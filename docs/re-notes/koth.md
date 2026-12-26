# King of the Hill (KotH) mode

**Scope:** the KotH mode on top of the flag rule (`BattleRuleType` 2), client 2.11.807+ plus `libkfpatch`. This file is the **unified source of truth** for KotH status, Phase 6A state, activation/rollout order, and the single consolidated `NO VERIFICADO` list (section 19).

Phase-specific technical references (kept as-is for detailed hook/RVA/probe context):
- `koth-slots.md` (slot register)
- `koth-phase2.md` (phase 2 hooks, hazards, emulator record)
- `koth-5.md` (phase 5 HUD bundle & stages 1–2)
- `koth-identity.md` (identity #107: rank redirection, gained/blocked stats, result screen, rotation art)
- `koth-bot-targeting.md` (bots #106: targeting analysis, hooks, probes, emulator findings)
- `../koth-contract.md` (server/client contract)

Tags: **VERIFIED** (checked at an RVA, path or value), **INFERRED** (reasoned, not observed), **UNKNOWN** (not established). RVAs are for arm64 `libil2cpp.so` 2.11.0. Names come from the IL2CPP dump, which has no recorded source hash (call targets agree with the binary at the sites checked). Call-site lists come from direct `b`/`bl` scans, so `blr`/delegate callers can be missing.

## 1. Mode rules (CONFIRMED by the user)

- Each team fills **only its own zone**, at its own flag goal. Nobody captures the rival zone. 100% takes `capture_ms` of filling (default 90 s, 1.111 %/s).
- **Any living enemy inside a zone blocks filling**, even a single one. More allies do not speed it up. The percent never decreases. Dead players do not count.
- **The zone slows both teams**; the factor is tuned from the balance page.
- **Only the halo is enlarged.** The goal model keeps its size; the halo edge matches the real zone radius.
- First to 100% wins, otherwise the higher percent at time-up. A tie goes to overtime until a 1% lead, at most 60 s, else draw.
- Progress bars have the states **idle, capturing, contested, complete**.

## 2. State of the components (Phase 6A merged)

| Component | State | Where |
|---|---|---|
| Server, balance page, rule ids 9 (casual) and 10 (ranked) | Implemented; off by default (`KF_KOTH_ENABLED=false`) | `../koth-contract.md` |
| Capture, room sync, slowdown, halo | Implemented; seen in game on emulators | sections 8, 11, 16 |
| Victory, overtime, takeover | Implemented; partly seen in game | sections 6, 8, 16 |
| Battle HUD (UI #105, two bars, banners, slow icon, overtime text) | Implemented (`hooks_kothhud.c`, `ui/koth/koth_ui.unity3d`); stage 2 verified manually & on emulator | `koth-5.md`, section 12 |
| Identity outside battle (#107, rank key 10, gained/blocked stats, result bars, rotation art) | Implemented (`hooks_koth_ui.c`, slots 44–62, 3 identity bundles) | `koth-identity.md` |
| Bot objective (#106, goals, movement, balance-page weights) | Implemented (`libkfpatch` slots 35–37); seen on emulator with bots, not multi-human | section 4.6, `koth-bot-targeting.md` |
| Phase 6A integration fixes | Complete (see 2.1) | below |
| In-battle reconnect | Broken (game-wide, separate work) | sections 14, 18 |

### 2.1 Phase 6A updates

- **Single catalog revision `47`:** HUD bundle (`ui/koth/koth_ui.unity3d`) plus the 3 identity bundles (logo and two result table icons), additive over `origin/main` revision `46`.
- **`S` rank letter fix:** `BattleRuleSelectCellView.SetData` no longer hides `_rankThumbnail`; all ranks `0..16` verified.
- **Ranked opening popup fix:** `BattleRuleOpenWindow.SetData` now scales/clones for 3 rows (previously KotH `id=10` would be dropped; now Rapid Ball, Flag Flight, and KotH all show).
- **Production build config:** `KF_NATIVE=1` is explicit in the production APK build config.
- **Rollback-safe bot storage:** KotH bot profiles are stored in a separate `koth_bot_profiles.json` (isolated from `bot_ai_profiles.json` for safe rollback with `origin/main`).
- **Bot save behavior & panel warning:** Saving bots during a battle bumps `x-app-master-hash` (same as existing bots when AI roles are enabled). `/battle/result` is saved server-side before returning `200`; the client returns to the title screen on the next HTTP request. A warning was added in the balance panel.
- **Panel weight copy:** The balance panel explicitly explains bot weights as `0–100` with `50 = neutral`.

### 2.2 Activation and rollout order

> **Important:** `Harness__KothRankMinClientVersion` is **empty** by default. While it is empty, the server does **NOT** send the KotH rank entry (`battleRuleType 10`) in `/home/index`.

Full rollout sequence:

1. **Merge PR #104 to `main`:** Deploys the server with KotH disabled by default (`KF_KOTH_ENABLED=false`), `koth_bot_profiles.json` separated for safe rollback, and catalog revision `47` additive over `46`.
2. **Build & publish the signed Android APK with `KF_NATIVE=1`:** Complete the mandatory `AGENTS.md` release gate against the live VPS (startup, login, matchmaking, and an actual battle), recording SHA-256, signing certificate identity/fingerprint, and effective build flags.
3. **Raise Android minimum client version & set `Harness__KothRankMinClientVersion`:** After release-gate proof, raise the Android minimum client version and set `Harness__KothRankMinClientVersion` to the KotH APK version so clients receive KotH rank (`battleRuleType 10`) in `/home/index`.
4. **Enable KotH and recreate `api`:** Set `KF_KOTH_ENABLED=true` in `/opt/kickflight/.env` and recreate the `api` container with `docker compose up -d --force-recreate` (required because `docker restart` does **not** re-read `.env`; full compose invocation in `../koth-contract.md`).

Rollback: set `KF_KOTH_ENABLED=false` and recreate the `api` container the same way. Because `koth_bot_profiles.json` is separate and progression key `10` is isolated, rolling back to `origin/main` is safe.

## 3. Artifacts and hashes

| Artifact | SHA-256 | Note |
|---|---|---|
| Release APK `Fenix-2.11.807.apk` (149094037 bytes, `world.global.fenix`, versionCode 72) | `5d59d6ed328e12675792d9b2f88aea3cc31fa0e4b275f66d1aa07da51b883164` | VERIFIED; matches `docs/re-notes/release-gate-2.11.807.md` and `config/resources/catalog.json` |
| Signer certificate | `81ca6334fd069edbc8756a49fc135c91141eba8265cb64d0510ed9b231b21537` | VERIFIED |
| 807 arm64 `libil2cpp.so` | `74fcd0d465de1ddf27d3001d8d0daf8aea73f7847e7fb8d30cd1a5057baec07e` | VERIFIED |
| 807 arm64 `libkfpatch.so` | `041efa45ed486ef8663296155a6cb11739946c4064103834b25cd30bfac154d8` | VERIFIED |
| 807 arm64 `libunity.so` | `4d6da0025b69e578858da6398d4a198a1ecfc15495570b38be64860246b82488` | VERIFIED |
| Base `base.apk` 2.11.0 (vc55) | `ffa620d2e2f905e729812606024e02741124951dce908bb2e0587f0a4e16e031` | VERIFIED |
| Pristine `libil2cpp.so` (`.local/run/lib/libil2cpp.pristine.so`) | `c92a03cc227b46bf3281653ca4ac23cc012919e1783ae889d69ff4b1cae9daa0` | VERIFIED, equals the one inside `base.apk` |

- VERIFIED: pristine vs 807 `libil2cpp.so` differs in 415 ranges / 3846 bytes, all attributed to our patcher. Replaying `scripts/patch-il2cpp-endpoints.py` with the release flags reproduces 807 `libil2cpp.so` and `libunity.so` byte for byte. So 807 is 2.11.0 code plus our patches only.
- VERIFIED: in the il2cpp section, file offset equals RVA.

**Limits:** the copy published on the server was not downloaded or compared; armv7 libraries were not compared; other libraries, dex and assets were not diffed against base; iOS is out of scope. `config/resources/catalog.json` still carries a "live-VPS gate pending" note while the gate document says accepted.

## 4. Client facts

### 4.1 Flag goals (the KotH zones)

- VERIFIED: not a `FlagGoal` gimmick. `FieldManager.CreateGoalObject` 0x17B6BD8 builds a local per-client object with model `gimmick/gm_001` (0x17B6D34), once per team, stored at `FieldManager+0x18` (blue) and `+0x20` (red). Gate `BattleRuleType == 2`. Sole direct caller `FlagFlightRuleController.CreateObject` 0x15F493C.
- VERIFIED: `GimmickType.FlagGoal` is unused: the 21 shipped `FieldData` bundles only place gimmicks in ball variants.
- VERIFIED: scoring is a distance test, no collider: `FieldManager.IsInGoalArea` 0x17B86AC, infinite vertical cylinder on XZ, strict `<`, radius 4.0, against `FieldData+0x50` (blue) / `+0x5C` (red) / `+0x68` (radius). A blue carrier scores at the blue centre.
- VERIFIED: correction to the brief: 0x1515630 is not a function. It is the `bl SetRoomFlagExecuteGoal` inside `ItemManager.FlagGoalRequest` 0x1515540, which does no geometry.
- VERIFIED runtime chain: `FieldManager` `+0x28` FieldInfo -> `+0x10` FieldData -> `+0x50`/`+0x5C`/`+0x68`. A hook should take `this` from a `FieldManager` method and not cache it across battles.

Goal positions (flag variant `fld<id>_2`, VERIFIED from typetrees, radius 4.0):

| Field | Blue goal | Red goal |
|---|---|---|
| 101 | (-71.3, 15, 26.5) | (71.3, 15, -26.5) |
| 301 | (51.96, 10, 30) | (-51.96, 10, -30) |
| 401 | (63, 15, 36) | (63, 15, -36) |
| 601 | (45.05, 17.5, -72.86) | (-45.05, 17.5, 72.86) |
| 701 | (-60.6, 21.9, -14.5) | (60.6, 21.9, 14.5) |
| 901 | (63.5, 6.5, -20.3) | (-63.5, 6.5, -20.3) |

- **DECIDED (user):** the KotH zones are each team's own flag goal: blue at `FieldData+0x50`, red at `FieldData+0x5C`, tested by XZ distance. The KotH radius is our own room value, not `FieldData+0x68`.
- VERIFIED in game: zone centres equal this table on fields 101, 301, 401, 701, 901.

### 4.2 Goal halo

- VERIFIED: the halo is a separate effect, `effect/cm/ef_cm_026/ef_cm_026` (`EffectPath[24]`), spawned without a model parent by `FieldManager.CreateGoalEffect` 0x17B71EC, with triggers `flag_goal_blue` / `flag_goal_red`. The model is a separate 0.17 m flat disc of radius 3.75.
- VERIFIED: the SPFX instance uses `localToWorldMatrix` including scale, and the native plugin stores the full 3x3 without normalising.
- VERIFIED in game: the halo follows that scale; its visible radius r0 is 3.33 m (section 11.2). The shape is not established (no hemisphere verified).
- `localScale = prefab scale * (radius/r0, 1, radius/r0)` with the room-copied radius. This scales **all layers**; the effects already sit at the zone centres. Per-layer control would need a vfxb asset edit.
- The instance is not stored in `FieldManager`; after creation it is only in `EffectManager._effects` (+0x30, `EffectInfo+0x10`).

### 4.3 Battle end, overtime, winner (native flag rules)

- VERIFIED: `GameManager.UpdateState` 0x156E8E0 is called every frame on **every** client, but its body is master-only. In `RoomState` 6 it runs `CheckRemainTime` 0x156EC74 every frame: `IsExtensionCheck` (when remaining <= 0), then `IsFinishedGame` (every frame), then `RoomEndTime` and `RoomState` 7. In state 7 the master calls `BattleEnd`, which writes the result and `RoomState` 8. Non-masters react in `CallbackRoomPropertiesUpdate` 0x1574BA4: 7 -> `Timeup` (reads no score), 8 -> `ChangeResultScene`, 9 -> network error.
- VERIFIED: base time is a code immediate, 180 s (`get_GameRemainingTime` 0x156DF10); the master column `battleTimeSecond` is not read there. Native flag overtime ends at elapsed 270 s (0x15F3794), so **native overtime is 90 s**. The only other rule user of the literal 270.0 is `BallShoot.IsFinishedExtension`; hook the function, do not patch the constant.
- VERIFIED: `common.suddenDeath` is only a localisation key (label text), not a setting.
- VERIFIED: `IsFinishedGame` for flag, with `+0x11 == 0`, ends on time up **or** score > 2; with `+0x11 != 0` it tests `IsExtension` time up or `IsFinishedExtension`. `CalcResult` 0x15F3840 passes the team score as an index into an `int[4]`, so **a team score of 4 or more throws**. Percent must not be stored as the team score.
- VERIFIED: in `CalcResult` unequal scores decide. Equal scores compare the integer `GetTeamMinRemainingDistance` 0x15F41B8 (less wins); only equal distances give the client `Draw` (the server calls it `Tie`).
- VERIFIED: the winner is client-reported to the server (`teamScoreList`); equal scores give `Tie`.
- VERIFIED: `GameManager+0x61` is written only by `ApplicationPause` and blocks the master path.
- UNKNOWN: result-screen `TeamScore`/`UserScore`/MVP sources.

### 4.4 Speed

- VERIFIED: `ConditionActionController.UpdateConditionParameter` 0x17BF820 rebuilds `SpeedRate` (float at `[[this+0x10]+0x18]`) from 1.0 on every call, on both owned and remote paths. A multiply after it does not accumulate and needs no restore. Owner is `[this+0x30]` (also used by `NPCGuardian`; filter for `PlayerCharacter`). The multiplier is the room-copied speed factor (section 7), applied inside a zone of the room-copied radius.
- VERIFIED: every `GetSpeed` with flag 4 applies it (flight, dash, acceleration, landing, skill end). **Force-move skill movement (flags = 1) does not**, so those are not slowed. **DECIDED (user):** accepted.
- VERIFIED: positions replicate from the owner, so slowing on the owner is what others see (INFERRED end to end).
- VERIFIED in game: about 59-60 calls per second per character, and velocity does not change at once (section 11.1).
- Unused fallback: entry hook on `GetSpeed(float,int)` 0x1755F38. It would also see force-move calls (not required), needs a float-typed stub and risks a double slow through `AutoMove`, which stores a `GetSpeed` result and feeds it back.
- **Speed fields (VERIFIED from the dump):** `ConditionActionController` `+0x10` is the `ConditionParameter` object (type `ConditionActionParameter`, `SpeedRate` float at `+0x18`), `+0x18` the variant without ability, `+0x30` `<Target>` (`CharacterBase`, the owner).
- **`CharacterBase.IsMine` 0x16B69BC is already patched in 807** (entry branches to our offline-ownership cave). Calling it runs that cave; do not assume pristine behaviour.

### 4.5 Players

- VERIFIED: `ObjectManager.GetPlayers` 0x1400348 is static and returns the live `List<PlayerCharacter>` (`_items +0x10`, `_size +0x18`). `get_Instance` creates the singleton if missing: call only in battle.
- VERIFIED: position `GetFootPosition` 0x13C6EF0 (returns a Vector3); team `get_TeamType` 0x13C61F8 (absolute, Blue 0 / Red 1).
- VERIFIED: alive = `*(this+0x1C8) != 0 && !IsCurrentState(9) && !IsCurrentState(10) && !IsDead()` (`IsDead` returns true with a null parameter object).
- VERIFIED: bots are created through the same `SendAddPlayer` path, by the master, and are listed by `GetPlayers` in game (4 v 4 seen).
- VERIFIED field limits (maxY): 101 = 33, 301 = 46.63, 401 = 39, 601 = 35, 701 = 40, 901 = 40; upward movement is capped there.

### 4.6 Bots

VERIFIED that `AIFlagBattleGameHelper.CollectTargets` 0x1801654 only adds the enemy flag if it is visible and unheld, and a bot sees only its own goal while carrying. Hidden flags therefore should drop out of targets (INFERRED). The zones are the goals. Bot support was added as a later, user-requested phase: after the original call each bot gets its own zone target (own zone to fill, the rival zone to block it) as an extra candidate, a second hook makes it win the scoring and a third moves the bot (`PerformDeposit` returns without moving a bot that carries no crystals). The game's goal objects are not changed. Details, probes and measurements are in `koth-bot-targeting.md`; slots in `koth-slots.md`.

### 4.7 Room properties and master switch

- VERIFIED: `PhotonUtil.SetRoomProperties` 0x18E16BC writes with no expected values (no CAS) and merges into the local cache immediately; the server stores then broadcasts; late joiners get all room properties; unknown keys are ignored by the 13 game handlers traced.
- VERIFIED: the client supports CAS, but with expected values it does not merge locally and the server broadcasts to others by default, so CAS is not used in v1.
- VERIFIED: master switch is `GameManager.CallbackMasterClientSwitched` 0x1574414, which calls the rule's `OnChangeMasterClient` (flag: 0x15F49BC). No server check stops a non-master write.
- VERIFIED: room properties are filled before the game resumes on the join/rejoin paths checked. The end states are handled by `CallbackRoomPropertiesUpdate` (7, 8, 9; see Q3).
- UNKNOWN: whether battle start (`BeginAsync`, which creates the goal objects) runs again after an app-restart rejoin. The in-process reconnect path does not run it; in 807 the other reconnect branch inside `BeginAsync` is skipped by our patch and unreachable.
- VERIFIED: `PhotonNetwork.InRoom` 0x2368080 is `NetworkClientState == Joined`; `CurrentRoom` alone has no connection check.
- Server: normal matchmaking gives every battle a new `BattleId` (`BattleMatchmakingService.cs`). Whether the Photon room name equals it, and whether a custom-battle rematch reuses a room, is not established (section 19).

### 4.8 Activation

- VERIFIED rule id origin: the lobby pick (`BattleRule` row id) is set at 0x1440B0C, sent in entry/start/team-create requests, packed by the host into room `RoomBattleRuleInfo` and unpacked by everyone. KotH can be a new rule id with `battleRuleType` 2.
- VERIFIED: mid-battle read: `ColorfulManager.get_Archive` 0x31DC818 (static, no arguments; loads the `.got` slot 0x44609C0, dereferences to the class, then `+0xB8` statics, `+0x10`) -> `ArchiveData+0x230` -> `BattleRuleInfo`. `battleRuleType` is at `+0x18` (VERIFIED); `battleRuleId` at `+0x14` comes from the dump (INFERRED). Calling `get_Archive()` and null-checking is simpler than walking the slot.
- VERIFIED: the server only ever sends types it serves; an unknown type value gives no rule controller, so the type must stay 2.
- VERIFIED: regular schedule rows are in `config/masters_regular_match_battle_schedule.json`; ranked rotation is generated in code (`RankedModeRotation.cs`, rules 7, 8, 4); `BattleRuleField` rows are generated in `DemoSessionApi.cs:281-282`.
- VERIFIED: there is no settings master for free parameters. `LocalizeManager.GetText(string)` 0x17900A0 reads the served `Translation` master, which the balance tool already edits; it is the config channel, and the native read works in game.
- UNKNOWN: how the custom-match UI resolves a type to an id, and whether a banner exists for a new id (`banner/battlerule/banner_battle_rule_<id>`). With KotH selected, the rule selector highlights "Flag Flight" (same rule type); the lobby card reads "King of the Hill".

### 4.9 Hooking constraints (libkfpatch)

- VERIFIED: production trampoline is **one 4-byte `b`** to a fail-safe veneer (`scripts/re/kfpatch_veneer.py`); the 12-byte form is legacy, used by proof/diag only. `AGENTS.md` section 3 still says 12 bytes and is stale, as is part of `docs/re-notes/kfpatch-design.md`.
- VERIFIED: a C entry hook can call the original and continue (post-hook). Production example: `hook_settime` in `src/native/kfpatch/hooks_pinghud.c:261-295`; also `hooks_pinghud_opt.c:131-136`. The stub runs the displaced instruction and jumps to entry+4; `ret` comes back into the hook.
- VERIFIED: the displaced instruction must be position independent. Existing stubs are `int64` x8 only: **float or vector arguments and returns need typed stubs**.
- VERIFIED: a plain C hook in the **middle** of a function is unsafe (it would clobber caller-saved registers, and the stub runs on the wrong stack frame). Use entry wrappers; a mid-function hook would first need an assembly thunk that saves and restores all registers, `NZCV` and `sp` (not built).
- VERIFIED: hooks must not be boot-time. The patcher rejects duplicated slots, overlapping veneers and overlapping hook sites.
- None of the hooked methods takes or returns a float or vector, so the `int64` stubs fit. Mid-function sites (0x17BF91C, 0x17B72C8, 0x17B7378, 0x1613198, call sites 0x17B7358 / 0x17B741C) were rejected.

## 5. Server side

- VERIFIED: all hook and call targets were re-checked against 807 (the `0x161DE68` site is patched by the ping HUD).
- VERIFIED server (`src/KickFlight.BootstrapApi/`): `/battle/result` takes `teamScoreList` from the client; 1-0 = Win, 0-1 = Loss, 0-0 = `Tie` (rank unchanged, but the streak is broken); no consensus between players; no rule requires a score of 3. Rule type must stay 1-3 for ranked and badge stats.
- With KotH the server receives only 1-0, 0-1 or 0-0, **never the percentages**; replays show the same.
- UNKNOWN: a captured real `/battle/result` body (test: capture one and check `teamScoreList`).

## 6. End rules

`C` = room-copied `capture_ms`, `L` = `lead_percent`, `O` = `overtime_max_ms` (section 7). Progress `a` (blue), `b` (red) is kept in milliseconds of filling and never decreases.

**Filling:** a team's progress grows by elapsed time (not multiplied by head count) while at least one living member is inside its own zone and no living enemy is inside it.

**Displayed percent:** `pct(ms) = min(100, floor(ms * 100 / C))`. The same function is used for the display and for the tie test. Use 64-bit (or otherwise overflow-safe) integer math.

**Normal time**
- A team reaching `ms >= C` ends the match at once; that team wins.
- At 180 s elapsed, if `pct(a) != pct(b)` the higher percent wins.
- If `pct(a) == pct(b)` at 180 s (equal displayed integer percent, not equal milliseconds), overtime starts.

**Overtime** (the lead requirement applies only here)
- A team reaching `ms >= C`: ends, that team wins.
- A lead of `L` percent of `C`, tested as `|a - b| * 100 >= C * L` in 64-bit (900 ms at the defaults): ends, the leader wins.
- `180 s + O` elapsed since battle start (240 s at the default): ends as a **draw**, even if one side is slightly ahead.

Both teams reaching `ms >= C` in the same tick is a **draw** (0-0 result).

`koth_decide` (`koth_core.c`) is the only decision function:

| Phase | Condition, in this order | Result |
|---|---|---|
| Any | a team reached `C` (both in the same tick: draw) | DONE, that team |
| Normal, elapsed >= 180 s | `floor(ms*100/C)` differs | DONE, higher |
| Normal, elapsed >= 180 s | equal percent | Overtime |
| Overtime | `\|a-b\|*100 >= C*L` | DONE, leader |
| Overtime | elapsed >= 180 s + `O` | DONE, draw |

A tick that crosses 180 s or 180 s + `O` is split, so progress after the limit does not affect the decision at it.

**What the game sees**
- `GetRoomTotalPlayerScore` is only **0 or 1** (`winner == team`), 0-0 until the match is decided.
- `GetExtensionRemainingTime`: `ceil((180000 + O - elapsed_ms) / 1000)`, 0 after the battle.
- `GetTeamMinRemainingDistance`: 0 for both teams, so 0-0 is a draw.
- The native `+0x11` flag is not set and `SetExtensionInfo` is never reached (flag-object dereferences).

## 7. Configuration

`config/koth_settings.json` (or the balance-page override) is served as `Translation` rows. The authority reads them with
`GetText` and copies them into the room; everyone else uses the room copy. **A balance change needs a game-server restart
and a client relaunch.**

| Translation key | Default | Range | Note |
|---|---|---|---|
| `koth.capture_ms` | 90000 | 10000..150000 | `C`: filling time for 100% |
| `koth.radius_cm` | 600 (6 m) | 500..1000 | Capture, slowdown area and halo |
| `koth.speed_permille` | 700 | 300..1000 | `SpeedRate` multiplier inside a zone; 1000 = no slowdown |
| `koth.lead_percent` | 1 | 1..10 | `L`: overtime lead in percent of `C` |
| `koth.overtime_max_ms` | 60000 | 0..120000 | `O`: counted from 180 s |

A missing, empty or non-numeric value reads as the default; a value out of range is clamped to the nearest limit. This holds
on server load, on the balance page display of a stored file (radius and overtime), and on the client (Translation and room
copy). The room copy is taken only when all five keys are present. New radius or speed input submitted to the balance page
outside the range is rejected (HTTP 400), not clamped.

## 8. Room synchronisation

### 8.1 Room properties (boxed `int32`)

Only the authority (the Photon master, `IsRoomLocalPlayerMaster` 0x156EC24) writes, one `Hashtable` per write, no CAS.

| Key | Content | Written | On a new battle in the same room |
|---|---|---|---|
| `KothCfgCaptureMs`, `KothCfgRadiusCm`, `KothCfgSpeedPm`, `KothCfgLeadPct`, `KothCfgOtMaxMs` | Config of this battle | With a snapshot, while the room holds no config of this battle | Ignored, then overwritten with the current config by the first publish |
| `KothSeq` | Monotonic sequence | Every publish | Ignored, then restarts at the new authority's sequence |
| `KothState` | Occupancy per zone, phase, winner | Every publish | Ignored, then overwritten |
| `KothTs` | Server timestamp (ms) of the sample; also tells which battle the room data belongs to | Every publish | Ignored, then overwritten |
| `KothBlueMs`, `KothRedMs` | Progress | Every publish | Ignored, then overwritten |

- **Which battle:** nothing in the room is used before the battle has started, or unless `KothTs >= battle start - 2000 ms`
  (`koth_room_current`; the start is `server time - GameElapsedTime`). So a reused room cannot pass on progress, phase,
  winner, radius or speed, and neither a master handover nor a rejoin resets anything (the data is current).
- **Cadence:** at once on every change of occupancy, phase or completion; every 500 ms while progress moves; every 2000 ms
  while idle; no heartbeat after DONE.
- A config change after the start is ignored.

### 8.2 Simulation and takeover

- Every client runs the core each `UpdateState` call (rate limited to 50 ms), before the original: observes the zones from
  its own player list and accumulates the fill it saw.
- An interval counts only if the client was connected at both ends, the battle was running at both ends and it is at most
  1000 ms long. A suspend, stall or reconnect adds nothing. A rejoined client has exactly the room values.
- Each room sample `(ms, ts)` re-anchors the simulation: `sim = ms + fill seen since ts`, capped at `C`.
- A new authority publishes its simulation with `seq + 1`, so it credits the gap it observed. This replaces the earlier
  fixed cap on the takeover gap.
- **Idle heartbeat:** while not DONE the authority writes at least every 2000 ms, so readers do not drift from an old
  sample. While progress moves it writes every 500 ms.
- Host tests: after a 34.5 s gap the progress equals an uninterrupted reference (0 ms when clients tick on the same grid,
  within 250 ms with offset ticks and unequal delays). Not measured in game.
- A force-stopped master left **34.5 s** (34.769 s measured) without authority: Luxon detects it (30 s timeout and 7 resends,
  checked only when a doubling retransmit timer expires; which branch fired is unknown; a force-stop sends no disconnect).
  Proposals only: check the timeout every tick; cap the retransmit interval; lower the timeout; log the retransmit values first.
- Remaining risk: no CAS and no server-side master check, so a late write from the old master can overwrite the server's
  copy. Readers reject it by `seq`; a player joining before the next heartbeat would receive the stale copy.

### 8.3 Single decision

- Phases only go forward; a DONE result is never rewritten, and a new authority that finds DONE keeps it.
- A non-authority latches its own result as a hidden candidate (never shown). It is published only if that client takes
  over and nothing newer in the room contradicts it. A time-limit candidate needs observation that started before the limit.
- "Published" means this client wrote the room property (the call returned) or read it. It is not a server acknowledgement:
  a write lost in a disconnect is decided again by the others.
- The end hooks read only the published result, kept as plain values until the next battle's goals are created.

### 8.4 Overtime and master switch

- In overtime the native `OnChangeMasterClient` would call `SetExtensionInfo`, which needs the flag objects. Its base
  copies `IsExtension` into `+0x10`/`+0x11`, so the slot 30 wrapper sets `IsExtension` false around the original. The only
  other caller of `SetExtensionInfo` is the native `IsExtensionCheck`, which KotH never runs.
- Non-masters also set `IsExtension` from the published phase (state 6 only), because it is not established that
  `RoomIsExtension` reaches a rejoiner.

### 8.5 Lifecycle

- Start: `CreateGoalObject` clears the per-battle state and the halo state, before the rule check (flag battles too).
- End: once DONE is published or `RoomState` >= 7, the core is reset, the zones stop (no more slowdown: the game rebuilds
  `SpeedRate` on its next call) and no player, field or `ObjectManager` call is made. A client whose state is DONE stops
  slowing even before that.
- Players whose native pointer (`m_CachedPtr`, +0x10) is 0, or whose model controller's is, are skipped.
- These guards address review suspects. **They are not proven causes of any observed crash.**

## 9. Hooks

One `b` each, 24-byte fail-safe veneers in the dead body of `PlayerCharacter.UpdateLookTarget` (ends at 0x13CE3DC).
Words are in stored byte order. Slot table: `.bss` RVA 0x4982C00; the full register is `koth-slots.md`. Free veneer room:
0x13CDBF0..0x13CDC20. Outside KotH (and, for slots 39-43, in replay playback) every hook calls the original.

| Slot | RVA | Method | Veneer | Original word | In KotH |
|---|---|---|---|---|---|
| 9 | 0x17BF820 | `ConditionActionController.UpdateConditionParameter` | 0x13CDBC0 | `ff4301d1` | original, then slow players inside a zone |
| 10 | 0x17B71EC | `FieldManager.CreateGoalEffect` | 0x13CDBD8 | `ea0f1cfc` | original, then scale the halos |
| 28 | 0x17B6BD8 | `FieldManager.CreateGoalObject` | 0x13CDB18 | `ea0f1cfc` | original, copy goal centres, reset battle state |
| 29 | 0x156E8E0 | `GameManager.UpdateState` | 0x13CDB30 | `ff0301d1` | tick on every client, then original |
| 30 | 0x15F49BC | `FlagFlightRuleController.OnChangeMasterClient` | 0x13CDB48 | `fc6fbaa9` | original with `IsExtension` false, step on next update |
| 31 | 0x15F5588 | `FlagFlightRuleController.CanGettingItem` | 0x13CDB60 | `f44fbea9` | returns false |
| 32 | 0x15FAC18 | `FlagModelController.SetVisible` | 0x13CDB78 | `f44fbea9` | original with false (3D flag) |
| 33 | 0x15F9928 | `BindMiniMapFlagModel` b__1 (minimap icon) | 0x13CDB90 | `f50f1df8` | original with false |
| 34 | 0x15FD68C | `FlagPositionIconView.SetVisible` | 0x13CDBA8 | `f657bda9` | original with false (screen marker) |
| 39 | 0x15F2BBC | `FlagFlightRuleController.IsFinishedGame` | 0x13CDC20 | `f44fbea9` | true once DONE is published |
| 40 | 0x15F2D74 | `FlagFlightRuleController.IsExtensionCheck` | 0x13CDC38 | `ff8302d1` | true only for published Overtime while `IsExtension` is false |
| 41 | 0x15F3794 | `FlagFlightRuleController.GetExtensionRemainingTime` | 0x13CDC50 | `e80f1efc` | section 6 |
| 42 | 0x18E2930 | `PhotonUtil.GetRoomTotalPlayerScore` (static) | 0x13CDC68 | `f90f1bf8` | 1 for the published winner, else 0 |
| 43 | 0x15F41B8 | `FlagFlightRuleController.GetTeamMinRemainingDistance` | 0x13CDC80 | `ffc301d1` | 0 for both teams |

Flags stay spawned but unpickable and hidden. `Flag.SetVisible` 0x15EBC94 is not the hook: `Flag.Initialize` 0x15EC018 shows
the model by calling the controller through its vtable. Lambda 0x15F9928 tail-branches to `MiniMapView.SetIconVisible`
(0x171E458). Still shown: the flag HUD bar and counters, and dashed circles on the minimap at the flag spots.

## 10. Native interface (`koth_api.h`)

- In use: `kf_koth_active`, `kf_koth_zones` (slowdown, halo, diagnostics), `kf_koth_halo_reset`, `kf_koth_halo_update`, the
  `kf_koth_player_*` calls.
- No caller yet: `kf_koth_view` (for the HUD: `shown_percent[]`, `status[]`, `phase`, `winner`, `published`, `centre[]`,
  `cfg`), `kf_koth_is_authority`, `kf_koth_set_phase`.

## 11. Slowdown and halo

Measurements of 2026-12-24 on two x86_64 emulators (arm64 translated), local server, gym or bot matches, test APKs with
`KF_KOTH_DIAG=1` unless noted. **VERIFIED** here means read from a log, screenshot or build on the stated number of runs; it
is not a live server or physical device result. Evidence is local and not committed: `.local/run/koth-phase3/` and `r2/` in
the phase 3 worktree. The radius range was then 3..15 m.

### 11.1 Slowdown

- Method (VERIFIED from source): call the original, which rebuilds `SpeedRate` from 1.0, then multiply it once.
- Check order: cached zones (static reads); release builds stop at 1000 permille; KotH active; owner and parameter present;
  owner is a player (NPCs share the code); owner not synchronised (`IsSynchronized` 0x16B6A94 false); permille not 1000;
  alive; XZ position inside either zone.
- Applied by the client that simulates the character (bots on the master). The zone test (`koth_zone_contains`, boundary
  inside) is the one capture uses.
- Call rate (VERIFIED): 59-60 per second per character; lower windows (55-58) also occur.

Speeds, team 1, override radius 15 m, cruise 1000 cm/s outside (VERIFIED):

| Permille | Steady speed inside | Battles |
|---|---|---|
| 300 | 301 cm/s (8 plateaus) | 1 |
| 700 | about 701 cm/s | 3 |
| 1000 | 1001 cm/s | 2 |

Time to cover 90 % of the change (VERIFIED, 100 ms samples):

| Permille | Entering | Leaving | Outliers |
|---|---|---|---|
| 700 | 0.92-0.97 s (3 battles) | 0.62-0.65 s | two short extra runs gave 0.92/1.05 s and 0.53/0.60 s |
| 300 | about 2.1 s (1 battle) | about 1.3 s | 0.9 to 1.3 s entering and 0.7 to 4.1 s leaving in passes with turns, stops or a partly slowed start |

- Combination with other speed conditions (VERIFIED from `SpeedRate` before and after): 1.2 gives 0.84 and 0.4 gives 0.28
  at 700 permille.
- Force-move dash (Giamoth) at 300 permille (VERIFIED, 1 run each): 59.6 m in 3.22 s through the zone, 59.5 m in 3.23 s
  outside. Not slowed, as decided.

### 11.2 Halo

- r0 = 3.33 m, the outer edge of the visible ring (VERIFIED, field 901: 8 views, forced scales 1 and 2, sd 0.05 m, range
  3.26-3.45 m). The ring mesh rim is 3.7 m; its texture stops being visible inside that.
- Scale is the prefab scale times (radius/r0, 1, radius/r0). The effect is the same shared one, so there is no bundle
  change; only these two instances are scaled.
- If the room config has not arrived at creation (every new battle), the scale is applied later from the update hook.
- The effects are found by position against the zone centres, and only if there is exactly one per team. No Unity pointer
  is kept between calls.
- Overlays at 3, 6 and 15 m: field 901 only. At 15 m the column widens too; the height does not change.
- At 3 m the halo is smaller than the 3.75 m goal disc, so it lies on top of it.
- Edge of the slowdown at 6 m (VERIFIED, 1 pass): `SpeedRate` stayed 1.0 down to 6.11 m from the centre and was 0.7 from
  5.95 m. Screenshots were taken at 6.37 m (outside) and 4.85 m (inside).
- Zones do not overlap even at 15 m (static): the closest centres are 72 m apart (401). On 601 a 15 m circle passed the
  field's bounding circle by about 0.7 m (INFERRED); the present 10 m maximum does not. Flag spawn points and crystals were
  not located.

## 12. HUD measures

Units are battle canvas units, origin top-left, y down.

**Measured (VERIFIED from shipped assets and code)**
- Canvas reference **750x1334**, scale mode Expand; 1080x1920 gives 750.4x1334, 1080x2400 gives 750x1666.7. The HUD panel is inset to the safe area (INFERRED, test on a notched device).
- Flag score view occupies x 0..750, y 0..100; distance view spans the timer row (y 93..141); timer x 336.5..416.5, y 96.5..127.5 (centre x 376.5); minimap rect x 247..503, y 133..389; team member icons at x 10..110 and 640..740; menu button y 373..443.
- **Free with the flag view hidden:** left x 141..336.5, y 0..133; right x 416.5..609.5, y 0..133; above the timer x 141..609.5, y 0..96.
- The ping HUD box sits below the last team row on the right and can reach y 112..148 with a single row (computed, approximate).

**Recommended (not measured in game)**

| Element | Units | At 1080 px wide (x1.44) | At 1440 (x1.92) | @2x export (sprite PPU 200) |
|---|---|---|---|---|
| Bar frame | 180x28 | 259x40 | 346x54 | 360x56 (9-slice about 16 px) |
| Bar fill | 172x20 | 248x29 | 330x38 | 344x40 (no 9-slice for Filled) |
| Zone icon | 56x56 | 81x81 | 108x108 | 112x112 |

- Positions: left bar x 148.5..328.5, right bar x 424.5..604.5, both y 98..126; zone icon centred at (376.5, 60); percent text size 20 centred on each bar.
- **Sides (DECIDED, user):** the **own** team's bar is on the left and the enemy's on the right, each in its **real** team colour (blue or red). Side is keyed to the local team; colour is keyed to the raw team number.
- CORRECTED (phase 5): the KotH bars do **not** follow the member list under `fixedLocation`. `MemberPresenter.Initialize` 0x170CC1C puts the own team on the left, but with `fixedLocation` swaps so that blue is on the left (VERIFIED); `TeamScorePresenter.Initialize` receives the same flag. The KotH HUD ignores it: the own team is always on the left (`koth_hud_logic`).
- Both colour variants of the fill are needed on both sides; the measures above do not change.
- UNKNOWN: which side a spectator or replay viewer sees.
- **Existing score view:** deactivate or move off-screen only its `_scoreRoot` (+0x38); keep view and presenter alive, because `OnScoreRefresh` dereferences the view. Never null the stored reference.
- **Bar states:** idle, capturing, contested, complete. Proposed mapping: complete at 100%; contested when a living enemy is inside the zone; capturing when a living owner-team member is inside and no enemy; idle otherwise. State visuals are not yet designed.
- **Cloneable bar:** member-icon HP gauge (68x14, `white_dot_in_game`, filled horizontal), no asset change.

## 13. Overtime countdown and rejoin offer (static)

**Overtime shows "Sudden Death" without a countdown: native behaviour, left as is.**
- VERIFIED: `TimePresenter.Update` 0x161DB30 passes `get_GameRemainingTime` to the time model every frame, but
  `TimeView.SetTime` 0x161DE68 reads static `GameManager.IsExtension` at 0x161DED8 and returns at once when it is true
  (branch at 0x161DEDC). The digits are not updated in any flag overtime, so the value of `GetExtensionRemainingTime`
  never reaches the text.
- VERIFIED: the HUD path reads only that static, not the controller's `+0x10`/`+0x11` or `GameUpdate`. Our hooks do not
  suppress the countdown; the ping HUD hook on `SetTime` runs the original first.
- UNKNOWN: whether `ShowExtension` 0x161E310 hides the digits or leaves them frozen. In game (diag client) no countdown
  was visible.

**No rejoin offer after a force-stop: cause NOT established. Nothing changed.**
- VERIFIED: the rejoin calls found are `NormalMatchingNoneState.Begin` 0x13F1A2C -> `RejoinTeamDirect` 0x13EA558 and the
  result screen's `RejoinBattleAsync` 0x18A3F44; both send `/battle/teamRejoin` (`battleEntryId`), which re-attaches to a
  team lobby, not to a running battle. The condition that makes `Begin` offer it was not decoded.
- VERIFIED: the in-battle reconnect (`IsReconnectEnable` 0x1576E34, `RECONNECT_MAX_TIME` 20 s) works inside a live
  process. No 180 s rejoin limit was found; 180 s is the match length. Which room states `IsReconnectEnable` accepts is
  not re-verified (repository diag notes say only 8).
- Server: no battle-session or reconnect-info response for a relaunched client, and no KotH or overtime handling. Room
  `PlayerTTL` / `EmptyRoomTTL` come from the client's create-game request; their values are unknown.
- The same "app went to home" was seen with the phase 2 build outside overtime, so it is not caused by the phase 4 end
  rules (INFERRED).
- Proposal: run the same force-stop in a stock Flag Flight match as a control; if it also offers nothing, decode
  `NormalMatchingNoneState.Begin` and what the client persists across restarts before changing anything.

## 14. In-battle reconnect: FAILED in both attempts

Known broken game-wide; separate work.

Cut with `svc wifi disable/enable` on one client (round 2, phase 3 diagnostic build, field 901, rule 9):

| Attempt | Cut | Into the battle | Client role at the cut | After the cut |
|---|---|---|---|---|
| 1 | 6.1 s | about 51 s | master | rejoined, exception; left again 5 s later, rejoined, exception; left 19 s later; `HomeScene` |
| 2 | 2.0 s | about 37 s | not master | rejoined, exception; left again 6 s later, rejoined, exception; left 19 s later; `HomeScene` |

In both, the client reached `HomeScene` without a `ResultScene`, while the battle still had time left. The exception:

```
KeyNotFoundException
  Dictionary`2.get_Item
  ObjectManager+<CreateItemAsync>d__75.MoveNext
  ItemManager.RegisterItem
  GameManager.CallbackRoomPropertiesUpdate
```

**The exception is not caused by phase 3 (VERIFIED).** The same stack appears twice in the phase 2 build, which has no
phase 3 code: `T7c-logcat-5558.txt`, 16:02:40.682 and 16:02:46.305 (`.local/run/koth-p2/` in the phase 2 worktree).

**Why the client did not get back into the battle: UNKNOWN.** The phase 2 "short network cut" pass (section 16) does not
answer it:
- `T7b` (8 s airplane-mode cut, about 85 s into the battle) had no exception and played on to `ResultScene`. It is a real
  recovery, but not through the failing path.
- `T7c` had the exception, but the cut came about 189 s after `GameScene` and `ResultScene` followed 0.5 s after the
  second rejoin, at the usual end of a match. It does not show that a client survives the exception.

Static analysis of pristine 2.11.0 (`libil2cpp.so` `c92a03cc...`):
- VERIFIED: the throwing indexer is the static `ItemManager._propertyItemKeys` (`Dictionary<int, List<string>>`), read in
  `CreateItemAsync`'s `MoveNext` (0x15450F4, 0x1545160) with a loop counter as the key. The cache is built once (0x1513000)
  while `ItemCountMax` is recomputed on each call.
- INFERRED: the missing key is an index at or above the cached size. `RegisterItem` appends to `_itemInfos` without
  clearing it (0x1518388), so a replay of the room properties could make the list longer than the cache. The key value
  was not logged.
- VERIFIED: `UpdateConditionParameter` is not called from `ReconnectItemAsync`, `RegisterItem` or `CreateItemAsync`.
  `ReconnectItemAsync` (entry 0x151B400) does call the hooked `CreateGoalEffect` (at 0x151C5F4), after it creates the
  `CreateItemAsync` enumerator. No halo log line appeared after any rejoin, so that hook was not seen to run there.

Not tested: the same cut on a flag battle or on a build without KotH, so it is UNKNOWN whether stock reconnect has this
failure. Phase 3 hooks were loaded in the process that failed and no identical cut was run without them.

## 15. Diagnostics and crashes

### 15.1 Production log lines

Always on, not per frame, logcat tag `KFPATCH` (no personal data): `adb logcat -d -v time -s KFPATCH`.

| Line (starts with `koth `) | Meaning |
|---|---|
| `reset match start last_hook=N` | new battle's goals created |
| `start rule= C= O= L= from_room=` | configuration (9 casual, 10 ranked; `from_room=0` = from Translation) |
| `role=authority/reader seq=` | role at start and at every change |
| `master switched overtime=` | Photon master-switch callback |
| `takeover gap= credit=b,r elapsed=` | ms since the last room sample and ms added per zone |
| `decided phase= winner= elapsed= ms=b,r` | authority decided, not yet written |
| `published overtime ...` / `published done winner= ...` | read from or written to the room |
| `extension set=` | non-master set `IsExtension` |
| `finished winner=` | first true from `IsFinishedGame` |
| `room_state=7/8 ... last_hook=` | time up / result seen |
| `reset match end (published or room state) phase= winner= last_hook=` | core reset |
| `end hook=N` | first call of end hook N after state >= 7 |
| `skipped player with dead native pointer` | once per battle |

`phase` 0 normal, 1 overtime, 2 done. `winner` 0 none, 1 blue, 2 red, 3 draw. `last_hook` is 39-43 (0 = none yet).

**After a crash:** save the whole buffer (`adb logcat -d -v time`, and `adb logcat -b crash -d`) before reopening the game.
Read the last `koth ` line before `Fatal signal`: no `reset match end` means the battle was still live; a trailing
`end hook=N` names the last end hook entered; `dead native pointer` means teardown was already under way. A missing line
proves nothing: state 7/8 lines appear only if `UpdateState` still runs then.

### 15.2 Diagnostic build

- `KF_KOTH_DIAG=1 scripts/build-kfpatch.sh` (independent of `KF_DIAG`; none of the measuring code is in a release build).
  Optional: `KF_KOTH_CENTRE=x,z[,x2,z2]` moves the zones, `KF_KOTH_HALO_FORCE=x,y,z` forces the halo scale.
- Runtime override, read at battle start from `/data/data/world.global.fenix/files/koth_diag.txt`: lines `force=x,y,z`,
  `centre=x,z[,x2,z2]`, `permille=1..1000`.
- KFDIAG: 120xx and 1210x state (table in `koth-phase2.md`), 12200 slowdown per player, 12300-12305 halo (12305 = duplicate
  halos), 12400 projected circles, 12500 speed samples, 12600-12602 overrides.
- `scripts/re/koth_speed_read.py LOGCAT`: steady speeds and transition times. Its target speed is the median of the next
  segment, so turns or stops after a crossing distort the time; the figures above use the nominal target on raw samples.
- `scripts/re/koth_halo_overlay.py LOGCAT SCREENSHOT [--edge x,y ...]`: draws the logged circles and solves radii
  (needs Pillow).
- Screenshots (local, `.local/run/koth-phase3/r2/`): `flag-goal.png` (before), `koth-off.png` (6 m), `three1-ov.png`
  (3 m), `six1-ov.png` (6 m), `fifteen1-ov.png` (15 m).

- libkfpatch load failure (fixed): `KF_KOTH_DIAG=1` builds from `efd86e9` to the fix `44bb230` failed with `dlopen failed:
  cannot locate symbol "hypotf"`; the build now links `-lm` with `-Wl,--no-undefined`.

### 15.3 Crashes and stability

**After a crash in a live session, look first for** `KFPATCH unity release guard: rejected old block` lines just before it
(the log caps them at 8 per process, so 8 means 8 or more), then the `koth ` trail and `end hook=N` of 15.1.

**Stability counts**

- With the **phase 2** hooks (643eb7b): 5 cold starts OK of 5, 5 match ends OK of 5.
- Without KotH hooks: 0 runs, because the emulator lock was held by another session. The 10+10 target per build was
  **NOT** reached.
- No repeated stability batch was run on the **phase 4** build; its only runs are the 4 functional matches, with no crash.
- **This shows nothing about whether the crashes are fixed.**
- Rerun: `scripts/README.txt` in `.local/run/koth-phase4/stability/` of the main checkout (local, untracked):
  `batch.sh koth-phase4 1 5` and `batch.sh nokoth 1 5`.

**Crash A** (title load, fault address 0x78, pc RVA 0x2D3C724): an unhooked invoke stub called from Octo
`BaseDownloadRequest.<Finish>` with a delegate object pointer of 0x10. No static link to KotH; earlier memory corruption is
not excluded. **Cause unknown.**

**Crash B** (match end): the original fault address is lost. 8 `KFPATCH unity release guard: rejected old block` lines (so
8 or more) appear in the same millisecond as the abort, 2.07 s after `ResultScene`. There are zero such lines in the 5 new
hooked match ends and in the surviving non-crashing phase 2 match ends that were examined. **This is a correlation, not a
cause:** the guard is in every `KF_NATIVE` build, and it suggests (inferred) an overwritten slot or stale element. There is
no no-hook data to compare.

**Mid-battle abort, integration build** (2026-12-25, one x86_64 emulator under ndk_translation): 2 of the 6 KotH matches
started aborted about 29 s after `koth start`. Each had `unity release guard: rejected old block=0xbf80000000000000` lines
(capped at 8) 60 ms or less before the abort; the guest frames were in libunity, none in libkfpatch or libil2cpp. Nobody had
entered a zone and no speed rate had been written. The halo had been scaled once in both, as in the 4 matches that
completed. No KotH write stores -1.0f (read of the code). The one Flag Flight match on the same APK did not abort.
**Cause unknown; too few runs to tie it to KotH or to clear KotH.** Evidence:
`.local/run/koth-int/logs/match1-crash*`, `match1b*`, `match1-tombstone.txt`.

Phase 2 record (two crashes, repetitions too few to compare): `koth-phase2.md`.

## 16. In-game results

**Capture and sync** (2026-12-24, two x86_64 emulators, local server, gym bots)
- The master reads the `koth.*` rows and copies them into the room; other clients use the room copy.
- Rule ids 9 and 10 reach the battle and are set when `CreateGoalObject` runs.
- `GameManager.UpdateState` runs once per frame (about 60-63 calls/s).
- Fill 0 to 100% takes 90.0 s at the default 90000 ms; the value never decreases; a living enemy inside stops it.
- Master switch and short network drop kept progress (the takeover rule of section 8.2 replaced the one used then).
- A second battle in the same app session started at 0 (gym mode).
- Flag Flight with the final diag APK: flag, icons and markers shown, AI players pick up and score, no `Koth*` room keys.

**End rules**

| Case | Result |
|---|---|
| Win at 100% (two clients) | **PASS**, one run: winner, screens, server. Request bodies not decoded |
| Win at 180 s by higher percent (two clients) | **PASS**, one run: one request body decoded, the other not |
| Normal APK as master | **PASS**, one run, two clients |
| Draw at 240 s | **Partial**, one client: DRAW screen, body 0-0, server `Tie` |

**Integration build** (2026-12-25, one x86_64 emulator, one human and seven bots, local server, `KF_KOTH_DIAG=1` APK of
branch `claude/koth-integration`; logs and screenshots in `.local/run/koth-int/`)

| Match (log) | Room, field | Setup | Result and observations |
|---|---|---|---|
| `match1`, `match1b` | `battle-798212637`/`638` | 6 m, 700 | Aborted mid-battle (15.3); not completed |
| `flag1` | `639` | Flag Flight | Played to the end; flags and scoring shown; no `koth ` or 12xxx lines. Two `NullReferenceException` lines, origin not examined |
| `match1c` | `640`, 301 | 6 m, 700 | DRAW at 240 s through overtime, 0-0 progress; one halo per team (x1.801), no 12305 |
| `match2` (same app session as `match1c`) | `641`, 101 | 6 m, 700 | Started at 0, no old winner, no `reset match end` at start; rate 1000 at start; DRAW at 240 s |
| `match3koth` | `battle-798215592`, 101 | 10 m, 500, diag `centre=` on the spawn | Own team (red) won at 180 s with 69021 ms against 72 ms, character inside at the end; rate halved inside (1000 to 500, 1200 to 600, 400 to 200), unchanged while dead, back after respawn; halo x3.003 |
| `match4koth` (same app session) | `battle-798215593`, 101 | 10 m, 500, no override | After a battle with progress: started at 0, no old winner, rate 1000 outside; DRAW at 240 s |

Every battle got a new room name, so the reused-room handling was **not** exercised. `match3koth` zones were moved by the
diag override, so halo and zone did not coincide there. Test setup note: the client only reached the game server when
Photon advertised its default ports; a second local stack needed those `external_address` values and a guest DNAT.

## 17. Product decisions

| Topic | Decision |
|---|---|
| Zone position | Each team's own flag goal (`FieldData+0x50` blue, `+0x5C` red), XZ distance |
| Tie at 180 s | Equal displayed integer percent starts overtime; otherwise the higher percent wins. Overtime ends on a 1% lead, at most 60 s |
| HUD sides | Own team left, enemy right, real team colours |
| Radius | 5..10 m, default 6 m; tuned from the balance page |
| Slowdown | Variable, tuned from the balance page; default 0.70 and range 0.30..1.00 are a proposal awaiting confirmation |
| Force-move skills | Not slowed |
| Both teams at 100% in the same tick | Draw (0-0) |
| Filling and blocking | Own zone only; any living enemy blocks; allies do not stack; percent never decreases; dead players ignored |
| Slowdown target | Both teams |
| Halo | Only the halo is enlarged, its edge matching the zone radius; goal model unchanged |
| Bar states | Idle, capturing, contested, complete |

Bots were added later as a requested phase (`koth-bot-targeting.md`). Open: whether a draw should break the win streak (it does now); a height band for the
zones (none today).

**Release gate:** do not publish a client with these changes before the gate in `AGENTS.md` is met: the exact signed APK
intended for publication completes startup, login, matchmaking and an actual battle against the live VPS, with its SHA-256,
signing certificate and build flags recorded. Emulator results against a local server do not satisfy it.

## 18. What to check in KotH once mid-battle reconnect is fixed

Play each with the zones partly filled, on a master and on a non-master, in regular time and in overtime.

| Check | Expected |
|---|---|
| Percent, phase, winner after rejoin | Equal to the other clients; `start ... from_room=1`; nothing restarts from 0 |
| Rejoined former master | Stays a reader; no `takeover`, no config rewrite, `KothSeq` not reset |
| Config | Same radius and speed as before the cut, even if the balance page changed meanwhile |
| Halos | One per team at the room radius; no KFDIAG 12305 |
| Flags | 3D flag, minimap icon and marker stay hidden |
| Slowdown | Applies again inside a zone; none outside |
| Overtime | `extension set=1` on the rejoined non-master |
| Match ends while cut off | On return the client shows the published result and no slowdown remains |
| `CreateGoalObject` on rejoin | Whether it runs again (`reset match start` in the log); state must reseed from the room |

## 19. NO VERIFICADO

Consolidated, deduplicated list of every unverified item from `koth.md`, `koth-5.md`, `koth-identity.md`, and `koth-bot-targeting.md`. Keep every phone's logcat when testing. Nothing here may be treated as working.

### Release gate, server, and artifacts

| Case | Details / steps | Look for |
|---|---|---|
| Live-VPS release gate for the KotH APK | Before raising min client version or enabling `KF_KOTH_ENABLED`, run startup, login, matchmaking, and a real battle against the live VPS on the exact signed `KF_NATIVE=1` APK | SHA-256, signer cert, build flags recorded (`AGENTS.md`) |
| Published artifact hash / stale catalog note | `config/resources/catalog.json` still carries a "live-VPS gate pending" note vs `release-gate-2.11.807.md`; published server APK not downloaded/re-hashed | Matching SHA-256 and updated note |
| Real `/battle/result` body capture | Capture a live client `/battle/result` request for rule 9 and rule 10 | `teamScoreList` 1-0, 0-1, 0-0 (never percentages) |
| Real 90 s capture timing end-to-end | If accelerated `capture_ms` values are used during testing, run a full match with the default `capture_ms=90000` on the release APK | Full 0→100% fill matches 90 s |
| Ranked points and streak | Play ranked (rule 10) to a win, a loss, and a draw | Points and streak before/after; decoded `/battle/result` |
| `Harness__KothRankMinClientVersion` end-to-end | Set env var to KotH APK version and check `/home/index` on both old and new clients | `battleRuleType 10` sent only to clients ≥ min version |
| Manual `docker compose up -d --force-recreate` on VPS | Run the documented compose command from `../koth-contract.md` | API log shows `King of the Hill enabled` |
| iOS port and catalog tests | Android-only (`BuildTarget 13` bundles + `libil2cpp.so` RVAs); 2 `IosResourceCatalogTests` fail locally if `.local/Fenix-2.11.807.apk` is missing | Not ported; no iOS players |

### Crashes and stability

| Case | Details / steps | Look for |
|---|---|---|
| Mid-battle abort (~29 s into KotH, 15.3) | Repeat KotH and Flag Flight matches in equal numbers, without diag, on an arm64 device | Abort counts per mode, `unity release guard` lines, tombstone |
| Stage 2 HUD release crash (`libunity+0x2b9f24`) | `SIGABRT` in `UnityMain` ~3.5 s after 3rd consecutive KotH match (`Fenix-koth5-release.apk`); repeat 2+ processes of 4+ KotH matches with HUD vs `KF_KOTHHUD_OFF=1` | Crash and `rejected old block` counts |
| Stability vs no-KotH-hooks baseline | 10 + 10 cold starts and match ends per build (crash A title load `0x78`, crash B match end abort; 2026-12-25: 2 aborts in 6 KotH, 0 in 1 Flag) | Comparable crash counts |
| Stage 1 "Communication Error" (`gr_00702_03.unity3d`) | Did not reproduce in stage 2; never compared against a non-KotH APK/catalog | 200 vs repeated fetch |
| `GetPlayers` / `GetFootPosition` on torn-down objects | Repeatedly end and leave matches | No crash; `dead native pointer` line |

### Gameplay, sync, slowdown, and halo

| Case | Details / steps | Look for |
|---|---|---|
| Slowdown edge and remote halo agreement | Fly slowly across the ring of a zone, on master and non-master | `12200` changes at ring edge |
| Two battles in one Photon room & reused `RoomState` | Play two in a row with different `koth.*` values (2026-12-25: every battle got a new room) | Second starts at 0 with new radius/speed; no `reset match end` at start |
| Whether any path reuses a room | Custom-battle rematch; log room name (custom battles are never KotH) | Two battles with one room name |
| Speed restored at match end | Stand inside a zone as the match finishes, on master and non-master | Normal speed, no further slow lines (restoration not directly observed) |
| Slowdown and halo after master handover | Force-close master, then enter a zone | Same radius and speed on new master |
| Halo and zone at 5 m and 10 m on all fields | Set `radius_cm` 500 and 1000 (measured only at 3, 6, 15 m on field 901; at 10 m scale x3.003 logged, edges not compared) | Ring edge matches slowdown edge on all fields |
| Halo shape and layers that grow | Screenshots from several angles | No unwanted layer growth |
| Overtime win by lead | Keep both percents equal until 180 s, then only one team fills | `published overtime` near 180000, `published done` before 240000; both screens agree |
| Master lost while filling | Force-close `role=authority`, wait ~35 s | `takeover gap=... credit=` matches gap; percent does not drop |
| Master lost across 180 s | Force-close master at ~160 s with one team ahead; overtake after 180 s | Winner must be the team ahead **at 180 s** |
| Master lost in overtime | Reach overtime, force-close master | `master switched overtime=1`, `takeover`, no crash |
| Master lost after DONE | Force-close master as soon as finish shows | One `published done` winner; new master reaches `room_state=7/8`; no second winner |
| Rejoin after app restart | Force-close non-master mid-match, in overtime, and in Flag Flight control | Rejoin offered? `start ... from_room=1`, zones/halos, `ms`/`seq`, `extension set=1` |
| In-battle reconnect & duplicate halos (**FAILED**) | Reconnect throws `KeyNotFoundException` in `CreateItemAsync`; compare Flag / PR #101 / current build | Cache size, `ItemCountMax`, `_itemInfos` count; after working rejoin check `12305` |
| Dead player in zone | (a) Ally dies while filling; (b) enemy dies inside zone | (a) Filling stops; (b) filling resumes |
| Flag regression and overtime | Play Flag Flight to goal win, native overtime, master kill in overtime, and human pickup/scoring | No `koth ` lines; flags/score/timer unchanged |
| Steady speed for team 2 | 15 m speed route on team 2 with `koth_speed_read.py` | Matches team 1 ratios |
| `NPCGuardian` not slowed, no crash | Summon guardian inside a zone | Speed unchanged, no crash |
| `SpeedRate` comparison in Flag battle | Flag battle on diag build (no `12200` seen in 1 match; speeds not compared) | Speeds unchanged |
| Remote view smoothness | Record other client through entries/exits at 10 Hz (only 1 pass at 1 Hz seen) | No jumps or rubber-banding |
| Progress value from normal-APK master | Enter first with normal APK, join with diag APK, enter zone | `v=12100 ... ms=` on diag client |
| Initial flag spawn & `CanGettingItem` consumers | Probe at match start | No flag interaction |
| Photon ordering of one sender's property writes | Two clients | Winner arrives before `RoomState` 7 |
| `_isPause` meaning and `UpdateState` while paused | Pause/background master | No filling while paused |

### HUD, identity, and UI (`koth-5.md`, `koth-identity.md`)

| Case | Details / steps | Look for |
|---|---|---|
| Rev 47 bundles downloaded on fresh existing client | `koth_ui.unity3d` (115 KiB, tag `common`) + 3 identity bundles; not tested on fresh device/emulator cache | Bundles download cleanly; sprites non-null |
| `LoadManager.LoadSprite` asset-name mapping | Unused by stage 1/2 (they load directly from the bundle); unconfirmed if `LoadSprite` resolves a path or missing sprite | Sprite resolution / CDN request |
| HUD score 0 to 1 transition | Watch score bar at KotH finish | Whether any goal animation plays when winner score becomes 1 |
| Overtime HUD on release client | Reach overtime on release client (only seen on diag build before) | "Sudden Death" / `OVERTIME m:ss`; note frozen digits |
| HUD side for spectator and replay | Open both | Which team is on the left |
| Disguise/confusion flag remnants | Trigger enemy confusion/disguise effect in KotH (not re-seen after stage 2 hiding pass) | No flag icons reappear |
| `ResultFlagFlightScoreView` transition banner & result table flags | Out of battle HUD scope; not modified | Known visual remnant |
| Invite window (`InviteListCellView.SetData`) | Hardcoded 3 fixed rank slots (types 1–3) | No KotH slot |
| Profile and friend screens | Hardcoded 3 fixed rank cards | 4th card needs prefab/UI work |
| Rank-up pending state in memory | Close app before returning to Home after a rank-up | Pending popup is lost |
| `TeamType` and bot `UserId` assumptions | `TeamType` in `PlayerBattleInfo` vs battle team ids; bot `UserId`s identical on every client | Verify in multi-client battle |
| Gained / blocked stat working definition | User confirmation pending on split definition (`koth-identity.md`) | Confirm formula |
| MVP and replay | Finish a win, open MVP screen, play replay | Winning team MVP shown; replay matches without crash |
| Custom-match mapping and banner for rule ids 9/10 | Open custom match and lobby | Correct card and banner |

### Bots (`koth-bot-targeting.md`)

| Case | Details / steps | Look for |
|---|---|---|
| Bots with real players (multi-human) | Tested on 1 emulator (1 human + 7 bots); not tested with multiple humans | Target selection, movement, stalls |
| Outside-zone bot stalls | Two stalls (20 s fight, 9 s block) in first fixed match lacked state data | Cause unconfirmed |
| Bots' actual slowed speed | Master keeps bot inside zone; check `12500 who=B` (`12709` `get_SpeedRate` returned `0` in all samples) | Actual slow applied to bots |
| `GetKickerAIParameterMaster` RVA discrepancy | `0x13C34FC` in `koth-bot-targeting.md` vs `0x13C3260` in `ai-role-native-semantics.md` | Reconcile dump/binary RVAs |
| Internal AI/goal unknowns | Goal `y` vs zone floor on all fields; `AutoMoveGoalDistance` hiding small moves; Attack engine scoring formula; AI state surviving master switch beyond re-adoption (`12705`); departed player character staying idle | Verify if stalls or mis-targeting recur |
