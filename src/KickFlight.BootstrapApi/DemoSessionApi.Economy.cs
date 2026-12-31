using System.Text;
using KickFlight.BootstrapApi.Otomo;

namespace KickFlight.BootstrapApi;

// The adapter's whole relationship with otomo's economy service, in one place: where a request gets the player's
// values from, and what it answers when it cannot.
//
// There is no cache. A request reads the slices of state it uses, on the player's own token, and builds its payload
// from that answer; nothing is kept between requests, so "what does this player own" has exactly one answer at any
// moment and this process is not a second copy of it. That is the difference between this and the demo economy that
// used to live in SessionState: the balances, the tickets, the disc force and the discs themselves are gone from the
// save, and a save from before this change simply loses them on its next write.
//
// A read that cannot be answered fails closed. The alternative - an empty wallet, an empty disc list - is a lie the
// client would render, and an operator would only hear about it from a player.
public sealed partial class DemoSessionApi
{
    // Which slices of a player's economy state one request needs. Every request asks for what it uses and nothing
    // else: the startup payload needs balances, inventory and the mission tracks, the home payload needs the balances
    // (player exp), the shop, the pools and the tracks (for the badge), and a purchase receipt needs the balances and inventory again
    // *after* the purchase.
    [Flags]
    private enum EconomyRead
    {
        Balances = 1,
        Inventory = 2,
        Shop = 4,
        Pools = 8,
        Tasks = 16
    }

    private sealed record EconomyLoad(EconomySnapshot? Snapshot, Exception? Error);

    // The payload builders, bound to this request's save and to the served masters. One per request is cheap; the
    // dictionaries it closes over are the boot-time ones.
    //
    // The gear in a kicker list's slots is the loadout's, which the caller passes in when the answer carries a kicker
    // list (the loadout is session's, so this method cannot fetch it); without one every slot reads as empty.
    private EconomyPayloads Payloads(SessionState state, Loadout? loadout = null) =>
        new(_costumeKicker, costumeId => loadout?.GearSlots(costumeId) ?? new int[3], _discIdList, _logger);

    // One round of reads, on the player's own token.
    //
    // The token is the one OtomoIdentity already holds for this device: the identity layer signs a player in and
    // this reuses that session, so there is no second credential and no second login. Its failure is reported as the
    // economy's, because from the caller's point of view the value is what could not be obtained.
    private async Task<EconomyLoad> ReadPlayerEconomyAsync(KfIdentityTicket ticket, EconomyRead reads, string path,
        CancellationToken cancellationToken)
    {
        if (!_economy.Enabled)
        {
            return new EconomyLoad(null, new OtomoEconomyException(OtomoEconomyFailure.Disabled,
                "Otomo:Economy:Enabled is false: this server holds no value and cannot answer what a player owns"));
        }

        try
        {
            var accessToken = (await _identity.GetSessionForDeviceIdAsync(ticket.DeviceId, cancellationToken)).AccessToken;

            IReadOnlyList<EconomyBalance> balances = [];
            IReadOnlyList<EconomyItem> items = [];
            IReadOnlyList<EconomyOffer> offers = [];
            IReadOnlyList<EconomyPool> pools = [];
            IReadOnlyList<EconomyTrack>? tracks = null;

            if (reads.HasFlag(EconomyRead.Balances))
            {
                balances = (await _economy.GetWalletAsync(accessToken, cancellationToken)).Balances ?? [];
            }
            if (reads.HasFlag(EconomyRead.Inventory))
            {
                items = (await _economy.GetInventoryAsync(accessToken, cancellationToken)).Items ?? [];
            }
            if (reads.HasFlag(EconomyRead.Shop))
            {
                offers = (await _economy.GetShopAsync(accessToken, cancellationToken)).Offers ?? [];
            }
            if (reads.HasFlag(EconomyRead.Pools))
            {
                pools = (await _economy.GetPoolsAsync(accessToken, cancellationToken)).Pools ?? [];
            }
            if (reads.HasFlag(EconomyRead.Tasks))
            {
                tracks = (await _economy.GetTasksAsync(accessToken, cancellationToken)).Tracks ?? [];
            }

            return new EconomyLoad(new EconomySnapshot(balances, items, offers, pools, tracks), null);
        }
        catch (Exception exception) when (exception is OtomoIdentityException or OtomoEconomyException)
        {
            _logger.LogWarning("Economy read for {Path} failed: {Error}", path, exception.Message);
            return new EconomyLoad(null, exception);
        }
    }

    // A read that needs a value and cannot get one. The answer is the game's error contract - HTTP 503 with a
    // non-zero x-app-status-code - and never a 500, because the client shows its generic network error for that and
    // an operator gets nothing to act on. Mirrors IdentityUnavailable, which is the same situation one layer up.
    private IResult EconomyUnavailable(HttpContext context, string path, Exception? failure)
    {
        var reason = failure switch
        {
            OtomoIdentityException identity => identity.Failure.ToString(),
            OtomoEconomyException economy => economy.Failure.ToString(),
            _ => OtomoEconomyFailure.Disabled.ToString()
        };
        var detail = failure?.Message ?? "Otomo:Economy:Enabled is false";
        _logger.LogError("Refusing {Path}: economy {Reason} ({Detail})", path, reason, detail);

        context.Response.Headers["x-app-status-code"] = "1";
        return Results.Json(new { error = "economy-unavailable", reason },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    // The counters of a purchase whose own answer carried the balances and the item movements but not the rest of
    // the inventory. Used only when the read *after* a successful purchase fails: the value has already moved, so
    // the answer has to describe it rather than fail.
    private static EconomySnapshot SnapshotFromPurchase(EconomyPurchase purchase) =>
        new(purchase.Balances ?? [],
            (purchase.Items ?? []).Select(move => new EconomyItem(move.Item, move.Total, Stackable: false, null, null)).ToList(),
            [], []);

    // The same, for a roll: economy answers the draws, the balances and what each item totals now.
    private static EconomySnapshot SnapshotFromRoll(EconomyRoll roll) =>
        new(roll.Balances ?? [],
            (roll.Items ?? []).Select(move => new EconomyItem(move.Item, move.Total, Stackable: false, null, null)).ToList(),
            [], []);

    // The battle's counters, reported to economy as facts: one play, one win for a ranked win, the kills and the MVP.
    //
    // This is the same trust level as the ranked result this handler already applies - the numbers are the client's
    // word, checked only against an entry this server issued - and it pays nothing. What a counter is worth is a
    // track's step, which the player claims on their own plane; a game server that could pay directly would be a
    // payout route with fewer checks. The key is <matchId>:<counter>, so a retried report counts once.
    private async Task ReportBattleProgressAsync(KfIdentityTicket ticket, string battleEntryId, bool won,
        int killCount, bool mvp, bool festivalMissions, CancellationToken cancellationToken)
    {
        if (!_economy.ProgressEnabled)
        {
            _logger.LogDebug("Battle progress for entry {Entry} not reported: Otomo:Economy:ProgressEnabled is off", battleEntryId);
            return;
        }

        var matchId = ProgressKeyPart(battleEntryId);
        if (matchId.Length == 0)
        {
            _logger.LogWarning("Battle progress for player {PlayerId} not reported: the result carried no battle entry id",
                ticket.OtomoPlayerId);
            return;
        }

        var counters = new List<(string Counter, long Delta)> { ("battle.play", 1) };
        if (killCount > 0) counters.Add(("battle.kill", killCount));
        if (won) counters.Add(("battle.win", 1));
        if (mvp) counters.Add(("battle.mvp", 1));
        // Declared by the festival tracks only, so they are sent only while those missions are switched on.
        if (festivalMissions)
        {
            counters.Add(("festival.play", 1));
            if (won) counters.Add(("festival.win", 1));
        }

        foreach (var (counter, delta) in counters)
        {
            var report = new EconomyProgressReport(ticket.OtomoPlayerId, counter, delta, $"{matchId}:{counter}",
                "battle_result", battleEntryId);
            try
            {
                await _economy.ReportProgressAsync(report, cancellationToken);
            }
            catch (Exception exception) when (exception is OtomoEconomyException or HttpRequestException)
            {
                // A counter that did not arrive is a warning, never a broken result screen: refusing the screen over a
                // mission counter would be worse than a late mission. An outage's report is sent again.
                if (EconomyRedelivery.IsOutage(exception))
                    _economyRedelivery.Add($"{ticket.OtomoPlayerId}:{report.Key}", token => _economy.ReportProgressAsync(report, token));
                _logger.LogWarning("Battle progress {Counter} for entry {Entry} was not reported: {Error}",
                    counter, battleEntryId, exception.Message);
            }
        }
    }

    // Player experience is an economy currency (the tenant's player_exp); the level is the client's own reading of it
    // against the PlayerLevelExp master. What a battle is worth (experience, Disc Force, anything else) is the tenant's
    // two classes, editable like any other.
    internal const string PlayerExpCurrency = "player_exp";
    internal const string MatchRewardWinClass = "match.reward.win";
    internal const string MatchRewardLossClass = "match.reward.loss";

    // What one battle paid: the experience after it, and one ResponseUserItem per item-backed currency the class paid,
    // carrying the total afterwards. The result screen shows the Disc Force line as that total minus what the client
    // held (ResultManager.<SendResult>b__56_0, 0x18A55C4..0x18A5630) and then takes the totals as its own.
    internal sealed record BattleReward(long UserExp, object[] ReceivedUserItems, long ExpGained = 0, bool Paid = false);

    internal static object[] ReceivedItemsOf(EconomyGrantResult? grant)
    {
        if (grant?.Entries is null || grant.Balances is null) return [];
        var rows = new List<object>();
        foreach (var currency in grant.Entries
                     .Where(entry => entry.Delta > 0 && entry.OwnerKind is null or "player")
                     .Select(entry => entry.Currency)
                     .Distinct(StringComparer.Ordinal))
        {
            if (!EconomyCatalog.TryItemIdForCurrency(currency, out var itemId)) continue;
            var after = grant.Balances.FirstOrDefault(balance => balance.Currency == currency);
            if (after is null) continue;
            rows.Add(new { itemId, amount = (int)Math.Clamp(after.Balance, 0, int.MaxValue) });
        }
        return rows.ToArray();
    }

    internal static long PlayerExpOf(IReadOnlyList<EconomyBalance>? balances) =>
        balances?.FirstOrDefault(balance => balance.Currency == PlayerExpCurrency)?.Balance ?? 0;

    private async Task<long> ReadPlayerExpAsync(KfIdentityTicket ticket, string path, CancellationToken cancellationToken)
    {
        var economy = await ReadPlayerEconomyAsync(ticket, EconomyRead.Balances, path, cancellationToken);
        return PlayerExpOf(economy.Snapshot?.Balances);
    }

    // Pays this battle's reward class and answers what it paid. A class the tenant does not declare, or an economy that
    // cannot be reached, is logged and answered with the experience as it stands and no items: a result screen is
    // never refused over a reward. An outage's payment is sent again under the same key, as is a retry the client makes (a
    // replay answers the first payment's balances, so the screen shows the same reward again).
    private async Task<BattleReward> PayBattleRewardAsync(KfIdentityTicket ticket, string battleEntryId, bool won,
        CancellationToken cancellationToken)
    {
        var rewardClass = won ? MatchRewardWinClass : MatchRewardLossClass;
        try
        {
            var grant = await GrantClassAsync(ticket, rewardClass, $"{rewardClass}:{battleEntryId}", "battle_result",
                battleEntryId, cancellationToken);
            var exp = grant?.Balances?.FirstOrDefault(balance => balance.Currency == PlayerExpCurrency);
            if (grant is not null)
            {
                return new BattleReward(
                    exp?.Balance ?? await ReadPlayerExpAsync(ticket, "/battle/result", cancellationToken),
                    ReceivedItemsOf(grant),
                    grant.Entries?.Where(entry => entry.Currency == PlayerExpCurrency && (entry.OwnerKind is null or "player"))
                        .Sum(entry => entry.Delta) ?? 0,
                    Paid: true);
            }
        }
        catch (Exception exception) when (exception is OtomoEconomyException or HttpRequestException)
        {
            _logger.LogWarning("Battle reward {Class} for entry {Entry} was not paid: {Error}",
                rewardClass, battleEntryId, exception.Message);
            if (EconomyRedelivery.IsOutage(exception))
                _economyRedelivery.Add($"{ticket.OtomoPlayerId}:{rewardClass}:{battleEntryId}", token => GrantClassAsync(ticket,
                    rewardClass, $"{rewardClass}:{battleEntryId}", "battle_result", battleEntryId, token));
        }
        return new BattleReward(await ReadPlayerExpAsync(ticket, "/battle/result", cancellationToken), []);
    }

    internal const string CasualVictoryClass = "match.casual";
    internal const string RankedVictoryClass = "match.ranked";

    // economy's refusal of a grant that would pass the class's 24 h ceiling.
    private const string BudgetExceededCode = "budget_exceeded";

    // The Jet Coin row of a victory, and whether there is anything left to try. Its own grant, apart from the reward
    // class, so that neither one failing loses or repeats the other.
    private sealed record VictoryCoins(object[] ReceivedUserItems, bool Settled);

    private async Task<VictoryCoins> PayVictoryCoinsAsync(KfIdentityTicket ticket, string battleEntryId, int? matchType,
        CancellationToken cancellationToken)
    {
        var victoryClass = matchType switch { 1 => CasualVictoryClass, 2 => RankedVictoryClass, _ => null };
        if (victoryClass is null) return new VictoryCoins([], Settled: true);

        var key = $"{victoryClass}:{battleEntryId}";
        Task<EconomyGrantResult?> Grant(CancellationToken token) =>
            GrantClassAsync(ticket, victoryClass, key, "battle_result", battleEntryId, token);
        try
        {
            var grant = await Grant(cancellationToken);
            return new VictoryCoins(ReceivedItemsOf(grant), Settled: grant is not null);
        }
        // Final: the player's ceiling for the day is used up, and this battle is not owed once it frees up.
        catch (OtomoEconomyException exception) when (exception.Code == BudgetExceededCode)
        {
            _logger.LogWarning("Victory Jet Coin {Class} for entry {Entry} not paid, daily ceiling reached: {Error}",
                victoryClass, battleEntryId, exception.Message);
            return new VictoryCoins([], Settled: true);
        }
        catch (Exception exception) when (exception is OtomoEconomyException or HttpRequestException)
        {
            _logger.LogWarning("Victory Jet Coin {Class} for entry {Entry} was not paid: {Error}",
                victoryClass, battleEntryId, exception.Message);
            if (EconomyRedelivery.IsOutage(exception))
                _economyRedelivery.Add($"{ticket.OtomoPlayerId}:{key}", Grant);
            return new VictoryCoins([], Settled: false);
        }
    }

    // One class paid on the internal plane, keyed by the fact it pays for. Null when the internal plane is off (the
    // caller decides what "nothing to pay with" means for its route); the economy's failure is thrown as it came,
    // so a caller can tell an outage (answer 503) from a refusal (answer the error contract).
    private async Task<EconomyGrantResult?> GrantClassAsync(KfIdentityTicket ticket, string grantClass, string key,
        string reason, string reference, CancellationToken cancellationToken)
    {
        if (!_economy.ProgressEnabled)
        {
            _logger.LogWarning("Class {Class} for player {PlayerId} not paid: the internal plane is off " +
                               "(Otomo:Economy:ProgressEnabled and a gameserver key)", grantClass, ticket.OtomoPlayerId);
            return null;
        }

        var result = await _economy.GrantAsync(
            new EconomyGrantRequest(ticket.OtomoPlayerId, grantClass, ProgressKeyPart(key), reason, ProgressKeyPart(reference)),
            cancellationToken);
        _logger.LogInformation("Paid {Class} to player {PlayerId} under {Key}{Replayed}",
            grantClass, ticket.OtomoPlayerId, key, result.Replayed ? " (replayed)" : "");
        return result;
    }

    // Paid once per account, before the name step. Order matters only for the log.
    private static readonly string[] StarterClasses =
        ["starter.discs", "starter.jetcoin", StarterDiscForceClass, StarterStampsClass];

    // The 15 chat stamps (item ids stamp:6051001 ... stamp:6051015). Chat checks ownership of a stamp attachment in
    // economy (services/chat/README.md, "Attachments are items"), so a new account must own them. Last in the list so
    // an economy that does not declare the class yet leaves everything above paid.
    private const string StarterStampsClass = "starter.stamps";

    private const string StarterDiscForceClass = "starter.disc_force";

    // The starter grant, once per account whatever its name: a new player walks the tutorial with it, and a player
    // from before the move to otomo starts with an empty economy and needs the same deck to be able to fight. The key
    // is the player, so a retry, a concurrent login, a lost save flag or a second device is economy's replay and pays
    // nothing more. A grant that cannot be made is logged and tried again on the
    // next startup; the startup itself still answers, because the wallet read after this is what it shows.
    private async Task PayStarterDiscForceAsync(KfIdentityTicket ticket, SessionState state, string path,
        CancellationToken cancellationToken)
    {
        if (state.StarterDiscForcePaid) return;
        try
        {
            // Everything a brand-new player must hold before the tutorial's first screen: the whole
            // starting deck, the coin the tutorial spends, and the force its level-up lesson needs. A
            // client with no discs dereferences an empty deck the moment the tutorial battle starts, so
            // this is paid before the name step rather than alongside the tutorial rewards.
            foreach (var starterClass in StarterClasses)
            {
                var grant = await GrantClassAsync(ticket, starterClass,
                    $"{starterClass}:{ticket.OtomoPlayerId}", "starter", path, cancellationToken);
                if (grant is null) return;
            }
        }
        catch (OtomoEconomyException ex)
        {
            _logger.LogWarning("{Path}: {Class} for user {UserId} not paid ({Failure} {Status} {Code}); retried on " +
                "the next startup", path, StarterDiscForceClass, state.UserId, ex.Failure, ex.StatusCode, ex.Code);
            return;
        }

        lock (state)
        {
            state.StarterDiscForcePaid = true;
            SaveUserState(state);
        }
    }

    // The player's own access token, for a player-plane call outside ReadPlayerEconomyAsync (a roll, a claim).
    private async Task<string> PlayerTokenAsync(KfIdentityTicket ticket, CancellationToken cancellationToken) =>
        (await _identity.GetSessionForDeviceIdAsync(ticket.DeviceId, cancellationToken)).AccessToken;

    // A progress key is 1-128 characters of [A-Za-z0-9._:-] on economy's side and a battle entry id is opaque, so it
    // is mapped rather than trusted.
    private static string ProgressKeyPart(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, 128));
        foreach (var character in value)
        {
            if (builder.Length == 128) break;
            builder.Append(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-' ? character : '-');
        }
        return builder.ToString();
    }
}
