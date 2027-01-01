using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.Otomo;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>
/// King of the Hill progression is separate from Flag Flight although both are battleRuleType 2: its own session ladder
/// (king_of_the_hill) and its own rule_type / rank_rule (10) in the battle fact economy's badge tracks read.
/// </summary>
public sealed partial class KothTests
{
    private const string Crystal = "crystal_scramble";
    private const string Flag = "flag_flight";
    private const string Ball = "rapid_ball";
    private const string Hill = "king_of_the_hill";

    private int Points(Session player, string ladder) => _otomo.PointsOf(player.Account, ladder);

    // The one battle.result fact reported for an entry.
    private static JsonElement BattleFact(Session player, string entryId) =>
        Assert.Single(OtomoTestEnvironment.Economy.FactReports, report => report.PlayerId == player.Account
            && report.Fact == DemoSessionApi.BattleFact && report.Key == "badge-battle:" + entryId && !report.Replayed).Fields;

    // UTC hour of the next ranked rotation slot of rule 10 (KothHour) or, two hours later, rule 8.
    private static DateTimeOffset NextHour(int ruleId)
    {
        var hour = ruleId == RankedModeRotation.FlagRuleId ? KothHour.AddHours(2) : KothHour;
        while (hour < DateTimeOffset.UtcNow) hour = hour.AddHours(4);
        Assert.Equal(ruleId == RankedModeRotation.FlagRuleId ? ruleId : KothRules.RankedRuleId,
            RankedModeRotation.RuleIdAt(hour, koth: true));
        return hour;
    }

    // A KotH-enabled server with a simulated clock and two players who can be matched against each other.
    private sealed record Arena(Clock Clock, HttpClient Client, BattleMatchmakingService Matchmaking, Session[] Players);

    private sealed record Match(string BattleId, string[] EntryIds, int[] Teams);

    private async Task<Arena> ArenaAsync()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var factory = Server(true, clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        return new Arena(clock, client, matchmaking, [await AuthAsync(client), await AuthAsync(client)]);
    }

    private static async Task<Match> MatchAsync(Arena arena, int ruleId)
    {
        arena.Clock.Now = NextHour(ruleId == RankedModeRotation.FlagRuleId ? ruleId : KothRules.RankedRuleId);
        using var cancel = new CancellationTokenSource();
        var entries = new List<(string EntryId, Task Stream, Writer Writer)>();
        foreach (var player in arena.Players)
        {
            using var entry = await PostAsync(arena.Client, player, "/battle/entry", new { battleRuleId = ruleId });
            var writer = new Writer();
            var stream = arena.Matchmaking.StreamAssignmentsAsync(
                entry.RootElement.GetProperty("battleEntryTicketId").GetString()!, writer, cancel.Token);
            entries.Add((entry.RootElement.GetProperty("battleEntryId").GetString()!, stream, writer));
        }
        foreach (var e in entries) await e.Writer.Final.WaitAsync(TimeSpan.FromSeconds(20));
        var contexts = entries.Select(e => arena.Matchmaking.GetBadgeBattleContext(e.EntryId)!).ToArray();
        Assert.Equal(contexts[0].BattleId, contexts[1].BattleId);
        cancel.Cancel();
        foreach (var e in entries)
            try { await e.Stream; } catch (OperationCanceledException) { }
        return new Match(contexts[0].BattleId!, entries.Select(e => e.EntryId).ToArray(),
            contexts.Select(c => c.OwnTeamType!.Value).ToArray());
    }

    private static Task<JsonDocument> ResultAsync(Arena arena, Match match, int index, int own, int other) =>
        PostAsync(arena.Client, arena.Players[index], "/battle/result", new
        {
            battleEntryId = match.EntryIds[index],
            flagGoalCount = 2,
            enemyFlagDropCount = 1,
            teamScoreList = new[]
            {
                new { teamType = match.Teams[index], score = own }, new { teamType = 1 - match.Teams[index], score = other }
            },
            userScoreList = new[]
            {
                new { userId = arena.Players[index].PlayerId, score = 1, mvpFlag = false, aiFlag = false, breakawayFlag = false, badConnectionFlag = false }
            }
        });

    [Theory]
    [InlineData(KothRules.CasualRuleId)]
    [InlineData(KothRules.RankedRuleId)]
    [InlineData(2)]
    [InlineData(RankedModeRotation.FlagRuleId)]
    public async Task Flag_and_koth_rules_never_touch_each_others_progression(int ruleId)
    {
        var arena = await ArenaAsync();
        // Distinct standings, so that a mixed up read cannot pass by coincidence.
        foreach (var player in arena.Players)
        {
            _otomo.SeedRank(player.Account, Crystal, 1500);
            _otomo.SeedRank(player.Account, Flag, 3700);
            _otomo.SeedRank(player.Account, Ball, 2000);
            _otomo.SeedRank(player.Account, Hill, 4200);
        }
        var koth = ruleId is KothRules.CasualRuleId or KothRules.RankedRuleId;
        var ranked = ruleId is KothRules.RankedRuleId or RankedModeRotation.FlagRuleId;
        var (ladder, otherLadder) = koth ? (Hill, Flag) : (Flag, Hill);

        foreach (var (firstScore, secondScore) in new[] { (1, 0), (0, 1), (0, 0) })
        {
            var match = await MatchAsync(arena, ruleId);
            arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
            for (var i = 0; i < 2; i++)
            {
                var player = arena.Players[i];
                var (own, other) = i == 0 ? (firstScore, secondScore) : (secondScore, firstScore);
                var (before, untouched) = (Points(player, ladder), Points(player, otherLadder));
                using var result = await ResultAsync(arena, match, i, own, other);

                // Each ladder is priced by the rank it holds: Hill at rank_9, Flag at rank_8.
                var (win, loss) = ladder == Hill ? (40, -60) : (45, -55);
                var expected = before + (own > other ? win : own < other ? loss : 0);
                Assert.Equal(expected, Points(player, ladder));
                Assert.Equal(untouched, Points(player, otherLadder));
                Assert.Equal((1500, 2000), (Points(player, Crystal), Points(player, Ball)));

                // The wire keeps the client's type, with the standing of the ladder that moved.
                foreach (var (name, points) in new[] { ("beforeUserBattleRank", before), ("userBattleRank", expected) })
                {
                    var rank = result.RootElement.GetProperty(name);
                    Assert.Equal(KothRules.BattleRuleType, rank.GetProperty("battleRuleType").GetInt32());
                    Assert.Equal(points, rank.GetProperty("battlePoint").GetInt32());
                }

                // Badge tracks condition on these: 2 is Flag Flight's streak, objective and rank badges.
                var fact = BattleFact(player, match.EntryIds[i]);
                Assert.Equal(koth ? 10 : 2, fact.GetProperty("rule_type").GetInt32());
                Assert.Equal(ranked ? (koth ? 10 : 2) : 0, fact.GetProperty("rank_rule").GetInt32());
                Assert.Equal(koth ? 0 : 2, fact.GetProperty("flag_goals").GetInt32());
                Assert.Equal(koth ? 0 : 1, fact.GetProperty("flag_drops").GetInt32());
                Assert.True(fact.GetProperty("credited").GetBoolean());
                Assert.Equal(own > other, fact.GetProperty("won").GetBoolean());
            }
        }

        // Profile: exactly the client's three types, type 2 carrying Flag Flight only.
        using var detail = await PostAsync(arena.Client, arena.Players[0], "/user/detail",
            new { searchUserId = arena.Players[1].PlayerId.ToString() });
        var list = Find(detail.RootElement, "userBattleRankList")!.Value.EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, list.Select(r => r.GetProperty("battleRuleType").GetInt32()));
        Assert.Equal(Points(arena.Players[1], Flag), list[1].GetProperty("battlePoint").GetInt32());
    }

    private static JsonElement? Find(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty(name, out var found)) return found;
            foreach (var property in element.EnumerateObject())
                if (Find(property.Value, name) is { } nested) return nested;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (Find(item, name) is { } nested) return nested;
        }
        return null;
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(8, false)]
    [InlineData(9, true)]
    [InlineData(10, true)]
    public async Task Roster_and_guardian_rank_follow_the_rules_progression(int ruleId, bool koth)
    {
        var arena = await ArenaAsync();
        int[] flag = [16, 14], hill = [9, 11];
        for (var i = 0; i < 2; i++)
        {
            _otomo.SeedRank(arena.Players[i].Account, Flag, FakeOtomoSocial.TierMinPoints[flag[i] - 1]);
            _otomo.SeedRank(arena.Players[i].Account, Hill, FakeOtomoSocial.TierMinPoints[hill[i] - 1]);
        }
        var expected = koth ? hill : flag;

        var match = await MatchAsync(arena, ruleId);
        var roster = arena.Matchmaking.GetRoomRoster(match.BattleId);
        for (var i = 0; i < 2; i++)
        {
            var id = arena.Players[i].PlayerId.ToString();
            Assert.Equal(expected[i], Assert.Single(roster, p => p.userId == id).rank);
        }

        foreach (var player in arena.Players)
        {
            using var start = await PostAsync(arena.Client, player, "/battle/start",
                new { battleId = match.BattleId, battleRuleId = ruleId });
            var guardian = start.RootElement.GetProperty("guardianParameter");
            // The room's lowest human rank, in the standing of this rule.
            Assert.Equal(expected.Min(), guardian.GetProperty("rank").GetInt32());
            Assert.Equal(GuardianBalance.RowId(ruleId, expected.Min()), guardian.GetProperty("id").GetInt32());
        }
    }

    [Fact]
    public async Task Ranking_endpoints_serve_the_ladder_of_the_hours_rule()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var client = Server(true, clock).CreateClient();
        var flagPlayer = await AuthAsync(client);
        var hillPlayer = await AuthAsync(client);
        _otomo.SeedRank(flagPlayer.Account, Flag, 7500);
        _otomo.SeedRank(flagPlayer.Account, Hill, 900);
        _otomo.SeedRank(hillPlayer.Account, Flag, 500);
        _otomo.SeedRank(hillPlayer.Account, Hill, 3400);

        async Task<(Dictionary<long, int> Points, JsonElement Self)> Ranking()
        {
            using var response = await PostAsync(client, flagPlayer, "/ranking/index", new { });
            return (response.RootElement.GetProperty("battleRankingList").EnumerateArray().ToDictionary(
                    row => long.Parse(row.GetProperty("userId").GetString()!), row => row.GetProperty("battlePoint").GetInt32()),
                response.RootElement.GetProperty("battleRanking").Clone());
        }

        var hill = await Ranking();
        Assert.Equal((900, 3400), (hill.Points[flagPlayer.PlayerId], hill.Points[hillPlayer.PlayerId]));
        Assert.Equal(900, hill.Self.GetProperty("battlePoint").GetInt32());

        clock.Now = NextHour(RankedModeRotation.FlagRuleId);
        var flag = await Ranking();
        Assert.Equal((7500, 500), (flag.Points[flagPlayer.PlayerId], flag.Points[hillPlayer.PlayerId]));
        Assert.Equal(7500, flag.Self.GetProperty("battlePoint").GetInt32());
    }

    [Theory]
    [InlineData(2, 2, true, ProgressionKey.Flag)]
    [InlineData(8, 2, true, ProgressionKey.Flag)]
    [InlineData(9, 2, true, ProgressionKey.KingOfTheHill)]
    [InlineData(10, 2, true, ProgressionKey.KingOfTheHill)]
    [InlineData(10, 2, false, ProgressionKey.Flag)]
    [InlineData(7, 1, true, ProgressionKey.Crystal)]
    [InlineData(4, 3, true, ProgressionKey.Ball)]
    public void Progression_key_comes_from_the_rule_id_and_only_while_koth_is_on(
        int ruleId, int ruleType, bool enabled, ProgressionKey expected) =>
        Assert.Equal(expected, ProgressionKeys.Resolve(ruleId, ruleType, enabled));

    // Session refuses an award for a rule type its policy does not name, so every KotH result would be a 503.
    [Fact]
    public async Task Koth_stays_off_until_the_published_ladder_names_it()
    {
        var ladder = JsonNode.Parse(FakeOtomoSocial.DefaultLadderDocument())!;
        ladder["rule_types"] = new JsonArray(Crystal, Flag, Ball);
        _otomo.LadderDocument = ladder.ToJsonString();

        var off = await ServedAsync(false);
        var on = await ServedAsync(true);
        Assert.Equal(off.Version, on.Version);
        AssertNoKoth(on);

        var client = Server(true, new Clock(KothHour)).CreateClient();
        var player = await AuthAsync(client);
        using var home = await PostAsync(client, player, "/home/index", new { });
        Assert.Equal(3, Find(home.RootElement, "userBattleRankList")!.Value.GetArrayLength());
    }

    // The rows are laid over whatever the current release holds, so a publish neither drops them nor is lost under them.
    [Fact]
    public async Task A_new_release_keeps_the_koth_rows_and_one_that_cannot_carry_them_is_not_served()
    {
        var factory = Server(true);
        var client = factory.CreateClient();
        var masters = factory.Services.GetRequiredService<OtomoMasters>();
        var before = await ServedAsync(factory, client);

        var root = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
        var translation = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "config/masters_translation.json")))!.AsArray();
        translation[0]!["text"] = "Published later";
        _otomo.ReplaceMasterRows("kf.masters.translation", translation.ToJsonString());
        _otomo.Release = "test-release-2";
        Assert.True(await masters.RefreshAsync(CancellationToken.None));

        var after = await ServedAsync(factory, client);
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal("Published later", after.Table("Translation")[0]!["text"]!.GetValue<string>());
        string[] Koth(Served served) => served.Table("Translation").Select(r => r!["key"]!.GetValue<string>())
            .Where(k => k.StartsWith("koth.", StringComparison.Ordinal)).Order().ToArray();
        Assert.NotEmpty(Koth(after));
        Assert.Equal(Koth(before), Koth(after));
        Assert.Equal(before.Plain("BattleRule"), after.Plain("BattleRule"));

        // Rule id 9 taken by the release: the last catalogue that carries the mode stays.
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "config/masters_battle_rule.json")))!.AsArray();
        var taken = rules.First(r => Int(r, "id") == 2)!.DeepClone();
        taken["id"] = 9;
        rules.Add(taken);
        _otomo.ReplaceMasterRows("kf.masters.battle_rule", rules.ToJsonString());
        _otomo.Release = "test-release-3";
        await masters.RefreshAsync(CancellationToken.None);
        Assert.Equal(after.Version, (await ServedAsync(factory, client)).Version);
    }
}
