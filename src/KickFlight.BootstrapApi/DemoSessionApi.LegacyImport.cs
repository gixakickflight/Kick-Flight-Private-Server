using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.Otomo;
using KickFlight.BootstrapApi.PlayerStore;

namespace KickFlight.BootstrapApi;

// The one-time carry-over of a player's pre-otomo data, read from the archive the store keeps (IPlayerStore.LoadLegacy)
// and written only through the calls this adapter already makes. Harness:LegacyImport is "off" (default), "dryrun"
// (counts are logged, nothing is written) or "apply". Each part is marked done on the row when it succeeds; a part
// that fails is tried again on the next startup.
//
// The name is not here: DemoSessionApi.ReturningPlayer.cs already gives it to session for every returning player.
// Carried over: decks, active deck, costume gears, pending gear roll, honors and the shown honor, follows.
// Not carried over, because no call here can write it: rank points, disc ownership, copies and levels, currencies and
// tickets, real friends and friend codes, badge progress counters and login days. The old disc and currency values
// were also this server's defaults, not something a player earned.
public sealed partial class DemoSessionApi
{
    private const string LegacyLoadout = "loadout";
    private const string LegacyGearRoll = "gearroll";
    private const string LegacyHonors = "honors";
    private const string LegacyFollowPrefix = "follow:";

    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, SemaphoreSlim> _legacyImportGates = new();

    private async Task ImportLegacyAsync(KfIdentityTicket ticket, SessionState state, CancellationToken cancellationToken)
    {
        var mode = (_harnessOptions.LegacyImport ?? "").Trim().ToLowerInvariant();
        if (mode is not ("dryrun" or "apply")) return;

        var gate = _legacyImportGates.GetOrAdd(state.PlayerId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_playerStore.LoadLegacy(state.PlayerId) is not { } legacy) return;
            var decks = LegacyValue<Dictionary<int, List<int>>>(legacy, "Decks") ?? new();
            var gears = LegacyValue<Dictionary<int, int[]>>(legacy, "CostumeGears") ?? new();
            var roll = LegacyValue<LegacyGear>(legacy, "PendingGear");
            var honors = legacy.HonorIds.Concat(LegacyValue<List<int>>(legacy, "UserHonorIds") ?? [])
                .Where(id => id > 0 && id != BadgeCatalog.DefaultHonorId).Distinct().Order().ToArray();

            if (mode == "dryrun")
            {
                _logger.LogInformation(
                    "Legacy import dry run for player {PlayerId}: decks={Decks} costumeGears={Gears} pendingGear={Roll} " +
                    "honors={Honors} follows={Follows}; not importable: discs={Discs} currencyCounters=4",
                    state.PlayerId, decks.Count, gears.Count, roll is { GearId: > 0 } ? 1 : 0, honors.Length,
                    legacy.FollowedPlayerIds.Count, (legacy.Document["Discs"] as JsonObject)?.Count ?? 0);
                return;
            }

            await ImportPartAsync(state, LegacyLoadout, () => ImportLegacyLoadoutAsync(ticket, state, decks, gears,
                LegacyValue<int?>(legacy, "ActiveDeckNumber") ?? 1, cancellationToken));
            await ImportPartAsync(state, LegacyGearRoll, () => ImportLegacyRollAsync(ticket, roll, cancellationToken));
            await ImportPartAsync(state, LegacyHonors, () => ImportLegacyHonorsAsync(ticket, state, honors,
                LegacyValue<int?>(legacy, "HonorId") ?? 0, cancellationToken));
            foreach (var target in legacy.FollowedPlayerIds)
            {
                // A target without an otomo account yet stays pending.
                if (_playerStore.FindOtomoPlayer(target) is not { } link) continue;
                await ImportPartAsync(state, LegacyFollowPrefix + target, async () =>
                {
                    await _social.FollowAsync(await PlayerTokenAsync(ticket, cancellationToken), link.OtomoPlayerId,
                        cancellationToken);
                    return true;
                });
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "Legacy import for player {PlayerId} failed; retried on the next startup",
                state.PlayerId);
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record LegacyGear(int KickerId, int GearId);

    private T? LegacyValue<T>(LegacySave legacy, string name)
    {
        try
        {
            return legacy.Document[name] is { } node ? node.Deserialize<T>() : default;
        }
        catch (JsonException exception)
        {
            _logger.LogWarning("Legacy field {Field} is not readable and is not imported: {Error}", name, exception.Message);
            return default;
        }
    }

    // Runs one part unless it is marked done. True from the part marks it; an exception leaves it for the next startup
    // and does not stop the other parts.
    private async Task ImportPartAsync(SessionState state, string part, Func<Task<bool>> import)
    {
        if (state.LegacyImported.Contains(part)) return;
        try
        {
            if (!await import()) return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning("Legacy import of {Part} for player {PlayerId} failed: {Error}", part, state.PlayerId,
                exception.Message);
            return;
        }
        lock (state)
        {
            state.LegacyImported.Add(part);
            SaveUserState(state);
        }
        _logger.LogInformation("Legacy import of {Part} for player {PlayerId} done", part, state.PlayerId);
    }

    private async Task<bool> ImportLegacyLoadoutAsync(KfIdentityTicket ticket, SessionState state,
        Dictionary<int, List<int>> decks, Dictionary<int, int[]> gears, int activeDeck,
        CancellationToken cancellationToken)
    {
        var token = await PlayerTokenAsync(ticket, cancellationToken);
        var stored = await _profile.GetOwnLoadoutAsync(token, cancellationToken);
        var current = stored is null ? Loadout.Starter(GearRoll.None) : Loadout.FromSession(stored, GearRoll.None);
        var defaults = Loadout.Starter(GearRoll.None);
        // A loadout the player already changed is theirs; the old one does not replace it.
        if (current.ActiveDeck != defaults.ActiveDeck || current.GearsByCostume.Count > 0 ||
            !SameDecks(current.DeckSets, defaults.DeckSets))
            return true;

        var (snapshot, _) = await ReadPlayerEconomyAsync(ticket, EconomyRead.Inventory, "legacy-import",
            cancellationToken);
        if (snapshot is null) return false;
        var owned = snapshot.Items.Select(item => EconomyCatalog.TryDiscId(item.Item, out var discId) ? discId : 0)
            .ToHashSet();
        var edited = current.Copy();
        var skipped = 0;
        foreach (var (number, discs) in decks)
        {
            // A deck holding a disc the account does not own is left as the starter's.
            if (discs.Count > 0 && discs.All(owned.Contains)) edited.DeckSets[number] = [.. discs];
            else skipped++;
        }
        if (edited.DeckSets.ContainsKey(activeDeck)) edited.ActiveDeck = activeDeck;
        foreach (var (costume, slots) in gears) edited.GearsByCostume[costume] = slots;

        var write = await _profile.PutOwnLoadoutAsync(token, edited.ToDocument(), current.Revision, cancellationToken);
        if (write.Saved is null)
        {
            _logger.LogWarning("Legacy loadout of player {PlayerId} was not saved: {Problems}", state.PlayerId,
                DescribeIssues(write.Issues));
            return false;
        }
        if (skipped > 0)
        {
            _logger.LogWarning("Legacy import for player {PlayerId}: {Skipped} decks use discs the account does not own " +
                               "and were not imported", state.PlayerId, skipped);
        }
        return true;
    }

    private static bool SameDecks(Dictionary<int, List<int>> left, Dictionary<int, List<int>> right) =>
        left.Count == right.Count &&
        left.All(pair => right.TryGetValue(pair.Key, out var discs) && discs.SequenceEqual(pair.Value));

    private async Task<bool> ImportLegacyRollAsync(KfIdentityTicket ticket, LegacyGear? roll,
        CancellationToken cancellationToken)
    {
        if (roll is not { GearId: > 0 }) return true;
        var me = await _profile.GetOwnProfileAsync(await PlayerTokenAsync(ticket, cancellationToken), cancellationToken);
        if (Loadout.RollFromExt(me.Ext).GearId > 0) return true;
        var ext = new JsonObject
        {
            [Loadout.GearRollField] = Loadout.RollToExt(new GearRoll(roll.KickerId, roll.GearId))
        };
        await _profile.WriteExtAsync(ticket.OtomoPlayerId, ext, $"legacy-gear:{ticket.OtomoPlayerId}", true,
            cancellationToken);
        return true;
    }

    private async Task<bool> ImportLegacyHonorsAsync(KfIdentityTicket ticket, SessionState state, int[] honors,
        int shown, CancellationToken cancellationToken)
    {
        if (honors.Length == 0) return true;
        var granted = new HashSet<int>();
        foreach (var honor in honors)
        {
            var grantClass = BadgeTrackPrefix + honor;
            try
            {
                if (await GrantClassAsync(ticket, grantClass, $"{grantClass}:{ticket.OtomoPlayerId}", "legacy",
                        "legacy-import", cancellationToken) is null)
                    return false;
                granted.Add(honor);
            }
            catch (OtomoEconomyException exception) when (exception.Failure == OtomoEconomyFailure.Refused)
            {
                _logger.LogWarning("Legacy honor {Honor} of player {PlayerId} has no grantable class: {Code}", honor,
                    state.PlayerId, exception.Code);
            }
        }
        if (granted.Contains(shown))
        {
            await _profile.SetDisplayAsync(await PlayerTokenAsync(ticket, cancellationToken), HonorSlot,
                HonorItem(shown), cancellationToken);
        }
        return true;
    }
}
