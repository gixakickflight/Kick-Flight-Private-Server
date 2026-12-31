# King of the Hill (KotH): server/client contract

Phase 1 (server only). **VERIFIED** = checked in the server code and/or by tests. **UNKNOWN** = never seen in a
game. No KotH client exists yet, so no client-side behaviour here has been observed. Binary offsets are static
analysis of the Android client, not runtime evidence.

## Rule ids

- VERIFIED: rule **9** is casual (`matchType` 1, copied from rule 2) and rule **10** is ranked (`matchType` 2,
  copied from rule 8). Both have `battleRuleType` 2 (Flag), `battleTimeSecond` 180, name `King of the Hill`.
- Contract: the client treats a battle as KotH if and only if its battle rule id is 9 or 10. `battleRuleType`
  cannot be used for this.
- VERIFIED: two ids are needed because rank points are applied only when `matchType` is 2.

## Switch

- VERIFIED: `Harness:EnableKoth` (compose: `KF_KOTH_ENABLED`), default false, read once at startup.
- VERIFIED: off, all served tables and the master version are identical to the commit before this work
  (`scripts/compare_served_masters.py`: 86 tables).
- VERIFIED: on, rows for rules 9/10 are added to `BattleRule`, `BattleRuleField`, `BattleRuleFlagFlightScore`,
  `BattleRuleParameter`, `BattleRuleRoleParameter`, `BattleRankingClass`, `GuardianParameter` and
  `RegularMatchBattleSchedule`, `koth.*` rows to `Translation`, and `RankerMatchBattleSchedule` is regenerated.
  Existing rows do not move.
- VERIFIED: fail-safe. If the rows cannot be built (id 9 or 10 already used, Flag source rows missing), the server
  logs an error and KotH stays completely off.
- The copied rows follow rules 2 and 8, including their `/balance` overrides. The carry slowdown tab does not list
  9/10, so KotH always inherits the Flag values there.

## Ranked and casual schedule

- VERIFIED: ranked rotation is `[7, 8, 4, 10]` indexed by JST hour % 4 (without KotH `[7, 8, 4]` % 3, which equals
  the previous UTC formula). Enabling it changes the hour of the existing modes; the calendar is a pure function
  of the time, so past hours are recomputed too.
- VERIFIED: rule 10 schedule rows use `seasonMatchBattleRuleType` 2 and -1. Rule 9 rows use 3 and -1 with
  `sortOrder` 4. The client's `BattleRuleType` enum has no value 4.
- VERIFIED: a ranked entry for 10 is rejected outside its hour; 9 is accepted at any hour.
- UNKNOWN: how the client shows two rules in season type 2 and a fourth regular rule.

## Parameters

Served as `Translation` rows `koth.<key>` with a decimal integer as text.

| Key | Default | Range | Unit |
| --- | --- | --- | --- |
| `capture_ms` | 90000 | 10000..150000 | ms |
| `radius_cm` | 600 | 500..1000 | cm |
| `speed_permille` | 700 | 300..1000 | 1/1000 of normal speed (1000 = no slowdown) |
| `lead_percent` | 1 | 1..10 | percent |
| `overtime_max_ms` | 60000 | 0..120000 | ms |

- VERIFIED: source is `config/koth_settings.json`; `<override dir>/koth_settings.json`
  (`.local/masters-overrides`) replaces the whole file. Out-of-range integers are clamped by the server; missing
  or non-integer values and unreadable files fall back to the defaults.
- VERIFIED: the `/balance` KotH tab edits only `radius_cm` (metres, 5.00..10.00) and `speed_permille`
  (percent, 30.0..100.0) and lists a save or revert as pending until the API restarts.
- Client contract: missing or non-numeric -> default; out of range -> clamp. The master client copies the values
  into the room.
- **Difference (client phase 2):** `libkfpatch` clamps `overtime_max_ms` to **0..120000**; the server still accepts
  0..180000. A served value above 120000 is used as 120000 by the client. Server unchanged.
- VERIFIED (emulator, 2026-12-24): the client master reads the `Translation` keys and copies them into the room
  (changed `radius_cm` and `capture_ms` reached both clients after an API and app restart).
- Change flow: save, restart the game server (`/balance`, "Restart API to apply"), relaunch the game.

## Texts

| Key | Served value |
| --- | --- |
| `koth.name` | King of the Hill |
| `koth.description` | Hold your own zone; enemies inside block it. First to 100%, or the highest percent at time-up, wins. |
| `koth.contested` | CONTESTED |
| `koth.overtime` | OVERTIME |
| `koth.captured` | ZONE CAPTURED |

- VERIFIED: only English is served and masters have no per-language mechanism. The Spanish wording
  ("EN DISPUTA", "TIEMPO EXTRA", "ZONA CAPTURADA") is **not** served.
- Regenerate with `python scripts/generate_translations.py` (writes `config/koth_translation.json`; hand edits are
  kept).

## Result (`/battle/result`)

- Contract: send `teamScoreList` with **both** rows (`teamType` 0 and 1) and `score` 1-0, 0-1 or 0-0. Never
  percentages.
- VERIFIED: 0-0 is a tie: rank unchanged, ranked win streak reset.
- VERIFIED: the server does not reject a result with a missing row or list; win/loss is then undetermined and rank
  does not change. A missing `score` counts as 0, so always send it. A duplicate or unknown `teamType`, or a
  negative, fractional or >10,000,000 score rejects the battle stats.
- VERIFIED: accepted from 90 s after room finalization until 3 h after entry. Duration is not validated.
- UNKNOWN: the body a real client sends (never captured).

## Time

- VERIFIED (simulated clock): a result 240 s after start is normal.
- VERIFIED: ops labels a battle `dropped_silent` at start + 300 s (180 + 120) until the result arrives. With the
  default overtime this leaves 60 s of margin, which also has to cover loading. `overtime_max_ms` is capped at
  120000: the server and `/balance` clamp a larger stored value (up to 180000 was once valid); see "Ops label" below.
- UNKNOWN: Luxon player TTL over the longer battle.

### Ops label

VERIFIED in code: `T0` is when the server receives `/battle/start`; a participant is `dropped_silent` once
`now >= T0 + 180 + 120` (`OpsStatusRules.cs`), evaluated by a 60 s sweep.

The result arrives at `T0 + load + countdown + 180 + overtime + result latency`, where load is whatever remains after
`/battle/start` (UNKNOWN, never measured).

- Overtime 60 s: labelled only if `load + countdown + latency >= 60 s`.
- Overtime 120 s: the battle alone reaches `T0 + 300`, so any load, countdown or latency puts the result past the
  threshold. A full overtime can therefore be labelled `dropped_silent` until the result arrives.

The label is temporary: a late result recomputes the participant status and the battle outcome while the battle is
still in memory (10 minutes after its outcome). It stays only if the result comes later than that or after a server
restart. It affects the ops panel only. The threshold was not changed.

## On the otomo adapter

This branch keeps no rank, streak or badge of its own, so the storage notes under "Progression" describe `main` only.
Here the same separation is otomo's:

- Rank: session's ladder `king_of_the_hill` (`Otomo:Social:RuleTypeNames:10`). It must be in the published
  `session.rank` `rule_types`; without it the mode stays off and the log says why. Start, floor and points are the
  document's, so a new player starts at 200 (C), not `main`'s 2900.
- Casual rule 9 moves that ladder too, through `regular_win` / `regular_loss`, as every regular match does here.
- Badges: the `battle.result` fact carries `rule_type` 10 and, when ranked, `rank_rule` 10. No track reads 10 yet.
- Tables: the rows are laid over the current otomo release on every publish. If a later release cannot carry them (rule
  id 9 or 10 taken), the previous catalogue stays served and an error is logged.
- Bots: `KingOfTheHill` rows in `kf.bot_ai_profiles` win; without them `config/koth_bot_profiles.json` is used. The
  `/balance` panel edits only the zone settings.
- Activation: publish `session.rank`, raise the Android minimum in otomo's update gate, then set `KF_KOTH_ENABLED=true`
  and recreate the API container.

## Progression (separate from Flag)

VERIFIED here means server code and tests. Client statements come from static analysis of Android 2.11.0
`libil2cpp.so` (sha256 `c92a03cc...daa0`) and are marked CLIENT-STATIC (read in the binary) or INFERRED. Nothing was
tried on a device.

### Key and storage

- VERIFIED: rank, ladder, win streak, mode wins and mode badges are addressed by `ProgressionKey`
  (`ProgressionKey.cs`): 1 Scramble, 2 Flag Flight, 3 Rapid Ball, **10 King of the Hill**. One resolver:
  rule 9 or 10 while KotH is on -> 10, otherwise the `battleRuleType`.
- VERIFIED: no schema change and no data rewrite. KotH uses `player_ranks.battle_rule_type = 10`, streak key `"10"`,
  counter `mode_wins:10`, and `ModeWins[10]` / `WinStreaks[10]` in account JSON. Neither column has a constraint on
  the value. A missing row is a new player (2900 points, rank 7). Flag data is never copied.
- The JSON store (local runs) keeps ranks in memory only, for every mode.
- As in Flag (rules 2 and 8), casual 9 and ranked 10 share one streak and mode-win counter. Only rule 10 moves rank.
- A tie leaves KotH points and rank unchanged and sets the KotH streak to 0; a loss also sets it to 0. The Flag
  streak is untouched.
- This also holds (KotH only) when the stats report is rejected but the server still decided a tie or loss, which
  today means a stat field out of bounds. Nothing else is credited, a rejected win does not advance the streak, and
  a retry of the same entry does nothing.
- When the caller carries the breakaway or bad-connection flag, the streak is neither advanced nor cut and rank does
  not move.
- When no outcome is decided (for example `too_early`, `entry_too_old`, no room, missing or malformed team scores or
  user list), rank and streak do not move. Such an entry still counts as processed, so a later retry of it does not
  touch the streak.
- Flag and the other modes keep their earlier behaviour: a rejected report never moves their streak.

### On the wire

- `/battle/result`: `beforeUserBattleRank` and `userBattleRank` carry the KotH standing with `battleRuleType` 2.
- `userBattleRankList` (profile): exactly types 1, 2, 3; type 2 is Flag only. Home adds a fourth entry, `battleRuleType`
  10 (KotH standing), only when KotH is on and the Android client is at least `Harness:KothRankMinClientVersion`
  (empty by default; see `docs/re-notes/koth-identity.md`).
- Ranking endpoints: in the hours whose rotation rule is 10 they serve the KotH ladder, self entry and next reward;
  players without a KotH row show the starting points. Other hours are unchanged.
- Matchmaking roster rank and guardian rank use the KotH standing for rules 9/10. Pairing never used rank.

### What the current client shows

- CLIENT-STATIC: own ranks are cached by type and filled only at startup/home. `RegularBattleRank` takes the best
  rank over all entries, so no fourth entry is sent.
- CLIENT-STATIC: the result screen takes both ranks from the response and the traced flow does not write the cache.
  INFERRED: it shows KotH points without changing the displayed Flag rank. If the rank rises the client sets
  `IsRankUpLastBattle`; what it shows later is UNKNOWN.
- **Check the ranked result screen on an emulator before enabling the flag.**
- Limitation (INFERRED): mode cards, rule info and friend/invite cells read the cached rank by type, so a KotH card
  shows the player's **Flag** rank. The server cannot change this without corrupting Flag's display.
- Limitation: ranking rows carry no type or rule field, so the ranking screen does not say which ladder it is.
  Which rule id the client sends to ranking endpoints is UNKNOWN (the server ignores it).

Options to show KotH progression (none implemented): a leaderboard on the website read from key 10, or a phase 5
client hook that shows KotH rank on KotH cards and names the ladder.

### Badges

- VERIFIED: KotH advances no Flag badge: no rank, win streak or mode-win badge of type 2, and no `flag_goals` or
  `flag_drops` stat.
- Mode-agnostic counters keep counting and still feed their badges: verified battle count (`battle_count`), total
  wins (`wins_total`), kicker wins (`kicker_wins`), solo/team queue wins (`queue_wins`), and the `stat_total` /
  `mvp_count` badges of kills, deaths, MVP, moving distance and likes received.
- No KotH badge exists and no new honor id is granted (CLIENT-STATIC: an unknown honor id raises a
  NullReferenceException in `BadgeSetWindow`, 0x3205890).

**Proposal for phase 5, not implemented.** Mirror the Flag rank tiers (`rank` rules with `rule` 2) and Flag win
streak tiers (`win_streak` with `battleRuleType` 2) of `config/badge_rule_catalog.json` for key 10. Each tier needs:
a new honor id with its `HonorMaster` row, the badge art bundle for that id (Android and iOS) in the client's
catalog, name and description translations, and a catalog rule. The client must have the row and art before the
server grants the id.

### Seasons

No season rollover, reset or reward exists for any mode, and none was added. `RankerMatchBattleSchedule` rows for
rule 10 keep season type 2.

### Earlier data and rollback

- Any KotH result recorded by a server without this change (phase 1 with the flag on) was stored under Flag (key 2).
  It is not migrated and cannot be told apart. The flag is off by default.
- Rollback: turn `KF_KOTH_ENABLED` off, or revert the code. Key 10 rows are then never read. The previous code loads
  them without error; if it runs with KotH on again it writes KotH under key 2.
- Optional cleanup, only after a database backup and only key 10:
  `delete from player_ranks where battle_rule_type = 10;`
  `delete from player_badge_streaks where streak_key = '10';`
  `delete from player_badge_counters where counter_key = 'mode_wins:10';`
  The JSON mirror in `players.state` keeps `ModeWins["10"]` / `WinStreaks["10"]` and the code folds it back into the
  tables, so remove those two entries too if the values must be gone.

The ranked push text names no mode.

## Banner (correction to `docs/re-notes/koth.md`)

- Static analysis: the client builds `banner/battlerule/banner_battle_rule_<battleRuleType>_<page>`
  (`GetBannerBattleRulePath` 0x1876E58, called at 0x1899F8C; type 2 has pages 1-5). KotH therefore requests the same
  resources as Flag, shows Flag art and description, and adds no new missing resource. Own art needs a client hook
  (phase 5).
- UNKNOWN: behaviour on a missing sprite. The path is absent from the repo catalogs for the existing modes too.

## Bots

- VERIFIED: rules 9/10 use the Flag team composition and the Flag AI profile rows.
- Objective weights: the balance page saves `KingOfTheHill` profiles (capture/defend/block/fight `0–100`, where
  `50 = neutral`, and a decision interval) in a separate `koth_bot_profiles.json` (isolated from
  `bot_ai_profiles.json` for safe rollback with `origin/main`); the server serves them as `Translation` rows
  `koth.bot.<kickerId>` and reloads them without a restart. The client reads them once per kicker per battle.
- Behaviour runs in libkfpatch (slots 35-37, `docs/re-notes/koth-bot-targeting.md`). Saving bots during a battle bumps
  `x-app-master-hash` (same as existing bots when AI roles are enabled). `/battle/result` is saved server-side before
  returning 200; on its next HTTP request the running client returns to the title screen. A warning is shown in the
  panel.
- VERIFIED: with `KF_EXPERIMENTAL_AI_ROLES` off, panel profile rows are not used (the compose files default it on).

## Activation and rollback

A KotH-unaware client would play plain Flag under the KotH name, so the order matters.
`Harness__KothRankMinClientVersion` defaults to `2.11.900` (code and compose; an empty env value gets the default too):
`/home/index` sends the KotH rank entry (`battleRuleType 10`) to Android clients from that version on. Set it to `off`
to stop sending it.

1. Merge PR #104 to `main` (deploys server with KotH disabled by default, `koth_bot_profiles.json` separate for safe
   rollback, and catalog revision `47` additive over `46`).
2. Build & publish the signed Android APK with `KF_NATIVE=1` (passing the mandatory release gate in `AGENTS.md`
   against the live VPS).
3. Raise the Android minimum client version (after release-gate proof). `Harness__KothRankMinClientVersion` already
   defaults to the first KotH APK (`2.11.900`).
4. Set `KF_KOTH_ENABLED=true` in `/opt/kickflight/.env` and recreate the `api` container with `--force-recreate`.

`docker restart` (the panel's Apply button) does **not** re-read `.env`. A normal deploy recreates the container
with it (deploys keep `.env` and `.local`). The manual equivalent is

```bash
docker compose --env-file /opt/kickflight/.env --project-name deploy \
  -f /opt/kickflight/deploy/docker-compose.vps.yml up -d --no-deps --force-recreate api
```

with the same `KF_ASSETS_PATH` and `KF_RELEASE_SHA` exports that `scripts/deploy-vps-ci.sh` sets before calling
compose. UNKNOWN: this manual command has not been run. Check the API log for `King of the Hill enabled`.

Rollback: set `KF_KOTH_ENABLED=false` and recreate the container the same way.

## Open items (phases 2-6)

- Lobby card for a fourth regular rule.
- Reading the custom `koth.*` keys in the client (spike S2).
- Origin of the field variant suffix `_2`.
- Every UNKNOWN above.
