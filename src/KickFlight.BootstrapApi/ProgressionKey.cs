namespace KickFlight.BootstrapApi;

/// <summary>
/// What rank, ladder, win streak, mode wins and mode badges are stored under. The first three values are the client's
/// battleRuleType. King of the Hill is a Flag Flight rule type on the wire, so it gets its own key, derived from the
/// battle rule id. The numeric value is what gets persisted (player_ranks.battle_rule_type, streak and mode-win keys).
/// </summary>
public enum ProgressionKey
{
    Crystal = 1,
    Flag = 2,
    Ball = 3,
    KingOfTheHill = 10,
}

public static class ProgressionKeys
{
    /// <summary>
    /// The only mapping from a battle rule to its progression. <paramref name="kothEnabled"/> is the effective
    /// switch: while KotH is off, ids 9 and 10 are not KotH rows (the overlay also stays off when the ids are taken).
    /// </summary>
    public static ProgressionKey Resolve(int battleRuleId, int battleRuleType, bool kothEnabled) =>
        kothEnabled && battleRuleId is KothRules.CasualRuleId or KothRules.RankedRuleId
            ? ProgressionKey.KingOfTheHill
            : (ProgressionKey)battleRuleType;
}
