# KotH bot targeting: binary findings

Static analysis only; nothing below was run in game. C = confirmed in disassembly or dump, I = inferred.
No REA tools on libil2cpp, so there are no Evidence IDs.

## Artifacts
- `libil2cpp.so` arm64 from `base.apk` (2.11.0), SHA-256 `c92a03cc227b46bf3281653ca4ac23cc012919e1783ae889d69ff4b1cae9daa0`, same as `.local/re/lib/arm64-v8a/libil2cpp.so`.
- `base.apk` SHA-256 `ffa620d2e2f905e729812606024e02741124951dce908bb2e0587f0a4e16e031`.
- `.local/il2cpp-dump/out/dump.cs` `27564f34...b5521`, `script.json` `e3aed44a...22ae8`. The dump records no source-binary hash (RVAs spot-checked only).
- Some symbols from shared generics are mislabelled by the disassembler (`List<JSONNode>.Add` is `List<ISearchTarget>.Add`).

## Chain: tick to movement
- C `PlayerCharacter.UpdateAi` 0x13BEAEC tail-branches (at 0x13BEB80) to `AIPlayerEngine.ManagedUpdate` 0x18056F4.
- C `ManagedUpdate` -> `AddUpdateRouteRequest` 0x1805B48 (-> `UpdateTargetDistance` 0x180610C, `SetCurrentTarget` 0x1806824).
- C `ExecuteUpdate` 0x18049D4; `PerformBehavior` 0x1805C30 -> `PerformAttack` 0x180643C / `PerformDefesce` 0x180658C / `PerformGetScore` 0x18066D4.
- C `TargetSearcher.CollectTargets` 0x160F168 (only direct caller `SphereSearchPlayer` 0x160F08C) -> `AIManager.get_Helper` 0x1803BE8 -> virtual helper call. I: slot 7.
- C `UpdateTarget` 0x180714C: candidates from `TargetSearcher.get_Targets` 0x160EBE8; each enabled engine in list `+0x38` scores each candidate (virtual `+0x188`); best wins.
  Current target kept if `|best - +0x78| < +0x30`, else `SetCurrentTarget(best)`. False if there is no best.
- C `SetCurrentTarget` sets `+0x74 = Time.time + 10` (`AI_CHANGE_TARGET_INTERVAL = 10`). `UpdateTarget` does not read the clock in the range read.
- Not read: per-engine scoring and attribute masks.

## AIPlayerEngine and master fields
- C `_interval` 0x24, `_lockTargetMode` 0x28, `_scoreMargin` 0x30, `_evaluationEngines` 0x38, `_owner` 0x40, `_sercher` 0x48, `_performer` 0x50, `_nextExecutionTime` 0x70, `_nextChangeTargetTime` 0x74, `_currentScore` 0x78, `_currentPurpose` 0x7C, `_currentTarget` 0x80, `_target` 0x88.
- C `PlayerCharacter`: `_aiParameterMaster` 0xC8, `_aiPlayerEngine` 0xD8, `AIOption` 0xE4.
- C `KickerAiParameterMasterData`: attack/defense/score motivation 0x1C/0x20/0x24, negative/positive correction 0x28/0x2C, canLockon 0x30, dash intervals 0x38-0x40, skill intervals 0x44-0x54, rank 0x58, measure accuracy 0x5C/0x60, scoreToDeposit 0x64, changeAttributeInterval 0x68.
- C load path: `DelayEnableAI` -> `InitAiParameter` 0x13C2F78. Field-by-field copy into the engines not read.
- C motivation getters on `PlayerCharacter`: attack 0x13BE278, defense 0x13BE31C, score 0x13BE3C0.
- Open: `GetKickerAIParameterMaster` is 0x13C34FC here and 0x13C3260 in `ai-role-native-semantics.md`.

## AIFlagBattleGameHelper.CollectTargets 0x1801654
- C override, vtable slot 7, `(this, List<ISearchTarget> targets, Transform center, PlayerCharacter owner)`, void. No direct callers.
- C fields `_goalMap` 0x98 (team -> `GenericSearchTarget`), `_flagMap` 0xA0 (team -> `Flag`), scratch list 0x88.
- C own goal is added (0x18B0-0x18F0) only when the own flag's ItemInfo `+0x1C` equals `owner.ObjectId` (I: the owner carries it).
- C own flag added if `+0x1C == 0` and visible; enemy flag added if visible, `+0x1C == 0` and positions `+0x24`/`+0x34` differ (I: away from base).
- C the enemy goal is not added by this function's own code. Unresolved virtual calls at 0x1980 (`vt+0x208`) and 0x1998 (`vt+0x218`).
- C `_targetActive` is not checked here.
- C `IsExclusiveScoreMotivation` 0x1801AAC: true if score motivation exceeds `this+0x48` and attack/defense do not; then returns early with the flag list.
- C if the list is still empty, the scratch list is appended. I: it holds the other players (`CollectOtherPlayerTargets` 0x17FE508).
- C goals are loaded by `CollectGoalTargetAsync` 0x1801418 (MoveNext 0x1802240): `GetComponent<GenericSearchTarget>` on blueGoal/redGoal, keyed by `TargetTeamType` 0x176F690.

## Helper choice and rules
- C `BattleRuleType`: Scramble50 1, FlagBattle 2, BallShoot 3, Trial 100. Read via `ColorfulManager.get_Archive` 0x31DC818 -> `get_BattleRuleInfo` 0x31F4DD8 -> `get_BattleRuleType` 0x1895260 (`_battleRuleId` 0x14, `_battleRuleType` 0x18).
- C helper is attached by prefab name from the rule type (`GameScene.PreBeginAsync` 0x1762800-0x176290C, `AIManager.AttachHelper` 0x1803DB4).
- I rules 9/10 (type 2 per `docs/koth-contract.md` on the KotH branches) get `AIFlagBattleGameHelper`.

## Destinations
- C movement takes a `Transform`: `SetTraceTarget(Transform)` 0x1806EE4, `RouteTracer._traceTarget` 0x58, `set_TraceTarget` 0x1701338. Routes come from a junction graph. No Vector3 destination found.
- C `GenericSearchTarget` fields: targetActive 0x28, targetHidden 0x29, attribute 0x2C, team 0x30, radius 0x34, attackRange 0x38, score 0x3C, damageRate 0x40, motivations 0x44/0x48/0x4C.
- C `AITargetAttribute`: Attacker 1, Attackable 2, SkillHolder 4, ScoreHolder 8, DepositPlace 16, DepositProgress 32, GoalRing 64, Via 128.
- I best destination without new objects: the goal `GenericSearchTarget`s in `_goalMap` (KotH zone x/z are copied from the goal positions; verified in game on fields 101/301/401/701/901 per `koth.md` on the KotH branch).
- Unknown: goal y against zone floor; which attribute the goals carry; who consumes DepositPlace/GoalRing/Via.

## Arrival
- C `PerformGetScore` needs a current target whose `+0x38` route list has count >= 2; after a successful performer call it clears the target and re-runs `ExecuteUpdate`.
- Unknown: stop distance, whether the performer issues a deposit action at a goal, whether the bot fights while holding the goal.

## Flag behaviour and skills
- C `PlayerCharacter.UpdateBattleRule` 0x13CB9C0 -> `UpdateFlagBattle` 0x13E1E08 (not decoded; I: result stats and carried-flag visibility).
- I pick-up and carry are already off under KotH (kfpatch hook on `CanGettingItem` 0x15F5588), so the own-goal branch never fires.
- Unknown: whether hidden KotH flags report `ItemBase.get_IsVisible` 0x151018C false. If not, bots still target them.
- C `TryUseAISkill(SkillCategoryType, AIPurpose, SearchTargetInfo)` 0x13C42C8, called from `PerformAttack/Defense/GetScore`. I: skill use depends on the chosen target.

## Ownership
- C `get_IsSynchronized` 0x16B6A94 = `ReplayMode == 1 || !IsMine`. `CheckAIEngine` 0x13BE60C disables the engine for synchronized characters; otherwise enabled when `AIOption != 0x3F`.
- C `CheckAIEngine` is reached from the `set_AI*` setters, `DelayEnableAI` and `ReceiveChangePlayerType` (0x13C54C8).
- Unknown: whether a Photon master switch re-runs it, and what AI state survives.

## Hook candidates
The first 12 bytes of each are PC-independent, all are non-leaf, and none has an entry patch in `scripts/patch-il2cpp-endpoints.py` or `scripts/re/*cave*.py`.

| RVA | Function | First instructions | Direct callers |
|---|---|---|---|
| 0x1801654 | helper CollectTargets | `sub sp,#0xa0; stp d13,d12; stp d11,d10` | virtual only |
| 0x160F168 | TargetSearcher.CollectTargets | `str x23,[sp,#-0x40]!; stp x22,x21; stp x20,x19` | 1 |
| 0x1806824 | SetCurrentTarget | `str x21,[sp,#-0x30]!; stp x20,x19; stp x29,x30` | 13 |
| 0x180692C | UpdateTraceTarget | `str x19,[sp,#-0x20]!; stp x29,x30; add x29` | not checked |
| 0x1805B48 | AddUpdateRouteRequest | `str x21,[sp,#-0x30]!; stp x20,x19; stp x29,x30` | ManagedUpdate |
| 0x18049D4 | ExecuteUpdate | `stp x20,x19; stp x29,x30; add x29` | several |

- `UpdateTarget` 0x180714C was not prologue-checked. AI-role hooks sit inside it (0x18072D0, 0x1807474).
- `UpdateAi` 0x13BEAEC is already hooked at entry (bot special skill).
- I all candidates run only in battle, after kfpatch slots are filled. Slot-fill timing against battle start was not traced.

# Follow-up: hook blockers and weight channel

Same artifacts and static-only limits. Where this section differs from the text above, this section wins.

## Engine scoring
- C `AIEvaluationEngine.Evaluate` 0x1801138 (virtual `+0x188`): `CalcScore * GetMotivation()`, times 0.1 if the target's `_canHit` is 0; stored in `target._score[purpose]`.
- C purposes: Attack 0, Defense 1, Score 2. CalcScore: attack 0x17FD530, defense 0x17FFE20, score 0x18086A4, scramble 0x1808A70, ball shoot 0x17FFA5C.
- C score engine, `DepositPlace` branch: 0 unless the evaluator's team equals the target's team. Then 4.0 if the evaluator has `DepositProgress`, else 4.0 if `TargetScore >= 7`, else 0. No distance or `scoreToDeposit` term.
- So a KotH bot with nothing carried scores its own goal 0, and the enemy goal always 0.
- C score motivation is the owner's `KickerAiParameter.scoreMotivation`.
- Attack score formula and range: not decoded.
- Engines come from prefab components (`AIHelper.SetEvaluator` 0x18031F4). Whether the flag prefab holds `AIScoreEvaluationEngine`: not determined statically.

## Goals
- C `FieldManager.CreateGoalObject` 0x17B6BD8 (rule type 2 only) -> private 0x17B6D34 (team, position, radius): gimmick model at the full xyz, child `GenericSearchTarget` at local (0,2,0), `TargetTeamType` = colour (Blue 0, Red 1), `TargetRadius` = FieldData `+0x68`, attribute 0x10, active.
- C FieldData blue `+0x50/54/58`, red `+0x5C/60/64`. I goal target is at zone x/z, centre y + 2.
- C `_goalMap` is `Dictionary<TeamType, ISearchTarget>`.

## Hidden flags
- C `IsVisible` 0x151018C reads `[ModelController+0x38]`, written by `SetVisible` 0x15FAC18 -> 0x151CE70 -> 0x14532BC; `CollectTargets` checks it before adding a flag.
- I the KotH hook forces visible=false on that path, so hidden flags are not candidates. KotH bots then have only players as candidates.

## Arrival
- C `PerformBehavior` dispatches on purpose; with purpose Score it never calls `PerformAttack`. Skills can still fire through `TryUseAISkill` in `PerformGetScore` 0x13C01E0.
- C `PerformGetScore`: route count > 2 -> `PerformMove`; else `DepositPlace` -> `PerformDeposit` 0x13C04D4. If `IsDepositable` 0x13C0814 is false it ends in `PerformMove(mode 2)` and returns 0, so the target is kept.
- C `SetCurrentTarget` locks `+0x74 = now + 10`; `Execute` 0x1804E04 skips search while locked.
- Unknown: `PerformMove` stop condition (compares against `AutoMoveGoalDistance`).

## Destination
- C the traced Transform's position is read at 0x1701E60 inside static `RouteTracer.SearchRoute` 0x1701C64 (x1 tracer, x2 target Transform). No Vector3 parameter. Callers: `RouteTracer.UpdateTrace` and the wrapper used by `TargetSearcher.SearchRoute` 0x160F23C, which builds each candidate's route.
- C `GetTraceTargetPosition` 0x1806F94 returns a Vector3 but has no direct caller.

## Master switch and master data
- C `GameManager.CallbackMasterClientSwitched` 0x1574414: the new master calls `ChangePlayerType` 0x13C55DC on AI characters it did not own, which runs `DelayEnableAI` and `PhotonView.TransferOwnership`.
- C `ReceiveChangePlayerType` is 0x13C5410 (0x13C54C8 above is a call site inside it).
- C `InitAiParameter` 0x13C2F78 (one-shot, guard `+0xD4`) sets `+0xC8` from `GetKickerAIParameterMaster()` 0x13C3260 using id `+0xC4`; fallback overload 0x13C34FC (characterId, rank).
- C fields: kickerId 0x14, kickerCostumeId 0x18, motivations 0x1C-0x24, corrections 0x28/0x2C, canLockon 0x30, healDamageRate 0x34, dash 0x38-0x40, skill 0x44-0x54, rank 0x58, measure 0x5C/0x60, scoreToDeposit 0x64, changeAttributeInterval 0x68.
- C all 22 columns have a client reader. `scoreToDeposit` is read only by `ApplyAIHelper` 0x1805474.

## Recommended hooks (kfpatch, rules 9/10, owned bots only)
Proposal from before the implementation; the "Implementation" section replaces it and the weight channel below.
1. 0x1801654 post-wrapper: when the decision is a zone, add that team's `_goalMap` target to the list.
2. 0x1801138 wrapper: for goal targets under the score engine, return a large value for the chosen zone and 0 otherwise.
3. 0x1806824 post-wrapper, only if the decision interval must be under 10 s: rewrite `+0x74`.
No destination hook. All three have PC-independent first 12 bytes and no existing entry patch.

## Weight channel
Recommended: room keys `KothCfgBot<kickerId>` (kickerId = master `+0x14`), one int each: capture | defend<<7 | block<<14 | fight<<21 | intervalStep<<28 (step 1-7, 2 s each). Kept outside the all-or-nothing five-key config; absent or 0 -> compiled default. Source: `koth.bot.<kickerId>` Translation rows from `koth_settings.json`.

## Runtime probes (KF_KOTH_DIAG build, rule 9 with bots)
1. In hook 2 log GetPurpose, candidate attribute and original return: proves a score engine exists and gives the attack score range.
2. In hook 1 count list entries by attribute: no flag entries expected.
3. Log bot XZ distance to the zone centre, route count and `PerformGetScore` result every second: stop distance and staying.
4. Log goal Transform position per team against `kf_koth_view().centre`.
5. Disconnect the master; on the new master log bot ids, `+0xC4`, `+0xC8` and hook 1 calls.
6. `python scripts/re/served_master.py KickerAiParameter`: actual values on the flag rows.

## Fallback: creating a destination object
- kfpatch (integration 5441b61) can allocate objects (`il2cpp_object_new` 0x120A214), call `AddComponent` 0x23DE6D4 and read positions, but has no `GameObject` constructor or `Transform.set_position` RVA. A new destination object is not supported as is.

# Implementation (branch claude/koth-bots)

Where this section differs from the text above, this section wins.

## Extra findings used
- `Evaluate` 0x1801138 is `float Evaluate(SearchTargetInfo)`: x0 engine, x1 info, result s0. No subclass override. `SearchTargetInfo`: `_target` 0x10, `_score` float[] 0x30, `_routes` 0x38.
- Lock: only reader of `+0x74` is `Execute` 0x1804E2C (`Time.time < +0x74`). `SetCurrentTarget(null)` zeroes it. `ClearTarget` 0x1804EC4 also resets `+0x78`/`+0x7C`/`+0x70`, which is needed because `UpdateTarget` keeps a target within `_scoreMargin`.
- `CollectTargets`: x0 helper, x1 list, x2 center, x3 owner. List.Add 0x2EE6A34, MethodInfo through the pointer slot 0x4449CD0.
- `SearchRoute` 0x1701C64 reads the target position at 0x1701E60, 0x17020B4 (direct path last waypoint) and 0x1702B08 (junction path last waypoint).
- `CreateGoalObject` adds one `GenericSearchTarget` to the goal child: no collider or layer. `GenericSearchTarget` and `MonoBehaviourBase` declare no Awake/OnEnable/Start. `_targetActive`/`_targetHidden` are not serialized.

## Design
- Decision: `kf_koth_bots_tick` from the KotH step, every 200 ms, one snapshot, owned (`!IsSynchronized`) `IsAiPlayer` bots.
- Hooks: slot 35 `CollectTargets` (veneer 0x13CDBF0), slot 36 `Evaluate` (veneer 0x13CDC08), slot 37 `PerformDeposit` (veneer 0x13CDC98). They pass through without a decision
  newer than 1 s.
- Selection: capture, block and defend without an enemy use the zone clone (the only candidate that scores, apart from
  players). Fight and defend with an engaged enemy use the native selection, with that enemy's score doubled.
- Approach: in the native selection, an engaged enemy farther than 7.5 m (XZ) from the logic destination is not a
  candidate the game can use in KotH (no flags, no crystals), so the bot stood still. It now walks to the destination
  with the zone clone until within 5 m (`koth_bot_approach`).
- Movement: approach (a). One `Object.Instantiate` clone per bot of a goal's `GenericSearchTarget`, moved to the decided point, added only to that bot's list. Approach (b) needs 3+ `bl` retargets and has no safe way to identify the bot.
- Weights: Translation `koth.bot.<kickerId>`, bits 0-6 capture, 7-13 defend, 14-20 block, 21-27 fight (0..100, 50 = 1.0), 28-31 step s, interval (s+1)*500 ms. Missing: 50/50/50/50, 1500 ms.

## KF_KOTH_DIAG probes (tag KFDIAG, range 127xx)
| v | Fields | Meaning |
|---|---|---|
| 12700 | id, purpose, kind, attr, score_milli | original Evaluate result, 1/s per purpose and kind. purpose 0 attack, 1 defence, 2 score; kind 0 own zone clone, 1 game goal, 2 player, 3 other; attr only for kinds 0/1 |
| 12701 | id, zone, added, players, goals, other, flags_dropped | candidate list after the hook, 1/s per bot; zone -1 = normal selection |
| 12702 | id, goal, target, dist_cm (blue,red), in (blue,red), routes, dest_cm | per bot 1/s; goal 1 capture, 2 defend, 3 block, 4 fight; routes = route points of its clone at last evaluation |
| 12703 | id, in_blue_ms, in_red_ms | accumulated time in each zone |
| 12704 | zone, goal_cm (x,y,z), centre_cm | goal target position against zone centre |
| 12705 | id, team, goal | bot adopted: first decision, respawn, or gained on master switch |
| 12706 | kicker, capture, defend, block, fight, interval | weights in use (0..100 scale) |
| 12707 | id, goal, zone, target | decision changed, target and lock cleared |
| 12708 | id, moved, connected, routes | slot 37: `PerformMove` result and route point counts, 1/s per bot |
| 12709 | id, state, rate_milli, approach, gap_cm | `PlayerStateType` (6 blow-off, 7 pull-in, 8 knock-back, 9 dead, 11 skill, 13 special), approach mode, distance to destination; rate_milli (`get_SpeedRate`) read 0 in every sample looked at, so it says nothing about slows |

## Emulator run must confirm
1. 12700 shows purpose 2 with kind 0 (a score engine exists on the flag prefab). Without it the zone target never wins.
2. 12700 player scores are far below 1000000.
3. 12702: distance to the zone falls, `in` becomes 1, the bot keeps moving as dest changes (close range: routes <= 2 goes to `PerformDeposit`; `AutoMoveGoalDistance` may hide small moves).
4. No duplicate goal ring or model from the clone, no crash or NRE on clone, `ClearTarget` or `List.Add`.
5. 12704 goal matches centre; the height is valid on each field.
6. 12705 after a master switch, and those bots move.

# Emulator findings (2026-12-25)

- First run (rule 9, field 701): bots stalled 7-19 m from their target with `routes=2`. `PerformGetScore` sends a target
  with 2 route points or fewer and `DepositPlace` to `PerformDeposit`, which returns 1 without calling `PerformMove` when the
  bot has no crystals. `PerformMove` also uses the target's `TargetRadius` (copied goal radius, 6 m) as goal distance.
- Fix: slot 37 (`PerformDeposit`) calls `PerformMove` for the bot's own zone clone; the clone radius is 1.5 m.
- Probe 12708: id, `PerformMove` result, connected and route point counts, 1/s per bot.
- After the fix, rule 9 with bots was played on fields 101, 301, 401, 601, 701 and 901; bots entered both zones.
  A Photon master switch re-adopts the bots (12705); the departed player's character stays idle (no candidate list).
- Stalls of 10-26 s (`routes=0` or `3`; `routes` is the zone clone's route count at its last evaluation, 0 = never in zone
  mode) were mostly bots in native selection with a far target and no usable candidate. With the approach mode, default
  weights, stalls of 8 s or more went from 8 (96 bot-seconds, one match) to 3, 0 and 4 in three matches; the 4 of the
  last (state probe on) were all inside a zone. Two outside-zone stalls of the first fixed match (20 s fight, 9 s block)
  have no state data.
- Zone-edge flips: capture-heavy weights filled the zone (90 s of presence) in 97.5 s with margin 0.75 m and 101.5 s with
  1.5 m (one match each, different line-ups). No measurable cost, so the margin stays 0.75 m.
- Weights changed on the balance page reached the next battle without a server restart: block 100 gave 92% block goals,
  capture 100 gave 95% capture goals, interval 8000 ms cut goal changes from 160 to 74 per 180 s match.
