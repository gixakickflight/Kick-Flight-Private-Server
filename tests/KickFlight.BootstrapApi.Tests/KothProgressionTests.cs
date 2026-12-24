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
            if (hill.Self is not { } self) continue;
            Assert.Equal(RankProgression.StartBattlePoint, self.GetProperty("battlePoint").GetInt32());
            Assert.Equal(RankProgression.StartRank, self.GetProperty("rank").GetInt32());
            var fresh = await Ranking(newcomer, route);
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
