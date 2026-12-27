// King of the Hill out-of-battle identity (docs/re-notes/koth-identity.md). KotH (rule ids 9/10) reuses Flag Flight's type 2,
// so menus would show Flag's art, rules text and rank. All hooks are function entries that call the original and only
// change something for a KotH row; every other rule id runs the original unchanged.
//
// Scoping: a screen hook notes whether its row is KotH, and a shared helper acts only when its RETURN ADDRESS is that
// screen's own call site. The note is rewritten on every entry of the screen function, so nothing can leak to another
// screen, the next list cell or a later continuation, even if a managed exception skips the reset.
#include "kfpatch.h"
#include "koth_api.h"
#include "koth_core.h"
#include <stdio.h>
#include <string.h>
#include <stdint.h>
#include <stddef.h>

extern uintptr_t g_base;

typedef int64_t i64;
#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))
#define AT(type, p, off) (*(type*)((uint8_t*)(p) + (off)))
#define ARR_LEN(a) AT(int32_t, a, 0x18)
#define ARR_AT(a, i) AT(void*, a, 0x20 + 8 * (size_t)(i))

#define RVA_STRING_NEW      0x120A2A4u
#define RVA_GET_TEXT        0x17900A0u  // LocalizeManager.GetText(string), static
#define RVA_SET_TEXT        0x266BC94u  // UnityEngine.UI.Text.set_text
#define RVA_SET_ENABLED     0x29A8408u  // UnityEngine.Behaviour.set_enabled(bool)
#define RVA_BUNDLE_EXISTS   0x1A83638u  // ResourceManager.IsAssetBundleExists(string), catalog lookup only
#define RVA_BANNER_PATH     0x1876E58u  // ResourceUtil.GetBannerBattleRulePath(int, int)

#define ART_NUMBER 4  // path number only: not a BattleRuleType, never written to a row
#define KOTH_RANK_KEY 10
#define FLAG_TYPE 2

// Return addresses (instruction after the bl) of the calls a screen note applies to.
#define RA_THUMB_DEFAULT   0x1890D54u  // BattleRuleDefaultView.SetView
#define RA_THUMB_SELECT    0x1897754u  // BattleRuleSelectCellView.SetData
#define RA_THUMB_HEADER    0x14DD22Cu  // MatchingHeaderView.SetBattleRule
#define RA_THUMB_REPLAY    0x17861E8u  // ReplaySelectCellView.SetRule
#define RA_THUMB_INVITE    0x158B5A4u  // InvitationMatchCellView.SetData
#define RA_THUMB_SEASON    0x16C7208u  // RankerMatchScheduleWindow.SetData, season row
#define RVA_RESULT_INFO    0x189EDCCu  // ResultManager.get_ResultInfo (static; BattleRuleId at +0x18)
#define RA_RANK_LOBBY      0x1898FDCu  // BattleRuleViewInfo..ctor
#define RA_RANK_CARD       0x1896484u  // BattleRuleRotationScrollCellView.RefreshView (null hides the rank)

enum { SC_DEFAULT, SC_SELECT, SC_HEADER, SC_REPLAY, SC_INVITE, SC_SEASON, SC_LOBBY_RANK, SC_CARD_RANK, SC_COUNT };
static uint8_t g_scope[SC_COUNT];
// The rule of the match being made: rewritten by every matchmaking header, which is built before its player list. The
// client's own current-rule object is only updated after the room is joined, so it cannot be used there.
static uint8_t g_matching_koth;

static int is_koth_row(void* row) {
    return row && AT(int32_t, row, 0x34) == FLAG_TYPE && koth_is_koth(AT(int32_t, row, 0x10));
}

static void* il2_str(const char* s) { return FN(void*, RVA_STRING_NEW, const char*)(s); }
static void* loc_text(const char* key) { return FN(void*, RVA_GET_TEXT, void*, void*)(il2_str(key), NULL); }

// Images hidden for a KotH row, so that a recycled view gets its picture back for any other row.
static void* g_hidden[32];
static unsigned g_hidden_next;

static void image_show(void* image, int hide) {
    if (!image) return;
    int slot = -1;
    for (int i = 0; i < 32; i++)
        if (g_hidden[i] == image) { slot = i; break; }
    if (hide) {
        if (slot < 0) g_hidden[g_hidden_next++ % 32] = image;
        FN(void, RVA_SET_ENABLED, void*, int, void*)(image, 0, NULL);
    } else if (slot >= 0) {
        g_hidden[slot] = NULL;
        FN(void, RVA_SET_ENABLED, void*, int, void*)(image, 1, NULL);
    }
}

#define PASS a, b, c, d, e, f, g, h
#define ARGS i64 a, i64 b, i64 c, i64 d, i64 e, i64 f, i64 g, i64 h
#define PTR(x) ((void*)(uintptr_t)(x))

// ---- shared helpers ----

// LoadSprite disables its Image and enables it again when an async load ends, so hiding an image after the original ran
// does not stick: every KotH row instead asks for art number 4 (no bundle = the image stays disabled, never Flag's art).
// Where the caller has no per-row hook point, the row is still in one of its callee-saved registers: the schedule window
// keeps it in x23, the ranked-open window keeps a pointer to it in x26. x1/x2 are free (the original takes none).
#define ROW_STUB(NAME)                                                                                       \
    __asm__(".pushsection .text\n.balign 4\n.globl hook_" #NAME "\n.hidden hook_" #NAME "\n.type hook_" #NAME    \
            ",%function\nhook_" #NAME ":\n mov x1, x23\n mov x2, x26\n b " #NAME "_row\n.popsection")

#define RA_THUMB_SCHED_REGULAR 0x16C746Cu  // RankerMatchScheduleWindow.SetData, x23 = row
#define RA_THUMB_SCHED_RANKED  0x16C7740u  // same
#define RA_THUMB_OPEN          0x1895848u  // BattleRuleOpenWindow.SetData, *x26 = row
#define RA_BANNER_OPEN         0x18958B8u  // same

KF_ORIG_STUB1(koth_ui_thumb, 0xf81e0ff3)  // str x19,[sp,#-0x20]!
ROW_STUB(koth_ui_thumb);
__attribute__((used, visibility("hidden"))) i64 koth_ui_thumb_row(i64 a, i64 x23, i64 x26) {
    uintptr_t ra = (uintptr_t)__builtin_return_address(0) - g_base;
    int sc = ra == RA_THUMB_DEFAULT ? SC_DEFAULT : ra == RA_THUMB_SELECT ? SC_SELECT : ra == RA_THUMB_HEADER ? SC_HEADER
           : ra == RA_THUMB_REPLAY ? SC_REPLAY : ra == RA_THUMB_INVITE ? SC_INVITE : ra == RA_THUMB_SEASON ? SC_SEASON : -1;
    if ((int32_t)a == FLAG_TYPE &&
        ((sc >= 0 && g_scope[sc]) ||
         ((ra == RA_THUMB_SCHED_REGULAR || ra == RA_THUMB_SCHED_RANKED) && is_koth_row(PTR(x23))) ||
         (ra == RA_THUMB_OPEN && x26 && is_koth_row(*(void**)PTR(x26)))))
        a = ART_NUMBER;
    if ((int32_t)a == KOTH_RANK_KEY) a = ART_NUMBER;  // rank-up popup: the entry's own type
    return koth_ui_thumb_orig(a, 0, 0, 0, 0, 0, 0, 0);
}

KF_ORIG_STUB1(koth_ui_openbanner, 0xf81d0ff5)  // str x21,[sp,#-0x30]!
ROW_STUB(koth_ui_openbanner);
__attribute__((used, visibility("hidden"))) i64 koth_ui_openbanner_row(i64 a, i64 x23, i64 x26) {
    (void)x23;
    uintptr_t ra = (uintptr_t)__builtin_return_address(0) - g_base;
    if ((int32_t)a == FLAG_TYPE && ra == RA_BANNER_OPEN && x26 && is_koth_row(*(void**)PTR(x26))) a = ART_NUMBER;
    return koth_ui_openbanner_orig(a, 0, 0, 0, 0, 0, 0, 0);
}

static int result_is_koth(void) {
    void* info = FN(void*, RVA_RESULT_INFO, void*)(NULL);
    return info && koth_is_koth(AT(int32_t, info, 0x18));
}

// ---- KotH's own rank where the client picks one by rule type (all "Flag" otherwise) ----

#define RA_RANK_RESULT     0x18A7A08u  // ResultManager.CollectResultInfoAsync: the rank before this battle
#define RA_RANK_UP_TASK    0x144963Cu  // BattleDisplayPresenter.RankUpTask: the popup's entry
#define RA_SAFE_RANK_PROPS 0x18E41F0u  // PhotonUtil.GetDefaultLocalPlayerProperties
#define RA_BEST_HOME       0x159FF28u  // HomeUIManager.IsRankUp
#define RA_BEST_RESULT     0x18A419Cu  // ResultManager.IsForceReturnHome

static int g_rankup_pending;  // the last battle was KotH and its rank-up has not been shown
static int g_rankup_pre;      // KotH rank before that battle
static int g_result_rank_missing;

KF_ORIG_STUB1(koth_ui_rank, 0xf81d0ff5)  // str x21,[sp,#-0x30]!
i64 hook_koth_ui_rank(ARGS) {  // UserBattleRankListInfo.GetRankInfo(this, type)
    uintptr_t ra = (uintptr_t)__builtin_return_address(0) - g_base;
    if ((int32_t)b == FLAG_TYPE &&
        ((ra == RA_RANK_LOBBY && g_scope[SC_LOBBY_RANK]) || (ra == RA_RANK_CARD && g_scope[SC_CARD_RANK])))
        b = KOTH_RANK_KEY;  // the server's own KotH entry (sent only to builds with this hook)
    if (ra == RA_RANK_RESULT) {
        g_result_rank_missing = 0;
        if ((int32_t)b == FLAG_TYPE && (kf_koth_active() || result_is_koth())) {
            i64 own = koth_ui_rank_orig(a, KOTH_RANK_KEY, c, d, e, f, g, h);
            g_rankup_pending = own != 0;
            if (own) {
                g_rankup_pre = AT(int32_t, PTR(own), 0x18);
                return own;
            }
            g_result_rank_missing = 1;  // no entry: the original runs, and the rank row is hidden
        } else {
            g_rankup_pending = 0;
        }
    }
    if (ra == RA_RANK_UP_TASK && g_rankup_pending) {
        g_rankup_pending = 0;
        b = KOTH_RANK_KEY;
    }
    return koth_ui_rank_orig(PASS);
}

// The client compares only types 1-3 against their stored best, so KotH's rank-up is decided here.
KF_ORIG_STUB1(koth_ui_best, 0xa9bd57f6)  // stp x22,x21,[sp,#-0x30]!
i64 hook_koth_ui_best(ARGS) {  // UserBattleRankListInfo.IsBestRank(this, type, out info)
    uintptr_t ra = (uintptr_t)__builtin_return_address(0) - g_base;
    if (!g_rankup_pending || (ra != RA_BEST_HOME && ra != RA_BEST_RESULT)) return koth_ui_best_orig(PASS);
    void* own = PTR(koth_ui_rank_orig(a, KOTH_RANK_KEY, 0, d, e, f, g, h));
    int now = own ? AT(int32_t, own, 0x18) : 0;
    if (ra == RA_BEST_RESULT) {  // the list is not rebuilt yet: the new rank is in the battle result
        void* info = FN(void*, RVA_RESULT_INFO, void*)(NULL);
        void* current = info ? AT(void*, info, 0xB0) : NULL;
        now = current ? AT(int32_t, current, 0x18) : 0;
    }
    int up = own && now >= 2 && g_rankup_pre >= 1 && now > g_rankup_pre;
    if (c) *(void**)PTR(c) = up ? own : NULL;
    if (!up && ra == RA_BEST_HOME) g_rankup_pending = 0;
    return up;
}

// The local player's rank as published to the room.
KF_ORIG_STUB1(koth_ui_saferank, 0xa9be4ff4)  // stp x20,x19,[sp,#-0x20]!
i64 hook_koth_ui_saferank(ARGS) {  // BattleUtil.GetSafeMyRank(type)
    uintptr_t ra = (uintptr_t)__builtin_return_address(0) - g_base;
    if ((int32_t)a == FLAG_TYPE && ra == RA_SAFE_RANK_PROPS && (g_matching_koth || kf_koth_active())) a = KOTH_RANK_KEY;
    return koth_ui_saferank_orig(PASS);
}

KF_ORIG_STUB1(koth_ui_myrank, 0xd102c3ff)  // sub sp,sp,#0xb0
i64 hook_koth_ui_myrank(ARGS) {  // ResultMyRankView.Initialize(this): no KotH entry, so no rank at all
    void* self = PTR(a);
    i64 r = koth_ui_myrank_orig(PASS);
    void* root = self && g_result_rank_missing && result_is_koth() ? AT(void*, self, 0x48) : NULL;
    if (root) FN(void, 0x23DED74u, void*, int, void*)(root, 0, NULL);
    return r;
}

KF_ORIG_STUB1(koth_ui_rankup, 0xd101c3ff)  // sub sp,sp,#0x70
i64 hook_koth_ui_rankup(ARGS) {  // RankUpWindow.SetInfo(this, info, onComplete)
    void* self = PTR(a);
    void* info = PTR(b);
    int koth = info && AT(int32_t, info, 0x10) == KOTH_RANK_KEY;
    i64 r = koth_ui_rankup_orig(PASS);
    if (!self) return r;
    void* label = koth ? AT(void*, self, 0x58) : NULL;
    if (label) FN(void, RVA_SET_TEXT, void*, void*, void*)(label, loc_text("koth.name"), NULL);
    return r;
}


// ---- one-row screens ----

#define SCREEN(NAME, I0, SC, ROW_EXPR, KOTH_EXPR)                        \
    KF_ORIG_STUB1(NAME, I0)                                                        \
    i64 hook_##NAME(ARGS) {                                                        \
        void* self = PTR(a);                                                       \
        (void)self;                                                                \
        void* row = (ROW_EXPR);                                                    \
        int koth = (KOTH_EXPR);                                                    \
        g_scope[SC] = (uint8_t)koth;                                               \
        i64 result = NAME##_orig(PASS);                                            \
        g_scope[SC] = 0;                                                           \
        return result;                                                             \
    }

static void* default_view_row(void* self) {
    void* info = self ? AT(void*, self, 0x130) : NULL;
    return info ? AT(void*, info, 0x58) : NULL;
}

SCREEN(koth_ui_default, 0xfc1b0fea, SC_DEFAULT, default_view_row(self), is_koth_row(row))
KF_ORIG_STUB1(koth_ui_select, 0xf81c0ff7)  // str x23,[sp,#-0x40]!
i64 hook_koth_ui_select(ARGS) {  // BattleRuleSelectCellView.SetData(this, info, onClick)
    int koth = b && is_koth_row(AT(void*, PTR(b), 0x58));
    g_scope[SC_SELECT] = (uint8_t)koth;
    i64 result = koth_ui_select_orig(PASS);
    g_scope[SC_SELECT] = 0;
    // Leave _rankThumbnail (+0x58) enabled: BattleRuleViewInfo..ctor redirects FLAG_TYPE -> KOTH_RANK_KEY (10), so
    // SetRegularView/SetRankerView load KotH's own ui/league/thumbnail_league_<rank> sprite for all ranks (0..16).
    return result;
}
SCREEN(koth_ui_header, 0xf81d0ff5, SC_HEADER, PTR(b), (g_matching_koth = (uint8_t)is_koth_row(row)))
SCREEN(koth_ui_replay, 0xa9bd57f6, SC_REPLAY, PTR(b), is_koth_row(row))
// InvitationMatchInfo carries the rule id (+0x30) and type (+0x34) instead of a row.
SCREEN(koth_ui_invite, 0xd10243ff, SC_INVITE, PTR(b),
       row && AT(int32_t, row, 0x34) == FLAG_TYPE && koth_is_koth(AT(int32_t, row, 0x30)))

// ---- lobby card rank ----

KF_ORIG_STUB1(koth_ui_viewinfo, 0xf81a0ffb)  // str x27,[sp,#-0x60]!
i64 hook_koth_ui_viewinfo(ARGS) {  // BattleRuleViewInfo..ctor(this, matchType, row)
    g_scope[SC_LOBBY_RANK] = (uint8_t)is_koth_row(PTR(c));
    i64 result = koth_ui_viewinfo_orig(PASS);
    g_scope[SC_LOBBY_RANK] = 0;
    return result;
}

KF_ORIG_STUB1(koth_ui_card, 0xd10143ff)  // sub sp,sp,#0x50
i64 hook_koth_ui_card(ARGS) {  // BattleRuleRotationScrollCellView.RefreshView(this): row = SelectedInfo.RuleMaster
    void* info = a ? AT(void*, PTR(a), 0xD0) : NULL;
    g_scope[SC_CARD_RANK] = (uint8_t)(info && is_koth_row(AT(void*, info, 0x58)));
    i64 result = koth_ui_card_orig(PASS);
    g_scope[SC_CARD_RANK] = 0;
    return result;
}

// ---- result screen: team percentages and each player's share instead of Flag's flags ----

#define RVA_TMP_SET_TEXT 0x19ABA80u  // TMP_Text.set_text, as the HUD uses it
#define RVA_GET_GAMEOBJECT 0x29ADEF0u
#define RVA_SET_ACTIVE 0x23DED74u

static void component_off(void* component) {
    void* go = component ? FN(void*, RVA_GET_GAMEOBJECT, void*, void*)(component, NULL) : NULL;
    if (go) FN(void, RVA_SET_ACTIVE, void*, int, void*)(go, 0, NULL);
}

#define RVA_LOAD_SPRITE 0x16E22A4u     // LoadManager.LoadSprite(path, Image, callback, destroyFlag, isFront), static
#define RVA_PRESERVE_ASPECT 0x2492114u  // Image.set_preserveAspect
#define RVA_SET_COLOR 0x248A810u        // Graphic.set_color

typedef struct { float r, g, b, a; } color_t;  // passed in s0-s3, like UnityEngine.Color
typedef struct { float x, y, z; } v3_t;
typedef struct { float x, y; } v2f_t;
static void* component_transform(void* component);

// A table icon: white art drawn black like the game's own KO mark. Hidden if its bundle is missing.
static void row_icon(void* image, const char* name) {
    if (!image) return;
    char path[64];
    snprintf(path, sizeof path, "ui/koth/%s.unity3d", name);
    int there = FN(int, RVA_BUNDLE_EXISTS, void*, void*)(il2_str(path), NULL) & 0xff;
    image_show(image, !there);
    if (!there) return;
    path[strlen(path) - (sizeof ".unity3d" - 1)] = '\0';
    static const color_t black = {0.0f, 0.0f, 0.0f, 1.0f};
    FN(void, RVA_LOAD_SPRITE, void*, void*, void*, uint32_t, int, void*)(il2_str(path), image, NULL, 0, 1, NULL);
    FN(void, RVA_PRESERVE_ASPECT, void*, int, void*)(image, 1, NULL);
    FN(void, RVA_SET_COLOR, void*, color_t, void*)(image, black, NULL);
    // The cell's count sits under its icon (as under the KO icon): shrink the icon around a low pivot so the number
    // below it stays readable. Rect.pivot is the prefab's centre, so this keeps the icon in the upper part of its cell.
    void* rect = component_transform(image);
    if (rect) {
        v2f_t pivot = {0.5f, 0.2f};
        v3_t scale = {0.62f, 0.62f, 1.0f};
        FN(void, 0x2777EE8u, void*, v2f_t, void*)(rect, pivot, NULL);   // RectTransform.set_pivot
        FN(void, 0x278A05Cu, void*, v3_t, void*)(rect, scale, NULL);    // Transform.set_localScale
    }
}

static void* component_transform(void* component) { return FN(void*, 0x29ADE84u, void*, void*)(component, NULL); }


// Flag's banner (three slots per side and a flag on a distance track) goes entirely; the battle HUD's two bars take its
// place. The winner is the game's own result for the local team, not a comparison of the rounded numbers.
KF_ORIG_STUB1(koth_ui_score, 0x6dba2beb)  // stp d11,d10,[sp,#-0x60]!
i64 hook_koth_ui_score(ARGS) {  // ResultFlagFlightScoreView.Initialize(this)
    void* self = PTR(a);
    i64 r = koth_ui_score_orig(PASS);
    if (!self || !result_is_koth()) return r;
    int32_t mine = kf_kothhud_local_team();
    int32_t percent[2] = {0};
    int have = kf_koth_result_team(mine, &percent[0]) && kf_koth_result_team(mine ^ 1, &percent[1]);
    void* labels = AT(void*, self, 0x78);
    int winner = kf_koth_result_winner();      // authoritative team, never the rounded numbers
    if (have && labels && ARR_LEN(labels) > 0)
        kf_kothhud_result(component_transform(self), AT(void*, self, 0xA8), ARR_AT(labels, 0), mine, percent,
                          winner < 0 ? -1 : winner == mine ? 0 : 1);
    // After the bars are built from them: the originals used as templates.
    static const int arrays[] = {0x48, 0x50, 0x58, 0x60, 0x68, 0x70, 0x78, 0x80};
    for (int i = 0; i < 8; i++) {
        void* list = AT(void*, self, arrays[i]);
        for (int32_t j = 0; list && j < ARR_LEN(list); j++) component_off(ARR_AT(list, j));
    }
    for (int off = 0x88; off <= 0xC0; off += 8) component_off(AT(void*, self, off));
    return r;
}

// Two icon columns with a percentage under each, where Flag has flags taken and lost. Empty when not known.
static void share_label(void* label, int have, int32_t percent) {
    if (!label) return;
    char text[16] = "";
    if (have) snprintf(text, sizeof text, "%d%%", percent);
    FN(void, 0x266BE70u, void*, int, void*)(label, 0, NULL);  // Text.set_resizeTextForBestFit
    FN(void, 0x266C33Cu, void*, int, void*)(label, 1, NULL);  // horizontalOverflow = Overflow: "100%" must not wrap
    FN(void, RVA_SET_TEXT, void*, void*, void*)(label, il2_str(text), NULL);
}

KF_ORIG_STUB1(koth_ui_resultcell, 0xfc190fea)  // str d10,[sp,#-0x70]!
i64 hook_koth_ui_resultcell(ARGS) {  // ResultTeamMemberListCellView.Initialize(this, result, battle, isFollow)
    void* self = PTR(a);
    void* battle = PTR(c);
    i64 r = koth_ui_resultcell_orig(PASS);  // first: nothing may run before it that could touch the FP registers
    if (!self || !result_is_koth()) return r;
    row_icon(AT(void*, self, 0x58), "koth_icon_result");   // gained
    row_icon(AT(void*, self, 0x68), "koth_icon_blocked");  // blocked
    int32_t gained = 0, blocked = 0;
    int have = battle && kf_koth_result_player(AT(void*, battle, 0x10), AT(int32_t, battle, 0x58), &gained, &blocked);
    share_label(AT(void*, self, 0x60), have, gained);
    share_label(AT(void*, self, 0x70), have, blocked);
    return r;
}

// ---- ranked-open popup: the prefab has 2 fixed slots (Rule1/Rule2); clone extra rows if needed ----

#define RVA_THUMB_PATH      0x1875CB0u  // ResourceUtil.GetThumbnailBattleRulePath(int)
#define RVA_OPENBANNER_PATH 0x1877100u  // ResourceUtil.GetBannerBattleRuleOpenPath(int)
#define RVA_OPEN_DESC       0x1895924u  // BattleRuleOpenWindow.GetDescription(BattleRuleType)
#define RVA_TR_PARENT       0x277944Cu  // Transform.get_parent
#define RVA_TR_CHILD_COUNT  0x278B11Cu  // Transform.get_childCount
#define RVA_TR_GET_CHILD    0x278B6C0u  // Transform.GetChild(int)
#define RVA_RECT_GET_POS    0x2777BE4u  // RectTransform.get_anchoredPosition
#define RVA_RECT_SET_POS    0x2777C80u  // RectTransform.set_anchoredPosition
#define RVA_OBJ_INSTANTIATE 0x23EF774u  // Object.Instantiate(Object, Transform, bool)
#define RVA_OBJ_GET_TYPE    0x24C79F4u  // System.Object.GetType
#define RVA_GO_GET_COMP     0x23DE744u  // GameObject.GetComponent(Type)
#define RVA_GO_GET_TR       0x23DEC28u  // GameObject.get_transform

static int find_child_index(void* parent, void* target_comp) {
    if (!parent || !target_comp) return -1;
    void* target_tr = component_transform(target_comp);
    if (!target_tr) return -1;
    int32_t count = FN(int32_t, RVA_TR_CHILD_COUNT, void*, void*)(parent, NULL);
    for (int32_t i = 0; i < count; i++) {
        if (FN(void*, RVA_TR_GET_CHILD, void*, int32_t, void*)(parent, i, NULL) == target_tr) return i;
    }
    return -1;
}

static void* clone_child_comp(void* clone_tr, int idx, void* template_comp) {
    if (!clone_tr || idx < 0 || !template_comp) return NULL;
    void* child_tr = FN(void*, RVA_TR_GET_CHILD, void*, int32_t, void*)(clone_tr, idx, NULL);
    void* child_go = child_tr ? FN(void*, RVA_GET_GAMEOBJECT, void*, void*)(child_tr, NULL) : NULL;
    void* type = FN(void*, RVA_OBJ_GET_TYPE, void*, void*)(template_comp, NULL);
    return (child_go && type) ? FN(void*, RVA_GO_GET_COMP, void*, void*, void*)(child_go, type, NULL) : NULL;
}

static void* open_view_root_tr(void* view) {
    void* comp = view ? AT(void*, view, 0x10) : NULL;  // OpenRuleViewInfo._name
    void* comp_tr = comp ? component_transform(comp) : NULL;
    return comp_tr ? FN(void*, RVA_TR_PARENT, void*, void*)(comp_tr, NULL) : NULL;
}

KF_ORIG_STUB1(koth_ui_open, 0xa9bb67fa)  // stp x26,x25,[sp,#-0x50]!
i64 hook_koth_ui_open(ARGS) {  // BattleRuleOpenWindow.SetData(this, BattleRuleMasterData[], onNext)
    void* self = PTR(a);
    void* rows = PTR(b);
    i64 result = koth_ui_open_orig(PASS);
    void* views = self ? AT(void*, self, 0x40) : NULL;
    if (!views || !rows) return result;
    int32_t rlen = ARR_LEN(rows);
    int32_t vlen = ARR_LEN(views);
    int32_t n = rlen < vlen ? rlen : vlen;
    for (int32_t i = 0; i < n; i++) {
        void* view = ARR_AT(views, i);
        if (!view) continue;
        int koth = is_koth_row(ARR_AT(rows, i));
        void* description = AT(void*, view, 0x20);
        if (koth && description)
            FN(void, RVA_SET_TEXT, void*, void*, void*)(description, loc_text("koth.openRule"), NULL);
    }
    if (rlen <= vlen || vlen < 2) return result;
    if (rlen > 6) rlen = 6;
    void* tr0 = open_view_root_tr(ARR_AT(views, 0));
    void* tmpl_view = ARR_AT(views, vlen - 1);
    void* tr1 = open_view_root_tr(tmpl_view);
    void* win_tr = tr0 ? FN(void*, RVA_TR_PARENT, void*, void*)(tr0, NULL) : NULL;
    void* tmpl_go = tr1 ? FN(void*, RVA_GET_GAMEOBJECT, void*, void*)(tr1, NULL) : NULL;
    if (!tr0 || !tr1 || !win_tr || !tmpl_go) return result;

    v2f_t pos0 = FN(v2f_t, RVA_RECT_GET_POS, void*, void*)(tr0, NULL);
    v2f_t pos1 = FN(v2f_t, RVA_RECT_GET_POS, void*, void*)(tr1, NULL);
    float orig_step = (pos0.y - pos1.y) / (float)(vlen - 1);
    if (orig_step <= 0.0f) return result;
    float mid = 0.5f * (pos0.y + pos1.y);
    float scale = (float)vlen / (float)rlen;
    if (scale < 0.45f) scale = 0.45f;
    float step = orig_step * scale;
    v3_t vscale = {scale, scale, 1.0f};

    // Fit existing prefab rows into the scaled vertical band.
    for (int32_t i = 0; i < vlen; i++) {
        void* rtr = open_view_root_tr(ARR_AT(views, i));
        if (!rtr) continue;
        v2f_t p = {pos0.x, mid + (0.5f * (float)(rlen - 1) - (float)i) * step};
        FN(void, RVA_RECT_SET_POS, void*, v2f_t, void*)(rtr, p, NULL);
        FN(void, 0x278A05Cu, void*, v3_t, void*)(rtr, vscale, NULL);
    }

    // Resolve child indices dynamically from the template slot so layout order is never assumed.
    void* t_name = AT(void*, tmpl_view, 0x10);
    void* t_icon = AT(void*, tmpl_view, 0x18);
    void* t_desc = AT(void*, tmpl_view, 0x20);
    void* t_thumb = AT(void*, tmpl_view, 0x28);
    int idx_name = find_child_index(tr1, t_name);
    int idx_icon = find_child_index(tr1, t_icon);
    int idx_desc = find_child_index(tr1, t_desc);
    int idx_thumb = find_child_index(tr1, t_thumb);

    for (int32_t i = vlen; i < rlen; i++) {
        void* row = ARR_AT(rows, i);
        if (!row) continue;
        void* clone_go = FN(void*, RVA_OBJ_INSTANTIATE, void*, void*, int, void*)(tmpl_go, win_tr, 0, NULL);
        void* clone_tr = clone_go ? FN(void*, RVA_GO_GET_TR, void*, void*)(clone_go, NULL) : NULL;
        if (!clone_tr) continue;
        v2f_t p = {pos0.x, mid + (0.5f * (float)(rlen - 1) - (float)i) * step};
        FN(void, RVA_RECT_SET_POS, void*, v2f_t, void*)(clone_tr, p, NULL);
        FN(void, 0x278A05Cu, void*, v3_t, void*)(clone_tr, vscale, NULL);

        void* c_name = clone_child_comp(clone_tr, idx_name, t_name);
        void* c_icon = clone_child_comp(clone_tr, idx_icon, t_icon);
        void* c_desc = clone_child_comp(clone_tr, idx_desc, t_desc);
        void* c_thumb = clone_child_comp(clone_tr, idx_thumb, t_thumb);

        int koth = is_koth_row(row);
        int32_t rule_type = AT(int32_t, row, 0x34);
        int32_t art = koth ? ART_NUMBER : rule_type;

        if (c_name) FN(void, RVA_SET_TEXT, void*, void*, void*)(c_name, AT(void*, row, 0x18), NULL);
        if (c_desc) {
            void* desc_str = koth ? loc_text("koth.openRule")
                                  : FN(void*, RVA_OPEN_DESC, void*, int32_t, void*)(self, rule_type, NULL);
            FN(void, RVA_SET_TEXT, void*, void*, void*)(c_desc, desc_str, NULL);
        }
        if (c_icon) {
            void* icon_path = FN(void*, RVA_THUMB_PATH, int32_t, void*)(art, NULL);
            FN(void, RVA_LOAD_SPRITE, void*, void*, void*, uint32_t, int, void*)(icon_path, c_icon, NULL, 0, 0, NULL);
        }
        if (c_thumb) {
            void* thumb_path = FN(void*, RVA_OPENBANNER_PATH, int32_t, void*)(art, NULL);
            FN(void, RVA_LOAD_SPRITE, void*, void*, void*, uint32_t, int, void*)(thumb_path, c_thumb, NULL, 0, 0, NULL);
        }
    }
    return result;
}

// ---- rules popup: keep the original list, replace its Flag pages ----

KF_ORIG_STUB1(koth_ui_rules, 0xa9bb67fa)  // stp x26,x25,[sp,#-0x50]!
i64 hook_koth_ui_rules(ARGS) {  // List<BattleRuleDescriptionInfo> BattleRuleWindow.GetRuleDescription(this, row)
    static const char* const titles[] = {"koth.rule1Title", "koth.rule2Title", "koth.rule3Title"};
    static const char* const texts[] = {"koth.rule1", "koth.rule2", "koth.rule3"};
    int koth = is_koth_row(PTR(b));
    void* list = PTR(koth_ui_rules_orig(PASS));
    if (!koth || !list) return (i64)(uintptr_t)list;
    void* items = AT(void*, list, 0x10);
    int32_t n = AT(int32_t, list, 0x18);
    if (!items) return (i64)(uintptr_t)list;
    if (n > 3) n = 3, AT(int32_t, list, 0x18) = 3;
    for (int32_t i = 0; i < n; i++) {
        void* page = ARR_AT(items, i);
        if (!page) continue;
        AT(void*, page, 0x10) = loc_text(titles[i]);
        AT(void*, page, 0x18) = loc_text(texts[i]);
        // No rules banner exists for any mode; number 4 keeps any that ever appears for type 2 off this page.
        AT(void*, page, 0x20) = FN(void*, RVA_BANNER_PATH, int, int, void*)(ART_NUMBER, i + 1, NULL);
    }
    return (i64)(uintptr_t)list;
}

// ---- ranked schedule window ("Rule Update"): the thumb hook picks each row's art; this scopes the season row ----

KF_ORIG_STUB1(koth_ui_schedule, 0xa9ba6ffc)  // stp x28,x27,[sp,#-0x60]!
i64 hook_koth_ui_schedule(ARGS) {  // RankerMatchScheduleWindow.SetData(this, regularIds, rankerIds, seasonRow, onClose)
    int season = is_koth_row(PTR(d));
    g_scope[SC_SEASON] = (uint8_t)season;
    i64 result = koth_ui_schedule_orig(PASS);
    g_scope[SC_SEASON] = 0;
    return result;
}
