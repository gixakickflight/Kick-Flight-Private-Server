using System.Text.Json;
using Xunit;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>King of the Hill progression is separate from Flag Flight although both are battleRuleType 2.</summary>
public sealed partial class KothTests
{
    // Catalog honors that only Flag Flight progress may award (rank, win streak and flag objective stats).
    private static HashSet<int> FlagHonorIds()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "KickFlight.PrivateServer.sln"))) directory = directory.Parent!;
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "config/badge_rule_catalog.json")));
        var ids = new HashSet<int>();
        foreach (var entry in catalog.RootElement.GetProperty("entries").EnumerateArray())
        {
            if (!entry.TryGetProperty("requirements", out var requirements)
                || !requirements.TryGetProperty("kind", out var kind)) continue;
            var flag = kind.GetString() switch
            {
                "rank" => requirements.GetProperty("rule").GetInt32() == 2,
                "win_streak" or "mode_wins" => requirements.GetProperty("battleRuleType").GetInt32() == 2,
                "stat_total" => requirements.GetProperty("stat").GetString()!.StartsWith("flag_", StringComparison.Ordinal),
                _ => false
            };
            if (flag) ids.Add(entry.GetProperty("id").GetInt32());
        }
        Assert.NotEmpty(ids);
        return ids;
    }

    private sealed record Progress(RankState Crystal, RankState Flag, RankState Ball, RankState Koth,
        string FlagStats, string KothStats);

    private static Progress Snapshot(IPlayerStore store, long playerId)
    {
        var stats = store.TryLoad(playerId)?.BadgeStats ?? new BadgeStatState();
        string Mode(ProgressionKey key)
        {
            var streak = stats.WinStreaks.GetValueOrDefault((int)key);
            return $"wins={stats.ModeWins.GetValueOrDefault((int)key)} streak={streak?.Battles},{streak?.Current},{streak?.Best}";
        }
        return new Progress(
            store.LoadRank(playerId, ProgressionKey.Crystal), store.LoadRank(playerId, ProgressionKey.Flag),
            store.LoadRank(playerId, ProgressionKey.Ball), store.LoadRank(playerId, ProgressionKey.KingOfTheHill),
            $"{Mode(ProgressionKey.Flag)} goals={stats.Total(BadgeStatNames.FlagGoals)} drops={stats.Total(BadgeStatNames.FlagDrops)}",
            Mode(ProgressionKey.KingOfTheHill));
    }

    // UTC hour of the next ranked rotation slot of rule 10 (KothHour) or, two hours later, rule 8.
    private static DateTimeOffset NextHour(int ruleId)
    {
        var hour = ruleId == RankedModeRotation.FlagRuleId ? KothHour.AddHours(2) : KothHour;
        while (hour < DateTimeOffset.UtcNow) hour = hour.AddHours(4);
        Assert.Equal(ruleId == RankedModeRotation.FlagRuleId ? ruleId : KothRules.RankedRuleId,
            RankedModeRotation.RuleIdAt(hour, koth: true));
        return hour;
    }

    [Fact]
    public async Task Flag_and_koth_rules_never_touch_each_others_progression()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var factory = Server(true, clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        var store = factory.Services.GetRequiredService<IPlayerStore>();
        var players = new[] { await AuthAsync(client), await AuthAsync(client) };
        var flagHonors = FlagHonorIds();
        foreach (var player in players)
        {
            // Distinct standings, above any floor, so that a mixed up read cannot pass by coincidence.
            store.SaveRank(player.PlayerId, ProgressionKey.Flag, new RankState(3700, 8));
            store.SaveRank(player.PlayerId, ProgressionKey.KingOfTheHill, new RankState(4200, 9));
        }

        foreach (var ruleId in new[] { KothRules.CasualRuleId, KothRules.RankedRuleId, 2, RankedModeRotation.FlagRuleId })
        foreach (var (firstScore, secondScore) in new[] { (1, 0), (0, 1), (0, 0) })
        {
            var koth = ruleId is KothRules.CasualRuleId or KothRules.RankedRuleId;
            var ranked = ruleId is KothRules.RankedRuleId or RankedModeRotation.FlagRuleId;
            var entryTime = ruleId == RankedModeRotation.FlagRuleId ? NextHour(ruleId) : NextHour(KothRules.RankedRuleId);
            clock.Now = entryTime;
            using var cancel = new CancellationTokenSource();
            var entries = new List<(string EntryId, Task Stream, Writer Writer)>();
            foreach (var player in players)
            {
                using var entry = await PostAsync(client, player, "/battle/entry", new { battleRuleId = ruleId });
                var writer = new Writer();
                var stream = matchmaking.StreamAssignmentsAsync(
                    entry.RootElement.GetProperty("battleEntryTicketId").GetString()!, writer, cancel.Token);
                entries.Add((entry.RootElement.GetProperty("battleEntryId").GetString()!, stream, writer));
            }
            foreach (var e in entries) await e.Writer.Final.WaitAsync(TimeSpan.FromSeconds(20));
            var contexts = entries.Select(e => matchmaking.GetBadgeBattleContext(e.EntryId)!).ToArray();
            Assert.Equal(contexts[0].BattleId, contexts[1].BattleId);
            clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);

            for (var i = 0; i < 2; i++)
            {
                var player = players[i];
                var team = contexts[i].OwnTeamType!.Value;
                var (own, other) = i == 0 ? (firstScore, secondScore) : (secondScore, firstScore);
                var before = Snapshot(store, player.PlayerId);
                using var result = await PostAsync(client, player, "/battle/result", new
                {
                    battleEntryId = entries[i].EntryId,
                    flagGoalCount = 2,
                    enemyFlagDropCount = 1,
                    teamScoreList = new[] { new { teamType = team, score = own }, new { teamType = 1 - team, score = other } },
                    userScoreList = new[]
                    {
                        new { userId = player.PlayerId, score = 1, mvpFlag = false, aiFlag = false, breakawayFlag = false, badConnectionFlag = false }
                    }
                });
                var after = Snapshot(store, player.PlayerId);
                var context = $"rule {ruleId}, {own}-{other}";

                Assert.Equal(before.Crystal, after.Crystal);
                Assert.Equal(before.Ball, after.Ball);
                if (koth)
                {
                    Assert.True(before.Flag == after.Flag && before.FlagStats == after.FlagStats, context);
                    Assert.NotEqual(before.KothStats, after.KothStats);
                    Assert.DoesNotContain(result.RootElement.GetProperty("receivedUserHonorList").EnumerateArray(),
                        honor => flagHonors.Contains(honor.GetProperty("honorId").GetInt32()));
                }
                else
                {
                    Assert.True(before.Koth == after.Koth && before.KothStats == after.KothStats, context);
                    Assert.NotEqual(before.FlagStats, after.FlagStats);
                }

                var (was, now) = koth ? (before.Koth, after.Koth) : (before.Flag, after.Flag);
                Assert.Equal(ranked && own != other ? RankProgression.Apply(was, own > other) : was, now);
                var mode = koth ? after.KothStats : after.FlagStats;
                if (own <= other) Assert.Matches(@"streak=\d+,0,", mode);

                foreach (var (name, standing) in new[] { ("beforeUserBattleRank", was), ("userBattleRank", now) })
                {
                    var rank = result.RootElement.GetProperty(name);
                    Assert.Equal(2, rank.GetProperty("battleRuleType").GetInt32());
                    Assert.Equal(standing.BattlePoint, rank.GetProperty("battlePoint").GetInt32());
                    Assert.Equal(standing.Rank, rank.GetProperty("rank").GetInt32());
                }
            }

            cancel.Cancel();
            foreach (var e in entries)
                try { await e.Stream; } catch (OperationCanceledException) { }
        }

        // Home and profile: exactly the client's three types, type 2 carrying Flag Flight only.
        foreach (var player in players)
        {
            using var home = await PostAsync(client, player, "/home/index", new { });
            using var detail = await PostAsync(client, players[0], "/user/detail",
                new { searchUserId = player.PlayerId.ToString() });
            foreach (var document in new[] { home, detail })
            {
                var list = Find(document.RootElement, "userBattleRankList")!.Value.EnumerateArray().ToArray();
                Assert.Equal(new[] { 1, 2, 3 }, list.Select(r => r.GetProperty("battleRuleType").GetInt32()));
                var flag = store.LoadRank(player.PlayerId, ProgressionKey.Flag);
                Assert.Equal(flag.BattlePoint, list[1].GetProperty("battlePoint").GetInt32());
                Assert.Equal(flag.Rank, list[1].GetProperty("rank").GetInt32());
                Assert.NotEqual(store.LoadRank(player.PlayerId, ProgressionKey.KingOfTheHill).BattlePoint, flag.BattlePoint);
            }
        }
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

    // A KotH-enabled server with a simulated clock and two players who can be matched against each other.
    private sealed record Arena(Clock Clock, HttpClient Client, BattleMatchmakingService Matchmaking,
        IPlayerStore Store, Session[] Players);

    private sealed record Match(string BattleId, string[] EntryIds, int[] Teams);

    private async Task<Arena> ArenaAsync()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var factory = Server(true, clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        return new Arena(clock, client, matchmaking, factory.Services.GetRequiredService<IPlayerStore>(),
            [await AuthAsync(client), await AuthAsync(client)]);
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

    // The first player wins; returns the honors the result newly awarded to them.
    private static async Task<int[]> WinAsync(Arena arena, int ruleId)
    {
        var match = await MatchAsync(arena, ruleId);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        var player = arena.Players[0];
        using var result = await PostAsync(arena.Client, player, "/battle/result", new
        {
            battleEntryId = match.EntryIds[0],
            teamScoreList = new[]
            {
                new { teamType = match.Teams[0], score = 1 }, new { teamType = 1 - match.Teams[0], score = 0 }
            },
            userScoreList = new[]
            {
                new { userId = player.PlayerId, score = 1, mvpFlag = false, aiFlag = false, breakawayFlag = false, badConnectionFlag = false }
            }
        });
        return result.RootElement.GetProperty("receivedUserHonorList").EnumerateArray()
            .Select(honor => honor.GetProperty("honorId").GetInt32()).ToArray();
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
            var id = arena.Players[i].PlayerId;
            arena.Store.SaveRank(id, ProgressionKey.Flag, new RankState(RankProgression.FloorBattlePoint(flag[i]), flag[i]));
            arena.Store.SaveRank(id, ProgressionKey.KingOfTheHill, new RankState(RankProgression.FloorBattlePoint(hill[i]), hill[i]));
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
    public async Task Koth_wins_never_reach_a_flag_streak_or_rank_badge()
    {
        const int flagStreakHonor = 6010801; // Flag Flight Hero: 3 wins in a row
        const int flagRankHonor = 6010701;   // Flag Flight Meister: rank 13
        var flagHonors = FlagHonorIds();
        Assert.Contains(flagStreakHonor, flagHonors);
        Assert.Contains(flagRankHonor, flagHonors);
        var arena = await ArenaAsync();
        var playerId = arena.Players[0].PlayerId;
        // A KotH standing already at the Flag rank badge's threshold.
        arena.Store.SaveRank(playerId, ProgressionKey.KingOfTheHill, new RankState(RankProgression.FloorBattlePoint(13), 13));

        foreach (var ruleId in new[] { KothRules.RankedRuleId, KothRules.CasualRuleId, KothRules.RankedRuleId })
            Assert.DoesNotContain(await WinAsync(arena, ruleId), flagHonors.Contains);
        var state = arena.Store.TryLoad(playerId)!;
        Assert.Equal(3, state.BadgeStats.WinStreaks[(int)ProgressionKey.KingOfTheHill].Current);
        Assert.False(state.BadgeStats.WinStreaks.ContainsKey((int)ProgressionKey.Flag));
        Assert.DoesNotContain(state.UserHonorIds, flagHonors.Contains);

        // The Flag streak starts from zero: only the third Flag win awards it.
        Assert.DoesNotContain(flagStreakHonor, await WinAsync(arena, RankedModeRotation.FlagRuleId));
        Assert.DoesNotContain(flagStreakHonor, await WinAsync(arena, 2));
        Assert.Contains(flagStreakHonor, await WinAsync(arena, RankedModeRotation.FlagRuleId));
        Assert.DoesNotContain(flagRankHonor, arena.Store.TryLoad(playerId)!.UserHonorIds);
    }

    // One decided battle where the first player sends the given result; a moving distance above the cap voids the
    // stats but leaves the outcome, which is what rank trusts.
    private static async Task ReportAsync(Arena arena, Match match, int own, int other, bool rejected)
    {
        var player = arena.Players[0];
        using var result = await PostAsync(arena.Client, player, "/battle/result", new
        {
            battleEntryId = match.EntryIds[0],
            movingDistance = rejected ? BadgeStatLimits.MaxMovingDistanceMetres + 1 : 10,
            killCount = 1,
            teamScoreList = new[]
            {
                new { teamType = match.Teams[0], score = own }, new { teamType = 1 - match.Teams[0], score = other }
            },
            userScoreList = new[]
            {
                new { userId = player.PlayerId, score = 1, mvpFlag = true, aiFlag = false, breakawayFlag = false, badConnectionFlag = false }
            }
        });
    }

    [Fact]
    public async Task A_rejected_report_cuts_only_the_koth_streak_and_only_once()
    {
        var arena = await ArenaAsync();
        var playerId = arena.Players[0].PlayerId;
        BadgeStatState Stats() => arena.Store.TryLoad(playerId)!.BadgeStats;
        int Streak(ProgressionKey key) => Stats().WinStreaks[(int)key].Current;
        string Counters()
        {
            var stats = Stats();
            return JsonSerializer.Serialize(new
            {
                stats.WinsTotal, stats.Totals, stats.ModeWins, stats.KickerWins, stats.QueueWins, stats.CreditedBattles
            });
        }
        async Task<Match> PlayAsync(int ruleId, int own, int other, bool rejected)
        {
            var match = await MatchAsync(arena, ruleId);
            arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
            await ReportAsync(arena, match, own, other, rejected);
            return match;
        }

        foreach (var (ruleId, own, other) in new[] { (KothRules.RankedRuleId, 0, 0), (KothRules.CasualRuleId, 0, 1) })
        {
            await PlayAsync(KothRules.RankedRuleId, 1, 0, rejected: false);
            Assert.Equal(1, Streak(ProgressionKey.KingOfTheHill));
            var counters = Counters();
            var rank = arena.Store.LoadRank(playerId, ProgressionKey.KingOfTheHill);
            var cut = await PlayAsync(ruleId, own, other, rejected: true);
            Assert.Equal(0, Streak(ProgressionKey.KingOfTheHill));
            Assert.Equal(counters, Counters());
            if (own == other) Assert.Equal(rank, arena.Store.LoadRank(playerId, ProgressionKey.KingOfTheHill));

            // A retry of the old entry leaves a streak built afterwards alone.
            await PlayAsync(KothRules.CasualRuleId, 1, 0, rejected: false);
            var before = Stats().WinStreaks[(int)ProgressionKey.KingOfTheHill];
            await ReportAsync(arena, cut, own, other, rejected: true);
            var after = Stats().WinStreaks[(int)ProgressionKey.KingOfTheHill];
            Assert.Equal((before.Battles, before.Current), (after.Battles, after.Current));
            Assert.Equal(1, after.Current);
            // Start the next round from a cut streak.
            await PlayAsync(KothRules.CasualRuleId, 0, 1, rejected: false);
        }

        await PlayAsync(KothRules.CasualRuleId, 1, 0, rejected: false);
        var streak = Stats().WinStreaks[(int)ProgressionKey.KingOfTheHill];
        var credited = Counters();
        await PlayAsync(KothRules.RankedRuleId, 1, 0, rejected: true);
        Assert.Equal((streak.Battles, 1), (Stats().WinStreaks[(int)ProgressionKey.KingOfTheHill].Battles, Streak(ProgressionKey.KingOfTheHill)));
        Assert.Equal(credited, Counters());

        // Flag Flight keeps its behaviour: a rejected report leaves the streak as it was.
        await PlayAsync(2, 1, 0, rejected: false);
        await PlayAsync(RankedModeRotation.FlagRuleId, 0, 0, rejected: true);
        await PlayAsync(2, 0, 1, rejected: true);
        Assert.Equal(1, Streak(ProgressionKey.Flag));
        Assert.Equal(1, Streak(ProgressionKey.KingOfTheHill));
    }

    [Fact]
    public void A_flagged_caller_with_a_rejected_report_keeps_the_koth_streak()
    {
        var rules = BadgeAwardRules.Parse("""{ "entries": [] }""");
        var state = new SessionState { UserId = "1000001" };
        state.BadgeStats.RecordStreak(ProgressionKey.KingOfTheHill, won: true);
        var report = new BadgeBattleStatReport
        {
            CreditStats = false, Key = ProgressionKey.KingOfTheHill, Outcome = BadgeBattleOutcome.Tie, CallerFlagged = true
        };
        Assert.True(rules.TryApplyVerifiedBattle(state, "flagged", out _, stats: report));
        Assert.Equal(1, state.BadgeStats.WinStreaks[(int)ProgressionKey.KingOfTheHill].Current);
    }

    [Fact]
    public async Task Ranking_endpoints_serve_the_ladder_of_the_hours_rule()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var factory = Server(true, clock);
        var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<IPlayerStore>();
        var flagOnly = await AuthAsync(client);
        var kothPlayer = await AuthAsync(client);
        var newcomer = await AuthAsync(client);
        foreach (var (player, name) in new[] { (flagOnly, "Flag only"), (kothPlayer, "Hill"), (newcomer, "Newcomer") })
        {
            using var _ = await PostAsync(client, player, "/user/change", new { name });
        }
        store.SaveRank(flagOnly.PlayerId, ProgressionKey.Flag, new RankState(7500, 16));
        store.SaveRank(kothPlayer.PlayerId, ProgressionKey.KingOfTheHill, new RankState(3400, 8));
        using (await PostAsync(client, flagOnly, "/follow/add", new { followUserId = kothPlayer.PlayerId.ToString() })) { }

        async Task<(Dictionary<long, int> Points, JsonElement? Self, int? Next)> Ranking(Session player, string route)
        {
            using var response = await PostAsync(client, player, route, new { });
            var root = response.RootElement;
            var points = root.GetProperty("battleRankingList").EnumerateArray().ToDictionary(
                row => long.Parse(row.GetProperty("userId").GetString()!), row => row.GetProperty("battlePoint").GetInt32());
            return (points,
                root.TryGetProperty("battleRanking", out var self) ? self.Clone() : null,
                root.TryGetProperty("nextRewardRemainingBattlePoint", out var next) ? next.GetInt32() : null);
        }

        foreach (var route in new[] { "/ranking/index", "/ranking/user", "/ranking/region" })
        {
            var hill = await Ranking(flagOnly, route);
            Assert.Equal(3400, hill.Points[kothPlayer.PlayerId]);
            // Without a KotH row a player is a new player there, whatever their Flag Flight standing.
            Assert.Equal(RankProgression.StartBattlePoint, hill.Points[flagOnly.PlayerId]);
            Assert.Equal(RankProgression.StartBattlePoint, hill.Points[newcomer.PlayerId]);
            // Only the region ranking carries no self entry and no next reward.
            if (route == "/ranking/region")
            {
                Assert.Null(hill.Self);
                Assert.Null(hill.Next);
                continue;
            }
            var self = Assert.NotNull(hill.Self);
            Assert.NotNull(hill.Next);
            Assert.Equal(RankProgression.StartBattlePoint, self.GetProperty("battlePoint").GetInt32());
            Assert.Equal(RankProgression.StartRank, self.GetProperty("rank").GetInt32());
            var fresh = await Ranking(newcomer, route);
            Assert.NotNull(fresh.Next);
            Assert.Equal(fresh.Next, hill.Next);
            Assert.Equal(fresh.Self!.Value.GetProperty("percentile").GetDouble(), self.GetProperty("percentile").GetDouble());
        }
        Assert.Equal(3400, (await Ranking(flagOnly, "/ranking/follow")).Points[kothPlayer.PlayerId]);

        clock.Now = NextHour(RankedModeRotation.FlagRuleId);
        var flag = await Ranking(flagOnly, "/ranking/index");
        Assert.Equal(7500, flag.Points[flagOnly.PlayerId]);
        Assert.Equal(RankProgression.StartBattlePoint, flag.Points[kothPlayer.PlayerId]);
        Assert.Equal(7500, flag.Self!.Value.GetProperty("battlePoint").GetInt32());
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

    [Fact]
    public void Old_account_json_keeps_every_value_and_koth_data_is_added_beside_it()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "old-account"));
        IPlayerStore NewStore() => new JsonPlayerStore(
            Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonPlayerStore>.Instance, new OldAccountEnvironment(directory.FullName));
        var setup = NewStore();
        var playerId = setup.ResolvePlayerId("old-account");
        setup.Save(new SessionState { UserId = playerId.ToString() });
        var path = Assert.Single(Directory.EnumerateFiles(directory.FullName, playerId + ".json", SearchOption.AllDirectories));
        File.WriteAllText(path, """
            {"UserId":"PLAYER_ID","VerifiedBattleCount":7,
             "BadgeStats":{"WinsTotal":4,"Totals":{"flag_goals":9},"ModeWins":{"2":4},"KickerWins":{"1":4},"QueueWins":{"solo":4},
                           "WinStreaks":{"2":{"Battles":5,"Current":2,"Best":3}}}}
            """.Replace("PLAYER_ID", playerId.ToString()));

        var store = NewStore();
        var loaded = store.TryLoad(playerId)!;
        loaded.BadgeStats.RecordStreak(ProgressionKey.KingOfTheHill, won: true);
        loaded.BadgeStats.RecordModeWin(ProgressionKey.KingOfTheHill);
        store.Save(loaded);
        var twice = NewStore();
        twice.Save(twice.TryLoad(playerId)!);

        var saved = NewStore().TryLoad(playerId)!;
        Assert.Equal(7, saved.VerifiedBattleCount);
        Assert.Equal(4, saved.BadgeStats.WinsTotal);
        Assert.Equal(9, saved.BadgeStats.Total("flag_goals"));
        Assert.Equal((4L, 1L), (saved.BadgeStats.ModeWins[2], saved.BadgeStats.ModeWins[10]));
        Assert.Equal((5L, 2, 3), (saved.BadgeStats.WinStreaks[2].Battles, saved.BadgeStats.WinStreaks[2].Current, saved.BadgeStats.WinStreaks[2].Best));
        Assert.Equal((1L, 1, 1), (saved.BadgeStats.WinStreaks[10].Battles, saved.BadgeStats.WinStreaks[10].Current, saved.BadgeStats.WinStreaks[10].Best));
    }

    private sealed class OldAccountEnvironment(string contentRoot) : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "koth-tests";
        public string ContentRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Test";
        public string WebRootPath { get; set; } = contentRoot;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
