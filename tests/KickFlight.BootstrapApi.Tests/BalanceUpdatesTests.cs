using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.BalanceUpdates;
using Xunit;
using Xunit.Abstractions;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalanceUpdatesTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DiscReference Reference = DiscReference.Load();
    private static readonly DiscCatalog Catalog = DiscCatalog.FromReference(Reference);

    private static BalanceMasters Masters(
        double discCoefficient = 1, double skillCoefficient = 4, int hp = 8000, int cooldown = 35,
        int cooldownMin = 41, int skillCooldown = 35,
        string condition = """[{"id":1,"skillId":1,"conditionType":2,"triggerType":1,"duration":5,"effectValue":0.6}]""") =>
        new(
            $$"""[{"id":3010001,"skillId":1,"minHp":3000,"maxHp":{{hp}},"minAttack":200,"maxAttack":500,"minCoefficient":{{discCoefficient}},"maxCoefficient":{{discCoefficient}},"minCoolTime":{{cooldownMin}},"maxCoolTime":{{cooldown}}}]""",
            $$"""[{"id":1,"coolTime":{{skillCooldown}},"range":8,"speed":20,"coefficient":{{skillCoefficient}}}]""",
            condition, "[]", "[]", "[]", "[]");

    private static BalanceSnapshot Snapshot(BalanceMasters masters) => SnapshotExtractor.Extract(masters, Now);

    private static BalanceSnapshot Repository()
    {
        var root = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
        var noOverrides = new MasterOverrides(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), root);
        return Snapshot(BalanceMasters.Load(noOverrides, root));
    }

    [Fact]
    public void MovingAMultiplierFromDiscToSkillIsNoChange()
    {
        var before = Snapshot(Masters(discCoefficient: 4, skillCoefficient: 1));
        var after = Snapshot(Masters(discCoefficient: 1, skillCoefficient: 4));

        Assert.Empty(BalanceDiff.Compare(before, after));
        Assert.Equal(before.Hash, after.Hash);
    }

    [Fact]
    public void RepositorySnapshotHoldsValuesWithoutAntiTamperOffsets()
    {
        var leorex = Repository().Discs[3010001].Fields;

        Assert.Equal(3128, leorex[BalanceFields.HpMin]);
        Assert.Equal(8024, leorex[BalanceFields.HpMax]);
        Assert.Equal(220, leorex[BalanceFields.AttackMin]);
        Assert.Equal(563, leorex[BalanceFields.AttackMax]);
        Assert.Equal(35, leorex[BalanceFields.SkillCooldown]);
    }

    [Fact]
    public void MixedChangesAreAnAdjustment()
    {
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(hp: 9000, skillCoefficient: 3)));

        Assert.Equal(ChangeGroup.Adjustment, BalanceDiff.GroupOf(changes));
        Assert.Contains(changes, c => c.Field == BalanceFields.HpMax && c.Direction == ChangeDirection.Buff);
        Assert.Contains(changes, c => c.Field == BalanceFields.DamageMax && c.Direction == ChangeDirection.Nerf);
    }

    [Fact]
    public void LowerDiscCooldownIsAPublishedBuffShownAtMaxLevel()
    {
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(cooldown: 30, cooldownMin: 36)));

        Assert.All(changes, c => Assert.True(c.PublicSafe && c.Direction == ChangeDirection.Buff));
        var markdown = BalanceMarkdown.Render(changes, Catalog, "en").Markdown;
        Assert.Contains("## Buffs", markdown);
        Assert.Contains("- {{ Leorex }}: cooldown 35s → 30s\n", markdown);
        Assert.DoesNotContain("Lv 1", markdown);
    }

    [Fact]
    public void LevelOneCooldownIsAddedWhenItMovesTheOtherWay()
    {
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(cooldown: 30, cooldownMin: 45)));

        var markdown = BalanceMarkdown.Render(changes, Catalog, "en").Markdown;
        Assert.Contains("## Adjustments", markdown);
        Assert.Contains("cooldown (Lv 1) 41s → 45s", markdown);
        Assert.Contains("cooldown 35s → 30s", markdown);
    }

    [Fact]
    public void SkillCooldownIsNeverPublishedAndDoesNotDecideTheGroup()
    {
        var alone = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(skillCooldown: 20)));
        var change = Assert.Single(alone);
        Assert.False(change.PublicSafe);
        Assert.Equal(ChangeDirection.Neutral, change.Direction);
        Assert.All(BalanceMarkdown.SupportedLanguages,
            language => Assert.DoesNotContain("{{", BalanceMarkdown.Render(alone, Catalog, language).Markdown));

        var withBuff = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(hp: 9000, skillCooldown: 20)));
        Assert.Equal(ChangeGroup.Buff, BalanceDiff.GroupOf(withBuff));
        Assert.Contains("- {{ Leorex }}: HP (Lv 10) 8000 → 9000\n",
            BalanceMarkdown.Render(withBuff, Catalog, "en").Markdown);
    }

    [Fact]
    public void AFieldUnknownToAnOlderSchemaIsNoChange()
    {
        var after = Snapshot(Masters());
        var discs = new SortedDictionary<int, DiscStats>();
        foreach (var (id, disc) in after.Discs)
        {
            var fields = new SortedDictionary<string, double>(disc.Fields, StringComparer.Ordinal);
            fields.Remove(BalanceFields.Range);
            discs[id] = new DiscStats(fields, new(StringComparer.Ordinal));
        }

        var older = BalanceSnapshot.Create(discs, Now, schemaVersion: after.SchemaVersion - 1);

        Assert.Empty(BalanceDiff.Compare(older, after));
    }

    [Fact]
    public void ARemovedEffectIsReportedWithoutNumbers()
    {
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(condition: "[]")));

        Assert.False(Assert.Single(changes).PublicSafe);
        Assert.Contains("Effect adjusted: status effect", BalanceMarkdown.Render(changes, Catalog, "en").Markdown);
    }

    [Theory]
    // Beneficial on self or own team, harmful on the enemy, harmful on self.
    [InlineData(1, 3, 1.5, ChangeDirection.Buff)]
    [InlineData(4, 3, 0.5, ChangeDirection.Buff)]
    [InlineData(11, 6, 0.1, ChangeDirection.Buff)]
    [InlineData(8, 1, 0, ChangeDirection.Buff)]
    [InlineData(2, 1, 0.4, ChangeDirection.Buff)]
    [InlineData(17, 5, 0.2, ChangeDirection.Buff)]
    [InlineData(9, 3, 0, ChangeDirection.Nerf)]
    [InlineData(4, 3, 1.5, ChangeDirection.Nerf)]
    // Unknown target, polarity or condition.
    [InlineData(8, 4, 0, ChangeDirection.Neutral)]
    [InlineData(1, 1, 1.5, ChangeDirection.Neutral)]
    [InlineData(1, 3, 1, ChangeDirection.Neutral)]
    [InlineData(34, 3, 2, ChangeDirection.Neutral)]
    public void ConditionDurationHasADirectionOnlyWhenAllowed(
        int type, int trigger, double value, ChangeDirection longer)
    {
        BalanceSnapshot With(int duration) => Snapshot(Masters(condition: string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $$"""[{"id":1,"skillId":1,"conditionType":{{type}},"triggerType":{{trigger}},"duration":{{duration}},"effectValue":{{value}}}]""")));

        var change = Assert.Single(BalanceDiff.Compare(With(5), With(8)));

        Assert.Equal((longer, true), (change.Direction, change.PublicSafe));
        Assert.Contains("effect duration 5s → 8s",
            BalanceMarkdown.Render([change], Catalog, "en").Markdown);
    }

    private static BalanceSnapshot Trap(int type, double duration, double radius = 3) => Snapshot(Masters() with
    {
        SkillTrap = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $$"""[{"id":1,"skillId":1,"trapType":{{type}},"duration":{{duration}},"radius":{{radius}}}]"""),
    });

    [Theory]
    [InlineData(3, ChangeDirection.Buff)]
    [InlineData(7, ChangeDirection.Neutral)]
    [InlineData(10, ChangeDirection.Neutral)]
    public void TrapDurationIsABuffOnlyForLastingTraps(int type, ChangeDirection longer)
    {
        var change = Assert.Single(BalanceDiff.Compare(Trap(type, 5), Trap(type, 8)));

        Assert.Equal((longer, true), (change.Direction, change.PublicSafe));
    }

    [Theory]
    [InlineData("en", "Effect adjusted: area")]
    [InlineData("es", "Efecto ajustado: área")]
    [InlineData("ja", "効果を調整： 範囲")]
    [InlineData("zh", "效果调整： 范围")]
    [InlineData("pt", "Efeito ajustado: área")]
    public void RadiusIsAPublicAreaLineWithoutNumbers(string language, string line)
    {
        var change = Assert.Single(BalanceDiff.Compare(Trap(1, 5), Trap(1, 5, radius: 4.5)));

        Assert.Equal((ChangeDirection.Neutral, false), (change.Direction, change.PublicSafe));
        Assert.Equal("effect.trap:1.radius: 3 -> 4.5", change.Note);
        Assert.Contains($"- {{{{ Leorex }}}}: {line}\n", BalanceMarkdown.Render([change], Catalog, language).Markdown);
    }

    [Fact]
    public void RangeAndSpeedArePublicLinesWithoutNumbers()
    {
        var after = Masters();
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(after with
        {
            Skill = after.Skill.Replace("\"range\":8,\"speed\":20", "\"range\":9,\"speed\":25"),
        }));

        Assert.All(changes, c => Assert.Equal((ChangeDirection.Neutral, false), (c.Direction, c.PublicSafe)));
        Assert.Equal(["range: 8 -> 9", "speed: 20 -> 25"], changes.Select(c => c.Note).Order(StringComparer.Ordinal));
        var markdown = BalanceMarkdown.Render(changes, Catalog, "en").Markdown;
        Assert.Contains("Effect adjusted: range", markdown);
        Assert.Contains("Effect adjusted: speed", markdown);
        Assert.DoesNotContain("→", markdown);
    }

    [Fact]
    public void ChangesThatVanishWhenRoundedAreSkipped()
    {
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(skillCoefficient: 4.001)));

        Assert.Empty(changes);
    }

    [Fact]
    public void HashAndSnapshotSurviveRowReorderingAndJsonRoundTrip()
    {
        const string rows = """[{"id":1,"skillId":1,"conditionType":2,"triggerType":1,"duration":5},{"id":2,"skillId":1,"conditionType":2,"triggerType":1,"duration":9}]""";
        var reordered = new JsonArray(JsonNode.Parse(rows)!.AsArray().Reverse().Select(r => r!.DeepClone()).ToArray());
        var first = Snapshot(Masters(condition: rows));
        var second = SnapshotExtractor.Extract(Masters(condition: reordered.ToJsonString()), Now.AddDays(1));
        var restored = JsonSerializer.Deserialize<BalanceSnapshot>(JsonSerializer.Serialize(first))!;

        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(first.Hash, BalanceSnapshot.ComputeHash(restored.SchemaVersion, restored.Discs));
    }

    [Fact]
    public void IdenticalRepositoryDataGivesAnEmptyDiff()
    {
        Assert.Empty(BalanceDiff.Compare(Repository(), Repository()));
    }

    [Fact]
    public void AllTemplatesListTheSameDiscsAndNumbers()
    {
        var live = Repository();
        var changes = BalanceDiff.Compare(Reference.ComposeBaseline(live), live);
        Assert.NotEmpty(changes);

        static List<string> Facts(string markdown) => markdown.Split('\n')
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
            .Select(line => line[..(line.IndexOf("}}", StringComparison.Ordinal) + 2)] + " " + string.Join(' ',
                System.Text.RegularExpressions.Regex.Matches(line[line.IndexOf("}}", StringComparison.Ordinal)..],
                    @"x?\d+(\.\d+)?s? → x?\d+(\.\d+)?s?").Select(m => m.Value)))
            .ToList();

        var english = Facts(BalanceMarkdown.Render(changes, Catalog, "en", BalancePostKind.Initial).Markdown);
        foreach (var language in BalanceMarkdown.SupportedLanguages)
        {
            var post = BalanceMarkdown.Render(changes, Catalog, language, BalancePostKind.Initial);
            Assert.Equal(english, Facts(post.Markdown));
        }

        // Summary of the first post against the repository config, shown with a verbose test logger.
        output.WriteLine(BalanceMarkdown.Render(changes, Catalog, "en", BalancePostKind.Initial).Markdown);
        foreach (var group in changes.GroupBy(c => c.DiscId).GroupBy(g => BalanceDiff.GroupOf(g)))
        {
            output.WriteLine($"{group.Key}: {group.Count()}");
        }

        foreach (var change in changes) output.WriteLine($"{change.DiscId} {change.Note}");
    }

    [Fact]
    public void EmbeddedReferenceMatchesTheDiscCards()
    {
        var path = Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory), "docs", "disc_cards.json");
        var cards = JsonNode.Parse(File.ReadAllText(path))!["cards"]!.AsArray();

        Assert.Equal(cards.Count, Reference.Discs.Count);
        var byId = Reference.Discs.ToDictionary(d => d.Id);
        foreach (var card in cards)
        {
            var disc = byId[(int)card!["discId"]!];
            var coefficient = ((string?)card["coefficient_appliv"])?.Split('×')[0];
            Assert.Equal((string?)card["name"], disc.Name);
            Assert.Equal((string?)card["name_jp"], disc.NameJa);
            Assert.Equal((double)card["lv1"]!["hp"]!, disc.Lv1.Hp);
            Assert.Equal((double)card["lv10"]!["hp"]!, disc.Lv10.Hp);
            Assert.Equal((double)card["lv1"]!["atk"]!, disc.Lv1.Atk);
            Assert.Equal((double)card["lv10"]!["atk"]!, disc.Lv10.Atk);
            Assert.Equal((double)card["lv1"]!["coolTime"]!, disc.Lv1.CoolTime);
            Assert.Equal((double)card["lv10"]!["coolTime"]!, disc.Lv10.CoolTime);
            Assert.Equal(
                coefficient is null ? null : (double?)double.Parse(coefficient, System.Globalization.CultureInfo.InvariantCulture),
                disc.Coefficient);
        }
    }

    [Theory]
    [InlineData("Fairy Lizard")]
    [InlineData("  fairy    LIZARD ")]
    [InlineData("フェアリザード")]
    public void ResolverFindsEitherLanguage(string name)
    {
        Assert.Equal(3010029, Catalog.Resolve(name).Match?.Id);
    }

    [Theory]
    [InlineData("Airy Lizard")]
    [InlineData("Fairy Lizzard")]
    [InlineData("fairylizard")]
    public void ResolverSuggestsTheClosestDisc(string name)
    {
        var resolution = Catalog.Resolve(name);

        Assert.Null(resolution.Match);
        Assert.Equal("Fairy Lizard", resolution.Suggestions[0].NameEn);
    }
}
