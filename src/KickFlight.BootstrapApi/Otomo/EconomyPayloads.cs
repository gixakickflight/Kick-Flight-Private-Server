namespace KickFlight.BootstrapApi.Otomo;

// The client's inventory payloads, built from a player's economy state.
//
// This is the whole of the adapter's economy read path: nothing is remembered between calls, so every field below
// is a value economy answered for *this* request. The shapes are the ones the patched client deserializes
// (docs/ECONOMY_DTOS.md), field for field - the adapter does not get to rename a key here, because the client is a
// binary nobody can recompile.
//
// Two rules about what is *not* owned:
//
//   * A disc's level is economy's too, and it is read from the disc's own possession: attrs.level on the
//     `disc:<id>` inventory row (POST /internal/economy/items/advance moves it). It is handed in here as a function
//     so this class never decides it, and the same function says how many copies those levels spent, which the
//     client counts back into the disc's amount (EconomyDiscLevels explains why).
//   * A kicker is owned when a costume of it is. The active kicker and kicker 1's tutorial costume are always
//     included: they are the player's own selection (SessionState keeps that, and it is not a value), and a client
//     that is handed no kicker cannot render the player at all. Kicker 2's first costume is always included too:
//     it stands in for the tutorial's kicker draw, which the name-entry step assumes has happened.
// A disc as economy and the build-up table describe it: the level its possession is at, and how many duplicate
// copies its levels have already spent (EconomyDiscLevels.CopiesSpent).
public readonly record struct DiscStanding(int Level, int CopiesSpent);

public sealed class EconomyPayloads
{
    // Kicker 1's first costume: the id the client hardcodes for the tutorial's placeholder player
    // (TutorialUtil.KICKER_COSTUME_ID) and the one a fresh account starts on.
    private const int TutorialKickerId = 1;
    private const int TutorialCostumeId = 2010101;

    // Kicker 2's first costume: the kicker the tutorial's kicker gacha would have handed out. An account without a
    // name is sent tutorialProgressStatus 206 (KickerChange, "the drawn kicker is selected"), and at that step
    // KickerDisplayPresenter.UpdateView (0x15303EC) preselects the first unlocked kicker whose id is not 1 and
    // dereferences it without a null check. With kicker 1 alone the home dies there with a NullReferenceException
    // before the name window opens. Kicker 2 is the one the client picked when every kicker was served.
    private const int TutorialDrawKickerId = 2;
    private const int TutorialDrawCostumeId = 2020101;

    private readonly IReadOnlyDictionary<int, int> _costumeKicker;
    private readonly Func<int, int[]> _gearSlots;
    private readonly IReadOnlyCollection<int> _knownDiscIds;
    private readonly ILogger _logger;

    public EconomyPayloads(IReadOnlyDictionary<int, int> costumeKicker, Func<int, int[]> gearSlots,
        IReadOnlyCollection<int> knownDiscIds, ILogger logger)
    {
        _costumeKicker = costumeKicker;
        _gearSlots = gearSlots;
        _knownDiscIds = knownDiscIds;
        _logger = logger;
    }

    // ResponseUserItem[]: the client's eight Item master rows, in id order, whether or not the player holds any.
    public object[] BuildUserItemList(EconomySnapshot snapshot)
    {
        var amounts = new Dictionary<int, int>();
        foreach (var balance in snapshot.Balances)
        {
            if (EconomyCatalog.TryItemIdForCurrency(balance.Currency, out var itemId))
            {
                amounts[itemId] = ToClientAmount(balance.Balance);
                continue;
            }
            if (EconomyCatalog.IsCapsuleToken(balance.Currency)) continue;
            _logger.LogWarning("Economy holds currency {Currency}, which the client's Item master has no row for", balance.Currency);
        }

        foreach (var item in snapshot.Items)
        {
            if (EconomyCatalog.TryItemIdForItem(item.Item, out var itemId))
            {
                amounts[itemId] = ToClientAmount(item.Qty);
                continue;
            }
            // A disc or a costume is not a counter on this screen; anything else is a name this adapter does not
            // know how to show, and it is said out loud rather than dropped in silence.
            if (!EconomyCatalog.TryDiscId(item.Item, out _) && !EconomyCatalog.TryDiscCopyId(item.Item, out _) &&
                !EconomyCatalog.TryCostumeId(item.Item, out _))
            {
                _logger.LogWarning("Economy holds item {Item}, which this adapter has no client id for", item.Item);
            }
        }

        // Row 6 is the DiscFragment counter, and the Discs tab draws its fragment-conversion block from it. Nothing
        // here converts fragments, so a zero row is only an empty banner; it is left out so the block has no count
        // to render against.
        return EconomyCatalog.ItemMasterIds
            .Where(itemId => itemId != EconomyCatalog.DiscFragmentItemId || amounts.GetValueOrDefault(EconomyCatalog.DiscFragmentItemId) != 0)
            .Select(itemId => (object)new { itemId, amount = amounts.GetValueOrDefault(itemId) })
            .ToArray();
    }

    // ResponseUserDisc[]: the discs the player owns, by Disc master row id, as standingOf says they stand. The
    // amount is the client's cumulative count: the disc and its duplicate copies (disc_copy:<id>) economy holds, plus
    // what the disc's levels spent.
    public object[] BuildUserDiscList(EconomySnapshot snapshot, Func<int, DiscStanding> standingOf)
    {
        var rows = new List<object>();
        foreach (var item in snapshot.Items)
        {
            if (!EconomyCatalog.TryDiscId(item.Item, out var discId)) continue;
            if (!_knownDiscIds.Contains(discId))
            {
                // The client resolves every disc id through DiscMasterData; an id it does not have is a failed
                // lookup on the deck screen, so it is not served.
                _logger.LogWarning("Economy holds disc {DiscId}, which is not in the served Disc master", discId);
                continue;
            }
            rows.Add(BuildUserDisc(discId, EconomyCatalog.HeldDiscCopies(snapshot.Items, discId), standingOf(discId),
                item.AcquiredAt));
        }
        return rows.ToArray();
    }

    // ResponseUserDisc[] for a receipt: one row per disc a call moved into the inventory, whether it moved the disc
    // itself or a duplicate copy of it (a draw that lands on a disc the player owns grants disc_copy:<id>). Each row's
    // amount is the disc plus its copies as they stand after the call: the move's own total where the call moved it,
    // otherwise the inventory read after the call (`after`). A copy alone means the disc was already owned, so with no
    // read to go on the disc counts as the one held.
    public object[] BuildReceivedUserDiscList(IReadOnlyList<EconomyItemMove>? moves, Func<int, DiscStanding> standingOf,
        EconomySnapshot? after = null)
    {
        var order = new List<int>();
        var discTotals = new Dictionary<int, long>();
        var copyTotals = new Dictionary<int, long>();
        foreach (var move in moves ?? [])
        {
            if (EconomyCatalog.TryDiscId(move.Item, out var discId)) discTotals[discId] = move.Total;
            else if (EconomyCatalog.TryDiscCopyId(move.Item, out discId)) copyTotals[discId] = move.Total;
            else continue;
            if (_knownDiscIds.Contains(discId) && !order.Contains(discId)) order.Add(discId);
        }

        var rows = new List<object>();
        foreach (var discId in order)
        {
            var held = after?.Items.FirstOrDefault(item => item.Item == $"disc:{discId}");
            var disc = discTotals.TryGetValue(discId, out var discTotal) ? discTotal : held?.Qty ?? 1;
            var copies = copyTotals.TryGetValue(discId, out var copyTotal)
                ? copyTotal
                : after?.Items.FirstOrDefault(item => item.Item == EconomyCatalog.DiscCopyItem(discId))?.Qty ?? 0;
            // A disc this call granted is new now; one it only added a copy to keeps the date it was first acquired.
            var acquired = discTotals.ContainsKey(discId) ? DateTimeOffset.UtcNow : held?.AcquiredAt ?? DateTimeOffset.UtcNow;
            rows.Add(BuildUserDisc(discId, disc + copies, standingOf(discId), acquired));
        }
        return rows.ToArray();
    }

    // One ResponseUserDisc. held is what economy says the player has now; the copies the disc's levels spent are
    // added back because the client's amount counts every copy the disc ever collected.
    public static object BuildUserDisc(int discId, long held, DiscStanding standing, DateTimeOffset? acquiredAt) =>
        new
        {
            discId,
            amount = ToClientAmount(held + standing.CopiesSpent),
            level = standing.Level,
            exp = 0,
            registerDatetime = Stamp(acquiredAt)
        };

    // ResponseDropDisc[]: what each draw landed on, in draw order. A draw on a disc the player already had is a
    // duplicate; when the pool converts it to Disc Force the amount is shown in discForceAmount, which is the
    // client's own column for exactly that.
    //
    // The client marks a card NEW from the inventory it held before the draw, so a disc that arrives new and is drawn
    // again in the same roll reads NEW on both cards. That second copy's Disc Force is left off its card and stays in
    // the reward list (BuildReceivedRewards), which keeps the summary total right without a NEW card showing a payout.
    public object[] BuildDropDiscList(IReadOnlyList<EconomyDraw>? draws) => BuildDropDiscList(draws, out _);

    public object[] BuildDropDiscList(IReadOnlyList<EconomyDraw>? draws, out long discForceOnCards)
    {
        var rows = new List<object>();
        var newInThisRoll = new HashSet<int>();
        discForceOnCards = 0;
        foreach (var draw in draws ?? [])
        {
            if (!EconomyCatalog.TryDiscId(draw.Item, out var discId))
            {
                _logger.LogWarning("Economy drew {Item} from a disc pool; the client cannot show it", draw.Item);
                continue;
            }
            if (!draw.Duplicate) newInThisRoll.Add(discId);
            var discForce = draw.Duplicate && !newInThisRoll.Contains(discId) &&
                            EconomyCatalog.TryItemIdForCurrency(draw.PaidCurrency, out var itemId) && itemId == EconomyCatalog.DiscForceItemId
                ? ToClientAmount(draw.PaidAmount)
                : 0;
            discForceOnCards += discForce;
            rows.Add(new { discId, amount = 1, discForceAmount = discForce });
        }
        return rows.ToArray();
    }

    // ResponseUserItem[] for a receipt: the counters a call changed, as the totals the player holds afterwards. The
    // currencies come from the call's balances, filtered to the ones its journal actually moved, and the stackable
    // items from its item moves.
    public object[] BuildReceivedCounters(IReadOnlyList<EconomyBalance>? balances, IReadOnlyList<EconomyEntry>? entries,
        IReadOnlyList<EconomyItemMove>? moves)
    {
        var moved = PlayerDeltas(entries).Keys.ToHashSet(StringComparer.Ordinal);
        var rows = new List<object>();
        foreach (var balance in balances ?? [])
        {
            if (moved.Count > 0 && !moved.Contains(balance.Currency)) continue;
            if (EconomyCatalog.TryItemIdForCurrency(balance.Currency, out var itemId))
                rows.Add(new { itemId, amount = ToClientAmount(balance.Balance) });
        }
        foreach (var row in BuildReceivedUserItemList(moves)) rows.Add(row);
        return rows.ToArray();
    }

    // ResponseReceivedReward[]: what a call paid, as (goodsType, goodsId, amount) deltas - the popup that lists a
    // mission's or a capsule's reward. originalReceivedReward is the same row: nothing here is converted.
    //
    // discForceOnCards is the Disc Force a draw already shows per card (dropDiscList). The client's summary adds the
    // cards and the 302 reward together, so only what is not on a card may be listed here.
    public object[] BuildReceivedRewards(IReadOnlyList<EconomyEntry>? entries, IReadOnlyList<EconomyItemMove>? moves,
        long discForceOnCards = 0)
    {
        var rows = new List<object>();
        void Add(int goodsType, int goodsId, long amount) => rows.Add(BuildReceivedReward(goodsType, goodsId, amount));

        foreach (var (currency, delta) in PlayerDeltas(entries))
        {
            if (delta <= 0 || !EconomyCatalog.TryItemIdForCurrency(currency, out var itemId)) continue;
            var listed = itemId == EconomyCatalog.DiscForceItemId ? delta - discForceOnCards : delta;
            if (listed > 0 && EconomyCatalog.TryGoodsTypeForItemId(itemId, out var goodsType)) Add(goodsType, itemId, listed);
        }
        foreach (var move in moves ?? [])
        {
            if (move.Qty <= 0) continue;
            // A duplicate copy is a disc received, shown as one, the same as a new disc.
            if (EconomyCatalog.TryDiscId(move.Item, out var discId) || EconomyCatalog.TryDiscCopyId(move.Item, out discId))
                Add(301, discId, move.Qty);
            else if (EconomyCatalog.TryCostumeId(move.Item, out var costumeId)) Add(201, costumeId, move.Qty);
            else if (EconomyCatalog.TryItemIdForItem(move.Item, out var itemId) &&
                     EconomyCatalog.TryGoodsTypeForItemId(itemId, out var goodsType)) Add(goodsType, itemId, move.Qty);
        }
        return rows.ToArray();
    }

    // One ResponseReceivedReward.
    public static object BuildReceivedReward(int goodsType, int goodsId, long amount)
    {
        // The receipt popup draws each reward icon from "ui/goods/thumbnail/<goodsId>", and the asset list holds those
        // as "<goodsType>0001.unity3d": a raw Item row (1 for Jet Coins, 7 for a ticket) matches no asset and renders
        // an empty frame. Discs and costumes keep their own ids - they are drawn from their own thumbnails, not from a
        // goods sheet.
        var displayId = goodsType is 101 or 102 or 302 or 303 or 401 or 402 ? goodsType * 10000 + 1 : goodsId;
        var original = new { goodsType, goodsId = displayId, amount = ToClientAmount(amount) };
        return new { goodsType, goodsId = displayId, amount = ToClientAmount(amount), originalReceivedReward = original };
    }

    // currency -> what the player's side of a journal moved by. The system side of each pair is the faucet or the
    // sink, and counting it too would show every payout as zero.
    private static Dictionary<string, long> PlayerDeltas(IReadOnlyList<EconomyEntry>? entries)
    {
        var deltas = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var entry in entries ?? [])
        {
            if (!string.Equals(entry.OwnerKind, "player", StringComparison.Ordinal)) continue;
            deltas[entry.Currency] = deltas.GetValueOrDefault(entry.Currency) + entry.Delta;
        }
        return deltas;
    }

    // ResponseUserMissionProgress[]: one row per track the mission masters know, with one task row per step.
    //
    // A step's status is economy's answer read three ways: claimed is ReceivedReward (3), reached is Completion (2)
    // - which is what lights the receive button - and anything else is InProgress (1). Which reached step a claim
    // actually pays is still economy's decision (the next one), so a client tapping a later rung cannot skip ahead.
    //
    // The client holds one in-progress step per mission (UserMissionProgressInfo.UpdateData: the last status 1
    // wins) and shows the step below it as received without being told, so only the first such step is sent. With
    // every step sent, the second one won and the first looked already claimed.
    //
    // Only for a client that has the mission masters loaded: the caller decides that (DemoSessionApi.MissionRows).
    public object[] BuildMissionProgressList(IReadOnlyList<EconomyTrack>? tracks,
        IReadOnlyList<EconomyMissions.Mission>? festival = null)
    {
        var rows = new List<object>();
        foreach (var track in tracks ?? [])
        {
            var mission = EconomyMissions.ByTrack(track.TrackId, festival);
            if (mission is null)
            {
                // A badge track is one Badge-tab mission per step that pays a badge (EconomyMissions.BadgeMission).
                if (track.TrackId.StartsWith(DemoSessionApi.BadgeTrackPrefix, StringComparison.Ordinal))
                {
                    rows.AddRange(BadgeProgressRows(track));
                    continue;
                }
                // A festival's tracks have rows only while it is on.
                if (track.TrackId.StartsWith("mission.festival.", StringComparison.Ordinal)) continue;
                _logger.LogWarning("Economy reports track {Track}, which the mission masters have no row for; not shown",
                    track.TrackId);
                continue;
            }

            var expires = EconomyMissions.PeriodEnd(track.Period);
            var statuses = new List<object>();
            var inProgressSent = false;
            foreach (var step in (track.Steps ?? []).OrderBy(step => step.Step))
            {
                var known = mission.Steps.FirstOrDefault(row => row.Index == step.Step);
                if (known is null)
                {
                    _logger.LogWarning("Economy reports step {Step} of {Track}, which the mission masters have no row for",
                        step.Step, track.TrackId);
                    continue;
                }
                if (known.Target != step.Target)
                {
                    _logger.LogWarning("Track {Track} step {Step}: economy's target is {Live}, the mission master says {Served}",
                        track.TrackId, step.Step, step.Target, known.Target);
                }
                var status = step.Claimed ? 3 : step.Reached || step.Claimable ? 2 : 1;
                if (status == 1)
                {
                    if (inProgressSent) continue;
                    inProgressSent = true;
                }
                statuses.Add(new
                {
                    missionTaskId = mission.TaskId(step.Step),
                    loopCount = track.Repetition,
                    missionTaskStatus = status,
                    receiptExpirationDatetime = expires,
                    expirationDatetime = expires,
                    newFlag = false
                });
            }

            rows.Add(new
            {
                missionId = mission.MissionId,
                loopCount = track.Repetition,
                value = ToClientAmount(track.Value),
                userMissionTaskStatusList = statuses.ToArray()
            });
        }
        return rows.ToArray();
    }

    // The Badge-tab rows of one badge track: each step that pays a listed badge, at the track's progress (a streak's
    // best run, since the badge is held to its peak). Auto-claimed, so a reached step is received (3).
    private static IEnumerable<object> BadgeProgressRows(EconomyTrack track)
    {
        var value = string.Equals(track.Mode, "gauge", StringComparison.Ordinal) ? Math.Max(track.Best, track.Value) : track.Value;
        foreach (var step in track.Steps ?? [])
        {
            var badge = EconomyMissions.BadgeForClass(step.Class);
            if (badge is null) continue;
            yield return new
            {
                missionId = badge.HonorId,
                loopCount = 0,
                value = ToClientAmount(Math.Min(value, badge.Target)),
                userMissionTaskStatusList = new object[]
                {
                    new
                    {
                        missionTaskId = badge.TaskId,
                        loopCount = 0,
                        missionTaskStatus = step.Claimed || step.Reached ? 3 : 1,
                        receiptExpirationDatetime = "",
                        expirationDatetime = "",
                        newFlag = false
                    }
                }
            };
        }
    }

    // The home's mission badge: how many steps are reached and not yet claimed.
    public static int CountClaimable(IReadOnlyList<EconomyTrack>? tracks, IReadOnlyList<EconomyMissions.Mission>? festival = null) =>
        (tracks ?? []).Where(track => EconomyMissions.ByTrack(track.TrackId, festival) is not null)
            .Sum(track => (track.Steps ?? []).Count(step => (step.Reached || step.Claimable) && !step.Claimed));

    // ResponseUserKicker[]: one row per kicker the player owns a costume of, with the costumes they own.
    public object[] BuildUserKickerList(EconomySnapshot snapshot, int activeKickerId, int activeCostumeId)
    {
        var costumes = OwnedCostumes(snapshot, activeCostumeId);
        return costumes.Keys
            .OrderBy(kickerId => kickerId)
            .Select(kickerId => BuildUserKicker(kickerId, costumes[kickerId], activeKickerId, activeCostumeId))
            .Where(row => row is not null)
            .Select(row => row!)
            .ToArray();
    }

    // ResponseDropKickerCostume[]: what each draw landed on, in draw order. The kicker id is the owner of the
    // costume; 0 when the costume is not in the served master, which is what the client tolerates.
    public object[] BuildDropKickerCostumes(IReadOnlyList<EconomyDraw>? draws)
    {
        var rows = new List<object>();
        foreach (var draw in draws ?? [])
        {
            if (!EconomyCatalog.TryCostumeId(draw.Item, out var costumeId))
            {
                _logger.LogWarning("Economy drew {Item} from a cosmetic pool; the client cannot show it", draw.Item);
                continue;
            }
            rows.Add(new
            {
                kickerId = _costumeKicker.GetValueOrDefault(costumeId),
                kickerCostumeId = costumeId
            });
        }
        return rows.ToArray();
    }

    // ResponseUserItem[] for a receipt list: one row per item the call moved, with the total the player holds
    // afterwards (which is what the client's counters show).
    public object[] BuildReceivedUserItemList(IReadOnlyList<EconomyItemMove>? moves)
    {
        var rows = new List<object>();
        foreach (var move in moves ?? [])
        {
            if (!EconomyCatalog.TryItemIdForItem(move.Item, out var itemId))
            {
                // A disc or a costume has a receipt list of its own; anything else is a name with no client id.
                if (!EconomyCatalog.TryDiscId(move.Item, out _) && !EconomyCatalog.TryDiscCopyId(move.Item, out _) &&
                    !EconomyCatalog.TryCostumeId(move.Item, out _))
                    _logger.LogWarning("Economy granted item {Item}, which this adapter has no client id for", move.Item);
                continue;
            }
            rows.Add(new { itemId, amount = ToClientAmount(move.Total) });
        }
        return rows.ToArray();
    }

    // The kickers a set of draws touched, deduplicated, for a draw's receivedUserKickerList.
    //
    // showDrawn makes each row's kickerCostumeId the costume that was drawn rather than the player's selection. The
    // tutorial's draw has no dropKickerCostumeList: GachaKickerDrawInfo..ctor(TutorialGachaKickerDrawResponseData)
    // (0x156C4E0) builds the drop it shows from receivedUserKickerList[i].{kickerId, kickerCostumeId}, so a row that
    // carries the selection shows the standard colour of a kicker the player already had instead of the skin.
    public object[] BuildReceivedUserKickerList(IReadOnlyList<EconomyDraw>? draws, EconomySnapshot snapshot,
        int activeKickerId, int activeCostumeId, bool showDrawn = false)
    {
        var costumes = OwnedCostumes(snapshot, activeCostumeId);
        var drawn = new Dictionary<int, int>();
        foreach (var draw in draws ?? [])
        {
            if (!EconomyCatalog.TryCostumeId(draw.Item, out var costumeId)) continue;
            var kickerId = _costumeKicker.GetValueOrDefault(costumeId);
            if (kickerId != 0) drawn.TryAdd(kickerId, costumeId);
        }
        return drawn.Keys
            .Where(kickerId => costumes.ContainsKey(kickerId))
            .OrderBy(kickerId => kickerId)
            .Select(kickerId => showDrawn
                ? BuildUserKicker(kickerId, costumes[kickerId], kickerId, drawn[kickerId])
                : BuildUserKicker(kickerId, costumes[kickerId], activeKickerId, activeCostumeId))
            .Where(row => row is not null)
            .Select(row => row!)
            .ToArray();
    }

    // Whether the player owns a costume: an inventory skin, or one every account has (the tutorial costumes and the
    // standard colours). Unlike the served list, the active selection alone does not count, because /kicker/change
    // accepts any costume.
    public bool OwnsCostume(EconomySnapshot snapshot, int costumeId) =>
        _costumeKicker.ContainsKey(costumeId) &&
        OwnedCostumes(snapshot, activeCostumeId: null).Values.Any(list => list.Contains(costumeId));

    // kickerId -> the costume row ids the player owns of it, in ascending order.
    private Dictionary<int, List<int>> OwnedCostumes(EconomySnapshot snapshot, int? activeCostumeId)
    {
        var owned = new Dictionary<int, List<int>>();
        void Add(int costumeId)
        {
            if (!_costumeKicker.TryGetValue(costumeId, out var kickerId) || kickerId == 0)
            {
                _logger.LogWarning("Costume {CostumeId} is not in the served KickerCostume master; not served", costumeId);
                return;
            }
            if (!owned.TryGetValue(kickerId, out var list))
            {
                list = [];
                owned[kickerId] = list;
            }
            if (!list.Contains(costumeId)) list.Add(costumeId);
        }

        foreach (var item in snapshot.Items)
        {
            if (EconomyCatalog.TryCostumeId(item.Item, out var costumeId)) Add(costumeId);
        }
        // The player's own selection, and the tutorial costume, so a client with an empty inventory still has a
        // kicker it can render. Both are identity, not value: the selection is already in the save.
        if (activeCostumeId is { } active) Add(active);
        if (_costumeKicker.TryGetValue(TutorialCostumeId, out var tutorialOwner) && tutorialOwner == TutorialKickerId)
        {
            Add(TutorialCostumeId);
        }
        if (_costumeKicker.TryGetValue(TutorialDrawCostumeId, out var drawOwner) && drawOwner == TutorialDrawKickerId)
        {
            Add(TutorialDrawCostumeId);
        }

        // Every kicker is unlocked for every account, and a kicker is only playable through a costume, so the
        // standard colour of all fourteen is served unconditionally: identity, not value, exactly like the active
        // selection above. Costume ids read 2_KK_CC_01, so "costume number 1" is ((id / 100) % 100) == 1.
        foreach (var costumeId in _costumeKicker.Keys)
        {
            if (costumeId / 100 % 100 == 1) Add(costumeId);
        }

        foreach (var list in owned.Values) list.Sort();
        return owned;
    }

    private object? BuildUserKicker(int kickerId, List<int> costumes, int activeKickerId, int activeCostumeId)
    {
        if (costumes.Count == 0) return null;
        var selected = kickerId == activeKickerId && costumes.Contains(activeCostumeId) ? activeCostumeId : costumes[0];
        return new
        {
            kickerId,
            kickerCostumeId = selected,
            userKickerCostumeList = costumes.Select(costumeId =>
            {
                var slots = _gearSlots(costumeId);
                return new
                {
                    kickerCostumeId = costumeId,
                    gearId1 = slots.Length > 0 ? slots[0] : 0,
                    gearId2 = slots.Length > 1 ? slots[1] : 0,
                    gearId3 = slots.Length > 2 ? slots[2] : 0
                };
            }).ToArray()
        };
    }

    // The client reads every one of these counters as an int; a balance that has outgrown int is clamped rather
    // than wrapped, so a number is never shown as a smaller one.
    private static int ToClientAmount(long amount) =>
        (int)Math.Clamp(amount, 0, int.MaxValue);

    // The client's date columns are strings it parses with DateTime.Parse; an empty one is what the payload has
    // always used for "unknown".
    public static string Stamp(DateTimeOffset? value) =>
        value is { } stamp ? stamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss") : "";

    // An instant the client compares with its own clock (a capsule's unlock time), with the offset written out. The
    // client reads these with DateTimeOffset.TryParse, which takes an offset-less string in the device's zone.
    public static string Instant(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
