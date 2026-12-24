using System.Text.Json;

namespace KickFlight.BootstrapApi;

/// <summary>
/// The ranked mode rotates in hour blocks, indexed by the JST (UTC+9) hour of day because that is what the daily
/// client schedule is evaluated in. Both the mode count without KotH (3) and with it (4) divide 24, so the slots
/// stay continuous across midnight.
/// </summary>
public static class RankedModeRotation
{
    public const int CrystalRuleId = 7;
    public const int FlagRuleId = 8;
    public const int RapidBallRuleId = 4;
    private static readonly int[] Modes = [CrystalRuleId, FlagRuleId, RapidBallRuleId];
    private static readonly int[] ModesWithKoth = [.. Modes, KothRules.RankedRuleId];

    public static int RuleIdAt(DateTimeOffset utcNow, bool koth = false)
    {
        var modes = koth ? ModesWithKoth : Modes;
        return modes[utcNow.ToOffset(TimeSpan.FromHours(9)).Hour % modes.Length];
    }

    public static bool IsRankedRule(int ruleId, bool koth = false) =>
        (koth ? ModesWithKoth : Modes).Contains(ruleId);

    /// <summary>
    /// The served RankerMatchBattleSchedule: one row per JST hour for each seasonMatchBattleRuleType group.
    /// </summary>
    /// <remarks>
    /// BattleScheduleUtil.GetBattleViewRuleInfo asks for the ranker schedule of the in-date season rule. With no
    /// season rule in date it passes -1, and RankerMatchBattleScheduleMaster.GetRankerMatchSchedule filters the
    /// rows down to <c>seasonMatchBattleRuleType == -1</c> (the predicate compares the raw value, -1 included).
    /// Those rows are therefore the rotation the client actually uses, so they must be present and cover every
    /// hour; the 1/2/3 rows are kept for the in-season path and are harmless otherwise.
    ///
    /// The window format matches the client: the start and end of each row are combined with today's JST date and
    /// TimeUtil.InRange keeps <c>start &lt;= now &lt; end</c> (end exclusive). When the end hour is earlier than the
    /// start hour GetRankerMatchSchedule adds one day to the end before the check, so the 23:00 row "23:00:00" ->
    /// "00:00:00" is really [23:00, 00:00 next day): the 24 hourly windows partition the day with no gap and no
    /// overlap. Using "23:59:59" there would leave the last second of the day uncovered.
    /// </remarks>
    public static string BuildScheduleJson(bool koth = false)
    {
        var modes = koth ? ModesWithKoth : Modes;
        var rows = new List<object>(48);
        var sortOrderByType = new int[Modes.Length];
        for (var hour = 0; hour < 24; hour++)
        {
            var modeIndex = hour % modes.Length;
            var battleRuleId = modes[modeIndex];
            // The 1/2/3 values are the client's BattleRuleType enum, which has no fourth member: KotH is a Flag rule.
            var seasonRuleType = battleRuleId == KothRules.RankedRuleId ? KothRules.BattleRuleType : modeIndex + 1;
            sortOrderByType[seasonRuleType - 1]++;
            var nextHour = (hour + 1) % 24;
            var startTime = $"{hour:00}:00:00";
            var endTime = $"{nextHour:00}:00:00";
            // Ids order the client's list (GetRankerMatchSchedule sorts by MasterData.Id), so the -1 rows use a
            // second, disjoint id block and stay in hour order inside their own group.
            rows.Add(new
            {
                id = hour + 1,
                seasonMatchBattleRuleType = seasonRuleType,
                groupId = 1,
                startTime,
                endTime,
                battleRuleId,
                sortOrder = sortOrderByType[seasonRuleType - 1]
            });
            rows.Add(new
            {
                id = hour + 25,
                seasonMatchBattleRuleType = -1,
                groupId = 1,
                startTime,
                endTime,
                battleRuleId,
                sortOrder = hour + 1
            });
        }

        return JsonSerializer.Serialize(rows);
    }
}
