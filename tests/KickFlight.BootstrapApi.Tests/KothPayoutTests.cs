using System.Text.Json;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

public sealed partial class KothTests
{
    // Session may hold no King of the Hill entry for a player who has standings from before that ladder. The result is
    // answered from the published start points, for a tie (nothing awarded) and for a decided battle alike.
    [Theory]
    [InlineData(KothRules.CasualRuleId)]
    [InlineData(KothRules.RankedRuleId)]
    public async Task A_missing_koth_entry_reads_as_start_points(int ruleId)
    {
        var arena = await ArenaAsync();
        foreach (var player in arena.Players) _otomo.HideKothEntry(player.Account);

        foreach (var (own, other) in new[] { (0, 0), (1, 0) })
        {
            var match = await MatchAsync(arena, ruleId);
            arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
            using var result = await ResultAsync(arena, match, 0, own, other);
            var before = result.RootElement.GetProperty("beforeUserBattleRank");
            Assert.Equal(FakeOtomoSocial.StartPoints, before.GetProperty("battlePoint").GetInt32());
            Assert.Equal(KothRules.BattleRuleType, before.GetProperty("battleRuleType").GetInt32());
        }
    }

    // A matched battle pays a loss as well as a win, on both King of the Hill rules and on Flag Flight: the reward
    // class, and the capsule the battle fact mints.
    [Theory]
    [InlineData(KothRules.CasualRuleId)]
    [InlineData(KothRules.RankedRuleId)]
    [InlineData(RankedModeRotation.FlagRuleId)]
    public async Task A_lost_match_is_paid_its_reward_and_capsule_once(int ruleId)
    {
        var arena = await ArenaAsync();
        var economy = OtomoTestEnvironment.Economy;
        var match = await MatchAsync(arena, ruleId);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);

        using var first = await ResultAsync(arena, match, 1, 0, 1);
        using var retry = await ResultAsync(arena, match, 1, 0, 1);

        Assert.Single(first.RootElement.GetProperty("receivedUserCapsuleList").EnumerateArray());
        Assert.Equal(FakeOtomoEconomy.MatchExpLoss, economy.BalanceOf(arena.Players[1].Account, "player_exp"));
    }

    // An entry that never reached a room is not a match, and an invented one even less: neither pays or counts.
    [Fact]
    public async Task A_result_without_a_match_earns_nothing()
    {
        var arena = await ArenaAsync();
        var economy = OtomoTestEnvironment.Economy;
        var player = arena.Players[0];
        using var entry = await PostAsync(arena.Client, player, "/battle/entry", new { battleRuleId = 2 });
        var unmatched = entry.RootElement.GetProperty("battleEntryId").GetString()!;

        foreach (var id in new[] { unmatched, "be-forged000000" })
        {
            using var result = await PostAsync(arena.Client, player, "/battle/result",
                new { battleEntryId = id, killCount = 9 });
            Assert.Empty(result.RootElement.GetProperty("receivedUserCapsuleList").EnumerateArray());
        }

        Assert.Equal(0, economy.BalanceOf(player.Account, "player_exp"));
        Assert.DoesNotContain(economy.Requests, call => call.Path == "/internal/economy/progress" &&
            call.Body!.Contains(player.Account));
    }

    // The reported kill count reaches economy bounded by the per-match limit.
    [Fact]
    public async Task A_reported_kill_count_is_bounded()
    {
        var arena = await ArenaAsync();
        var match = await MatchAsync(arena, 2);
        arena.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
        var player = arena.Players[0];

        using var result = await PostAsync(arena.Client, player, "/battle/result",
            new { battleEntryId = match.EntryIds[0], killCount = 1_000_000 });

        var kill = Assert.Single(OtomoTestEnvironment.Economy.Requests, call =>
            call.Path == "/internal/economy/progress" && call.Body!.Contains(player.Account) &&
            call.Body.Contains("battle.kill"));
        using var body = JsonDocument.Parse(kill.Body!);
        Assert.Equal(BadgeStatLimits.MaxKills, body.RootElement.GetProperty("delta").GetInt64());
    }
}
