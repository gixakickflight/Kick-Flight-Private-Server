using KickFlight.BootstrapApi.BalanceUpdates;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>First run against shipped config and reference data, cooldown levels, and values to check.</summary>
public sealed class BalanceUpdatesFirstRunTests : IDisposable
{
    private const int Leorex = 3010001;
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly NameCatalog Catalog = NameCatalog.FromReference(DiscReference.Load());
    private readonly string _directory = Directory.CreateTempSubdirectory("balance-first-run-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static BalanceMasters Masters(
        double coefficient = 1, int range = 8, int speed = 20, double effectValue = 1.2, int distance = 3,
        int cooldownMin = 41, int cooldownMax = 35, int skillCooldown = 35, int targetArea = 1, int attribute = 1) =>
        new(
            $$"""[{"id":{{Leorex}},"skillId":1,"minHp":3000,"maxHp":8000,"minAttack":200,"maxAttack":500,"minCoefficient":1,"maxCoefficient":1,"minCoolTime":{{cooldownMin}},"maxCoolTime":{{cooldownMax}}}]""",
            $$"""[{"id":1,"coolTime":{{skillCooldown}},"range":{{range}},"speed":{{speed}},"coefficient":{{coefficient}},"targetAreaType":{{targetArea}},"attributeType":{{attribute}}}]""",
            $$"""[{"id":105,"skillId":1,"conditionType":2,"triggerType":1,"duration":5,"effectValue":{{effectValue}}}]""",
            "[]",
            $$"""[{"id":1,"skillId":1,"distance":{{distance}},"speed":10}]""",
            "[]", "[]");

    private static BalanceSnapshot Snapshot(BalanceMasters masters) => SnapshotExtractor.Extract(masters, Now);

    private BalanceUpdatesService Boot(BalanceMasters live, BalanceMasters shipped, double reference)
    {
        var data = new DiscReference(Now,
        [
            new ReferenceDisc(Leorex, "Leorex", "Leorex",
                new ReferenceLevel(3000, 200, 41), new ReferenceLevel(8000, 500, 35), reference),
        ]);
        var service = new BalanceUpdatesService(
            new BalancePostStore(_directory), () => Snapshot(live), data.ComposeBaseline, Catalog,
            new NullBalanceTranslationQueue(), TimeProvider.System, NullLogger.Instance, () => Snapshot(shipped));
        service.Initialize();
        Assert.Equal("ready", service.Status.DiffState);
        return service;
    }

    private static BalanceUpdatePost Initial(BalanceUpdatesService service) => service.Get(service.Status.AutoDraftId!);

    [Fact]
    public void AnEditBackToTheReferenceValueIsInTheInitialDraftAgainstTheShippedOne()
    {
        // Shipped x1 (the reference says x0.8 here), and the panel set it to the reference value.
        var service = Boot(Masters(coefficient: 0.8), Masters(coefficient: 1), reference: 0.8);

        var draft = Initial(service);
        Assert.Contains("damage x1 → x0.8", draft.Working.Body);
        Assert.Single(service.List());
    }

    [Fact]
    public void AnEditWhereTheReferenceDiffersFromBothStartsAtTheShippedValue()
    {
        var service = Boot(Masters(coefficient: 3), Masters(coefficient: 4), reference: 5);

        Assert.Contains("damage x4 → x3", Initial(service).Working.Body);
        Assert.Single(service.List());
    }

    [Fact]
    public void AnUntouchedValueThatDiffersFromTheReferenceIsOnlyACorrection()
    {
        var service = Boot(Masters(coefficient: 4), Masters(coefficient: 4), reference: 5);

        Assert.Null(service.Status.AutoDraftId);
        Assert.Contains("damage x5 → x4", service.Get(BalanceUpdatesService.CorrectionsPostId).Working.Body);
    }

    [Fact]
    public void RangeSpeedAndSubTableEditsAreInTheInitialDraft()
    {
        var service = Boot(
            Masters(range: 10, speed: 25, effectValue: 1.25, distance: 4), Masters(), reference: 1);

        var draft = Initial(service);
        Assert.Equal(
            [
                "effect.blowOff.distance", "effect.condition:2:1.effectValue", "range", "speed",
            ],
            draft.Changes.Select(c => c.Field).Order(StringComparer.Ordinal));
        Assert.Contains("Effect adjusted: range", draft.Working.Body);
        Assert.Contains("Effect adjusted: speed", draft.Working.Body);
        Assert.Contains("Effect adjusted: knockback", draft.Working.Body);
        Assert.Contains("Effect adjusted: status effect", draft.Working.Body);
        Assert.Single(service.List());
    }

    [Fact]
    public void TargetAreaAndAttributeAreForStaffOnly()
    {
        var changes = BalanceDiff.Compare(Snapshot(Masters()), Snapshot(Masters(targetArea: 2, attribute: 3)));

        Assert.Equal(["attributeType", "targetAreaType"], changes.Select(c => c.Field).Order(StringComparer.Ordinal));
        Assert.All(changes, c => Assert.Equal(ChangeVisibility.Operator, c.Visibility));
        Assert.DoesNotContain("{{", BalanceMarkdown.Render(changes, Catalog, "en").Markdown);
    }

    [Fact]
    public void ARestartAfterTheFirstRunRepeatsNothing()
    {
        var live = Masters(coefficient: 3, range: 10);
        var shipped = Masters(coefficient: 4);
        var service = Boot(live, shipped, reference: 5);
        var draft = Initial(service);

        service = Boot(live, shipped, reference: 5);
        Assert.Equal((draft.Id, draft.Revision), (Initial(service).Id, Initial(service).Revision));
        service.Publish(draft.Id, draft.Revision, "ana");

        service = Boot(live, shipped, reference: 5);
        Assert.Null(service.Status.AutoDraftId);
        Assert.Single(service.List());
    }

    [Theory]
    // Same value at both levels, before and after: no level.
    [InlineData(30, 30, 20, 20, "- {{ Leorex }}: cooldown 30s → 20s\n")]
    // Different values: the level is named, and level 1 is left out when it moves the same way.
    [InlineData(41, 35, 36, 30, "- {{ Leorex }}: cooldown (Lv 10) 35s → 30s\n")]
    [InlineData(35, 35, 35, 30, "- {{ Leorex }}: cooldown (Lv 10) 35s → 30s\n")]
    // It now grows with the level: both, even though both got shorter.
    [InlineData(23, 20, 12, 14, "- {{ Leorex }}: cooldown (Lv 10) 20s → 14s; cooldown (Lv 1) 23s → 12s\n")]
    public void CooldownLinesNameTheLevelWhenTheLevelsDiffer(int min, int max, int newMin, int newMax, string line)
    {
        var changes = BalanceDiff.Compare(
            Snapshot(Masters(cooldownMin: min, cooldownMax: max)),
            Snapshot(Masters(cooldownMin: newMin, cooldownMax: newMax)));

        Assert.Contains(line, BalanceMarkdown.Render(changes, Catalog, "en").Markdown);
    }

    private static string[] Checks(BalanceSnapshot before, BalanceSnapshot after) => BalanceDiff.Notes(before, after)
        .Where(note => note.Code == BalanceNoteCodes.CheckValue)
        .Select(note => note.Field!)
        .ToArray();

    [Fact]
    public void SuspiciousValuesAreMarkedForStaff()
    {
        var before = Snapshot(Masters(coefficient: 2, cooldownMin: 23, cooldownMax: 20));
        string[] After(BalanceMasters masters) => Checks(before, Snapshot(masters));

        // Exactly double or half is not marked; beyond that is.
        Assert.Empty(After(Masters(coefficient: 4, cooldownMin: 23, cooldownMax: 20)));
        Assert.Empty(After(Masters(coefficient: 1, cooldownMin: 23, cooldownMax: 20)));
        Assert.Equal(["damageMax", "damageMin"], After(Masters(coefficient: 5, cooldownMin: 23, cooldownMax: 20)).Order());
        Assert.Equal(["discCooldownMax"], After(Masters(coefficient: 2, cooldownMin: 12, cooldownMax: 14)));
        Assert.Equal(["skillCooldown"], After(Masters(coefficient: 2, cooldownMin: 23, cooldownMax: 20, skillCooldown: 1)));
        Assert.Empty(After(Masters(coefficient: 2, cooldownMin: 23, cooldownMax: 20, skillCooldown: 2)));
    }

    [Fact]
    public void AStatThatDropsToZeroIsMarkedEvenWhenItsNumbersAreNotPublished()
    {
        static BalanceSnapshot Kicker(double defense) => BalanceSnapshot.Create(
            new SortedDictionary<int, EntityStats>(), Now, kickers: new SortedDictionary<int, EntityStats>
            {
                [1] = new(new SortedDictionary<string, double> { ["defense"] = defense }, new()),
            });

        Assert.Equal(["defense"], Checks(Kicker(100), Kicker(0)));
        Assert.Empty(Checks(Kicker(100), Kicker(40)));
    }

    [Fact]
    public void ASuspiciousCorrectionCarriesTheNoteAndCanStillBePublished()
    {
        var service = Boot(Masters(coefficient: 4), Masters(coefficient: 4), reference: 1);

        var draft = service.Get(BalanceUpdatesService.CorrectionsPostId);
        Assert.Equal(
            ["damageMax", "damageMin"],
            draft.Notes.Where(n => n.Code == BalanceNoteCodes.CheckValue).Select(n => n.Field!).Order());
        Assert.Equal(BalancePostStatuses.Published, service.Publish(draft.Id, draft.Revision, "ana").Status);
    }
}
