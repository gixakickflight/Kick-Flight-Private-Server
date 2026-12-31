using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.BalanceUpdates;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>Kickers, on the repository masters with panel-like overrides on top.</summary>
public sealed class BalanceUpdatesKickerTests(ITestOutputHelper output) : IDisposable
{
    private static readonly string Root = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
    private static readonly NameCatalog Catalog = NameCatalog.Load();
    private readonly string _directory = Directory.CreateTempSubdirectory("balance-kickers-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>One edited cell, in the row with this id.</summary>
    private sealed record Edit(string Table, int Id, string Column, double Value);

    private BalanceSnapshot Snapshot(params Edit[] edits)
    {
        var overrides = Path.Combine(_directory, "overrides", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(overrides);
        foreach (var table in edits.GroupBy(edit => edit.Table))
        {
            var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "config", $"masters_{table.Key}.json")))!
                .AsArray();
            foreach (var edit in table)
            {
                var row = rows.Single(r => (int)r!["id"]! == edit.Id)!.AsObject();
                Assert.True(row.ContainsKey(edit.Column), $"{edit.Table}.{edit.Column}");
                row[edit.Column] = edit.Value;
            }

            File.WriteAllText(Path.Combine(overrides, $"masters_{table.Key}.json"), rows.ToJsonString());
        }

        return SnapshotExtractor.Extract(
            BalanceMasters.Load(new MasterOverrides(overrides, Root), Root), DateTimeOffset.UnixEpoch);
    }

    private IReadOnlyList<BalanceChange> Changes(Edit[] before, Edit[] after) =>
        BalanceDiff.Compare(Snapshot(before), Snapshot(after));

    private static string Render(IReadOnlyList<BalanceChange> changes, string language = "en") =>
        BalanceMarkdown.Render(changes, Catalog, language).Markdown;

    [Theory]
    [InlineData("en", "## Kickers", "### Buffs", "Movement speed: 10 → 11")]
    [InlineData("es", "## Kickers", "### Mejoras", "Velocidad de movimiento: 10 → 11")]
    [InlineData("ja", "## キッカー", "### 強化", "移動速度: 10 → 11")]
    [InlineData("zh", "## Kicker", "### 增强", "移动速度: 10 → 11")]
    [InlineData("pt", "## Kickers", "### Melhorias", "Velocidade de movimento: 10 → 11")]
    public void AKickerOverrideIsOneLineInEveryLanguage(string language, string part, string section, string line)
    {
        var changes = Changes([], [new("kicker_parameter", 1, "speed", 11)]);

        var markdown = Render(changes, language);

        Assert.Contains($"\n{part}\n\n{section}\n\n- {{{{ Tsubame }}}}\n  - {line}\n", markdown);
    }

    [Fact]
    public void ComboStepsAreReportedSeparately()
    {
        var changes = Changes(
            [new("weapon_attack", 12, "coefficient", 1.0), new("weapon_attack", 13, "coefficient", 2.0)],
            [new("weapon_attack", 12, "coefficient", 1.2), new("weapon_attack", 13, "coefficient", 1.5)]);

        var markdown = Render(changes);

        Assert.Contains("### Adjustments", markdown);
        Assert.Contains("  - Basic attack, hit 2: x1.0 → x1.2\n", markdown);
        Assert.Contains("  - Basic attack, hit 3: x2.0 → x1.5\n", markdown);
    }

    [Fact]
    public void KickerSkillCooldownIsPublishedAndADiscSkillCooldownIsNot()
    {
        var changes = Changes(
            [new("skill", 20001, "coolTime", 15), new("skill", 1, "coolTime", 15)],
            [new("skill", 20001, "coolTime", 12), new("skill", 1, "coolTime", 12)]);

        var kicker = Assert.Single(changes, c => c.Kind == EntityKind.Kicker);
        Assert.Equal((1, ChangeDirection.Buff, ChangeVisibility.Numbers), (kicker.EntityId, kicker.Direction, kicker.Visibility));
        Assert.All(changes.Where(c => c.Kind == EntityKind.Disc),
            c => Assert.Equal(ChangeVisibility.Operator, c.Visibility));
        var markdown = Render(changes);
        Assert.Contains("  - Kicker skill cooldown: 15s → 12s\n", markdown);
        Assert.DoesNotContain("## Discs", markdown);
    }

    [Fact]
    public void ServeTimeOffsetsNeverAppear()
    {
        var changes = Changes(
            [new("skill", 20001, "coolTime", 15), new("special_skill_hit", 1, "fixedDamage", 500), new("kicker_ability", 1, "overlapCount", 1)],
            [new("skill", 20001, "coolTime", 12), new("special_skill_hit", 1, "fixedDamage", 600), new("kicker_ability", 1, "overlapCount", 2)]);

        Assert.Equal(3, changes.Count);
        Assert.Equal((15d, 12d), Values(changes, "skill.coolTime"));
        Assert.Equal((500d, 600d), Values(changes, "effect.specialHit.fixedDamage"));
        Assert.Equal((1d, 2d), Values(changes, "overlapCount"));
        Assert.Contains("Special skill damage: 500 → 600", Render(changes));

        static (double?, double?) Values(IEnumerable<BalanceChange> changes, string suffix)
        {
            var change = Assert.Single(changes, c => c.Field.EndsWith(suffix, StringComparison.Ordinal));
            return (change.Before, change.After);
        }
    }

    [Fact]
    public void APassiveChangeIsALineWithoutNumbers()
    {
        var changes = Changes([], [new("kicker_ability", 1, "value", 123)]);

        var change = Assert.Single(changes);
        Assert.Equal((EntityKind.Kicker, ChangeVisibility.Line), (change.Kind, change.Visibility));
        Assert.Contains("-> 123", change.Note);
        var markdown = Render(changes);
        Assert.Contains("  - Effect adjusted: passive ability\n", markdown);
        Assert.DoesNotContain("123", markdown);
    }

    [Fact]
    public void AFixedDamageSwitchIsNeutralAndHidesTheCoefficient()
    {
        var switched = Changes([], [new("weapon_attack_hit", 11, "fixedDamage", 900)]);
        Assert.Equal((ChangeDirection.Neutral, ChangeVisibility.Line),
            (Assert.Single(switched).Direction, switched[0].Visibility));
        Assert.Contains("Effect adjusted: basic attack, hit 1", Render(switched));

        Edit fixedDamage = new("weapon_attack_hit", 11, "fixedDamage", 900);
        var before = Snapshot(fixedDamage);
        var after = Snapshot(fixedDamage, new("weapon_attack", 11, "coefficient", 9));
        Assert.Equal(ChangeVisibility.Operator, Assert.Single(BalanceDiff.Compare(before, after)).Visibility);
        Assert.Equal([new BalanceNote("may_not_affect_game", EntityKind.Kicker, 1)], BalanceDiff.Notes(before, after));
    }

    [Fact]
    public void EveryRecordedKickerValueRendersInEveryLanguage()
    {
        var before = Snapshot();
        var kickers = new SortedDictionary<int, EntityStats>();
        foreach (var (id, stats) in before.Kickers)
        {
            kickers[id] = new EntityStats(
                Bump(stats.Fields),
                new(stats.Effects.ToDictionary(e => e.Key, e => Bump(e.Value)), StringComparer.Ordinal));
        }

        var changes = BalanceDiff.Compare(before, BalanceSnapshot.Create(before.Discs, before.TakenAt, kickers: kickers));

        Assert.Equal(14, changes.Select(c => c.EntityId).Distinct().Count());
        Assert.All(BalanceMarkdown.SupportedLanguages,
            language => Assert.Equal(14, Render(changes, language).Split("{{").Length - 1));
        output.WriteLine(Render(changes));
        output.WriteLine(Render(changes, "es"));

        static SortedDictionary<string, double> Bump(SortedDictionary<string, double> values) =>
            new(values.ToDictionary(v => v.Key, v => v.Value + 1), StringComparer.Ordinal);
    }

    [Fact]
    public void AnOlderSchemaSnapshotYieldsNoKickerChanges()
    {
        var after = Snapshot();
        var stored = JsonSerializer.SerializeToNode(BalanceSnapshot.Create(after.Discs, after.TakenAt, schemaVersion: 1))!;
        Assert.True(stored.AsObject().Remove("Kickers"));
        var older = stored.Deserialize<BalanceSnapshot>()!;

        Assert.Empty(older.Kickers);
        Assert.Empty(BalanceDiff.Compare(older, after));
        Assert.Empty(BalanceDiff.Notes(older, after));
    }

    private BalanceUpdatesService Boot(BalanceSnapshot live, BalanceSnapshot shipped)
    {
        var service = new BalanceUpdatesService(
            new BalancePostStore(Path.Combine(_directory, "store")), () => live, snapshot => shipped with { Kickers = snapshot.Kickers },
            Catalog, new NullBalanceTranslationQueue(), TimeProvider.System, NullLogger.Instance, () => shipped);
        service.Initialize();
        return service;
    }

    [Fact]
    public void DiscsAndKickersShareTheFirstDraftWithTheShippedKickersAsBaseline()
    {
        var shipped = Snapshot();
        // Both are panel edits: they differ from the shipped config.
        var live = Snapshot(new("kicker_parameter", 1, "speed", 11), new("disc", 3010001, "maxHp", 9999));

        var service = Boot(live, shipped);

        var draft = service.Get(service.Status.AutoDraftId!);
        Assert.Equal(BalancePostKinds.Initial, draft.Kind);
        Assert.Equal("Balance changes so far", draft.Working.Title);
        Assert.Contains("## Discs", draft.Working.Body);
        Assert.Contains("{{ Leorex }}: HP (Lv 10)", draft.Working.Body);
        Assert.Contains("## Kickers", draft.Working.Body);
        Assert.Contains("- {{ Tsubame }}\n  - Movement speed: 10 → 11\n", draft.Working.Body);
        Assert.Equal([EntityKind.Disc, EntityKind.Kicker], draft.Changes.Select(c => c.Kind));
        output.WriteLine(draft.Working.Body);
        output.WriteLine(draft.Working.Translations["es"].Body);
        Assert.Equal(BalancePostStatuses.Published, service.Publish(draft.Id, draft.Revision, "ana").Status);
    }

    [Fact]
    public void AMissingKickerFailsTheDiff()
    {
        var all = Snapshot();
        Boot(all, all);
        var kickers = new SortedDictionary<int, EntityStats>(all.Kickers);
        kickers.Remove(14);

        var service = Boot(BalanceSnapshot.Create(all.Discs, all.TakenAt, kickers: kickers), all);

        Assert.Equal(("failed", "kickers_missing"), (service.Status.DiffState, service.Status.StoreError));
    }

    [Fact]
    public void NamesAndAliasesEachBelongToOneEntity()
    {
        var shared = Catalog.Entities
            .SelectMany(entity => entity.KnownNames.Select(name => (Name: NameCatalog.Normalise(name), Entity: entity)))
            .GroupBy(pair => pair.Name)
            .Where(group => group.Select(pair => (pair.Entity.Kind, pair.Entity.Id)).Distinct().Count() > 1)
            .Select(group => group.Key);

        Assert.Empty(shared);
    }

    [Theory]
    [InlineData("Coco Guamrail", 3)]
    [InlineData("anna  starling", 8)]
    [InlineData("アンナ", 8)]
    [InlineData("Buzzy Big", 12)]
    public void ResolverFindsKickers(string name, int id)
    {
        var match = Catalog.Resolve(name).Match!;

        Assert.Equal((EntityKind.Kicker, id), (match.Kind, match.Id));
    }

    [Fact]
    public void KickerNamesMatchTheTranslationsAndTheMaster()
    {
        var rows = File.ReadAllLines(Path.Combine(Root, "config", "i18n", "masters.psv"))
            .Select(line => line.Split('|')).Where(cells => cells.Length == 5)
            .GroupBy(cells => cells[0]).ToDictionary(g => g.Key, g => g.First());
        using var master = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "config", "masters_kicker.json")));
        var kickers = Catalog.Entities.Where(e => e.Kind == EntityKind.Kicker).ToList();

        Assert.Equal(master.RootElement.GetArrayLength(), kickers.Count);
        foreach (var row in master.RootElement.EnumerateArray())
        {
            var kicker = kickers.Single(k => k.Id == row.GetProperty("id").GetInt32());
            Assert.Equal(rows[row.GetProperty("name").GetString()!],
                new[] { "en", "ja", "es", "pt", "zh" }.Select(language => kicker.Names[language]));
        }
    }
}
