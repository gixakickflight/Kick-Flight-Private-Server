# The economy: the adapter is a client of otomo

The adapter holds no value. Every balance, ticket, disc and costume the Kick-Flight client is shown comes from
otomo's economy service, read on the player's own access token; every purchase and every draw is one call to that
service. `SessionState` keeps what a player *chose* - their name, their kicker and costume, their decks, their gear
slots, their rank - and nothing they own.

This is the port described by `ECONOMY_RESTORATION_MAP.md` steps 1 and 2 onto otomo, and the counterpart of
`OTOMO_IDENTITY.md`: accounts moved to otomo first, values move now.

## The client

`Otomo/OtomoEconomy.cs` is the client; `Otomo/IOtomoEconomy.cs` is its interface and the wire types, which are
economy's own bodies (`services/economy/internal/api/player.go`) rather than a local invention.
`Otomo/EconomyCatalog.cs` is the translation table, and `Otomo/EconomyPayloads.cs` turns one player's economy state
into the client's arrays.

| Client call | Economy route | Credential |
|---|---|---|
| `GetWalletAsync` | `GET /api/player/economy/wallet` | player token |
| `GetInventoryAsync` | `GET /api/player/economy/inventory` | player token |
| `GetShopAsync` | `GET /api/player/economy/shop` | player token |
| `PurchaseAsync` | `POST /api/player/economy/shop/purchase` | player token |
| `GetPoolsAsync` | `GET /api/player/economy/gacha/pools` | player token |
| `RollAsync` | `POST /api/player/economy/gacha/roll` | player token |
| `GetTasksAsync` | `GET /api/player/economy/tasks` | player token |
| `ClaimAsync` | `POST /api/player/economy/tasks/claim` | player token |
| `ReportProgressAsync` | `POST /internal/economy/progress` | game-server service key, opt-in |

The player token is the one `OtomoIdentity` already caches per device: `KfIdentityTicket` carries otomo's device id,
and `IOtomoIdentity.GetSessionForDeviceIdAsync` hands back that device's session without deriving the id a second
time. No route here takes a player id, because on the player plane the token *is* the subject - there is no argument
a caller could change to reach another player's wallet.

Two transport rules, both tested in `OtomoEconomyTests`:

- **One retry, and only for a failure that says nothing about the request** - a transport error or a 5xx. The retry
  rebuilds the request from the same values, so the same idempotency key travels with it and economy answers a
  replay rather than charging twice.
- **A 4xx is an answer and is never repeated.** It is reported as `OtomoEconomyFailure.Refused` with economy's own
  code (`insufficient_funds`, `unknown_offer`, `not_claimable`, …), so a caller can tell "you cannot afford this"
  from "the economy is down" without parsing a message.

`OtomoEconomyOptions` (`Otomo:Economy` in configuration) is the configuration. `Enabled` is off by default, and with it
off a request that needs a value fails closed - see *Failures* below.

## The translation table

otomo is game-agnostic: an item id, a currency code, an offer id and a pool id are opaque strings there, and no
Kick-Flight vocabulary appears upstream. `EconomyCatalog` is the only place the two vocabularies meet.

| Economy name | Client meaning |
|---|---|
| `jetcoin` (currency) | Item 1, `GoodsType.JetCoinFree` (101) |
| `(not published: no IAP)` (currency) | Item 2, `JetCoinPaid` (102) |
| `disc_force` (currency) | Item 3, `DiscForce` (302) |
| `(not published: retired)` (currency) | Item 4, `KickPoint` (701) |
| `fragment` (item) | Item 5, `GearMaterial` (202) |
| `fragment` (item) | Item 6, `DiscFragment` (303) |
| `kicker_ticket` (item) | Item 7, `KickerGachaTicket` (401) |
| `(not published: discs are drawn for Jet Coin)` (item) | Item 8, `DiscGachaTicket` (402) |
| `disc:<discId>` (item) | a disc in `userDiscList`, at the save's level (`SessionState.DiscLevels`, default the rarity's start level) |
| `disc_copy:<discId>` (item) | a duplicate of that disc, counted in `userDisc.amount` |
| `skin:<kickerCostumeId>` (item) | a costume in `userKickerList`; owning one owns its kicker |
| `(no offer)`, `ticket.single`, `gear_chip.10` (offers) | goods-shop products 1-3; only product 3 (gear chips) is listed |
| `cosmetic.standard` (pool) | the kicker gacha (`ResponseGacha.id` 1) |
| `disc.standard`, `disc.eleven` (pools) | the disc tab's single draw and eleven-draw (`DiscGacha` rows 1 and 2) |

The startup payload always carries all eight Item rows, in id order, whether or not the player holds any - the
client's counters screen has always been served that way and its row count is part of what it renders. A currency or
item economy holds that has no row here is logged and skipped; it is never folded into a guess.

## What each payload is built from

| Client field | Source |
|---|---|
| `userItemList` | `wallet.balances` + `inventory.items`, mapped by `EconomyCatalog` |
| `userDiscList` | `inventory.items` with the `disc:` prefix at the save's level, filtered to the served Disc master; `amount` is held + copies the level already spent (see below) |
| `userKickerList` / `userKickerCostumeList` | `inventory.items` with the `skin:` prefix, grouped by kicker, **plus** the save's active costume and kicker 1's tutorial costume |
| `goodsShopProductList` | the adapter's product rows named in `ListedGoodsShopProductIds` (only 3, gear chips: 100 Jet Coin for 10), priced and gated by the matching shop offer |
| `kickerGachaGroupList` | the served `KickerGacha` row, priced from the matching pool, drawable only while that pool is open |
| `discGachaGroupList` | the served `DiscGacha` rows, each priced from its pool |
| `/gacha/discDraw` drops | the roll's `draws`, each `disc:<discId>`; a disc the player already holds pays a `disc_copy:<discId>` and Disc Force |
| `/goodsShop/buy` receipt | the purchase result's `items` (their `total` is what the player holds afterwards) |
| `/gacha/kickerDraw` drops | the roll's `draws`, each `skin:<costumeId>` turned back into a costume row id and its kicker |

Two deliberate additions: the active costume and kicker 1's tutorial costume are always served even when the
inventory says nothing, because they are the player's own selection from the save (identity, not value) and a client
handed no kicker cannot render the player at all.

The Exchange allow-list decides both what is listed and what `/goodsShop/buy` accepts: a hand-made request for product
1 or 2 is refused with the game's error status before economy is asked.

### Gear rolls

`/gear/create` `{kickerId}` spends one chip, stores the roll as `pending_gear` in the player's session card ext and
answers `{gearId}`. `/gear/set` `{kickerCostumeId, gearIdNumber}` carries no gear id, and `/gear/destroy` is empty. A
roll nobody set or destroyed is served again in startup `userGear`. The server enforces on `/gear/set`:

- the gear is the pending roll, and it is cleared once equipped, so a set with no roll is refused;
- the slot is 1-3 and the costume is owned (an inventory `skin:` item, a standard colour or a tutorial costume; the
  active selection alone does not count, because `/kicker/change` accepts any costume);
- gear requests of one player run one at a time, so one roll cannot fill two slots;
- a retry of the last successful set (same `x-app-response-cache-id`, costume and slot) is answered as a success. That
  memory and the lock are per process.

A refusal changes nothing and leaves the roll pending. The costume is not required to belong to the roll's kicker: the
client's set window lists one kicker's costumes, but which kicker it is after a restart is unverified, and the gear
pool does not depend on the kicker.

A disc's level is the player's own progress, kept in the save (`SessionState.DiscLevels`); a disc with no entry is
at its rarity's start level (`economy-tuning.json` `startLevels`). Casual battles fight at the tuning's flat level
(5), ranked ones at the stored level.

**`/disc/buildup`** raises one level per call through `POST /internal/economy/consume` (game-server key):

- The price is the served `DiscBuildup` master, read the way the client reads it
  (`DiscParameterUtil.CalcBuildupParameter` 0x1638624): the step from L to L+1 costs row L+1's
  `necessaryDiscForceAmount` and `totalDiscAmount(L+1) - totalDiscAmount(L)` duplicate copies of the same disc.
  `totalDiscAmount` is cumulative in the client, so `userDisc.amount` is served as held copies plus the copies the
  current level already spent (`Otomo/EconomyDiscLevels.cs`).
- Copies and Disc Force leave in one call, keyed `level-up:<playerId>:<discId>:<targetLevel>`; a resend or a racing
  tap at the same level is economy's replay. The base copy is never spent (checked against a fresh inventory read).
- A client retry of a request whose answer it lost carries the same `x-app-response-cache-id`; the save keeps the id
  of the request that last raised each disc (`SessionState.DiscBuildupRequests`), and a match is answered with the
  disc as it stands, spending nothing. A new tap has a new id and is the next level at its own price.
- A refusal (not enough copies or Disc Force, max level) is the plaintext error contract with code **2502**, which
  the client shows in its generic dialog with the server's text; an unreachable economy is a 503.
- A `disc:*` item is non-stackable. Drawing one the player holds pays the pool's `duplicates` policy (`copy_currency`):
  a `disc_copy:<discId>` item and 50 Disc Force. Those copies pay for the steps that need them.

## Onboarding

- **Starter Disc Force.** The first `/startup/index` of an account that has no name yet pays class
  `starter.disc_force` (2,000 in the kf tenant) on the internal plane, keyed `starter.disc_force:<playerId>`, before
  the wallet is read; `SessionState.StarterDiscForcePaid` saves the call afterwards. A failed grant is logged and
  retried on the next startup; the startup still answers.
- **Short onboarding by default.** `Tutorial:Ladder` defaults to `false`: a nameless account is sent status 206 (the
  name window), the path known to work on devices.
- **The ladder** (`Tutorial:Ladder=true`) is only offered to an account that can finish it. The tutorial's build-up
  lesson raises the client's own placeholder disc 3010003 (rarity 1) from level 2 to 3, and the client greys the
  button out unless Item row 3 covers that step's `necessaryDiscForceAmount` (400 in the served master); the tutorial
  has nothing else to press. An account below that which has not passed the lesson is sent 206 instead. The tenant's
  starter of 2,000 covers the step. RE notes: `docs/re-notes/tutorial-onboarding.md`.
- `/tutorial/discBuildup` answers the placeholder disc the way the client builds it after the lesson (one level up,
  `amount` = that level's `totalDiscAmount`) and spends and stores nothing: the player does not own that disc.

## The rank-up grant: not implemented, deliberately

`/battle/result` still applies the rank progression this server has always applied, and a rank-up pays nothing.
Economy deliberately has no player-plane route that pays a class on the player's own assertion, and an adapter is not
a game server: it must not hold a payout-capable key. The three options, and why this port took none of them:

1. **The adapter holds a game-server key and calls `POST /internal/economy/grants` on a rank change.** Cheap, and
   wrong: that key can pay any configured class to any player, and the adapter would hold it in the internet-facing
   process, on the strength of a rank change a client asked for. If it is ever done, it must be a separate
   `Otomo:Economy:ProgressEnabled`-style switch, off by default and documented as a trust decision - Economy
   `ProgressEnabled` is already such a switch, and one is enough to explain.
2. **A new economy route that pays a rank-up.** Same trust problem with more surface: the route would have to decide
   whether the rank change was real, which is a game fact economy does not have.
3. **The match claim path (`T1`).** The right producer is the thing that knows a match finished: the matchmaker or
   the room server writes the claim (`POST /internal/economy/matches`) and the payout follows a match economy
   observed, keyed by its id. That is economy's own design for "a game fact, not a game server's word", and it is
   the option this port recommends. It is not this adapter's ticket: the adapter issues battle entries, it does not
   own matches, and inventing a claim from a client's `/battle/result` would defeat T1 rather than satisfy it.

So rank-up rewards wait for a producer that can tell economy a match happened. Nothing else in this port depends on
it.

## Jet Coin for a victory

`/battle/result` grants a second class for a victory, apart from the `match.reward.win|loss` reward, by the match
type of the entry this server issued (never of the request body):

| Match type | Class | Jet Coin | Tenant ceiling per 24 h |
|---|---|---|---|
| 1, normal | `match.casual` | 60 | 2000 |
| 2, ranked | `match.ranked` | 120 | 4000 |

The amounts and ceilings are the tenant's (`kf-otomo` economy.rules). The key is `<class>:<battleEntryId>`.

- A loss, a draw, an undetermined or uncredited result, a custom battle, an entry that never reached a room and any
  other match type (festival included) pay nothing.
- Whether the battle was won is judged once, on the first body accepted for the entry, and saved with it: a retry
  pays by that answer even when the same body would now be judged too old.
- The new balance is a `receivedUserItemList` row (item 1010001) of the result. `/battle/end` answers `jetCoin: 0`;
  the client reads only `replayUploadFlag` there, and no result screen has a Jet Coin line.
- At the ceiling economy answers 409 `budget_exceeded`. The result succeeds without the coins, the refusal is logged
  and the battle is not paid later.
- On an outage the grant waits for redelivery (see Failures). Any other refusal is logged; while either grant is
  unpaid the answer is not saved, so a result sent again tries both under the same keys.

## The progress report

`/battle/result` reports four counters to `POST /internal/economy/progress`: `battle.play` (1 per battle),
`battle.win` (1 for a ranked win), `battle.kill` (`killCount` from the request) and `battle.mvp` (`mvpFlag`). Each
key is `<matchId>:<counter>`, where the match id is the battle entry id this server issued, so a retried report
counts once.

It pays nothing: what a counter is worth is a track's step, and the player claims that on their own plane. The
numbers are the client's word, checked only against an entry this server issued - **the same trust level as the
ranked result this handler already applies**, which is why the report is acceptable at all.

It needs the game-server service key, so it is off unless `Otomo:Economy:ProgressEnabled` is true *and* a key is
readable. With it off the adapter reports nothing and `/battle/result` is unchanged; a report that fails is a warning
and never breaks the result screen.

## Failures

| Situation | Answer |
|---|---|
| `Otomo:Economy:Enabled` off, or the economy unreachable, on a read (startup, home, shop, reset, capsule counters) | HTTP 503, `x-app-status-code: 1`, body `{"error":"economy-unavailable","reason":…}` |
| Economy unreachable while `/battle/result` reports the counters, the battle fact or the reward | HTTP 200 without the reward; the reports wait in memory and are sent again every 5 s under the same keys (`Otomo/EconomyRedelivery.cs`). A restart of this server loses what still waits, with an error in the log |
| A purchase or a draw economy refused | HTTP 200, `x-app-status-code: 1`, schema-shaped body; the reason is logged |
| A purchase that succeeded but whose counters could not be re-read | HTTP 200 with the purchase's own balances and item totals, and an error in the log - never a 503, which would invite the player to buy again |

Failing closed on a read is the whole point: an empty wallet and an empty disc list are a lie the client would
render, and an operator would only hear about it from a player.

## Configuration

| Variable | Default | Notes |
|---|---|---|
| `Otomo__Economy__Enabled` | `false` | off, every value-bearing route fails closed |
| `Otomo__Economy__BaseUrl` | none | economy's player listener, e.g. `http://otomo-economy:8080`; the `/api/player/economy` prefix is kept |
| `Otomo__Economy__InternalBaseUrl` | BaseUrl | economy's internal listener for the progress report |
| `Otomo__Economy__Timeout` | `00:00:05` | per call; at most two calls are made |
| `Otomo__Economy__RetryDelay` | `00:00:00.100` | wait before the single retry |
| `Otomo__Economy__ProgressEnabled` | `false` | the battle progress report; needs a key as well |
| `Otomo__Economy__ServiceKeyFile` | none | the gameserver service key; read per report, so rotation needs no restart |
| `Otomo__Economy__ServiceKey` | none | inline alternative for a test or a local run |

## What is left in `SessionState`

`UserId`, `UserName`, `KickerId`, `KickerCostumeId` (and the derived `PlayerId`/`HasName`), plus the tutorial, badge and
onboarding facts. That is a player's choices - not a balance, a ticket, a disc, a currency, a deck or a gear slot.
`PostgresPlayerStore` migration 4 drops the four currency columns and migration 8 the active-deck column; a save
document written before them still carries the old keys, which are ignored on read and gone on the next write.

A battle capsule is an economy *entitlement* (kind `capsule`), claimed when the slot is opened
(`DemoSessionApi.Capsules.cs`). Its policy is the tenant's, not the adapter's: kf-otomo `economy.rules` declares the kind
(`max_open` 3, the five `match.capsule.<type>[.<discs>]` classes, a delay window) and an `entitlement_triggers` entry on
`battle.result` whose weighted picks draw the capsule (type, disc count and timer) when economy mints it per verified
battle. The adapter reports the fact (`DemoSessionApi.BattleFact.cs`), reads the trigger's answer for the battle result,
claims on `/capsule/open` (as many roll draws as the class paid tokens), and on `/capsule/immediateOpen` claims early at
the kind's `early_claim` price (the kf tenant's is 1 Jet Coin per 90 s left). The client works out the price it shows by
itself, at 1 Jet Coin per 200 s (`CapsuleSetupWindow.SECOND_PER_JETCOIN`), so it shows less than is charged. The adapter
decides nothing about a capsule; the type is the first segment of the class name. Slots are recomputed from the rows' created/claimed times, so nothing is stored.
Decks, the active deck, costume gears and a pending gear roll are the `ext`
of the player's session card (`DemoSessionApi.Loadout.cs`).

## Tests

- `OtomoEconomyTests` - the client against a scripted handler: exact path, bearer token, body field set, retry once
  on a 5xx with the same key, no retry on a 4xx, transport failures, the disabled switch, and the internal progress
  body including `ref`.
- `EconomyPayloadsTests` - the payload builders against a state written by hand: the eight rows, discs at their standing,
  costumes grouped by kicker, draws turned back into costume rows, totals as economy returned them.
- `EconomyEndToEndTests` - the adapter's routes against `FakeOtomoEconomy` over real HTTP: startup, home, a purchase,
  a roll, a refusal, a disc draw, and a startup that fails closed when the economy is unreachable.
- `ShopGachaTests` keeps the DTO shapes and the master tables, which are the client's contract rather than a value.
