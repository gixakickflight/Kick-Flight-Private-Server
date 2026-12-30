using System.Text.Json;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// Player experience as a player sees it: from zero, the same on the result screen and on home, each level paid once.
public sealed partial class KothTests
{
    private static async Task<long> HomeExpAsync(Arena arena, int index)
    {
        using var home = await PostAsync(arena.Client, arena.Players[index], "/home/index", new { });
        return home.RootElement.GetProperty("userPlayer").GetProperty("exp").GetInt64();
    }

    private static long ResultExp(JsonDocument result) => result.RootElement.GetProperty("userExp").GetInt64();

    private static int[] RewardedLevels(JsonDocument result) => result.RootElement.GetProperty("playerLevelUpRewardList")
        .EnumerateArray().Select(row => row.GetProperty("level").GetInt32()).ToArray();

    private static long Tickets(Session player) => OtomoTestEnvironment.Economy.BalanceOf(player.Account, "kicker_ticket");

    private static async Task<Match> PlayedMatchAsync(Arena arena)
    {
        var match = await MatchAsync(arena, KothRules.RankedRuleId);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        return match;
    }

    // Both players of one room, from zero: a win pays 800 and a loss 400, level 2 is at 1000, and the same result sent
    // again pays neither experience nor a ticket a second time.
    [Fact]
    public async Task Both_players_of_a_room_start_at_zero_and_are_paid_once_per_battle_and_level()
    {
        var arena = await ArenaAsync();
        var winner = arena.Players[0];
        var loser = arena.Players[1];
        Assert.Equal((0L, 0L), (await HomeExpAsync(arena, 0), await HomeExpAsync(arena, 1)));
        var (winnerTickets, loserTickets) = (Tickets(winner), Tickets(loser));

        foreach (var (won, lost, levels) in new[] { (800L, 400L, Array.Empty<int>()), (1600L, 800L, new[] { 2 }) })
        {
            var match = await PlayedMatchAsync(arena);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var first = await ResultAsync(arena, match, 0, 70, 30);
                using var second = await ResultAsync(arena, match, 1, 30, 70);
                Assert.Equal((won, lost), (ResultExp(first), ResultExp(second)));
                Assert.Equal(levels, RewardedLevels(first));
                Assert.Empty(RewardedLevels(second));
            }
            Assert.Equal((won, lost), (await HomeExpAsync(arena, 0), await HomeExpAsync(arena, 1)));
        }

        Assert.Equal((winnerTickets + 1, loserTickets), (Tickets(winner), Tickets(loser)));
    }

    [Fact]
    public async Task Several_levels_in_one_result_are_each_paid_one_ticket()
    {
        var arena = await ArenaAsync();
        var player = arena.Players[0];
        var match = await PlayedMatchAsync(arena);
        using (var first = await ResultAsync(arena, match, 0, 70, 30)) Assert.Equal(800, ResultExp(first));

        // Experience that arrived from elsewhere, so that the next battle crosses four levels at once.
        OtomoTestEnvironment.Economy.Seed(player.Account, [("player_exp", 3500L), ("kicker_ticket", 0L)]);
        match = await PlayedMatchAsync(arena);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var result = await ResultAsync(arena, match, 0, 70, 30);
            Assert.Equal(4300, ResultExp(result));
            Assert.Equal(new[] { 2, 3, 4, 5 }, RewardedLevels(result));
            Assert.Equal(4, Tickets(player));
        }
    }

    [Fact]
    public async Task Level_fifty_is_the_last_one_paid()
    {
        var arena = await ArenaAsync();
        var player = arena.Players[0];
        OtomoTestEnvironment.Economy.Seed(player.Account, [("player_exp", 48_500L), ("kicker_ticket", 0L)]);

        var match = await PlayedMatchAsync(arena);
        using (var reaching = await ResultAsync(arena, match, 0, 70, 30)) Assert.Equal(new[] { 50 }, RewardedLevels(reaching));

        OtomoTestEnvironment.Economy.Seed(player.Account, [("player_exp", 120_000L)]);
        match = await PlayedMatchAsync(arena);
        using (var beyond = await ResultAsync(arena, match, 0, 70, 30))
        {
            Assert.Equal(120_800, ResultExp(beyond));
            Assert.Empty(RewardedLevels(beyond));
        }
        Assert.Equal(1, Tickets(player));
        Assert.Equal(50, DemoSessionApi.PlayerLevelOf(await HomeExpAsync(arena, 0)));
    }

    // A battle left before it reached a room changes neither the experience nor the level on the screen.
    [Fact]
    public async Task An_abandoned_entry_pays_no_experience_and_no_level()
    {
        var arena = await ArenaAsync();
        var player = arena.Players[0];
        OtomoTestEnvironment.Economy.Seed(player.Account, [("player_exp", 900L), ("kicker_ticket", 0L)]);
        using var entry = await PostAsync(arena.Client, player, "/battle/entry", new { battleRuleId = 2 });

        using var result = await PostAsync(arena.Client, player, "/battle/result",
            new { battleEntryId = entry.RootElement.GetProperty("battleEntryId").GetString(), killCount = 9 });

        Assert.Equal(900, ResultExp(result));
        Assert.Empty(RewardedLevels(result));
        Assert.Equal((900L, 0L), (await HomeExpAsync(arena, 0), Tickets(player)));
    }

    [Fact]
    public async Task The_last_paid_level_survives_a_restart()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        Arena Start()
        {
            var factory = Server(true, clock, "restart");
            var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
            matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
            matchmaking.JoinIncrementBaseSeconds = 0;
            _restarted = factory.Services.GetRequiredService<IPlayerStore>();
            return new Arena(clock, factory.CreateClient(), matchmaking, []);
        }

        var before = Start();
        before = before with { Players = [await AuthAsync(before.Client), await AuthAsync(before.Client)] };
        var player = before.Players[0];
        OtomoTestEnvironment.Economy.Seed(player.Account, [("player_exp", 900L), ("kicker_ticket", 0L)]);
        var match = await PlayedMatchAsync(before);
        using (var result = await ResultAsync(before, match, 0, 70, 30)) Assert.Equal(new[] { 2 }, RewardedLevels(result));

        Start();
        Assert.Equal(2, _restarted!.TryLoad(player.PlayerId)!.LevelRewarded);
        Assert.Equal((1700L, 1L), (OtomoTestEnvironment.Economy.BalanceOf(player.Account, "player_exp"), Tickets(player)));
    }

    private IPlayerStore? _restarted;
}
