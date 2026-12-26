# libkfpatch hook slot register

Every slot occupied by the code, taken from the C hook tables, `caves_gen.S` / `caves_manifest.json` and the trampoline
tables in `scripts/patch-il2cpp-endpoints.py`. Take a free slot from here and add the row in the same change.

`libil2cpp.so` slot address: `0x4982C00 + 8 * slot` (`kfpatch.h`, patcher). RVAs are arm64. "main" means the slot
predates KotH. Phase 2 is PR #101, phase 3 is PR #103, phase 4 is PR #102.

## libil2cpp.so

| Slot | Hook site | RVA | Handler | Owner | Build condition |
|---|---|---|---|---|---|
| 0 | CreateSummonModel (proof) | `0x1552CDC` | `hook_proof` (`hooks_proof.c`) | main | `KF_PROOF_RVA` |
| 1 | ModelManager.InstantiateSummonModel | `0x1454714` | `h_inst` (`hooks_diag.c`) | main | `KF_NATIVE_DIAG` |
| 2 | CharacterAnimatorBase.Initialize | `0x16B5564` | `h_ainit` (`hooks_diag.c`) | main | `KF_NATIVE_DIAG` |
| 3 | Component.GetComponent<T> | `0x1912FB8` | `h_gcomp` (`hooks_diag.c`) | main | `KF_NATIVE_DIAG` |
| 4 | LoadModelAsync.MoveNext | `0x159E254` | `h_mnext` (`hooks_diag.c`) | main | reserved: trampoline dropped under `KF_NATIVE` |
| 5 | HomeSummonModelController.SetModel | `0x159D1BC` | `h_setm` (`hooks_diag.c`) | main | reserved: trampoline dropped under `KF_NATIVE` |
| 6 | SetDiscDetailRoot | `0x159DD1C` | `h_sddr` (`hooks_diag.c`) | main | `KF_NATIVE_DIAG` |
| 7 | PlayIdleLoopIfExist | `0x159DC54` | `h_pidl` (`hooks_diag.c`) | main | `KF_NATIVE_DIAG` |
| 8 | GRE.AudioManager.CreateSoundObject | `0x1BDBEFC` | `hook_csobj` (`hooks_cri.c`) | main | prod |
| 9 | ConditionActionController.UpdateConditionParameter | `0x17BF820` | `hook_koth_speed` (`hooks_koth_speed.c`) | KotH phase 3 | prod |
| 10 | FieldManager.CreateGoalEffect | `0x17B71EC` | `hook_koth_halo` (`hooks_koth_halo.c`) | KotH phase 3 | prod |
| 16 | PlayerCharacter.UpdateAi (cave `0x159D200`) | `0x13BEAEC` | cave (`caves_gen.S`) | main | prod |
| 17 | PlayerBoneController.GetDisplayAngles (cave `0x159D3E0`) | `0x13BC3A8` | cave | main | prod |
| 18 | AIPlayerEngine.UpdateTarget telemetry (cave `0x159D410`) | `0x1807474` | cave | main | `KF_AI_ROLES` |
| 19 | AI Scramble candidate weighting (cave `0x159D6E0`) | `0x18072D0` | cave | main | `KF_AI_ROLE_TARGETING` |
| 20 | Scramble carrier low-HP deposit (cave `0x159D854`) | `0x1808D40` | cave | main | `KF_AI_ROLE_DEPOSIT` |
| 21 | BatAbilityParameter..ctor HitInfo fallback (cave `0x159DA48`) | `0x1439AEC` | cave | main | prod |
| 22 | PlayerStateSkill.End tail (cave `0x159DF70`) | `0x17F8F1C` | cave | main | prod |
| 23 | SmogConditionAction.CreateSmog (cave `0x159E25C`) | `0x184961C` | cave | main | prod |
| 24 | SmogConditionAction.Initialize (cave `0x159E294`) | `0x184983C` | cave | main | prod |
| 25 | Rush push part 2, get_eulerAngles (cave `0x159E32C`) | `0x1A2AC44` | cave | main | prod |
| 26 | Colorful.TimeView.SetTime (ping HUD) | `0x161DE68` | `hook_settime` (`hooks_pinghud.c`) | main | prod |
| 27 | SettingBattleCategoryView.Initialize (ping HUD option) | `0x15E393C` | `hook_sbcv_init` (`hooks_pinghud_opt.c`) | main | `KF_PINGHUD_OPTION` |
| 28 | FieldManager.CreateGoalObject | `0x17B6BD8` | `hook_koth_goal` (`hooks_koth.c`) | KotH phase 2 | prod |
| 29 | GameManager.UpdateState | `0x156E8E0` | `hook_koth_update` (`hooks_koth.c`) | KotH phase 2 (body extended by 3 and 4) | prod |
| 30 | FlagFlightRuleController.OnChangeMasterClient | `0x15F49BC` | `hook_koth_master` (`hooks_koth.c`) | KotH phase 2 | prod |
| 31 | FlagFlightRuleController.CanGettingItem | `0x15F5588` | `hook_koth_canget` (`hooks_koth.c`) | KotH phase 2 | prod |
| 32 | FlagModelController.SetVisible | `0x15FAC18` | `hook_koth_visible` (`hooks_koth.c`) | KotH phase 2 | prod |
| 33 | Flag minimap icon (BindMiniMapFlagModel b__1) | `0x15F9928` | `hook_koth_minimap` (`hooks_koth.c`) | KotH phase 2 | prod |
| 34 | FlagPositionIconView.SetVisible | `0x15FD68C` | `hook_koth_marker` (`hooks_koth.c`) | KotH phase 2 | prod |
| 35 | AIFlagBattleGameHelper.CollectTargets | `0x1801654` | `hook_koth_collect` (`hooks_koth_bots.c`) | KotH bots | prod |
| 36 | AIEvaluationEngine.Evaluate | `0x1801138` | `hook_koth_evaluate` (`hooks_koth_bots.c`) | KotH bots | prod |
| 37 | PlayerCharacter.PerformDeposit | `0x13C04D4` | `hook_koth_deposit` (`hooks_koth_bots.c`) | KotH bots | prod |
| 39 | FlagFlightRuleController.IsFinishedGame | `0x15F2BBC` | `hook_koth_finished` (`hooks_koth.c`) | KotH phase 4 | prod |
| 40 | FlagFlightRuleController.IsExtensionCheck | `0x15F2D74` | `hook_koth_extcheck` (`hooks_koth.c`) | KotH phase 4 | prod |
| 41 | FlagFlightRuleController.GetExtensionRemainingTime | `0x15F3794` | `hook_koth_exttime` (`hooks_koth.c`) | KotH phase 4 | prod |
| 42 | PhotonUtil.GetRoomTotalPlayerScore (static) | `0x18E2930` | `hook_koth_score` (`hooks_koth.c`) | KotH phase 4 | prod |
| 43 | FlagFlightRuleController.GetTeamMinRemainingDistance | `0x15F41B8` | `hook_koth_distance` (`hooks_koth.c`) | KotH phase 4 | prod |

UI identity (`hooks_koth_ui.c`, `koth-identity.md`): 44-62 (sites in `KF_KOTH_UI_HOOKS`).

Free: 11-15, 38, 63 (`KF_MAX_HOOKS` is 64; nothing enforces it).

## libunity.so (separate slot table, base `0x1466C00`)

| Slot | Hook site | RVA | Handler | Owner | Build condition |
|---|---|---|---|---|---|
| 0 | Dependency walker (crash family 4) | `0x2C3070` | `hook_uwalk` (`hooks_unity.c`) | main | prod |
| 1 | Ref-counted block release (crash family 5) | `0x2BA824` | `hook_urel` (`hooks_unity.c`) | main | prod |

## Fail-safe veneer blocks used by KotH

Dead body of `PlayerCharacter.UpdateLookTarget` (`0x13CD984..0x13CE3DC`): slots 28-34, 9, 10, 35, 36 in
`0x13CDB18..0x13CDC20` (35 at `0x13CDBF0`, 36 at `0x13CDC08`), slots 39-43 and then 37 in `0x13CDC20..0x13CDCB0`
(37 at `0x13CDC98`, checked with `verify_dead_host.py`), and UI identity slots 44-62 in `0x13CDCB0..0x13CDE78`.
The rest of the body from `0x13CDE78` is unused by any veneer.
