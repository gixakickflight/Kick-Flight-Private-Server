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
- This differs from the single-id wording in `docs/re-notes/koth.md` (phase 0 notes, PR #98).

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
| `radius_cm` | 600 | 300..1500 | cm |
| `speed_permille` | 700 | 300..1000 | 1/1000 of normal speed (1000 = no slowdown) |
| `lead_percent` | 1 | 1..10 | percent |
| `overtime_max_ms` | 60000 | 0..180000 | ms |

- VERIFIED: source is `config/koth_settings.json`; `<override dir>/koth_settings.json`
  (`.local/masters-overrides`) replaces the whole file. Out-of-range integers are clamped by the server; missing
  or non-integer values and unreadable files fall back to the defaults.
- VERIFIED: the `/balance` KotH tab edits only `radius_cm` (metres, 3.00..15.00) and `speed_permille`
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
  default overtime this leaves 60 s of margin, which also has to cover loading. `overtime_max_ms` above 120000 can
  exceed it.
- UNKNOWN: Luxon player TTL over the longer battle.

## Shared with Flag (`battleRuleType` 2)

- VERIFIED: ranked rank and ladder (`DemoSessionApi.cs`, rank save and `ListRanks` in
  `DemoSessionApi.SocialRanking.cs`), win streak counter (`BadgeStatState.cs`, `BadgeAwardRules.cs`) and Flag
  badges (`BadgeAwardRules.cs`) are all keyed by rule type, so KotH and ranked Flag share them.
- VERIFIED: the ranked push text names no mode.

## Banner (correction to `docs/re-notes/koth.md`)

- Static analysis: the client builds `banner/battlerule/banner_battle_rule_<battleRuleType>_<page>`
  (`GetBannerBattleRulePath` 0x1876E58, called at 0x1899F8C; type 2 has pages 1-5). KotH therefore requests the same
  resources as Flag, shows Flag art and description, and adds no new missing resource. Own art needs a client hook
  (phase 5).
- UNKNOWN: behaviour on a missing sprite. The path is absent from the repo catalogs for the existing modes too.

## Bots

- VERIFIED: rules 9/10 use the Flag team composition and the Flag AI profile rows.
- Phase 4B reuses the existing per-mode profiles (motivations attack/defense/score, dash and skill intervals, hot
  reload): `bot_ai_profiles.json` -> `KickerAiParameter` master -> `kickerAiParameterId` in the roster, with a KotH
  mode and a new id range. The current id cap is 99 (`tools/balance/server.py`, `BotAiProfileSnapshot.cs`).
- A true per-objective weight needs a libkfpatch hook: the native Flag target-motivation getter (0x15ED638) returns
  a constant 0 (`docs/re-notes/ai-role-native-contract.md`).
- VERIFIED: with `KF_EXPERIMENTAL_AI_ROLES` off, panel profile rows are not used (the compose files default it on).

## Activation and rollback

A KotH-unaware client would play plain Flag under the KotH name, so the order matters:

1. Publish the APK with KotH (release gate in `AGENTS.md`).
2. Raise the minimum client version.
3. Set `KF_KOTH_ENABLED=true` in `/opt/kickflight/.env` and recreate the `api` container.

`docker restart` (the panel's Apply button) does **not** re-read `.env`. A normal deploy recreates the container
with it (deploys keep `.env` and `.local`). The manual equivalent is

```bash
docker compose --env-file /opt/kickflight/.env --project-name deploy \
  -f /opt/kickflight/deploy/docker-compose.vps.yml up -d --no-deps api
```

with the same `KF_ASSETS_PATH` and `KF_RELEASE_SHA` exports that `scripts/deploy-vps-ci.sh` sets before calling
compose. UNKNOWN: this manual command has not been run. Check the API log for `King of the Hill enabled`.

Rollback: set `KF_KOTH_ENABLED=false` and recreate the container the same way.

## Open items (phases 2-6)

- Lobby card for a fourth regular rule.
- Reading the custom `koth.*` keys in the client (spike S2).
- Origin of the field variant suffix `_2`.
- Every UNKNOWN above.
