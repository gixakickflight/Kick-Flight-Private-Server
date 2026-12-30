using System.Text.Json;
using KickFlight.BootstrapApi.Otomo;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// Jet Coin for a victory: match.casual or match.ranked, once per battle entry.
public sealed partial class KothTests
{
    private const int JetCoinItem = 1010001;

    private static long Coins(Arena arena, int index) =>
        OtomoTestEnvironment.Economy.BalanceOf(arena.Players[index].Account, "jetcoin");

    private static int[] CoinTotals(JsonDocument result) => result.RootElement.GetProperty("receivedUserItemList")
        .EnumerateArray().Where(row => row.GetProperty("itemId").GetInt32() == JetCoinItem)
        .Select(row => row.GetProperty("amount").GetInt32()).ToArray();

    private static int CoinGrantsAsked(Arena arena, int index) => OtomoTestEnvironment.Economy.Requests.Count(call =>
        call.Path == "/internal/economy/grants" && call.Body!.Contains(arena.Players[index].Account) &&
        (call.Body.Contains("\"match.casual\"") || call.Body.Contains("\"match.ranked\"")));

    private static async Task<Match> PlayedAsync(Arena arena, int ruleId)
    {
        var match = await MatchAsync(arena, ruleId);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        return match;
    }

    [Theory]
    [InlineData(KothRules.CasualRuleId, FakeOtomoEconomy.CasualVictoryCoins)]
    [InlineData(KothRules.RankedRuleId, FakeOtomoEconomy.RankedVictoryCoins)]
    public async Task A_victory_pays_jet_coin_once_whatever_is_sent_again(int ruleId, long coins)
    {
        var arena = await ArenaAsync();
        var match = await PlayedAsync(arena, ruleId);
        var (winner, loser) = (Coins(arena, 0), Coins(arena, 1));

        using var won = await ResultAsync(arena, match, 0, 70, 30);
        using var lost = await ResultAsync(arena, match, 1, 30, 70);
        using var again = await ResultAsync(arena, match, 0, 70, 30);
        using var changed = await ResultAsync(arena, match, 0, 30, 70);
        using var loserClaims = await ResultAsync(arena, match, 1, 70, 30);

        Assert.Equal((winner + coins, loser), (Coins(arena, 0), Coins(arena, 1)));
        foreach (var answer in new[] { won, again, changed })
            Assert.Equal(new[] { (int)(winner + coins) }, CoinTotals(answer));
        Assert.Empty(CoinTotals(lost));
        Assert.Empty(CoinTotals(loserClaims));
        Assert.Equal((1, 0), (CoinGrantsAsked(arena, 0), CoinGrantsAsked(arena, 1)));
    }

    [Fact]
    public async Task A_draw_pays_no_jet_coin()
    {
        var arena = await ArenaAsync();
        var match = await PlayedAsync(arena, KothRules.RankedRuleId);
        var before = Coins(arena, 0);

        using var result = await ResultAsync(arena, match, 0, 50, 50);

        Assert.Empty(CoinTotals(result));
        Assert.Equal((before, 0), (Coins(arena, 0), CoinGrantsAsked(arena, 0)));
    }

    // Either grant may fail on its own. The retry, late enough that the body would no longer be judged a victory,
    // finishes the missing one and repeats neither.
    [Theory]
    [InlineData("match.ranked")]
    [InlineData("match.reward.win")]
    public async Task An_outage_of_one_grant_is_made_good_by_the_retry(string down)
    {
        var arena = await ArenaAsync();
        var economy = OtomoTestEnvironment.Economy;
        var account = arena.Players[0].Account;
        var match = await PlayedAsync(arena, KothRules.RankedRuleId);
        var before = Coins(arena, 0);

        economy.GrantFailures[(account, down)] = (500, "internal_error");
        try
        {
            using var first = await ResultAsync(arena, match, 0, 70, 30);
        }
        finally
        {
            economy.GrantFailures.TryRemove((account, down), out _);
        }

        arena.Clock.Now = arena.Clock.Now.AddHours(4);
        using var retry = await ResultAsync(arena, match, 0, 70, 30);
        using var again = await ResultAsync(arena, match, 0, 70, 30);

        Assert.Equal(before + FakeOtomoEconomy.RankedVictoryCoins, Coins(arena, 0));
        Assert.Equal(FakeOtomoEconomy.MatchExpWin, economy.BalanceOf(account, "player_exp"));
    }

    [Fact]
    public async Task A_victory_owed_through_an_outage_is_redelivered_once()
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var factory = Server(true, clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        var redelivery = factory.Services.GetRequiredService<EconomyRedelivery>();
        var arena = new Arena(clock, client, matchmaking, [await AuthAsync(client), await AuthAsync(client)]);
        var economy = OtomoTestEnvironment.Economy;
        var account = arena.Players[0].Account;
        var match = await PlayedAsync(arena, KothRules.CasualRuleId);
        var before = Coins(arena, 0);

        economy.GrantFailures[(account, "match.casual")] = (500, "internal_error");
        try
        {
            using var first = await ResultAsync(arena, match, 0, 70, 30);
        }
        finally
        {
            economy.GrantFailures.TryRemove((account, "match.casual"), out _);
        }

        await redelivery.DeliverAsync(CancellationToken.None);
        using var retry = await ResultAsync(arena, match, 0, 70, 30);

        Assert.Equal(before + FakeOtomoEconomy.CasualVictoryCoins, Coins(arena, 0));
    }

    [Fact]
    public async Task The_daily_ceiling_is_final_and_the_result_still_succeeds()
    {
        var arena = await ArenaAsync();
        var economy = OtomoTestEnvironment.Economy;
        var account = arena.Players[0].Account;
        var match = await PlayedAsync(arena, KothRules.RankedRuleId);
        var before = Coins(arena, 0);

        economy.GrantFailures[(account, "match.ranked")] = (409, "budget_exceeded");
        try
        {
            using var first = await ResultAsync(arena, match, 0, 70, 30);
            Assert.Equal(FakeOtomoEconomy.MatchExpWin, ResultExp(first));
            Assert.Empty(CoinTotals(first));
        }
        finally
        {
            economy.GrantFailures.TryRemove((account, "match.ranked"), out _);
        }

        using var again = await ResultAsync(arena, match, 0, 70, 30);
        Assert.Equal((before, 1), (Coins(arena, 0), CoinGrantsAsked(arena, 0)));
    }
}
