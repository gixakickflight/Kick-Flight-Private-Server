// Proof hook (Phase 1): logs and calls the original. Target RVA is chosen/verified when the NDK build is available.
#include "kfpatch.h"
#ifndef KF_PROOF_RVA
#define KF_PROOF_RVA 0
#endif
typedef int64_t i64;
KF_ORIG_STUB(proof, 0xa9bd57f6, 0xa9014ff4, 0xa9027bfd)  // stp x22,x21,[sp,#-0x30]!; stp x20,x19,[sp,#0x10]; stp x29,x30,[sp,#0x20]
#define orig_proof proof_orig
static i64 hook_proof(i64 a, i64 b, i64 c, i64 d, i64 e, i64 f, i64 g, i64 h) {
    KFLOG("proof hook this=%p a1=%p a2=%p", (void*)a, (void*)b, (void*)c);
    return orig_proof(a, b, c, d, e, f, g, h);
}
// hooks_cri.c: crash family 3 guard (slot 8, production).
extern i64 hook_csobj(i64, i64, i64, i64, i64, i64, i64, i64);
extern uint64_t csobj_ret;
extern i64 hook_settime(i64, i64, i64, i64, i64, i64, i64, i64);
extern uint64_t settime_ret;
// hooks_koth.c: King of the Hill (slots 9, 10, 28-34 and 39-43, pass-through outside KotH; docs/re-notes/koth-slots.md).
#define KOTH_HOOK_DECL(n) extern i64 hook_##n(i64, i64, i64, i64, i64, i64, i64, i64); extern uint64_t n##_ret;
KOTH_HOOK_DECL(koth_ui_thumb)
KOTH_HOOK_DECL(koth_ui_rank)
KOTH_HOOK_DECL(koth_ui_score)
KOTH_HOOK_DECL(koth_ui_myrank)
KOTH_HOOK_DECL(koth_ui_openbanner)
KOTH_HOOK_DECL(koth_ui_best)
KOTH_HOOK_DECL(koth_ui_rankup)
KOTH_HOOK_DECL(koth_ui_saferank)
KOTH_HOOK_DECL(koth_ui_viewinfo)
KOTH_HOOK_DECL(koth_ui_default)
KOTH_HOOK_DECL(koth_ui_select)
KOTH_HOOK_DECL(koth_ui_header)
KOTH_HOOK_DECL(koth_ui_replay)
KOTH_HOOK_DECL(koth_ui_invite)
KOTH_HOOK_DECL(koth_ui_open)
KOTH_HOOK_DECL(koth_ui_rules)
KOTH_HOOK_DECL(koth_ui_schedule)
KOTH_HOOK_DECL(koth_ui_card)
KOTH_HOOK_DECL(koth_ui_resultcell)
KOTH_HOOK_DECL(koth_goal)
KOTH_HOOK_DECL(koth_update)
KOTH_HOOK_DECL(koth_master)
KOTH_HOOK_DECL(koth_canget)
KOTH_HOOK_DECL(koth_visible)
KOTH_HOOK_DECL(koth_minimap)
KOTH_HOOK_DECL(koth_marker)
KOTH_HOOK_DECL(koth_finished)
KOTH_HOOK_DECL(koth_extcheck)
KOTH_HOOK_DECL(koth_exttime)
KOTH_HOOK_DECL(koth_score)
KOTH_HOOK_DECL(koth_distance)
KOTH_HOOK_DECL(koth_speed)  // hooks_koth_speed.c (slot 9)
KOTH_HOOK_DECL(koth_halo)   // hooks_koth_halo.c (slot 10)
KOTH_HOOK_DECL(koth_collect)  // hooks_koth_bots.c (slot 35)
KOTH_HOOK_DECL(koth_deposit)  // hooks_koth_bots.c (slot 37)
extern float hook_koth_evaluate(i64, i64, i64, i64, i64, i64, i64, i64);  // hooks_koth_bots.c (slot 36), returns in s0
extern uint64_t koth_evaluate_ret;
#ifdef KF_PINGHUD_OPTION
extern i64 hook_sbcv_init(i64, i64, i64, i64, i64, i64, i64, i64);
extern uint64_t sbcv_ret;
#endif
const kf_hook_t kf_hooks[] = {
#ifdef KF_PINGHUD_OPTION
    {27, 0x15E393C, (void*)hook_sbcv_init, &sbcv_ret, 4},  // SettingBattleCategoryView.Initialize (ping HUD Options toggle, stage 2)
#endif
    {26, 0x161DE68, (void*)hook_settime, &settime_ret, 4},  // Colorful.TimeView.SetTime (ping HUD)
    {8, 0x1BDBEFC, (void*)hook_csobj, &csobj_ret, 4},  // GRE.AudioManager.CreateSoundObject
#if KF_PROOF_RVA
    {0, KF_PROOF_RVA, (void*)hook_proof, &proof_ret, 0},
#endif
    {9, 0x17BF820, (void*)hook_koth_speed, &koth_speed_ret, 4},    // ConditionActionController.UpdateConditionParameter
    {10, 0x17B71EC, (void*)hook_koth_halo, &koth_halo_ret, 4},     // FieldManager.CreateGoalEffect
    {28, 0x17B6BD8, (void*)hook_koth_goal, &koth_goal_ret, 4},       // FieldManager.CreateGoalObject
    {29, 0x156E8E0, (void*)hook_koth_update, &koth_update_ret, 4},   // GameManager.UpdateState
    {30, 0x15F49BC, (void*)hook_koth_master, &koth_master_ret, 4},   // FlagFlightRuleController.OnChangeMasterClient
    {31, 0x15F5588, (void*)hook_koth_canget, &koth_canget_ret, 4},   // FlagFlightRuleController.CanGettingItem
    {32, 0x15FAC18, (void*)hook_koth_visible, &koth_visible_ret, 4}, // FlagModelController.SetVisible
    {33, 0x15F9928, (void*)hook_koth_minimap, &koth_minimap_ret, 4}, // flag minimap icon (BindMiniMapFlagModel b__1)
    {34, 0x15FD68C, (void*)hook_koth_marker, &koth_marker_ret, 4},   // FlagPositionIconView.SetVisible
    {35, 0x1801654, (void*)hook_koth_collect, &koth_collect_ret, 4},   // AIFlagBattleGameHelper.CollectTargets (KotH bots)
    {36, 0x1801138, (void*)hook_koth_evaluate, &koth_evaluate_ret, 4}, // AIEvaluationEngine.Evaluate (KotH bots)
    {37, 0x13C04D4, (void*)hook_koth_deposit, &koth_deposit_ret, 4},   // PlayerCharacter.PerformDeposit (KotH bots)
    {39, 0x15F2BBC, (void*)hook_koth_finished, &koth_finished_ret, 4}, // FlagFlightRuleController.IsFinishedGame
    {40, 0x15F2D74, (void*)hook_koth_extcheck, &koth_extcheck_ret, 4}, // FlagFlightRuleController.IsExtensionCheck
    {41, 0x15F3794, (void*)hook_koth_exttime, &koth_exttime_ret, 4},   // FlagFlightRuleController.GetExtensionRemainingTime
    {42, 0x18E2930, (void*)hook_koth_score, &koth_score_ret, 4},       // PhotonUtil.GetRoomTotalPlayerScore (static)
    {43, 0x15F41B8, (void*)hook_koth_distance, &koth_distance_ret, 4}, // FlagFlightRuleController.GetTeamMinRemainingDistance
    {44, 0x1875CB0, (void*)hook_koth_ui_thumb, &koth_ui_thumb_ret, 4},  // ResourceUtil.GetThumbnailBattleRulePath
    {45, 0x18F0514, (void*)hook_koth_ui_rank, &koth_ui_rank_ret, 4},  // UserBattleRankListInfo.GetRankInfo
    {46, 0x18852B8, (void*)hook_koth_ui_score, &koth_ui_score_ret, 4},  // ResultFlagFlightScoreView.Initialize
    {47, 0x1890B7C, (void*)hook_koth_ui_default, &koth_ui_default_ret, 4},  // BattleRuleDefaultView.SetView
    {48, 0x1897654, (void*)hook_koth_ui_select, &koth_ui_select_ret, 4},  // BattleRuleSelectCellView.SetData
    {49, 0x14DD178, (void*)hook_koth_ui_header, &koth_ui_header_ret, 4},  // MatchingHeaderView.SetBattleRule
    {50, 0x178611C, (void*)hook_koth_ui_replay, &koth_ui_replay_ret, 4},  // ReplaySelectCellView.SetRule
    {51, 0x158B27C, (void*)hook_koth_ui_invite, &koth_ui_invite_ret, 4},  // InvitationMatchCellView.SetData
    {52, 0x1898EA8, (void*)hook_koth_ui_viewinfo, &koth_ui_viewinfo_ret, 4},  // BattleRuleViewInfo..ctor
    {53, 0x1895638, (void*)hook_koth_ui_open, &koth_ui_open_ret, 4},  // BattleRuleOpenWindow.SetData
    {54, 0x1899F8C, (void*)hook_koth_ui_rules, &koth_ui_rules_ret, 4},  // BattleRuleWindow.GetRuleDescription
    {55, 0x16C714C, (void*)hook_koth_ui_schedule, &koth_ui_schedule_ret, 4},  // RankerMatchScheduleWindow.SetData
    {56, 0x1896290, (void*)hook_koth_ui_card, &koth_ui_card_ret, 4},  // BattleRuleRotationScrollCellView.RefreshView
    {58, 0x18B49F8, (void*)hook_koth_ui_resultcell, &koth_ui_resultcell_ret, 4},  // ResultTeamMemberListCellView.Initialize
    {62, 0x1877100, (void*)hook_koth_ui_openbanner, &koth_ui_openbanner_ret, 4},  // ResourceUtil.GetBannerBattleRuleOpenPath
    {57, 0x18A93E8, (void*)hook_koth_ui_myrank, &koth_ui_myrank_ret, 4},  // ResultMyRankView.Initialize
    {59, 0x18F0B60, (void*)hook_koth_ui_best, &koth_ui_best_ret, 4},  // UserBattleRankListInfo.IsBestRank
    {60, 0x16C534C, (void*)hook_koth_ui_rankup, &koth_ui_rankup_ret, 4},  // RankUpWindow.SetInfo
    {61, 0x15B7428, (void*)hook_koth_ui_saferank, &koth_ui_saferank_ret, 4},  // BattleUtil.GetSafeMyRank
    {0, 0, 0, 0},
};
const int kf_hook_count = sizeof kf_hooks / sizeof kf_hooks[0] - 1;  // without the terminator
void kf_register_hooks(void) {}
