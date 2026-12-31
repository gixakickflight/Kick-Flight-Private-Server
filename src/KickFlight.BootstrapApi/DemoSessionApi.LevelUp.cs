using System.Text.Json;
using KickFlight.BootstrapApi.Otomo;

namespace KickFlight.BootstrapApi;

// Player levels and what reaching one pays: one kicker ticket, for now the same at every level.
//
// The level is the client's reading of player_exp against the PlayerLevelExp master, so both sides use the same table
// here. The level-up window reads the reward from the PlayerLevelUpReward master (LevelUpWindow.SetInfo, 0x16E11A0);
// without a row it shows its placeholder text. The payment itself is economy's class level.up, once per level: what the
// master shows and what the class pays are kept equal by hand.
public sealed partial class DemoSessionApi
{
    internal const string LevelUpClass = "level.up";
    private const int LevelUpTickets = 1;
    private const int MaxPlayerLevel = 50;
    private const int ExpPerLevel = 1000;

    internal static int PlayerLevelOf(long exp) => (int)Math.Clamp(exp / ExpPerLevel + 1, 1, MaxPlayerLevel);

    private static string PlayerLevelExpMasterJson() => JsonSerializer.Serialize(
        Enumerable.Range(1, MaxPlayerLevel).Select(level => new { id = level, level, totalExp = (level - 1) * ExpPerLevel }));

    private static string PlayerLevelUpRewardMasterJson() => JsonSerializer.Serialize(
        Enumerable.Range(2, MaxPlayerLevel - 1).Select(level => new { id = level, level, goodsType = KickerTicketGoodsType, goodsId = EconomyCatalog.KickerTicketItemId, amount = LevelUpTickets }));

    private sealed record LevelUpReward(object[] Levels, object[] ReceivedUserItems);

    // Pays every level this player has reached and not been paid for. LevelRewarded remembers the last one paid, so a
    // payment economy could not take is made after a later battle; it starts at the level held before the first battle
    // this runs for, so levels reached before the reward existed are not paid back. A result the client sends again pays the
    // same levels under the same keys, which economy answers as replays, and shows the same reward.
    private async Task<LevelUpReward> PayLevelUpsAsync(KfIdentityTicket ticket, SessionState state, BattleReward reward,
        CancellationToken cancellationToken)
    {
        var before = PlayerLevelOf(reward.UserExp - reward.ExpGained);
        var now = PlayerLevelOf(reward.UserExp);
        int paid;
        lock (state)
        {
            if (state.LevelRewarded == 0)
            {
                state.LevelRewarded = before;
                SaveUserState(state);
            }
            paid = Math.Min(state.LevelRewarded, before);
        }

        var levels = new List<object>();
        EconomyGrantResult? last = null;
        for (var level = paid + 1; level <= now; level++)
        {
            try
            {
                var key = $"{LevelUpClass}:{ticket.OtomoPlayerId}:{level}";
                if (await GrantClassAsync(ticket, LevelUpClass, key, "level_up", key, cancellationToken) is not { } grant) break;
                last = grant;
            }
            catch (Exception exception) when (exception is OtomoEconomyException or HttpRequestException)
            {
                _logger.LogWarning("Level {Level} of player {PlayerId} was not paid and is tried again after the next battle: {Error}",
                    level, state.PlayerId, exception.Message);
                break;
            }
            levels.Add(new { level, goodsType = KickerTicketGoodsType, goodsId = EconomyCatalog.KickerTicketItemId, amount = LevelUpTickets });
            lock (state)
            {
                if (level <= state.LevelRewarded) continue;
                state.LevelRewarded = level;
                SaveUserState(state);
            }
        }
        return new LevelUpReward(levels.ToArray(), ReceivedItemsOf(last));
    }
}
