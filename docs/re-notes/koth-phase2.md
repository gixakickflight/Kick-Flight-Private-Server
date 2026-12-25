# KotH phase 2: hooks, room keys, hazards

Phase 4 added slots 39-43 and changed slot 29 (the step now runs before the original, on every client): `koth.md` section 13.

Code: `src/native/kfpatch/hooks_koth.c` (hooks), `koth_core.c` (pure logic), `koth_api.h` (interface for later phases).
Binary: pristine `libil2cpp.so` 2.11.0, SHA-256 `c92a03cc...`. Design background: `koth.md` sections 4-6.

## Hooks (one `b` + fail-safe veneer, veneers from 0x13CDB18, 24 B each)

| Slot | RVA | Method | In KotH |
|---|---|---|---|
| 28 | 0x17B6BD8 | `FieldManager.CreateGoalObject` | original, copy goal centres, reset battle state |
| 29 | 0x156E8E0 | `GameManager.UpdateState` | original, then tick (authority) or read |
| 30 | 0x15F49BC | `FlagFlightRuleController.OnChangeMasterClient` | original, then step on next update |
| 31 | 0x15F5588 | `FlagFlightRuleController.CanGettingItem` | returns false |
| 32 | 0x15FAC18 | `FlagModelController.SetVisible` | original with visible=false (3D flag) |
| 33 | 0x15F9928 | `FlagFlightRuleController.BindMiniMapFlagModel` b__1 | original with false (minimap flag icon) |
| 34 | 0x15FD68C | `FlagPositionIconView.SetVisible` | original with false (screen marker and distance) |

KotH = `ArchiveData.BattleRuleInfo` id (+0x14) 9 or 10 and type (+0x18) 2. Anything else: pure pass-through.

`Flag.SetVisible` 0x15EBC94 is not the hook: `Flag.Initialize` shows the model by calling the controller directly, so a
hook there never saw `true` and the flag stayed on screen. Lambda 0x15F9928 tail-branches to `MiniMapView.SetIconVisible`
(0x171E458). Still shown: the flag HUD bar and counters, and dashed circles on the minimap at the flag spots.

## Room keys (boxed Int32)

`KothCfgCaptureMs`, `KothCfgRadiusCm`, `KothCfgSpeedPm`, `KothCfgLeadPct`, `KothCfgOtMaxMs`, `KothSeq`, `KothState`, `KothTs`,
`KothBlueMs`, `KothRedMs`. Translation keys: `koth.capture_ms`, `koth.radius_cm`, `koth.speed_permille`,
`koth.lead_percent`, `koth.overtime_max_ms`.

## Verified facts used

- `PhotonNetwork.InRoom` 0x2368080 is `NetworkClientState == Joined` (offline: the offline room exists); false after a drop.
  `CurrentRoom` has no connection check.
- `GameManager.GameElapsedTime` 0x156DE78 is static, seconds: `NetworkTime - GameStartTime`, NetworkTime being
  `(uint32)ServerTimestamp / 1000`. `GameStartTime` is -1 until set, so values above 900 s are rejected.
- `IsGameStarted` 0x156DA9C and `IsFinishedGame` 0x156DB74 are static. The flag controller's `IsFinishedGame` writes
  only its class-init guard; its helpers were not audited.

## KFDIAG codes (`KF_KOTH_DIAG=1`, only with `KF_NATIVE=1`)

| v | Meaning |
|---|---|
| 12000 | goal centres captured (cm), rule id |
| 12002 | config, `from_room` 0 = read from Translation by the authority |
| 12004 | zone occupancy bits / status changed |
| 12005 | phase / winner changed |
| 12006 / 12007 | took over / stepped down |
| 12009 | snapshot resync or repair |
| 12011 / 12012 | left room / back |
| 12013 | master switch callback |
| 12014 / 12015 | flag pickup refused / 3D flag kept hidden |
| 12016 / 12017 | flag minimap icon / screen marker hidden |
| 12100 | 1/s status: players and teams (alive/total), occupancy, ms, percent, seq, writes, reads, stale, UpdateState calls |
| 12101 | 1/s per player, authority only: index, team, alive, x and z (cm) |

## Verified on emulators (2026-12-24)

Two x86_64 API 35 emulators (arm64 translated), local API and Luxon, mostly gym mode (bots that do not move).

- Rule id already set at `CreateGoalObject` (9 and 10); bots listed by `GetPlayers`; a second battle in the same app session
  starts at 0; zone centres match `koth.md`.
- Fill 0 to 100% in 90.0 s at the default values; stops at 100; does not drop on leaving.
- Contest (living enemy inside, or lone enemy) stops progress.
- Two clients: at equal `seq` the reader's ms is at most 484 ms behind the master's live value (publish interval 500 ms).
  Samples (master / reader): seq 5 2098 / 1633, seq 56 27976 / 27839, seq 60 30069 / 29893. `KothTs` is not logged, so
  values were matched by `seq`, not by `KothTs`.
- Master force-stop: the other client took over after 34.5 s. The phase 2 build lost almost all of that gap; phase 4
  replaces the takeover rule (`koth.md` section 13). Short network cut (in-process
  reconnect), both reader and master: progress kept.
- Hooks 32-34 hide the 3D flag, minimap icon and marker (checked on the normal APK).
- Flag Flight with the final diag APK: flag, icons and markers shown, AI players pick up and score, no `v=12xxx` lines, no
  `Koth*` room keys.

The capture, contest, two-client and config tests ran on the build before hooks 32-34 changed; those hooks do not touch
that logic.

## Not verified (with steps)

- **Progress value from a normal-APK master.** Enter first with the normal APK, then join with a diag APK; take the normal
  client into its own zone; read `v=12100 ... ms=` on the diag client. (Only indirect evidence: `KothSeq` writes every
  500 ms for 66 s in the Photon log while the player stood at the goal.)
- **Dead ally does not fill** (core test only). Two clients on one team; one dies inside the zone; `ms` must not move.
- **Dead enemy does not block** (core test only). Same, with the dead player from the other team while the owner stays in.
- **Rejoin after an app restart.** Force-stopping offered no rejoin (the app went to home). Look for the rejoin prompt
  after a crash or a shorter stop; compare `ms` and `seq` after rejoining.
- **Flag pickup and scoring by a human** with the final APK: play Flag Flight, carry the enemy flag to your goal.
- `GetPlayers` / `GetFootPosition` on torn-down objects; a second battle in the same Photon room.

## Crashes observed (open, cause unknown)

Both on `emulator-5556` (x86_64, arm64 translated), diag build with hooks 28-32 (`koth2b-diag`), one occurrence each.

1. `SIGSEGV`, fault address 0x78, `UnityMain`, while the title scene loaded, before any battle (15:20:47).
2. `SIGABRT` "Cannot process signal 11", `UnityMain`, at the end of a KotH battle (15:35:41). No `libil2cpp`,
   `libkfpatch` or veneer frame was seen; the guest block is `libc writev` <- `libunity+0x2b9c9c`. The `libunity` release
   guard logged 8 rejections in the same millisecond; a link is NOT proven.

Repetitions with the final diag build and with the same build without the KotH hook sites (battle ends, none crashed):

| Build | KotH battles | Flag battles |
|---|---|---|
| With hooks (`koth2d-diag`) | 3 | 5 |
| Without KotH hook sites | 1 | 4 |

Too few to compare. To repeat: play battles to the result screen on each build, with KotH selected again before every
battle (the lobby can fall back to Flag), and count process restarts and `Fatal signal` lines.

## Phase 1 UI observation

With King of the Hill selected, the rule selector highlights "Flag Flight" (same rule type); King of the Hill is further
down the list. The lobby card itself reads "King of the Hill".
