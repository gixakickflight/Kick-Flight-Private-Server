# KotH phase 2: hooks, room keys, hazards (static work only; NOT run in game)

Code: `src/native/kfpatch/hooks_koth.c` (hooks), `koth_core.c` (pure logic), `koth_api.h` (interface for later phases).
Binary: pristine `libil2cpp.so` 2.11.0, SHA-256 `c92a03cc...`. Design background: `koth.md` sections 4-6.

## Hooks (one `b` + fail-safe veneer, veneers from 0x13CDB18, 24 B each)

| Slot | RVA | Method | In KotH |
|---|---|---|---|
| 28 | 0x17B6BD8 | `FieldManager.CreateGoalObject` | original, copy goal centres, reset battle state |
| 29 | 0x156E8E0 | `GameManager.UpdateState` | original, then tick (authority) or read |
| 30 | 0x15F49BC | `FlagFlightRuleController.OnChangeMasterClient` | original, then step on next update |
| 31 | 0x15F5588 | `FlagFlightRuleController.CanGettingItem` | returns false |
| 32 | 0x15EBC94 | `Flag.SetVisible` | original with visible=false |

KotH = `ArchiveData.BattleRuleInfo` id (+0x14) 9 or 10 and type (+0x18) 2. Anything else: pure pass-through.

Not hooked: the flag minimap icon. `MiniMapFlagModel.UpdateState` 0x1715F48 writes `_isVisible` (+0x20), but the
subscriber of that bool (lambda 0x15F9928) makes no visible `SetActive`/`GetObject` call; the position and other
lambdas do. Neither skipping the original nor forcing the bool false is proven to hide the icon (slot 33 is unused).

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
| 12014 / 12015 | flag pickup refused / flag kept hidden |
| 12100 | 1/s status: players and teams (alive/total), occupancy, ms, percent, seq, writes, reads, stale, UpdateState calls |

## Not verified

Everything in game. Also: rule id already set when `CreateGoalObject` runs; bots present in `GetPlayers`; `GetPlayers`
and `GetFootPosition` throwing on torn-down objects; arrows/effects/announcements tied to flags; a second battle in the
same Photon room.
