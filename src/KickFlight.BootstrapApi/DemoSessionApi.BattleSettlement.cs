using System.Collections.Concurrent;
using System.Text.Json;

namespace KickFlight.BootstrapApi;

// A battle is settled once per player. The reward classes are keyed by outcome (match.reward.win / .loss), so a result
// sent again with the other outcome would be a second payment: the first body accepted for a played match is kept with
// the outcome it was judged to have, and every later one for that entry is answered from it. Once the reward (and a
// victory's Jet Coin) is paid the answer itself is kept and returned as it was. The economy keys are unchanged.
public sealed partial class DemoSessionApi
{
    // Matchmaking entries live in memory, so a result is only ever sent again shortly after its battle.
    private const int MaxRememberedBattles = 20;

    // One /battle/result at a time per player, so two copies of one result cannot both be taken for the first.
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _battleResultGates = new();

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private async Task<IDisposable> EnterBattleResultAsync(SessionState state, CancellationToken cancellationToken)
    {
        var gate = _battleResultGates.GetOrAdd(state.PlayerId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    private static SettledBattle? SettledBattleOf(SessionState state, string battleEntryId)
    {
        lock (state) return state.SettledBattles.FirstOrDefault(battle => battle.EntryId == battleEntryId);
    }

    // Before anything is paid for it, so that a payment that half succeeds is finished with the same outcome.
    private void RememberBattle(SessionState state, string battleEntryId, string request, bool won)
    {
        lock (state)
        {
            state.SettledBattles.Add(new SettledBattle { EntryId = battleEntryId, Request = request, Won = won });
            if (state.SettledBattles.Count > MaxRememberedBattles) state.SettledBattles.RemoveAt(0);
            SaveUserState(state);
        }
    }

    private void RememberBattleAnswer(SessionState state, string battleEntryId, string response)
    {
        lock (state)
        {
            if (state.SettledBattles.FirstOrDefault(battle => battle.EntryId == battleEntryId) is not { } battle) return;
            battle.Response = response;
            SaveUserState(state);
        }
    }

    private static (string BattleEntryId, int KillCount) ReadBattleResult(string resultBodyJson)
    {
        using var document = JsonDocument.Parse(resultBodyJson);
        var battleEntryId = document.RootElement.TryGetProperty("battleEntryId", out var entry)
                            && entry.ValueKind == JsonValueKind.String
            ? entry.GetString() ?? ""
            : "";
        // Bounded like every other counter the client reports.
        var killCount = document.RootElement.TryGetProperty("killCount", out var kills)
                        && kills.ValueKind == JsonValueKind.Number && kills.TryGetInt32(out var reported)
            ? (int)Math.Clamp(reported, 0, BadgeStatLimits.MaxKills)
            : 0;
        return (battleEntryId, killCount);
    }

    private IResult BattleResultAnswer(HttpContext context, string response, byte[] key)
    {
        context.Response.Headers["x-app-status-code"] = "0";
        context.Response.Headers["x-kickflight-fixture"] = "dynamic-battle-result";
        return BinaryJson(response, key);
    }
}
