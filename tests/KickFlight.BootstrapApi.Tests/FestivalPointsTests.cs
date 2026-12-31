using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>The festival's point lottery and its missions.</summary>
public sealed partial class KothTests
{
    private static string ShippedFestivalJson() => File.ReadAllText(Path.Combine(
        RepositoryPaths.FindRoot(AppContext.BaseDirectory), "config/festival_settings.json"));

    private async Task<(Arena Arena, WebApplicationFactory<Program> Factory, DateTimeOffset Start)> PointsArenaAsync(
        Action<JsonObject> change, DateTimeOffset? opening = null)
    {
        var start = opening ?? DateTimeOffset.UtcNow.AddDays(-1);
        File.WriteAllText(Path.Combine(_overrides, FestivalEvent.SettingsFileName), FestivalSettings(start, change));
        var clock = new Clock(DateTimeOffset.UtcNow);
        var factory = FestivalServer(clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        var arena = new Arena(clock, client, matchmaking, [await AuthAsync(client), await AuthAsync(client)]);
        foreach (var player in arena.Players) _otomo.SeedRank(player.Account, Crystal, SRankPoints);
        return (arena, factory, start);
    }

    private static int Number(JsonElement answer, string name) => answer.GetProperty(name).GetInt32();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_win_is_multiplied_once_everywhere_it_shows(int coefficient)
    {
        var (arena, factory, start) = await PointsArenaAsync(json => json["point_lottery"] = Lottery(coefficient));
        for (var i = 0; i < 2; i++) await JsonAsync(arena, i, "/festival/select", new { festivalTeamId = i + 1 });
        var match = await MatchAsync(arena, FestivalEvent.RuleId);
        var served = (await ServedAsync(factory, arena.Client)).Table("LotteryFestivalPointParameter");
        var row = Assert.Single(served)!;
        Assert.Equal((coefficient, coefficient), (Int(row, "lotteryFestivalPointId"), Int(row, "coefficient")));

        for (var i = 0; i < 2; i++) // a value the client sends is not read
            Assert.Equal(coefficient, Number(await JsonAsync(arena, i, "/battle/start",
                new { battleId = match.BattleId, battleRuleId = FestivalEvent.RuleId, lotteryFestivalPointId = 9 }), "lotteryFestivalPointId"));

        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        var won = 100 * coefficient;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var winner = await ResultAsync(arena, match, 0, 70, 30);
            using var loser = await ResultAsync(arena, match, 1, 30, 70);
            Assert.Equal((won, coefficient), (Number(winner.RootElement, "festivalPoint"), Number(winner.RootElement, "lotteryFestivalPointId")));
            // The bonus is a win's: a loss scores as it always does.
            Assert.Equal((40, coefficient), (Number(loser.RootElement, "festivalPoint"), Number(loser.RootElement, "lotteryFestivalPointId")));
            Assert.Equal((1, won), Team(winner.RootElement));
            Assert.Equal((2, 40), Team(loser.RootElement));
        }
        Assert.Equal([new FestivalTeamTotal(1, 1, won), new FestivalTeamTotal(2, 1, 40)],
            factory.Services.GetRequiredService<IPlayerStore>().FestivalTotals("christmas-2026"));

        _otomo.Follow(arena.Players[1].Account, arena.Players[0].Account);
        var friends = await JsonAsync(arena, 1, "/festival/follow", new { battleRuleId = FestivalEvent.RuleId });
        var friend = Assert.Single(friends.GetProperty("festivalPlayerList").EnumerateArray());
        Assert.Equal((won, 1), (Number(friend, "festivalPoint"), Number(friend, "rank")));

        arena.Clock.Now = start.AddDays(4).AddHours(1);
        var result = (await JsonAsync(arena, 0, "/home/index", new { })).GetProperty("festivalMatchResultNotification");
        Assert.Equal((1, won), Team(result));
        Assert.Equal(100d * won / (won + 40), result.GetProperty("festivalTeamResultList")[0].GetProperty("festivalPointRate").GetDouble(), 6);
        var history = (await JsonAsync(arena, 0, "/battleSummary/festival", new { })).GetProperty("festivalMatchResultList");
        Assert.Equal((1, won), Team(history[0]));
    }

    [Fact]
    public void Shipped_lottery_draws_only_its_values_and_the_same_one_for_a_match()
    {
        var festival = FestivalEvent.Parse(ShippedFestivalJson());
        Assert.Equal([1, 2, 3], festival.Multipliers.Select(row => row.Coefficient));
        var drawn = Enumerable.Range(0, 2000).Select(n => festival.Draw($"battle-{n}")!.Coefficient).ToList();
        Assert.Equal([1, 2, 3], drawn.Distinct().Order());
        Assert.InRange(drawn.Count(value => value == 1), 1300, 1500);
        Assert.Same(festival.Draw("battle-7"), festival.Draw("battle-7"));
        Assert.Null(festival.Draw(null));
        Assert.Equal(2, festival.Missions.Count()); // shipped on: kf-otomo must hold their tracks
    }

    [Theory]
    [InlineData("""[{"id":1,"name":"x0","coefficient":0,"weight":1}]""")]
    [InlineData("""[{"id":1,"name":"x11","coefficient":11,"weight":1}]""")]
    [InlineData("""[{"id":1,"name":"x1.5","coefficient":1.5,"weight":1}]""")]
    [InlineData("""[{"id":0,"name":"x1","coefficient":1,"weight":1}]""")]
    [InlineData("""[{"id":1,"name":"x1","coefficient":1,"weight":0}]""")]
    [InlineData("""[{"id":1,"name":"x1","coefficient":1,"weight":1},{"id":1,"name":"x2","coefficient":2,"weight":1}]""")]
    public void An_unusable_lottery_is_rejected(string lottery)
    {
        var json = FestivalSettings(DateTimeOffset.UtcNow, root => root["point_lottery"] = JsonNode.Parse(lottery));
        Assert.ThrowsAny<Exception>(() => FestivalEvent.Parse(json));
    }

    // Mission rows go only to a client that loaded the mission masters, which one past its tutorial does.
    private static async Task FinishTutorialAsync(Arena arena)
    {
        Assert.Equal("0", await StatusAsync(arena, 0, "/tutorial/end", new { name = $"Fes{Guid.NewGuid():N}"[..10] }));
        Assert.Equal(207, Number(await JsonAsync(arena, 0, "/startup/index", new { }), "tutorialProgressStatus"));
    }

    private static void MissionsOn(JsonObject json) => json["missions_enabled"] = true;

    [Fact]
    public async Task Festival_missions_are_served_only_while_switched_on()
    {
        File.WriteAllText(Path.Combine(_overrides, FestivalEvent.SettingsFileName),
            FestivalSettings(DateTimeOffset.UtcNow.AddDays(-1), json => json["missions_enabled"] = false));
        var plain = await ServedAsync(false);
        var quiet = FestivalServer(new Clock(DateTimeOffset.UtcNow));
        var off = await ServedAsync(quiet, quiet.CreateClient());
        Assert.True(plain.Bodies["Mission"].SequenceEqual(off.Bodies["Mission"]));

        var (arena, factory, start) = await PointsArenaAsync(MissionsOn);
        var on = await ServedAsync(factory, arena.Client);
        var missions = on.Table("Mission").Where(row => Int(row, "id") is 401 or 402).ToArray();
        Assert.Equal(new int?[] { 4, 5 }, missions.Select(row => Int(row, "missionType")));
        var condition = on.Table("MissionCondition").Single(row => Int(row, "id") == Int(missions[0], "missionConditionId"))!;
        Assert.Equal(FestivalEvent.RuleId, Int(condition, "battleRuleId"));
        var term = on.Table("MissionTerm").Single(row => Int(row, "id") == Int(missions[0], "missionTermId"))!;
        Assert.Equal((FestivalEvent.Wire(start), FestivalEvent.Wire(start.AddDays(3))),
            (term["startDatetime"]!.GetValue<string>(), term["endDatetime"]!.GetValue<string>()));
        Assert.Equal(on.Table("MissionReward").Count, on.Table("MissionReward").Select(row => Int(row, "id")).Distinct().Count());
        // Blank, so the client writes nothing over the tab's logo.
        var tab = on.Table("Translation").Single(row => row["key"]!.GetValue<string>() == "missionListType.festival")!;
        Assert.Equal("", tab["text"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Festival_battles_move_festival_missions_which_are_claimed_once_inside_the_window(bool enabled)
    {
        var (arena, _, start) = await PointsArenaAsync(json => json["missions_enabled"] = enabled);
        var economy = OtomoTestEnvironment.Economy;
        var account = arena.Players[0].Account;
        economy.FestivalTrackAccounts[account] = true;
        for (var i = 0; i < 2; i++) await JsonAsync(arena, i, "/festival/select", new { festivalTeamId = i + 1 });

        var regular = await MatchAsync(arena, 1);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        using (await ResultAsync(arena, regular, 0, 70, 30)) { }
        Assert.Equal(0, economy.Reported(account, "festival.play"));

        arena.Clock.Now = DateTimeOffset.UtcNow;
        var match = await MatchAsync(arena, FestivalEvent.RuleId);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        for (var attempt = 0; attempt < 2; attempt++)
            using (await ResultAsync(arena, match, 0, 70, 30)) { }
        Assert.Equal((enabled ? 1 : 0, enabled ? 1 : 0),
            (economy.Reported(account, "festival.play"), economy.Reported(account, "festival.win")));

        await FinishTutorialAsync(arena);
        async Task<JsonElement[]> RowsAsync() => (await JsonAsync(arena, 0, "/mission/index", new { }))
            .GetProperty("userMissionProgressList").EnumerateArray()
            .Where(row => Number(row, "missionId") is 401 or 402).ToArray();
        int ClaimCalls() => economy.Requests.Count(request => request.Path == "/api/player/economy/tasks/claim"
                                                              && request.Body!.Contains($"mission.festival."));
        var before = ClaimCalls();
        if (!enabled)
        {
            Assert.Empty(await RowsAsync());
            Assert.NotEqual("0", await StatusAsync(arena, 0, "/mission/receipt", new { missionTaskId = 40201 }));
            Assert.Equal(before, ClaimCalls());
            return;
        }

        var win = (await RowsAsync()).Single(row => Number(row, "missionId") == 402);
        Assert.Equal(1, Number(win, "value"));
        Assert.Equal([(40201, 2), (40202, 1)], Steps(win));

        Assert.Equal("0", await StatusAsync(arena, 0, "/mission/receipt", new { missionTaskId = 40201 }));
        Assert.NotEqual("0", await StatusAsync(arena, 0, "/mission/receipt", new { missionTaskId = 40201 }));
        Assert.Equal(before + 1, ClaimCalls());
        win = (await RowsAsync()).Single(row => Number(row, "missionId") == 402);
        Assert.Equal([(40201, 3), (40202, 1)], Steps(win));

        // Gone with the results: no rows, and a claim never reaches economy.
        arena.Clock.Now = start.AddDays(11);
        Assert.Empty(await RowsAsync());
        Assert.NotEqual("0", await StatusAsync(arena, 0, "/mission/receipt", new { missionTaskId = 40101 }));
        Assert.Equal(before + 1, ClaimCalls());
    }

    private static (int, int)[] Steps(JsonElement row) => row.GetProperty("userMissionTaskStatusList").EnumerateArray()
        .Select(step => (Number(step, "missionTaskId"), Number(step, "missionTaskStatus"))).ToArray();

    // The client keeps one in-progress step per mission and shows the step below it as received, so a second
    // status 1 made the first step of an untouched mission look claimed.
    [Fact]
    public async Task An_untouched_mission_sends_only_its_first_step()
    {
        var (arena, _, _) = await PointsArenaAsync(MissionsOn);
        OtomoTestEnvironment.Economy.FestivalTrackAccounts[arena.Players[0].Account] = true;
        await FinishTutorialAsync(arena);
        var rows = (await JsonAsync(arena, 0, "/mission/index", new { })).GetProperty("userMissionProgressList")
            .EnumerateArray().ToDictionary(row => Number(row, "missionId"));
        Assert.Equal([(40101, 1)], Steps(rows[401]));
        Assert.Equal([(40201, 1)], Steps(rows[402]));
    }

    [Fact]
    public async Task Festival_missions_wait_for_the_opening()
    {
        var (arena, _, _) = await PointsArenaAsync(MissionsOn, DateTimeOffset.UtcNow.AddDays(1));
        OtomoTestEnvironment.Economy.FestivalTrackAccounts[arena.Players[0].Account] = true;
        await FinishTutorialAsync(arena);
        var rows = (await JsonAsync(arena, 0, "/mission/index", new { })).GetProperty("userMissionProgressList");
        Assert.DoesNotContain(rows.EnumerateArray(), row => Number(row, "missionId") is 401 or 402);
        Assert.NotEqual("0", await StatusAsync(arena, 0, "/mission/receipt", new { missionTaskId = 40101 }));
    }
}
