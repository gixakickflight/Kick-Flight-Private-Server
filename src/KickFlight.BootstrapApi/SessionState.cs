namespace KickFlight.BootstrapApi;

// One player's mutable state, as a single document.
//
// This is the unit the API loads at the start of a request and saves at the end of one that changed
// something; there is no partial update. It used to live nested inside DemoSessionApi and be persisted one
// JSON file per user under <content root>/data/users, which is still the fallback (PlayerStore.JsonPlayerStore);
// the deployment persists it in PostgreSQL instead (PlayerStore.PostgresPlayerStore).
public sealed class SessionState
{
    // The player id, as a string. It is numeric in practice - the client parses it back with
    // long.TryParse and renders "Player NNNN" from it - and it is the primary key in either store, so it is
    // assigned once and never changes. Use PlayerId for the typed form.
    public string UserId { get; set; } = "";
    // Empty until the player picks one.
    //
    // This used to default to "Gixarde3" and be overwritten at authentication with an invented
    // "Player NNNN", which is why every account looked anonymous: there was nothing durable to read a real
    // name from. An empty name is now meaningful - it is what puts the client on the name-entry window
    // (see the tutorialProgressStatus handling in BuildStartupJson) - so it must not be defaulted here.
    public string UserName { get; set; } = "";
    public int KickerId { get; set; } = 1;
    // FCM registration token the client reported through POST /push/register, used for the "someone is searching
    // ranked" push (Push/). Null until the client registers; cleared when FCM reports it dead or another player
    // registers the same token (one device, one account). Never log it in full.
    public string? PushToken { get; set; }
    public DateTime? PushTokenUpdatedAtUtc { get; set; }
    public string? PushPlatform { get; set; }
    // Badges are not in this document. What a player owns is the honor:* items of their economy inventory, what they
    // show is their session display slot, and what counts toward the next one is economy's tracks (DemoSessionApi.Badges.cs).
    // A save written before that move still carries honors, counters and login days; they are ignored on read and gone
    // on the next write.
    // Kicker 1's first costume. Costume ids are the KickerCostume master's composite row ids (2|kicker|
    // costume|variant), not a sequential index: kicker 1 / costume 1 is 2010101, which is also the id the
    // client hardcodes for the tutorial's placeholder player (TutorialUtil.KICKER_COSTUME_ID). A fresh
    // account starts on it, and NormalizeCostume repairs a save that still carries an older numbering.
    public int KickerCostumeId { get; set; } = 2010101;
    // The decks, the active deck and the gear in each costume's slots are not in this document: they are the player's
    // session Loadout, and a pending gear roll is the ext of the session card (DemoSessionApi.Loadout.cs, Otomo/Loadout.cs).
    // The discs this player owns, as main's model holds them (discId -> level/amount). Our economy owns
    // possession, so nothing on this side reads it any more: it stays in the document because main's store and
    // gacha code load and save it, and a merge must not delete a model member its code still touches.
    public Dictionary<int, UserDiscState> Discs { get; set; } = new();
    // The four legacy item counters, likewise main's: the columns are dropped by migration 5 and economy serves
    // what the client renders, so these are only the document's mirror of a save written before that move.
    public int ItemJetCoins { get; set; } = 208754;
    public int ItemPaidJetCoins { get; set; } = 10000;
    public int ItemDiscForce { get; set; } = 999999;
    public int ItemKickPoints { get; set; } = 50000;
    // Item master ids 5-8: gear stamps (202), disc fragments (303) and the two gacha tickets (401/402). An
    // absent entry reads as DefaultStockAmount, so a session saved before round C starts with a full stock.
    public Dictionary<int, int> ItemAmounts { get; set; } = new();
    // The furthest TutorialProgressStatus the client has reported through a /tutorial/* step. 0 = none yet, which
    // a fresh account reads as Start (1); the name ends it at 207 regardless (see DemoSessionApi.TutorialStatus).
    public int TutorialProgress { get; set; }

    // The disc levels used to live here, as `discId -> level`. They do not any more: a level is attrs.level on the
    // disc's own possession in economy's inventory, raised by POST /internal/economy/items/advance, and every read of
    // it - the disc list, a build-up, a ranked deck's fight levels - goes there. A save written before that move still
    // carries the old key; it is ignored on read and gone on the next write.

    // discId -> the x-app-response-cache-id of the last /disc/buildup that raised it. The client sends the same id
    // again when it retries a request whose answer it lost, so a match is that retry and is answered without a
    // second spend (DemoSessionApi.HandleDiscBuildupAsync).
    public Dictionary<int, string> DiscBuildupRequests { get; set; } = new();

    // True once economy has paid this account's starter Disc Force (class starter.disc_force). The grant is keyed
    // per player, so this only saves the call on later startups; a lost flag pays nothing twice.
    public bool StarterDiscForcePaid { get; set; }

    // Capsule entitlements whose open was started and whose roll has not answered (DemoSessionApi.Capsules.cs). Saved
    // before the claim pays, so a paid capsule stays openable however long it takes. Replaced, never mutated.
    public List<string> PendingCapsuleOpens { get; set; } = new();

    // The team this player chose in a festival and what they earned for it (DemoSessionApi.Festival.cs). Null until
    // they choose one; an entry of an earlier event is replaced by the next choice.
    public FestivalEntry? Festival { get; set; }

    // Festival prizes won and not yet turned into a capsule: a player with three capsules has no slot for one, so it waits
    // here for the next visit to Home, also after the event is gone (DemoSessionApi.Festival.cs).
    public List<FestivalPrize> FestivalPrizes { get; set; } = [];

    // The last player level whose reward was paid (DemoSessionApi.LevelUp.cs). 0 until the first battle after levels
    // began to pay.
    public int LevelRewarded { get; set; }

    // The latest played battles this player sent a result for, oldest first (DemoSessionApi.BattleSettlement.cs).
    public List<SettledBattle> SettledBattles { get; set; } = [];

    // The parts of the one-time legacy import already done for this row (DemoSessionApi.LegacyImport.cs).
    public HashSet<string> LegacyImported { get; set; } = new(StringComparer.Ordinal);

    // Capsules are not here either: a battle's capsule is an entitlement in economy, and the home's slots are built from the
    // open ones (DemoSessionApi.Capsules.cs).

    // True once the player has chosen a name, which is also what ends onboarding.
    public bool HasName => !string.IsNullOrEmpty(UserName);

    // The primary key as a number. 0 means UserId was not numeric, which no store should ever see.
    public long PlayerId => long.TryParse(UserId, out var id) ? id : 0;
}

// One battle's result: the first request accepted for it, and the answer once its reward was paid.
public sealed class SettledBattle
{
    public string EntryId { get; set; } = "";
    public string Request { get; set; } = "";
    // Whether that first request was judged a victory. Judging the same body hours later can answer differently, so
    // every retry pays by this. Null on a row saved before it was recorded.
    public bool? Won { get; set; }
    public string? Response { get; set; }
}

public sealed class UserDiscState
{
    public int DiscId { get; set; }
    public int Level { get; set; } = 10;
    public int Amount { get; set; } = 99;
}
