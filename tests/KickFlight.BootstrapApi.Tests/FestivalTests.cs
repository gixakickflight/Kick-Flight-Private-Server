using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>
/// The festival event, from team choice to results. Part of KothTests for its server, clock and two-player match helpers;
/// King of the Hill is off here unless a test says otherwise.
/// </summary>
public sealed partial class KothTests
{
    private const int SRankPoints = 3000;
    private const string Refused = "2502";

    private static string FestivalSettings(DateTimeOffset start, Action<JsonObject>? change = null)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory),
            "config/festival_settings.json")))!.AsObject();
        json["start"] = FestivalEvent.Wire(start);
        json["end"] = FestivalEvent.Wire(start.AddDays(3));
        json["result_at"] = FestivalEvent.Wire(start.AddDays(4));
        json["result_until"] = FestivalEvent.Wire(start.AddDays(10));
        // One outcome, so a test's points do not depend on the draw; the multiplier tests set their own.
        json["point_lottery"] = Lottery(1);
        change?.Invoke(json);
        return json.ToJsonString();
    }

    private static JsonNode Lottery(int coefficient) => JsonNode.Parse(
        $$"""[{"id":{{coefficient}},"name":"x{{coefficient}}","coefficient":{{coefficient}},"weight":1}]""")!;

    private WebApplicationFactory<Program> FestivalServer(Clock clock, bool on = true, bool koth = false)
    {
        var factory = Server(koth, clock).WithWebHostBuilder(builder =>
            builder.UseSetting("Harness:EnableFestival", on ? "true" : "false"));
        _disposables.Add(factory);
        return factory;
    }

    // Two S-rank players in an open festival that started a day ago.
    private async Task<(Arena Arena, WebApplicationFactory<Program> Factory, DateTimeOffset Start)> FestivalArenaAsync(int points = SRankPoints)
    {
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        File.WriteAllText(Path.Combine(_overrides, FestivalEvent.SettingsFileName), FestivalSettings(start));
        var clock = new Clock(DateTimeOffset.UtcNow);
        var factory = FestivalServer(clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        var arena = new Arena(clock, client, matchmaking, [await AuthAsync(client), await AuthAsync(client)]);
        foreach (var player in arena.Players) _otomo.SeedRank(player.Account, Crystal, points);
        return (arena, factory, start);
    }

    private static async Task<string> StatusAsync(Arena arena, int player, string path, object payload)
    {
        using var response = await SendAsync(arena.Client, arena.Players[player], path, payload);
        return response.Headers.GetValues("x-app-status-code").Single();
    }

    private static async Task<JsonElement> JsonAsync(Arena arena, int player, string path, object payload)
    {
        using var document = await PostAsync(arena.Client, arena.Players[player], path, payload);
        return document.RootElement.Clone();
    }

    private static (int Team, int Points) Team(JsonElement answer)
    {
        var team = answer.GetProperty("userFestivalTeam");
        Assert.Equal(FestivalEvent.RuleId, team.GetProperty("battleRuleId").GetInt32());
        return (team.GetProperty("festivalTeamId").GetInt32(), team.GetProperty("festivalPoint").GetInt32());
    }

    [Fact]
    public async Task Festival_off_changes_no_table_and_answers_as_before()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var plain = await ServedAsync(false);
        var factory = FestivalServer(clock, on: false);
        var client = factory.CreateClient();
        var off = await ServedAsync(factory, client);
        Assert.Equal(plain.Version, off.Version);

        var player = await AuthAsync(client);
        _otomo.SeedRank(player.Account, Crystal, SRankPoints);
        using var home = await PostAsync(client, player, "/home/index", new { });
        Assert.False(home.RootElement.GetProperty("festivalMatchTeamSelectionNotificationFlag").GetBoolean());
        Assert.Equal(JsonValueKind.Null, home.RootElement.GetProperty("festivalMatchResultNotification").ValueKind);
        Assert.Equal(JsonValueKind.Null, home.RootElement.GetProperty("appFestivalMatchResult").ValueKind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Festival_tables_carry_the_event_and_move_no_other_row(bool koth)
    {
        var start = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(9));
        File.WriteAllText(Path.Combine(_overrides, FestivalEvent.SettingsFileName), FestivalSettings(start, json => json["missions_enabled"] = false)); // mission tables: FestivalPointsTests
        var off = await ServedAsync(koth);
        var factory = FestivalServer(new Clock(start.AddHours(1)), koth: koth);
        var on = await ServedAsync(factory, factory.CreateClient());

        Assert.Equal(FestivalEvent.Tables.Append("LotteryFestivalPointParameter").Order(),
            on.Bodies.Keys.Where(name => !off.Bodies.ContainsKey(name) || !on.Bodies[name].SequenceEqual(off.Bodies[name])).Order());

        var rule = on.Table("BattleRule").Single(row => Int(row, "id") == FestivalEvent.RuleId)!;
        Assert.Equal((4, 1, 100), (Int(rule, "matchType"), Int(rule, "battleRuleType"), Int(rule, "crystalAmount")));
        // With the offset: the client reads a bare date in the phone's own time zone.
        Assert.Equal("2026-12-28T00:00:00+09:00", rule["startDatetime"]!.GetValue<string>());
        Assert.Equal("2026-12-31T00:00:00+09:00", rule["endDatetime"]!.GetValue<string>());
        foreach (var name in new[] { "BattleRule", "BattleRuleField" })
        {
            var key = name == "BattleRule" ? "id" : "battleRuleId";
            Assert.Equal(off.Table(name).Where(row => Int(row, key) != FestivalEvent.RuleId).Select(row => row!.ToJsonString()),
                on.Table(name).Where(row => Int(row, key) != FestivalEvent.RuleId).Select(row => row!.ToJsonString()));
        }

        Assert.Equal(new int?[] { 102, 302, 402 },
            on.Table("BattleRuleField").Where(row => Int(row, "battleRuleId") == FestivalEvent.RuleId).Select(row => Int(row, "fieldId")));
        var fields = on.Table("Field").ToDictionary(row => Int(row, "id")!.Value, row => Int(row, "minimapId"));
        Assert.Equal((101, 301, 401), (fields[102], fields[302], fields[402]));
        Assert.Equal(2, on.Table("FestivalTeam").Count);
        foreach (var name in new[] { "BattleRuleField", "Field", "Translation" })
        {
            var added = on.Table(name).Count - off.Table(name).Count;
            Assert.Equal(on.Table(name).Select(row => Int(row, "id")).Distinct().Count(),
                off.Table(name).Select(row => Int(row, "id")).Distinct().Count() + added);
        }
    }

    [Fact]
    public async Task Festival_team_is_offered_to_S_rank_chosen_once_and_required_to_play()
    {
        var (arena, _, _) = await FestivalArenaAsync();
        _otomo.SeedRank(arena.Players[1].Account, Crystal, 100); // below S

        Assert.True((await JsonAsync(arena, 0, "/home/index", new { })).GetProperty("festivalMatchTeamSelectionNotificationFlag").GetBoolean());
        Assert.False((await JsonAsync(arena, 1, "/home/index", new { })).GetProperty("festivalMatchTeamSelectionNotificationFlag").GetBoolean());
        Assert.Equal((0, 0), Team(await JsonAsync(arena, 0, "/startup/index", new { })));
        Assert.Equal(Refused, await StatusAsync(arena, 0, "/battle/entry", new { battleRuleId = FestivalEvent.RuleId }));
        using (var shown = await SendAsync(arena.Client, arena.Players[0], "/battle/entry", new { battleRuleId = FestivalEvent.RuleId }))
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, shown.StatusCode); // the client reads the text of an error status only

        Assert.Equal(Refused, await StatusAsync(arena, 1, "/festival/select", new { festivalTeamId = 1 }));
        Assert.Equal(Refused, await StatusAsync(arena, 0, "/festival/select", new { festivalTeamId = 9 }));
        Assert.Equal((2, 0), Team(await JsonAsync(arena, 0, "/festival/select", new { festivalTeamId = 2 })));
        // Asking again, for either team, answers the choice already made.
        Assert.Equal((2, 0), Team(await JsonAsync(arena, 0, "/festival/select", new { festivalTeamId = 1 })));

        Assert.False((await JsonAsync(arena, 0, "/home/index", new { })).GetProperty("festivalMatchTeamSelectionNotificationFlag").GetBoolean());
        Assert.Equal((2, 0), Team(await JsonAsync(arena, 0, "/startup/index", new { })));
        Assert.Equal("0", await StatusAsync(arena, 0, "/battle/entry", new { battleRuleId = FestivalEvent.RuleId }));
        // Nor can a player without a team come in through someone else's party.
        var party = (await JsonAsync(arena, 0, "/battle/teamCreate", new { battleRuleId = FestivalEvent.RuleId, code = "1234" }))
            .GetProperty("matchmakingTeamId").GetString();
        Assert.Equal(Refused, await StatusAsync(arena, 1, "/battle/teamJoin", new { matchmakingTeamId = party }));
        // Other rules never needed a team.
        Assert.Equal("0", await StatusAsync(arena, 1, "/battle/entry", new { battleRuleId = 1 }));
    }

    [Fact]
    public void Shipped_festival_opens_at_30_December_UTC_and_ends_on_10_January_JST()
    {
        var festival = FestivalEvent.Parse(File.ReadAllText(Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory),
            "config/festival_settings.json")));
        var opening = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.FromHours(9));
        var second = TimeSpan.FromSeconds(1);
        Assert.Equal(FestivalPhase.Before, festival.PhaseAt(opening - second));
        Assert.Equal(FestivalPhase.Open, festival.PhaseAt(opening));
        Assert.Equal(FestivalPhase.Open, festival.PhaseAt(end - second));
        Assert.Equal(FestivalPhase.Counting, festival.PhaseAt(end));
        Assert.Equal(end.AddHours(12), festival.ResultAt);
        Assert.Equal(new DateTimeOffset(2027, 1, 24, 0, 0, 0, TimeSpan.FromHours(9)), festival.ResultUntil);
    }

    [Fact]
    public async Task Below_S_sees_the_festival_and_is_refused_at_every_way_in()
    {
        var (arena, factory, start) = await FestivalArenaAsync();
        await JsonAsync(arena, 1, "/festival/select", new { festivalTeamId = 1 });
        _otomo.SeedRank(arena.Players[1].Account, Crystal, 100); // has a team, no longer S

        // The rule is in the tables whoever asks, which is what draws the (locked) card.
        var rule = (await ServedAsync(factory, arena.Client)).Table("BattleRule").Single(row => Int(row, "id") == FestivalEvent.RuleId)!;
        Assert.Equal(FestivalEvent.Wire(start), rule["startDatetime"]!.GetValue<string>());

        Assert.Equal(Refused, await StatusAsync(arena, 1, "/battle/entry", new { battleRuleId = FestivalEvent.RuleId }));
        Assert.Equal(Refused, await StatusAsync(arena, 1, "/battle/teamCreate", new { battleRuleId = FestivalEvent.RuleId, code = "1234" }));

        await JsonAsync(arena, 0, "/festival/select", new { festivalTeamId = 2 });
        var party = await JsonAsync(arena, 0, "/battle/teamCreate", new { battleRuleId = FestivalEvent.RuleId, code = "1234" });
        var teamId = party.GetProperty("matchmakingTeamId").GetString();
        var entryId = party.GetProperty("battleEntryId").GetString();
        Assert.Equal(Refused, await StatusAsync(arena, 1, "/battle/teamJoin", new { matchmakingTeamId = teamId }));
        Assert.Equal("0", await StatusAsync(arena, 0, "/battle/teamRejoin", new { battleEntryId = entryId }));

        // A team that waited past the end neither starts nor takes anyone back.
        arena.Clock.Now = start.AddDays(3);
        Assert.Equal(Refused, await StatusAsync(arena, 0, "/battle/teamRejoin", new { battleEntryId = entryId }));
        Assert.Equal(Refused, await StatusAsync(arena, 0, "/battle/teamEntry",
            new { matchmakingTeamId = teamId, userIdList = new[] { arena.Players[0].PlayerId.ToString() } }));
    }

    [Fact]
    public async Task Festival_match_pays_points_once_and_the_results_open_once()
    {
        var (arena, factory, start) = await FestivalArenaAsync();
        for (var i = 0; i < 2; i++) await JsonAsync(arena, i, "/festival/select", new { festivalTeamId = i + 1 });

        var match = await MatchAsync(arena, FestivalEvent.RuleId);
        var arenas = new HashSet<int>();
        for (var i = 0; i < 2; i++)
            arenas.Add((await JsonAsync(arena, i, "/battle/start", new { battleId = match.BattleId, battleRuleId = FestivalEvent.RuleId }))
                .GetProperty("fieldId").GetInt32());
        Assert.Contains(Assert.Single(arenas), new[] { 102, 302, 402 });

        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        for (var attempt = 0; attempt < 2; attempt++) // the client repeats a result whose answer it lost
        {
            using var won = await ResultAsync(arena, match, 0, 70, 30);
            using var lost = await ResultAsync(arena, match, 1, 30, 70);
            Assert.Equal((1, 100), Team(won.RootElement));
            Assert.Equal((2, 40), Team(lost.RootElement));
            Assert.Equal((100, 40), (won.RootElement.GetProperty("festivalPoint").GetInt32(), lost.RootElement.GetProperty("festivalPoint").GetInt32()));
        }
        Assert.Equal((SRankPoints, SRankPoints), (Points(arena.Players[0], Crystal), Points(arena.Players[1], Crystal)));
        Assert.Equal([new FestivalTeamTotal(1, 1, 100), new FestivalTeamTotal(2, 1, 40)],
            factory.Services.GetRequiredService<IPlayerStore>().FestivalTotals("christmas-2026"));

        _otomo.Follow(arena.Players[1].Account, arena.Players[0].Account);
        var friends = await JsonAsync(arena, 1, "/festival/follow", new { battleRuleId = FestivalEvent.RuleId });
        var friend = Assert.Single(friends.GetProperty("festivalPlayerList").EnumerateArray());
        Assert.Equal((arena.Players[0].PlayerId.ToString(), 1, 1, 100, 1), (friend.GetProperty("userId").GetString(),
            friend.GetProperty("rank").GetInt32(), friend.GetProperty("festivalTeamId").GetInt32(),
            friend.GetProperty("festivalPoint").GetInt32(), friend.GetProperty("followStatus").GetInt32()));
        var own = friends.GetProperty("festivalPlayer");
        Assert.Equal((2, 2, 40), (own.GetProperty("rank").GetInt32(), own.GetProperty("festivalTeamId").GetInt32(), own.GetProperty("festivalPoint").GetInt32()));

        // Counting: closed for play, nothing to show yet.
        arena.Clock.Now = start.AddDays(3).AddHours(1);
        var counting = await JsonAsync(arena, 0, "/home/index", new { });
        Assert.Equal(JsonValueKind.Null, counting.GetProperty("festivalMatchResultNotification").ValueKind);
        Assert.Equal(FestivalEvent.Wire(start.AddDays(4)), counting.GetProperty("appFestivalMatchResult").GetProperty("resultDatetime").GetString());
        Assert.Equal(Refused, await StatusAsync(arena, 0, "/battle/entry", new { battleRuleId = FestivalEvent.RuleId }));

        arena.Clock.Now = start.AddDays(4).AddHours(1);
        var result = (await JsonAsync(arena, 1, "/home/index", new { })).GetProperty("festivalMatchResultNotification");
        Assert.Equal((2, 40), Team(result));
        var teams = result.GetProperty("festivalTeamResultList").EnumerateArray().ToArray();
        Assert.Equal(new[] { 1, 2 }, teams.Select(team => team.GetProperty("festivalTeamId").GetInt32()));
        Assert.Equal(new[] { 1, 2 }, teams.Select(team => team.GetProperty("festivalResultType").GetInt32()));
        Assert.Equal(100 * 100 / 140d, teams[0].GetProperty("festivalPointRate").GetDouble(), 6);
        Assert.Equal(50, teams[1].GetProperty("userCountRate").GetDouble(), 6);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(arena, 1, "/home/index", new { })).GetProperty("festivalMatchResultNotification").ValueKind);
        Assert.Equal(1, (await JsonAsync(arena, 1, "/battleSummary/festival", new { })).GetProperty("festivalMatchResultList").GetArrayLength());

        arena.Clock.Now = start.AddDays(11);
        Assert.Equal(JsonValueKind.Null, (await JsonAsync(arena, 0, "/home/index", new { })).GetProperty("festivalMatchResultNotification").ValueKind);
    }

    [Theory]
    [InlineData("teams", "[]")]
    [InlineData("fields", "[]")]
    [InlineData("fields", "[552]")] // no arena 501 to base it on
    [InlineData("crystals", "101")]
    [InlineData("winner_discs", "6")]
    [InlineData("end", "\"2001-01-01T00:00:00+09:00\"")]
    [InlineData("start", "\"tomorrow\"")]
    [InlineData("start", "\"2026-12-28 00:00:00\"")] // no offset
    public async Task An_unusable_festival_stays_off(string key, string value)
    {
        File.WriteAllText(Path.Combine(_overrides, FestivalEvent.SettingsFileName),
            FestivalSettings(DateTimeOffset.UtcNow.AddDays(-1), json => json[key] = JsonNode.Parse(value)));
        var plain = await ServedAsync(false);
        var factory = FestivalServer(new Clock(DateTimeOffset.UtcNow));
        var client = factory.CreateClient();
        Assert.Equal(plain.Version, (await ServedAsync(factory, client)).Version);
        var player = await AuthAsync(client);
        _otomo.SeedRank(player.Account, Crystal, SRankPoints);
        using var home = await PostAsync(client, player, "/home/index", new { });
        Assert.False(home.RootElement.GetProperty("festivalMatchTeamSelectionNotificationFlag").GetBoolean());
    }

    [Fact]
    public async Task Festival_prize_is_one_capsule_of_featured_discs_that_waits_for_a_free_slot()
    {
        var (arena, factory, start) = await FestivalArenaAsync();
        var economy = OtomoTestEnvironment.Economy;
        var (winner, loser) = (arena.Players[0].Account, arena.Players[1].Account);
        for (var i = 0; i < 2; i++) await JsonAsync(arena, i, "/festival/select", new { festivalTeamId = i + 1 });
        var match = await MatchAsync(arena, FestivalEvent.RuleId);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        using (await ResultAsync(arena, match, 0, 70, 30)) { }
        using (await ResultAsync(arena, match, 1, 30, 70)) { }

        string[] Festival(string account) => economy.EntitlementsOf(account)
            .Where(row => row.Rule.StartsWith("match.capsule.festival.", StringComparison.Ordinal)).Select(row => row.Rule).ToArray();
        // The loser's three slots are full when the results open.
        var api = factory.Services.GetRequiredService<Otomo.IOtomoEconomy>();
        for (var n = economy.EntitlementsOf(loser).Count(); n < 3; n++)
            await api.CreateEntitlementAsync(new Otomo.EconomyEntitlementRequest(loser, "capsule", "match.capsule.wooden", "test",
                DateTimeOffset.UtcNow.AddMinutes(15), null, $"seed-{n}"), default);

        await JsonAsync(arena, 0, "/home/index", new { });
        Assert.Empty(Festival(winner)); // still open: nothing yet

        // From here on the API's clock is the future one, and economy's has moved with it.
        economy.Clocks[winner] = economy.Clocks[loser] = arena.Clock;
        arena.Clock.Now = start.AddDays(4).AddHours(1);
        for (var visit = 0; visit < 2; visit++)
        {
            var home = await JsonAsync(arena, 0, "/home/index", new { });
            Assert.Single(home.GetProperty("userCapsuleList").EnumerateArray(), slot => slot.GetProperty("capsuleId").GetInt32() == 5010006);
            await JsonAsync(arena, 1, "/home/index", new { });
        }
        Assert.Equal(new[] { "match.capsule.festival.3" }, Festival(winner));
        Assert.Empty(Festival(loser));
        // Due by the API's clock, to the second the economy wire keeps.
        var due = economy.EntitlementsOf(winner).Single(row => row.Rule == "match.capsule.festival.3").AvailableAt;
        Assert.InRange(due, arena.Clock.Now.AddMinutes(15).AddSeconds(-1), arena.Clock.Now.AddMinutes(15).AddSeconds(1));

        // The loser opens one after the event is gone altogether, and the next Home hands the prize out.
        arena.Clock.Now = start.AddDays(20);
        economy.MakeDue(loser);
        await JsonAsync(arena, 1, "/capsule/open", new { slotNumber = 1 });
        var late = await JsonAsync(arena, 1, "/home/index", new { });
        Assert.Equal(new[] { "match.capsule.festival.1" }, Festival(loser));
        var prize = late.GetProperty("userCapsuleList").EnumerateArray().Single(slot => slot.GetProperty("capsuleId").GetInt32() == 5010006);

        economy.MakeDue(loser);
        var opened = await JsonAsync(arena, 1, "/capsule/open", new { slotNumber = prize.GetProperty("slotNumber").GetInt32() });
        Assert.Equal(1, opened.GetProperty("dropDiscList").GetArrayLength());
        Assert.Equal(0, economy.BalanceOf(loser, "capsule_festival"));
        await JsonAsync(arena, 1, "/home/index", new { });
        Assert.Single(Festival(loser));
    }

    [Fact]
    public void Remembered_battles_drop_the_oldest_first_also_after_a_reload()
    {
        var entry = new FestivalEntry();
        for (var i = 1; i <= 5; i++) entry.Remember($"b{i}", i, 3);
        Assert.Equal(new[] { "b3", "b4", "b5" }, entry.Battles.Keys);

        var loaded = JsonSerializer.Deserialize<FestivalEntry>(JsonSerializer.Serialize(entry))!;
        loaded.Remember("b6", 6, 3);
        loaded.Remember("b7", 7, 3);
        Assert.Equal(new[] { "b5", "b6", "b7" }, loaded.Battles.Keys);
    }

    [Fact]
    public async Task A_team_without_a_match_wins_no_capsule()
    {
        var (arena, _, start) = await FestivalArenaAsync();
        await JsonAsync(arena, 0, "/festival/select", new { festivalTeamId = 1 });
        arena.Clock.Now = start.AddDays(4).AddHours(1);
        await JsonAsync(arena, 0, "/home/index", new { });
        Assert.Empty(OtomoTestEnvironment.Economy.EntitlementsOf(arena.Players[0].Account));
    }

    [Fact]
    public async Task Every_level_pays_one_kicker_ticket_once_and_the_window_has_a_reward_to_show()
    {
        var (arena, factory, _) = await FestivalArenaAsync();
        var rewards = (await ServedAsync(factory, arena.Client)).Table("PlayerLevelUpReward");
        Assert.Equal(Enumerable.Range(2, 49).Select(level => (int?)level), rewards.Select(row => Int(row, "level")));
        Assert.All(rewards, row => Assert.Equal((401, 4010001, 1), (Int(row, "goodsType"), Int(row, "goodsId"), Int(row, "amount"))));

        // Level 5 already, from before levels paid: only what is reached from here on counts.
        var account = arena.Players[0].Account;
        OtomoTestEnvironment.Economy.Seed(account, [("player_exp", 4100L), ("kicker_ticket", 2L)]);
        int[] Levels(JsonDocument result) => result.RootElement.GetProperty("playerLevelUpRewardList").EnumerateArray()
            .Select(row => row.GetProperty("level").GetInt32()).ToArray();

        var match = await MatchAsync(arena, 1);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        using (var first = await ResultAsync(arena, match, 0, 70, 30)) Assert.Empty(Levels(first)); // 4900
        Assert.Equal(2, OtomoTestEnvironment.Economy.BalanceOf(account, "kicker_ticket"));

        match = await MatchAsync(arena, 1);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        for (var attempt = 0; attempt < 2; attempt++) // 5700, and the client sending the same result again
        {
            using var second = await ResultAsync(arena, match, 0, 70, 30);
            Assert.Equal(new[] { 6 }, Levels(second));
            Assert.Contains(second.RootElement.GetProperty("receivedUserItemList").EnumerateArray(),
                row => row.GetProperty("itemId").GetInt32() == 4010001 && row.GetProperty("amount").GetInt32() == 3);
            Assert.Equal(3, OtomoTestEnvironment.Economy.BalanceOf(account, "kicker_ticket"));
        }
    }
}
