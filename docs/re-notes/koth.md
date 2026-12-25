# King of the Hill (KotH) mode: phase 0 research (2026-12-24, static only)

**Scope:** feasibility of a KotH mode on top of the flag rule (`BattleRuleType` 2), client 2.11.807 plus libkfpatch.

**Sections 1-11 are static analysis (disassembly, IL2CPP dump, asset typetrees, repo source). What phase 2 later proved
or disproved on emulators is in section 12; the phase 4 implementation and the phase 3 results are in the two
sections numbered 13. Those sections win where they differ from 1-11. Sections 3, 6 and 9 carry the corrections found by
the phase 4 static pass.**

Tags: **VERIFIED** (checked at an RVA, path or value), **INFERRED** (reasoned, not observed), **UNKNOWN** (not established). RVAs are for arm64 `libil2cpp.so` 2.11.0. Names come from the IL2CPP dump, which has no recorded source hash (call targets agree with the binary at the sites checked). Call-site lists come from direct `b`/`bl` scans, so `blr`/delegate callers can be missing.

## Mode rules (CONFIRMED by the user)

- Each team fills **only its own zone**, at its own flag goal. Nobody captures the rival zone. 100% takes `capture_ms` of filling (default 90 s, 1.111 %/s).
- **Any living enemy inside a zone blocks filling**, even a single one. More allies do not speed it up. The percent never decreases. Dead players do not count.
- **The zone slows both teams**; the factor is tuned from the balance page.
- **Only the halo is enlarged.** The goal model keeps its size; the halo edge matches the real zone radius.
- First to 100% wins, otherwise the higher percent at time-up. A tie goes to overtime until a 1% lead, at most 60 s, else draw.
- Progress bars have the states **idle, capturing, contested, complete**.

## 1. Recommendation: ADJUST (not a plain "go")

No blocker was found by static analysis. Product decisions taken by the user on 2026-12-24 are listed in section 11. The plan should be adjusted, and a short emulator spike should run before phase 1, because:

- Question 2 is still partly open: it is not proven that scaling the goal effect visibly enlarges the halo, and its current radius is unknown. (Settled in section 13.)
- Loading a new sprite bundle is unproven.
- Bot behaviour with a KotH objective is unproven.

### Spike (before phase 1)

| # | Test | Pass | Fail | Fallback |
|---|---|---|---|---|
| S1 | Flag match; set the goal effect `localScale` to (2,1,2); screenshot at scale 1 and 2 | The ring visibly grows about 2x in the horizontal plane; r0 (outer radius at scale 1) measured against the 7.5 m goal disc | No visible change, wrong layers grow, or r0 not measurable | Edit the `ef_cm_026.vfxb` unit scales (bundle revision bump, also iOS), or draw a separate ring at the zone radius; the goal model keeps its size |
| S2 | Add `Translation` row `koth.test` through the master override; read it from native with `LocalizeManager.GetText` | Native reads the served string | Empty string or `"-="` | The safety defaults of section 5, built in, for v1 (balance changes then need a `libkfpatch` rebuild) or another served master |
| S3 | Add an extra `BattleRule` row (type 2) plus schedule rows; open the lobby | The card shows, matchmaking uses the new id, the id reads back in battle | No card, crash or wrong id | Reuse an existing rule slot (custom match or ranked rotation) for the first release |
| S4 | Ship one new sprite bundle and request one deliberately missing path via `LoadSprite` in battle, with probes; repeat with a fresh cache | Sprite arrives non-null; CDN request seen on fresh cache | No callback or null sprite | Clone an existing `white_dot_in_game` filled gauge and tint it (no asset change) |
| S5 | One wrapper hook (call original, then work) on `UpdateConditionParameter`, scaling `SpeedRate` | No crash across a full match; flight and dash are visibly slower | Crash or no effect | Entry hook on `PlayerParameter.GetSpeed(float,int)` 0x1755F38 (typed float stub; watch the double-slow risk, section 3 Q4) |
| S6 | Bot match; log the player list size and states | All 8 characters listed, bots included | Bots missing | Count presence from the pool (`_teamPlayers`) or another source; bots do not capture in v1 |

## 2. Artifacts and hashes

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

## 3. The ten questions

### Q1. What is the flag goal at runtime?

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
- UNKNOWN: goal objects seen in a live match (test: screenshot at the blue centre).

### Q2. Can only the halo be enlarged?

- VERIFIED: the halo candidate is a separate effect, `effect/cm/ef_cm_026/ef_cm_026` (`EffectPath[24]`), spawned without a model parent by `FieldManager.CreateGoalEffect` 0x17B71EC, with triggers `flag_goal_blue` / `flag_goal_red`. The model is a separate 0.17 m flat disc of radius 3.75.
- INFERRED (strong): this effect is what the player sees as the halo.
- VERIFIED: the SPFX instance uses `localToWorldMatrix` including scale, and the native plugin stores the full 3x3 without normalising.
- Phase 3 (section 13): the halo does follow that scale and its visible radius r0 is 3.33 m. Still UNKNOWN: the shape (no hemisphere verified).
- With r0 measured, `localScale = (radius/r0, 1, radius/r0)` (template scale is 1), where `radius` is the room-copied KotH radius (section 5). This scales **all layers** of the effect. Both effects already sit at the zone centres, so no move is needed.
- The instance is not stored in `FieldManager`; after creation it is only in `EffectManager._effects` (+0x30, `EffectInfo+0x10`). See section 6 for how to reach it.
- Settled in phase 3 (section 13).

### Q3. Battle end, overtime, winner

- VERIFIED: `GameManager.UpdateState` 0x156E8E0 is called every frame on **every** client, but its body is master-only. In `RoomState` 6 it runs `CheckRemainTime` 0x156EC74 every frame: `IsExtensionCheck` (when remaining <= 0), then `IsFinishedGame` (every frame), then `RoomEndTime` and `RoomState` 7. In state 7 the master calls `BattleEnd`, which writes the result and `RoomState` 8. Non-masters react in `CallbackRoomPropertiesUpdate` 0x1574BA4: 7 -> `Timeup` (reads no score), 8 -> `ChangeResultScene`, 9 -> network error.
- VERIFIED: base time is a code immediate, 180 s (`get_GameRemainingTime` 0x156DF10); the master column `battleTimeSecond` is not read there. Native flag overtime ends at elapsed 270 s (0x15F3794), so **native overtime is 90 s**. The only other rule user of the literal 270.0 is `BallShoot.IsFinishedExtension`; hook the function, do not patch the constant.
- VERIFIED: `common.suddenDeath` is only a localisation key (label text), not a setting.
- VERIFIED: `IsFinishedGame` for flag, with `+0x11 == 0`, ends on time up **or** score > 2; with `+0x11 != 0` it tests `IsExtension` time up or `IsFinishedExtension`. `CalcResult` 0x15F3840 passes the team score as an index into an `int[4]`, so **a team score of 4 or more throws**. Percent must not be stored as the team score.
- VERIFIED: in `CalcResult` unequal scores decide. Equal scores compare the integer `GetTeamMinRemainingDistance` 0x15F41B8 (less wins); only equal distances give the client `Draw` (the server calls it `Tie`).
- VERIFIED: the winner is client-reported to the server (`teamScoreList`); equal scores give `Tie`.
- VERIFIED: `GameManager+0x61` is written only by `ApplicationPause` and blocks the master path.
- UNKNOWN: result-screen `TeamScore`/`UserScore`/MVP sources.
- Design in sections 4 and 5. Test: tie at 180 s, lead in overtime, master leaving at about 179 s and during overtime.

### Q4. Slowdown in the zone

- VERIFIED: `ConditionActionController.UpdateConditionParameter` 0x17BF820 rebuilds `SpeedRate` (float at `[[this+0x10]+0x18]`) from 1.0 on every call, on both owned and remote paths. A multiply after it does not accumulate and needs no restore. Owner is `[this+0x30]` (also used by `NPCGuardian`; filter for `PlayerCharacter`). The multiplier is the room-copied speed factor (section 5), applied inside a zone of the room-copied radius.
- VERIFIED: every `GetSpeed` with flag 4 applies it (flight, dash, acceleration, landing, skill end). **Force-move skill movement (flags = 1) does not**, so those are not slowed. **DECIDED (user):** accepted.
- VERIFIED: positions replicate from the owner, so slowing on the owner is what others see (INFERRED end to end).
- Phase 3 (section 13): about 59-60 calls per second per character, and velocity does not change at once (about 1 s ramp at 700 permille). Still UNKNOWN: the bots' actual speed.
- Fallback if the wrapper fails: entry hook on `GetSpeed(float,int)` 0x1755F38. It would also see force-move calls (not required), needs a float-typed stub and risks a double slow through `AutoMove`, which stores a `GetSpeed` result and feeds it back.

### Q5. Who is inside the zone

- VERIFIED: `ObjectManager.GetPlayers` 0x1400348 is static and returns the live `List<PlayerCharacter>` (`_items +0x10`, `_size +0x18`). `get_Instance` creates the singleton if missing: call only in battle.
- VERIFIED: position `GetFootPosition` 0x13C6EF0 (returns a Vector3); team `get_TeamType` 0x13C61F8 (absolute, Blue 0 / Red 1).
- VERIFIED: alive = `*(this+0x1C8) != 0 && !IsCurrentState(9) && !IsCurrentState(10) && !IsDead()` (`IsDead` returns true with a null parameter object).
- VERIFIED: bots are created through the same `SendAddPlayer` path, by the master. UNKNOWN: runtime membership of bots in the list (spike S6).
- VERIFIED field limits (maxY): 101 = 33, 301 = 46.63, 401 = 39, 601 = 35, 701 = 40, 901 = 40; upward movement is capped there.
- **DECIDED (user):** XZ distance to the zone centre, within the room-copied radius. INFERRED recommendation: an optional height band, unlimited by default.

### Q6. Synchronisation

- VERIFIED: `PhotonUtil.SetRoomProperties` 0x18E16BC writes with no expected values (no CAS) and merges into the local cache immediately; the server stores then broadcasts; late joiners get all room properties; unknown keys are ignored by the 13 game handlers traced.
- VERIFIED: the client supports CAS, but with expected values it does not merge locally and the server broadcasts to others by default, so CAS is not used in v1.
- VERIFIED: master switch is `GameManager.CallbackMasterClientSwitched` 0x1574414, which calls the rule's `OnChangeMasterClient` (flag: 0x15F49BC). No server check stops a non-master write.
- VERIFIED: room properties are filled before the game resumes on the join/rejoin paths checked. The end states are handled by `CallbackRoomPropertiesUpdate` (7, 8, 9; see Q3).
- UNKNOWN: whether battle start (`BeginAsync`, which creates the goal objects) runs again after an app-restart rejoin. The in-process reconnect path does not run it; in 807 the other reconnect branch inside `BeginAsync` is skipped by our patch and unreachable.
- Design in section 5.

### Q7. Activation and configuration

- VERIFIED rule id origin: the lobby pick (`BattleRule` row id) is set at 0x1440B0C, sent in entry/start/team-create requests, packed by the host into room `RoomBattleRuleInfo` and unpacked by everyone. KotH can be a new rule id with `battleRuleType` 2.
- VERIFIED: mid-battle read: `ColorfulManager.get_Archive` 0x31DC818 (static, no arguments; loads the `.got` slot 0x44609C0, dereferences to the class, then `+0xB8` statics, `+0x10`) -> `ArchiveData+0x230` -> `BattleRuleInfo`. `battleRuleType` is at `+0x18` (VERIFIED); `battleRuleId` at `+0x14` comes from the dump (INFERRED). Calling `get_Archive()` and null-checking is simpler than walking the slot.
- VERIFIED: the server only ever sends types it serves; an unknown type value gives no rule controller, so the type must stay 2.
- VERIFIED: regular schedule rows are in `config/masters_regular_match_battle_schedule.json`; ranked rotation is generated in code (`RankedModeRotation.cs`, rules 7, 8, 4); `BattleRuleField` rows are generated in `DemoSessionApi.cs:281-282`.
- VERIFIED: there is no settings master for free parameters. `LocalizeManager.GetText(string)` 0x17900A0 reads the served `Translation` master, which the balance tool already edits. This is the proposed config channel (spike S2).
- UNKNOWN: how the downloaded rows reach that master object, how the custom-match UI resolves a type to an id, whether a banner exists for a new id (`banner/battlerule/banner_battle_rule_<id>`), how many cards the lobby shows.

### Q8. HUD

See section 8.

### Q9. Hooking constraints (libkfpatch)

- VERIFIED: production trampoline is **one 4-byte `b`** to a fail-safe veneer (`scripts/re/kfpatch_veneer.py`); the 12-byte form is legacy, used by proof/diag only. `AGENTS.md` section 3 still says 12 bytes and is stale, as is part of `docs/re-notes/kfpatch-design.md`.
- VERIFIED: a C entry hook can call the original and continue (post-hook). Production example: `hook_settime` in `src/native/kfpatch/hooks_pinghud.c:261-295`; also `hooks_pinghud_opt.c:131-136`. The stub runs the displaced instruction and jumps to entry+4; `ret` comes back into the hook.
- VERIFIED: the displaced instruction must be position independent. Existing stubs are `int64` x8 only: **float or vector arguments and returns need typed stubs**.
- VERIFIED: a plain C hook in the **middle** of a function is unsafe (it would clobber caller-saved registers, and the stub runs on the wrong stack frame). Use entry wrappers; a mid-function hook would first need an assembly thunk that saves and restores all registers, `NZCV` and `sp` (not built).
- VERIFIED capacity (phase 0 count, before any KotH hook): 128 slots, 13 used by il2cpp in release; veneer space about 0x8C4 bytes free in the host body `PlayerCharacter.UpdateLookTarget` (24 bytes per C veneer). Current KotH slots and veneers are in sections 12 and 13; the patcher now rejects duplicated slots.
- VERIFIED: no existing hook is per-frame. Hooks must not be boot-time.

### Q10. Versions and server

- Artifacts: section 2. VERIFIED: all hook and call targets were re-checked against 807 (section 6).
- VERIFIED server (`src/KickFlight.BootstrapApi/`): `/battle/result` takes `teamScoreList` from the client; 1-0 = Win, 0-1 = Loss, 0-0 = `Tie` (rank unchanged, but the streak is broken); no consensus between players; no rule requires a score of 3. Rule type must stay 1-3 for ranked and badge stats.
- With KotH the server receives only 1-0, 0-1 or 0-0, **never the percentages**; replays show the same.
- UNKNOWN: a captured real `/battle/result` body (test: capture one and check `teamScoreList`).

## 4. End rules (to implement exactly)

`C` = room-copied `capture_ms` (default 90000). `L` = room-copied `lead_percent` (default 1). `O` = room-copied `overtime_max_ms` (default 60000). Progress `a` (blue), `b` (red) is kept in milliseconds of filling and never decreases.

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

**Implementation shape (design, untested)**
- The master stores `phase` (Normal, Overtime, Done) and `winner` (Blue, Red, none) in room properties, **once each**.
- One idempotent `decide()` shared by both rule hooks, so call order does not matter; only the master writes.
- `IsExtensionCheck`: true if the stored phase is Overtime, or it is Normal and `pct(blue) == pct(red)` (store Overtime first). Keep the once-guard `+0x10`; do **not** set `+0x11` or call `SetExtensionInfo` (flag-object dereferences).
- `IsFinishedGame`: true when phase is Done. Non-masters only read.
- The team score exposed to the game (`GetRoomTotalPlayerScore`) is only **0 or 1**: `winner == team`. It shows 0-0 until the match is decided.
- `GetExtensionRemainingTime`: `max(0, ceil(180 + O/1000 - elapsed))`; at the default this is a 60 s window from elapsed 180 to 240.
- `GetTeamMinRemainingDistance`: constant, so 0-0 is a draw.
- INFERRED: Photon delivers one sender's property updates in order, so others see `winner` before `RoomState` 7.

## 5. Synchronisation design (not verified behaviour)

- **Authority:** the master, using the same gate as `UpdateState` (`IsRoomLocalPlayerMaster` 0x156EC24).
- **Storage:** boxed `int32` values in **one** `Hashtable` per write (one atomic operation). No byte array, no CAS.

| Key | Content |
|---|---|
| `KothCfg...` (CaptureMs, RadiusCm, SpeedPm, LeadPct, OtMaxMs) | Config copied by the master at match start |
| `KothSeq` | Monotonic sequence; readers drop lower values |
| `KothState` | Per zone: living owner inside, living enemy inside; phase, winner |
| `KothTs` | Server timestamp (ms) of the sample |
| `KothBlueMs`, `KothRedMs` | Progress |

- **Cadence:** write at once on every transition (zone occupancy, overtime, finish) plus a heartbeat every 500-1000 ms while progress moves. Far below the server limit of 1500 messages/s.
- **Readers:** extrapolate `progress = sample + rate * max(0, now - ts)` with `int32` subtraction, clamp to the cap; never declare a winner from extrapolation. The shown percent is kept monotonic (never lower than already displayed), since the rule is that it never decreases.
- **Takeover:** superseded by section 13: the new master continues from its own observed simulation with `seq + 1`. A new master that finds phase Done must still move the room to state 7.
- **Rejoin:** values come back with the room properties; the client reads them on each use. The zone visuals depend on the UNKNOWN in Q6 (app restart).
- **Remaining risk:** there is no CAS and no server-side master check, so a late write from the old master can overwrite the server's copy. Readers reject it by `seq`, but a player joining afterwards would receive the stale copy until the next heartbeat.

**Config channel:** `Translation` keys with integer text. Peers may hold different master versions (the server builds masters at boot; clients refresh at launch), so the master copies the five values into the room and everyone, including a new master and rejoiners, uses the room copy. **A balance change needs a game-server restart and a client relaunch.**

**DECIDED (user):** zone radius and slowdown are variable and tuned from the balance page; there is no fixed product value. The room-copied radius is the single runtime source for capture, slowdown area and halo scale (`radius / r0`, r0 = 3.33 m, section 13).

The keys, defaults and ranges below are a **PROPOSAL, not decided by the user**:

| Translation key | Default (PROPOSAL) | Range (PROPOSAL) | Note |
|---|---|---|---|
| `koth.capture_ms` | 90000 | 10000..150000 | `C`: filling time for 100% |
| `koth.radius_cm` | 600 (6.0 m) | 300..1500 | Capture, slowdown area and halo |
| `koth.speed_permille` | 700 (speed factor 0.70) | 300..1000 | `SpeedRate` multiplier inside a zone; 1000 = no slowdown |
| `koth.lead_percent` | 1 | 1..10 | `L`: overtime lead in percent of `C` |
| `koth.overtime_max_ms` | 60000 | 0..180000 | `O`: counted from 180 s; the confirmed rule is 60 s |

A missing, empty or non-numeric value falls back to these safety defaults (so a missing speed key still gives factor 0.70); out-of-range values are clamped.

## 6. Proposed hooks

All through libkfpatch (one `b` at the site). **Entry** = the C hook replaces the function in KotH and calls the original in every other mode. **Wrapper** = calls the original first, then does extra work. **Merge** = add code to an existing hook. Status 807: "same" means the whole function is identical to pristine. Every rule-controller hook must pass through when the battle is not KotH (rule type 2 is shared with flag).

| RVA | Method | Kind | Purpose | 807 | Risk |
|---|---|---|---|---|---|
| 0x17BF820 | `ConditionActionController.UpdateConditionParameter` | wrapper | Multiply `[[this+0x10]+0x18]` (SpeedRate) by the speed factor if the owner `[this+0x30]` is a player (either team) inside a zone | same | About 59-60 calls/s (section 13); NPC owners are filtered |
| 0x17B71EC | `FieldManager.CreateGoalEffect` | wrapper | Find the two effect-24 instances and scale them to `radius / r0` (positions already correct) | same | Instance lookup works (section 13) |
| 0x17B6BD8 | `FieldManager.CreateGoalObject` | wrapper | Capture `FieldManager` (zone centres); the goal models are left unchanged | same | Do not cache `this` across battles |
| 0x1612BA8 | `TeamScorePresenter.Initialize` | wrapper | View = `*(*(this+0x28)+0x20)`; hide `_scoreRoot`, add the HUD | same | Shared by all rules; filter |
| 0x156E8E0 | `GameManager.UpdateState` | wrapper | Progress tick (master only), HUD update (all clients) | same | Runs on every client; check master in the hook |
| 0x15F2BBC | `FlagFlightRuleController.IsFinishedGame` | entry | KotH end rule | same | Replaces base time-up and the `+0x11` branch for KotH (intended); other rules call the original |
| 0x15F2D74 | `FlagFlightRuleController.IsExtensionCheck` | entry | Overtime on tie | same | VERIFIED: `GameUpdate` 0x15F2924 returns if `+0x11 == 0` or `+0x18`/`+0x20` is null |
| 0x15F3794 | `FlagFlightRuleController.GetExtensionRemainingTime` | entry | `ceil(180 + O/1000 - elapsed)` | same | none found |
| 0x18E2930 | `PhotonUtil.GetRoomTotalPlayerScore` (static) | entry | Return winner bit 0/1 | same | 31 `bl` sites, pure read; HUD shows 0-0 until decided |
| 0x15F41B8 | `FlagFlightRuleController.GetTeamMinRemainingDistance` | entry | Constant, so 0-0 is a draw | same | `remainingDistance` sent and replayed becomes constant |
| 0x15F5588 | `FlagFlightRuleController.CanGettingItem` | entry | Flags unpickable | same | Consumer of the ownership list UNKNOWN |
| 0x15EBC94 | `Flag.SetVisible` | entry | Force `false` | same | **Superseded**: the hook is `FlagModelController.SetVisible` 0x15FAC18 (slot 32, section 12) |
| 0x15F49BC | `FlagFlightRuleController.OnChangeMasterClient` | wrapper | Authority takeover | same | The original sets `+0x11` and calls `SetExtensionInfo` by itself in overtime, which hooking after it does not block (section 13) |
| 0x1801654 | `AIFlagBattleGameHelper.CollectTargets` | wrapper | Bot zone objective (candidate) | same | Effect on bots UNKNOWN; extra scope |
| 0x161DE68 | `TimeView.SetTime` | merge | Timer-related HUD work, inside `hook_settime` | **patched** (our ping HUD, slot 26) | A second trampoline on this site is not possible; about 1 Hz |

- **Entry checks (VERIFIED):** the first instruction of every entry/wrapper target is position independent (0x1612BA8 starts with `sub sp,sp,#0x80`, 0x17BF820 with `sub sp,sp,#0x50`). For the three wrappers that replace mid-function sites (0x17BF820, 0x17B71EC, 0x1612BA8), no internal branch returns to the entry.
- **Speed fields (VERIFIED from the dump):** `ConditionActionController` `+0x10` is the `ConditionParameter` object (type `ConditionActionParameter`, `SpeedRate` float at `+0x18`), `+0x18` the variant without ability, `+0x30` `<Target>` (`CharacterBase`, the owner).
- **Budget (phase 0 estimate; actual slots are in sections 12 and 13):** 14 new C veneers x 24 bytes = 336 bytes of about 2244 free; 14 slots of 107 usable (slots 0-7 are proof/diag).
- **Arguments:** VERIFIED from the dump declarations, none of these methods takes or returns a float or vector, so the existing `int64` stub form fits. `CreateGoalEffect` ends in a tail branch (`b` `set_position`), which still returns into the wrapper.
- **Mid-function sites rejected:** 0x17BF91C, 0x17B72C8, 0x17B7378, 0x1613198 and the call sites 0x17B7358 / 0x17B741C. The entry wrappers above replace them, so no register-saving thunk is needed.
- **Effect lookup (phase 0 candidates; section 13 records the one built and tested):** `EffectManager._effects` (+0x30) is a `ModulePool<EffectInfo>` with `Spfx` at `EffectInfo+0x10` and no path field. Candidates: compare the set of active `Spfx` before and after the original call (two new entries expected); match the effect transform position with the `FieldData` goal centres; or read `SPFXInstanceBase.m_FilePath` (+0x20), if it is filled (UNKNOWN). How to obtain the `EffectManager` instance from native code still needs to be written and tested.
- **`CharacterBase.IsMine` 0x16B69BC is already patched in 807** (entry branches to our offline-ownership cave). Calling it runs that cave; do not assume pristine behaviour.

## 7. Feasibility per component

| Component | Feasibility | Basis | Main risk |
|---|---|---|---|
| Capture detection | High | Player list, foot position, team, alive state VERIFIED; zone centres are the two goals (DECIDED) | Bot membership |
| Slowdown | High for normal movement | `SpeedRate` rebuilt each call | Bot paths (force-move not slowed: accepted) |
| Halo | Medium | Separate effect with a scale path | Visible effect of scale unproven; all layers grow |
| Victory and overtime | Medium-high | Native overtime reusable; static reading of the end path | Master migration and result screen untested |
| HUD | Medium | Free rectangles and filled gauges exist | New sprite loading; layout not measured in game |
| Activation | Medium | Rule id travels end to end | Lobby card and custom-match mapping unknown |
| Balance values | Medium | Served `Translation` master | Native read unproven; restart and relaunch needed |
| Bots | Low to medium (extra scope) | `CollectTargets` candidate | Effect on scoring and movement UNKNOWN |
| Server | High | 1-0/0-1/0-0 already handled | Rule, schedule and rotation data work |

**Bots:** VERIFIED that `AIFlagBattleGameHelper.CollectTargets` 0x1801654 only adds the enemy flag if it is visible and unheld, and a bot sees only its own goal while carrying. Hidden flags therefore should drop out of targets (INFERRED). The zones are the goals: a bot objective would append a goal entry (own zone to fill; the enemy zone to block it, never to capture it) after the original call, regardless of flag holding (candidate, effect UNKNOWN). Bots are separate scope, not yet approved (section 10).

**Flags:** keep them spawned but **unpickable and hidden** (`CanGettingItem` 0x15F5588 returns false; visuals: see section 12, `Flag.SetVisible` is **not** enough), rather than suppressing the spawn, which would reach null guards.

## 8. HUD measures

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
- Follow the same rule as the member list: `MemberPresenter.Initialize` 0x170CC1C puts the own team on the left, and with `fixedLocation` swaps so that blue is on the left (VERIFIED). `TeamScorePresenter.Initialize` receives the same `fixedLocation` flag.
- Both colour variants of the fill are needed on both sides; the measures above do not change.
- UNKNOWN: which side a spectator or replay viewer sees.
- **Existing score view:** deactivate or move off-screen only its `_scoreRoot` (+0x38); keep view and presenter alive, because `OnScoreRefresh` dereferences the view. Never null the stored reference.
- **Bar states:** idle, capturing, contested, complete. Proposed mapping: complete at 100%; contested when a living enemy is inside the zone; capturing when a living owner-team member is inside and no enemy; idle otherwise. State visuals are not yet designed.
- **Cloneable bar:** member-icon HP gauge (68x14, `white_dot_in_game`, filled horizontal), no asset change.

## 9. Remaining unknowns

| Unknown | Settling test |
|---|---|
| Halo scales visibly; r0; which layers grow | Settled, section 13 |
| Height band for the zones (if any) | Play-test per field |
| HUD side for spectator and replay | Open a replay and a spectator session |
| Native read of a custom `Translation` key | Spike S2 |
| Lobby card for a new rule id; custom-match mapping; banner | Spike S3 |
| New bundle through `LoadSprite`; behaviour on a missing entry | Spike S4 |
| Wrapper hook stability; `UpdateConditionParameter` call rate | Spike S5 with a counter probe |
| Bots in the player list; bot movement slowed; bot objective | Spike S6, then a bot match |
| Wrapper hook stability; `UpdateConditionParameter` call rate | Settled, section 13 (59-60/s) |
| Bots in the player list; bot movement slowed; bot objective | List: yes (section 12). Slowed speed of bots: not measured (section 13). Objective: open |
| Call rate of `UpdateState`; `_isPause` meaning | Probe in a full match |
| Result screen, MVP and `TeamScore`/`UserScore` with 0/1 scores | Finish a win and a draw |
| Master leaves before, during and after overtime | Force-leave the master in each phase |
| Goal objects and effects after an app-restart rejoin | Kill and rejoin mid-match |
| Initial flag spawn; `CanGettingItem` consumers | Probe at match start |
| Photon ordering of one sender's property writes | Two clients, check winner before state 7 |
| Real `/battle/result` body | Capture one match |

## 10. Changes to the plan, by phase

**Before phase 1: emulator spike** (S1-S6, section 1), including the r0 measurement.

| Phase | Changes |
|---|---|
| 1. Contract, server and balance | Fix the room keys and `Translation` keys with the proposed defaults (section 5). Contract follows the mode rules above, including `capture_ms` (`C`) and `lead_percent`. Server: `BattleRule` row (type 2), schedule rows for both season groups, new id in the `BattleRuleField` generation (`DemoSessionApi.cs:281-282`), banner, server type/mode maps (`ScrambleBotCompositionSelector.cs:180-182`), `RankedModeRotation` for ranked. Balance page: radius and speed factor; a change needs a server restart and a client relaunch. The server receives 1-0, 0-1 or 0-0, never percentages |
| 2. Capture and sync | Two zones at `FieldData+0x50` / `+0x5C`, XZ distance with the room radius; each team fills only its own, any living enemy inside blocks, dead players ignored, progress never decreases. Master-authoritative room keys, takeover, rejoin. Flags unpickable and hidden |
| 3. Slowdown and halo | `UpdateConditionParameter` wrapper, slowing both teams; force-move skills are not slowed (accepted). Only the halo is scaled, to `radius / r0` (goal model unchanged); all effect layers grow (per-layer control needs a vfxb asset edit) |
| 4. Victory and overtime | Rule-controller hooks; finish at `ms >= C`, tie on `floor(ms*100/C)`, overtime lead `\|a-b\|*100 >= C*L`, overtime at most `O`, simultaneous 100% = draw; overflow-safe math |
| 5. UI | Own bar left, enemy right, real team colours, both fill variants, four bar states; hide the native `_scoreRoot` |
| 6. Integration and release | All new hooks through libkfpatch; master-switch and reconnect tests; client release gate (`AGENTS.md`); fix the stale 12-byte trampoline text separately |

**Separate scope, not yet approved: bot behaviour.** Depends on phase 2 (bots contesting the zones). Effect on scoring and movement is UNKNOWN.

## 11. Product decisions

**Decided by the user (2026-12-24)**

| Topic | Decision |
|---|---|
| Zone position | Each team's own flag goal (`FieldData+0x50` blue, `+0x5C` red), XZ distance |
| Tie at 180 s | Equal displayed integer percent starts overtime; otherwise the higher percent wins. Overtime ends on a 1% lead, at most 60 s |
| HUD sides | Own team left, enemy right, real team colours |
| Radius and slowdown | Variable, tuned from the balance page (numeric defaults in section 5 are only a proposal) |
| Force-move skills | Not slowed |
| Both teams at 100% in the same tick | Draw (0-0) |
| Filling and blocking | Own zone only; any living enemy blocks; allies do not stack; percent never decreases; dead players ignored |
| Slowdown target | Both teams |
| Halo | Only the halo is enlarged, its edge matching the zone radius; goal model unchanged |
| Bar states | Idle, capturing, contested, complete |

**Still open**

| Decision | Note |
|---|---|
| Bots | Separate scope, not yet approved |
| Draw and win streaks | A draw currently breaks the streak; confirm |
| Proposed defaults | Radius 6.0 m (3.0-15.0), speed factor 0.70 (0.30-1.00): PROPOSAL, awaiting confirmation |

## 12. Phase 2 results (2026-12-24, two x86_64 emulators, arm64 translated, local server, gym bots)

**Proven in game**
- The master reads `koth.*` `Translation` rows (spike S2) and copies them into the room; other clients use the room copy.
- A new rule id (9 casual, 10 ranked) reaches the battle; it is set when `CreateGoalObject` runs; lobby cards exist (phase 1).
- Bots are listed by `ObjectManager.GetPlayers` (spike S6, membership only; 4 v 4 seen).
- Zone centres equal the goal table in Q1 on fields 101, 301, 401, 701, 901.
- `GameManager.UpdateState` runs once per frame (about 60-63 calls/s on a 60 fps emulator).
- Fill 0 to 100% takes 90.0 s at the default 90000 ms; the value never decreases.
- Master switch and short network drop keep progress. A force-stopped master left **34.5 s** without authority
  (Luxon peer timeout). The phase 2 takeover lost almost all of that gap; phase 4 credits what the new master observed
  (section 13).

**Corrected**
- `Flag.SetVisible` 0x15EBC94 does not control the flag at spawn: `Flag.Initialize` 0x15EC018 shows the model by calling
  `FlagModelController.SetVisible` 0x15FAC18 through its vtable. That is the hooked method now.
- The minimap icon is hidden at `BindMiniMapFlagModel` b__1 0x15F9928, the screen marker at
  `FlagPositionIconView.SetVisible` 0x15FD68C.
- The patcher now rejects duplicated slots, overlapping veneers and overlapping hook sites.
- The client clamps `overtime_max_ms` to 0..120000 (section 5 proposed 0..180000).

**Final hooks** (one `b` each, 24-byte veneers, original instruction position independent)

| Slot | RVA | Method | Veneer | Original word |
|---|---|---|---|---|
| 28 | 0x17B6BD8 | `FieldManager.CreateGoalObject` | 0x13CDB18 | `ea0f1cfc` |
| 29 | 0x156E8E0 | `GameManager.UpdateState` | 0x13CDB30 | `ff0301d1` |
| 30 | 0x15F49BC | `FlagFlightRuleController.OnChangeMasterClient` | 0x13CDB48 | `fc6fbaa9` |
| 31 | 0x15F5588 | `FlagFlightRuleController.CanGettingItem` | 0x13CDB60 | `f44fbea9` |
| 32 | 0x15FAC18 | `FlagModelController.SetVisible` | 0x13CDB78 | `f44fbea9` |
| 33 | 0x15F9928 | `BindMiniMapFlagModel` b__1 (minimap icon) | 0x13CDB90 | `f50f1df8` |
| 34 | 0x15FD68C | `FlagPositionIconView.SetVisible` | 0x13CDBA8 | `f657bda9` |

Words are in stored byte order. Slot table: `.bss` RVA 0x4982C00.

**Room keys** (boxed Int32): `KothCfgCaptureMs`, `KothCfgRadiusCm`, `KothCfgSpeedPm`, `KothCfgLeadPct`, `KothCfgOtMaxMs`,
`KothSeq`, `KothState`, `KothTs`, `KothBlueMs`, `KothRedMs`. Writes every 500 ms while progress moves.

**What later phases need** (`src/native/kfpatch/koth_api.h`)

| Phase | Needs | From |
|---|---|---|
| 3 slowdown and halo | KotH on; radius, speed factor, zone centres | Done, section 13: `kf_koth_active`, `kf_koth_zones` (cached centres, radius, speed permille) |
| 4 victory and overtime | percent, phase, winner; authority; publish a decision | `kf_koth_view` (`percent[]`, `ms[]`, `cfg`, `phase`, `winner`), `kf_koth_is_authority`, `kf_koth_set_phase`. Rule-controller hooks still to do |
| 4B | NOT ESTABLISHED: not defined in this repository | - |
| 5 HUD | monotonic percent, status per zone, phase, winner | `kf_koth_view` (`shown_percent[]`, `status[]`, `phase`, `winner`). The flag HUD bar and counters are still shown |

**Not verified:** see `koth-phase2.md`.

## 13. Phase 4: end rules, takeover, lifecycle

Code: `koth_core.c` (pure logic, host tests `scripts/test-kfpatch-core.sh`), `hooks_koth.c` (glue). Binary facts from
static analysis of the pristine `libil2cpp.so` (SHA-256 `c92a03cc...`).

### 13.1 Hooks added

One `b` each, 24-byte fail-safe veneers from 0x13CDC20 in the dead `PlayerCharacter.UpdateLookTarget` body (ends at
0x13CE3DC). 0x13CDBC0..0x13CDC20 is left free for phase 3. Slots 35-38 are unused.

| Slot | RVA | Method | Veneer | Original word | In KotH |
|---|---|---|---|---|---|
| 39 | 0x15F2BBC | `FlagFlightRuleController.IsFinishedGame` | 0x13CDC20 | `f44fbea9` | true once DONE is published |
| 40 | 0x15F2D74 | `FlagFlightRuleController.IsExtensionCheck` | 0x13CDC38 | `ff8302d1` | true only for published Overtime while `IsExtension` is false |
| 41 | 0x15F3794 | `FlagFlightRuleController.GetExtensionRemainingTime` | 0x13CDC50 | `e80f1efc` | `ceil((180000 + O - elapsed_ms) / 1000)`, 0 after the battle |
| 42 | 0x18E2930 | `PhotonUtil.GetRoomTotalPlayerScore` (static) | 0x13CDC68 | `f90f1bf8` | 1 for the published winner, else 0 |
| 43 | 0x15F41B8 | `FlagFlightRuleController.GetTeamMinRemainingDistance` | 0x13CDC80 | `ffc301d1` | 0 for both teams |

Outside KotH, and in replay playback, all five call the original. Inside KotH the native flag end rules never run: with
no configuration or published result the answer is "not finished, no overtime, score 0".

### 13.2 Simulation and takeover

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

### 13.3 Decision rules

`koth_decide` is the only decision function; `C`, `L`, `O` are the room-copied values (section 4).

| Phase | Condition, in this order | Result |
|---|---|---|
| Any | a team reached `C` (both in the same tick: draw) | DONE, that team |
| Normal, elapsed >= 180 s | `floor(ms*100/C)` differs | DONE, higher |
| Normal, elapsed >= 180 s | equal percent | Overtime |
| Overtime | `\|a-b\|*100 >= C*L` | DONE, leader |
| Overtime | elapsed >= 180 s + `O` | DONE, draw |

A tick that crosses 180 s or 180 s + `O` is split, so progress after the limit does not affect the decision at it.

### 13.4 Single decision

- Phases only go forward; a DONE result is never rewritten, and a new authority that finds DONE keeps it.
- A non-authority latches its own result as a hidden candidate (never shown). It is published only if that client takes
  over and nothing newer in the room contradicts it. A time-limit candidate needs observation that started before the limit.
- "Published" means this client wrote the room property (the call returned) or read it. It is not a server acknowledgement:
  a write lost in a disconnect is decided again by the others.
- The end hooks read only the published result, kept as plain values until the next battle's goals are created.

### 13.5 Overtime and master switch

- In overtime the native `OnChangeMasterClient` would call `SetExtensionInfo`, which needs the flag objects. Its base
  copies `IsExtension` into `+0x10`/`+0x11`, so the slot 30 wrapper sets `IsExtension` false around the original. The only
  other caller of `SetExtensionInfo` is the native `IsExtensionCheck`, which KotH never runs.
- Non-masters also set `IsExtension` from the published phase (state 6 only), because it is not established that
  `RoomIsExtension` reaches a rejoiner.

### 13.6 Lifecycle

- Start: `CreateGoalObject` clears the per-battle state (before the rule check).
- End: once DONE is published or `RoomState` >= 7, the core is reset and no player, field or `ObjectManager` call is made.
- Players whose native pointer (`m_CachedPtr`, +0x10) is 0, or whose model controller's is, are skipped.
- These guards address review suspects. **They are not proven causes of any observed crash.**

### 13.7 Diagnostic lines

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

### 13.8 In-game results

| Case | Result |
|---|---|
| Win at 100% (two clients) | **PASS**, one run: winner, screens, server. Request bodies not decoded |
| Win at 180 s by higher percent (two clients) | **PASS**, one run: one request body decoded, the other not |
| Normal APK as master | **PASS**, one run, two clients |
| Draw at 240 s | **Partial**, one client: DRAW screen, body 0-0, server `Tie` |

**NOT VERIFIED in game.** For each, run in a live session with real players and keep every phone's logcat.

| Case | Steps | Look for |
|---|---|---|
| Overtime win by lead | Keep both percents equal until 180 s (nobody in a zone is enough), then only one team fills | `published overtime` near 180000, then `published done` with that winner before 240000; `finished`; both screens agree |
| Master lost while filling | Fill, then the `role=authority` player force-closes the game; wait about 35 s | on one other phone `role=authority`, `takeover gap=... credit=` about equal to the time filled during the gap; percent does not drop |
| Master lost across 180 s | Force-close the master at about 160 s with one team ahead; let the other team overtake after 180 s | after `takeover`, `published done winner=` the team ahead **at 180 s** |
| Master lost in overtime | Reach overtime, force-close the master | `master switched overtime=1`, `takeover`, no crash; match ends at the lead or at 240 s |
| Master lost after DONE | Force-close the master as soon as the finish shows | one `published done` winner on all phones; the new master reaches `room_state=7/8`; no second winner |
| Rejoin | Force-close a non-master mid-match and reopen; repeat in overtime, and once in Flag Flight as a control | whether a rejoin is offered; if so `start ... from_room=1`, same percent as the others, `extension set=1` in overtime |
| Ranked points and streak | Play ranked (rule 10) to a win, a loss and a draw | decoded `/battle/result` body (`teamScoreList` 1-0, 0-1, 0-0); points and streak before and after |
| MVP and replay | Finish a win, open the MVP screen, then play the replay | MVP shown on the winning team; replay shows the same result and does not crash |
| Dead player in the zone | (a) die inside your own zone while filling; (b) an enemy dies inside it | (a) filling stops; (b) filling resumes |
| Flag regression and overtime | Play Flag Flight to a goal win, and a tie into its native overtime; kill the master in overtime once | no `koth ` lines; flags visible; score and timer as before |
| HUD score 0 to 1 | Watch the score bar at the moment of the KotH finish | whether a goal animation plays when the winner's score becomes 1 |
| Overtime HUD | Reach overtime on a release client | "Sudden Death" with no countdown (expected, 13.9); note whether frozen digits show |

### 13.9 Overtime countdown and rejoin offer (static)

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

### 13.10 Open observations

**After a crash in a live session, look first for** `KFPATCH unity release guard: rejected old block` lines just before it
(the log caps them at 8 per process, so 8 means 8 or more), then the `koth ` trail and `end hook=N` of 13.7.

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

**34.5 s without authority** (34.769 s measured): detection by Luxon, not hand-off. The 30 s timeout and the 7 resends are
checked only when a doubling retransmit timer expires; which branch fired is unknown. A force-stop sends no disconnect.
Proposals only: check the timeout every tick; cap the retransmit interval; lower the timeout; log the retransmit values
first.

### 13.11 What the next phases need

- **4B:** not defined in this repository; its requirements are not established.
- **5 (HUD):** `kf_koth_view` (`shown_percent[]`, `status[]`, `phase`, `winner`, `published`, `centre[]`, `cfg`). Still to
  do: hide the native flag bar and counters, own bar left and enemy right, four bar states, an overtime indication if the
  native one is not enough (13.9).

### 13.12 Release gate

**Do not publish a client with these changes before the gate in `AGENTS.md` is met:** the exact signed APK intended for
publication completes startup, login, matchmaking and an actual battle against the live VPS, with its SHA-256, signing
certificate and build flags recorded. Emulator results against a local server do not satisfy it.

## 13. Phase 3 results (2026-12-24, slowdown and halo)

Two x86_64 emulators (arm64 translated), local server, gym bots or normal bot matches. Test APKs had `KF_KOTH_DIAG=1`
unless noted. **VERIFIED** here means read from a log, screenshot or build on the stated number of runs; it is not a live
server or physical device result. Evidence is local and not committed: `.local/run/koth-phase3/` (round 1) and
`.local/run/koth-phase3/r2/` (round 2) in the phase 3 worktree.

### 13.1 Hooks

| Slot | RVA | Method | Veneer | Original word |
|---|---|---|---|---|
| 9 | 0x17BF820 | `ConditionActionController.UpdateConditionParameter` | 0x13CDBC0 | `ff4301d1` |
| 10 | 0x17B71EC | `FieldManager.CreateGoalEffect` | 0x13CDBD8 | `ea0f1cfc` |

Words are in stored byte order. Slots 11 and 12 are free (veneer room 0x13CDBF0 and 0x13CDC08). Phase 4 uses slots 13
and above (39-43 on its branch, veneers from 0x13CDC20).

### 13.2 Slowdown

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

### 13.3 Halo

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

### 13.4 Zones at 15 m (static, from the goal table in Q1)

No two zones overlap on any field; the closest centres are 72 m apart (401). On 601 the 15 m circle passes the field's
bounding circle by about 0.7 m (INFERRED). Flag spawn points and crystals were not located.

### 13.5 libkfpatch load failure during phase 3

`libkfpatch.so` failed to load with `dlopen failed: cannot locate symbol "hypotf"` (libm was not linked). This affected
**only `KF_KOTH_DIAG=1` builds**, from `efd86e9` up to the fix `44bb230`: the only `hypotf` call was in diagnostic code.
VERIFIED by rebuilding `643eb7b` (PR #101), `efd86e9`, `5119bfc` and the head without `-lm`, with diagnostics off and on:
no diagnostics-off build and neither PR #101 build had an unresolved libm symbol. The build now links `-lm` with
`-Wl,--no-undefined`.

### 13.6 In-match reconnect: FAILED in both attempts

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

**Why the client did not get back into the battle: UNKNOWN.** The phase 2 "short network cut" pass (section 12) does not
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

### 13.7 Diagnostics and scripts

- Build: `KF_KOTH_DIAG=1 scripts/build-kfpatch.sh` (independent of `KF_DIAG`; none of the measuring code is in a release
  build). Optional: `KF_KOTH_CENTRE=x,z[,x2,z2]` moves the zones, `KF_KOTH_HALO_FORCE=x,y,z` forces the halo scale.
- Runtime override, read at battle start from `/data/data/world.global.fenix/files/koth_diag.txt`: lines `force=x,y,z`,
  `centre=x,z[,x2,z2]`, `permille=1..1000`.
- KFDIAG: 12200 slowdown per player, 12300-12305 halo (12305 = duplicate halos), 12400 projected circles, 12500 speed
  samples, 12600-12602 overrides.
- `scripts/re/koth_speed_read.py LOGCAT`: steady speeds and transition times. Its target speed is the median of the next
  segment, so turns or stops after a crossing distort the time; the figures above use the nominal target on raw samples.
- `scripts/re/koth_halo_overlay.py LOGCAT SCREENSHOT [--edge x,y ...]`: draws the logged circles and solves radii
  (needs Pillow).
- Screenshots (local, `.local/run/koth-phase3/r2/`): `flag-goal.png` (before), `koth-off.png` (6 m), `three1-ov.png`
  (3 m), `six1-ov.png` (6 m), `fifteen1-ov.png` (15 m).

### 13.8 NOT VERIFIED

| Item | How to check |
|---|---|
| Reconnect, and duplicate halos after it (**FAILED** before reaching the battle) | Run the same cut on a flag battle, on the PR #101 build and on this build; log the cached key count, `ItemCountMax` and `_itemInfos` count at the throw. After a rejoin that works, look for KFDIAG 12305 and take a screenshot |
| Steady speed for team 2 | Run the 15 m speed route on the other team and read it with `koth_speed_read.py` |
| Bots' actual slowed speed | On the master, keep a bot inside a zone while it flies and read its 12500 `who=B` samples |
| Death while inside a zone | Die inside; check 12200 shows `after` = `before` while dead and the zone rate returns on respawn |
| `NPCGuardian` not slowed, no crash | Summon the guardian inside a zone and watch its speed and the log |
| `SpeedRate` in a flag battle | Flag battle on a diagnostic build: no 12200 lines, speeds as before |
| Remote view (only one pass each way at 1 Hz, no jump seen) | Record the other client through several entries and exits and compare positions at 10 Hz |
| 15 m on fields other than 901 | Start each field at `radius_cm` 1500 and take top and edge views |
| Stale room keys from an earlier battle | Play two battles in a row with different `koth.*` values and check 12002 and the halo scale in the second |
