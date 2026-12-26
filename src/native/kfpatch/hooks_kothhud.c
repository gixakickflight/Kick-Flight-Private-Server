// KotH phase 5, HUD stage 1 (docs/re-notes/koth-5.md): two capture bars, percentages, zone icon and bar states.
// Sprites come from the AssetBundle embedded in this library (kothhud_bundle.S). Every decision is koth_hud_logic's; this file only
// turns its view into uGUI objects built under the battle Canvas. Stage 2 (announcements, overtime seconds, slow icon, hiding the
// flag widgets) goes in apply() under the matching KOTH_HUD_DIRTY_* bits.
// Driven by existing hooks, all on the Unity main thread: TimeView.SetTime (kf_kothhud_tick: which battle HUD is alive),
// GameManager.UpdateState (kf_kothhud_frame) and FieldManager.CreateGoalObject (kf_kothhud_reset).
// Cross-frame objects are held only through strong GC handles and checked with alive(). Any missing piece is logged once and
// skipped or drawn as a plain tinted Image.
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include "kfpatch.h"
#include "koth_api.h"
#include "koth_hud_logic.h"

extern uintptr_t g_base;
uint32_t kf_gc_new(void* o);            // hooks_pinghud.c
void* kf_gc_get(uint32_t h);
void kf_gc_free(uint32_t h);
void* kf_il2cpp_str(const char* s);

extern const unsigned char kf_kothhud_bundle[], kf_kothhud_bundle_end[];   // kothhud_bundle.S

#define HLOG(...) __android_log_print(ANDROID_LOG_INFO, "KFHUD", __VA_ARGS__)
#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))

typedef struct { float x, y, z; } v3_t;
typedef struct { float x, y; } v2f_t;
typedef struct { float x, y, w, h; } rectf_t;
typedef struct { float r, g, b, a; } col_t;

// Layout in Canvas units (reference 750x1334), x from the left edge, y from the top.
#define REF_HALF_W 375.0f
#define BAR_W 180.0f
#define BAR_H 28.0f
#define BAR_X_LEFT 148.5f               // left edge of the left bar
#define BAR_X_RIGHT 424.5f              // left edge of the right bar
#define BAR_Y 98.0f
#define FILL_W 172.0f                   // koth_bar_fill at 1/6 (frame 1080x168 -> 180x28)
#define FILL_H 20.0f
#define FILL_SLANT (FILL_H * 2.0f / 7.0f)
#define FILL_TRAVEL (FILL_W - FILL_SLANT)   // shifting the slanted fill by this much empties the slanted mask at every height
#define EDGE_W (128.0f / 6.0f)
#define EDGE_H (160.0f / 6.0f)
#define ZONE_X 376.5f                   // centre of the zone icon
#define ZONE_Y 60.0f
#define ZONE_SIZE 56.0f
#define SLOW_X (ZONE_X + 46.0f)        // beside the zone icon, above the right bar
#define SLOW_SIZE 32.0f
#define CONTEST_SIZE 36.0f              // icon_contested, centred on the outer end of its bar
#define PERCENT_FONT 22.0f
#define SHINE_PERIOD_MS 1200
#define BANNER_Y 520.0f                 // centre of the announcement: below the minimap and the native skill banner
#define BANNER_Y_OVERTIME 640.0f        // the game's own overtime notice sits at BANNER_Y
#define BANNER_W 440.0f                 // koth_banner is 4:1
#define BANNER_H 110.0f
#define BANNER_FONT 40.0f

enum { SP_FRAME, SP_FILL, SP_EDGE, SP_CONTESTED, SP_BANNER, SP_ICON_ZONE, SP_ICON_ZONE_BOLD, SP_ICON_CONTESTED, SP_ICON_SLOW, SP_N };
static const char* const kSpriteName[SP_N] = {"koth_bar_frame", "koth_bar_fill", "koth_bar_edge", "koth_bar_contested",
    "koth_banner", "koth_icon_zone", "koth_icon_zone_bold", "koth_icon_contested", "koth_icon_slow"};

// Every object of the HUD that is touched after creation. All are children (at any depth) of O_ROOT.
enum { O_ROOT, O_ZONE, O_SLOW, O_BANNER, O_BANNER_TEXT, O_SIDE };
enum { P_MASK, P_FILL, P_STRIPES, P_GLOW, P_FRAME, P_ICON, P_TEXT, P_N };   // per side, P_MASK is also the dim track
#define O_OF(side, piece) (O_SIDE + (side) * P_N + (piece))
#define O_N (O_SIDE + KOTH_HUD_TEAMS * P_N)

static uint32_t h_time_view, h_obj[O_N], h_sprite[SP_N];
static bool built, gave_up, masked;
static koth_hud_t hud;
static int32_t shown_percent[KOTH_HUD_TEAMS];  // last numbers drawn, kept for the result screen
static int32_t shown_team;                     // the local team, likewise
static bool result_shown;
int32_t kf_kothhud_local_team(void) { return shown_team == 1; }
int32_t kf_kothhud_percent(int32_t team) { return team >= 0 && team < KOTH_HUD_TEAMS ? shown_percent[team] : 0; }
static koth_hud_view_t last;            // what the widgets show
static uint32_t warned;
#define FLAG_MAX 48
static uint32_t h_flag[FLAG_MAX];   // flag widgets switched off in KotH
static int flag_count, flag_tries;

// .rodata icall names used by the AssetBundle wrappers (preflight: il2cpp_resolve_icall must know them)
#define LIT_LOAD_MEMORY 0x32E182Eu
#define LIT_LOAD_ASSET 0x32E18E7u
#define LIT_UNLOAD 0x32E197Au

static int alive(void* o) {
    return o && *(void* volatile*)((char*)o + 0x10) != NULL && FN(int, 0x23E1338u, void*, void*)(o, NULL) != 0;
}
static void* klass_of(void* o) { return *(void* volatile*)o; }
static void* type_of_class(void* klass) {   // il2cpp_type_get_object(il2cpp_class_get_type(klass))
    return FN(void*, 0x120A318u, void*)(FN(void*, 0x1208D10u, void*)(klass));
}
static void* find_class(const char* ns, const char* name) {
    size_t n = 0;
    void** as = FN(void**, 0x120A014u, void*, size_t*)(FN(void*, 0x120A008u, void)(), &n);
    void* klass = NULL;
    for (size_t i = 0; as && i < n && !klass; i++)
        klass = FN(void*, 0x1208CACu, void*, const char*, const char*)(FN(void*, 0x1208C84u, void*)(as[i]), ns, name);
    return klass;
}
static void warn_once(uint32_t bit, const char* what) {
    if (warned & (1u << bit)) return;
    warned |= 1u << bit;
    HLOG("missing %s: piece skipped or plain", what);
}

static uint64_t mono_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000u + (uint64_t)t.tv_nsec / 1000000u;
}

// ---- sprites ----

// The committed bundle is in the served (Octo) form, which the client de-obfuscates after download: the first 7 bytes are "UnityFS" XOR
// kXor, the plain file is "Uni" + bytes[7..] with byte 55 (inside the blocks info) inverted. Same transform as octo_to_unityfs in
// scripts/build-action-asset-bundles.py. Returns the plain bundle (built once, kept for the process) or NULL.
static const unsigned char* plain_bundle(size_t* out_n) {
    static unsigned char* plain;
    static size_t plain_n;
    static const unsigned char kXor[7] = {0x6F, 0x0F, 0xFA, 0x46, 0xD3, 0x28, 0x3A};
    if (!plain) {
        size_t n = (size_t)(kf_kothhud_bundle_end - kf_kothhud_bundle);
        if (n < 64) return NULL;
        for (int i = 0; i < 7; i++)
            if ((kf_kothhud_bundle[i] ^ kXor[i]) != (unsigned char)"UnityFS"[i]) return NULL;
        plain = malloc(n - 4);
        if (!plain) return NULL;
        memcpy(plain, "Uni", 3);
        memcpy(plain + 3, kf_kothhud_bundle + 7, n - 7);
        plain[55] ^= 0xFF;
        plain_n = n - 4;
    }
    *out_n = plain_n;
    return plain;
}

static int icall_known(uint32_t lit) {
    return FN(void*, 0x1208C54u, const char*)((const char*)(g_base + lit)) != NULL;
}

// Embedded bytes -> byte[] -> AssetBundle.LoadFromMemory -> LoadAsset(key, Sprite) x9 -> Unload(false). Returns sprites loaded.
static int load_sprites(void* spriteKlass) {
    size_t n = 0;
    const unsigned char* bytes = plain_bundle(&n);
    if (!bytes) return 0;
    if (!icall_known(LIT_LOAD_MEMORY) || !icall_known(LIT_LOAD_ASSET) || !icall_known(LIT_UNLOAD)) return 0;
    void* corlib = FN(void*, 0x1208C4Cu, void)();
    void* byteKlass = corlib ? FN(void*, 0x1208CACu, void*, const char*, const char*)(corlib, "System", "Byte") : NULL;
    void* arr = byteKlass ? FN(void*, 0x1208C6Cu, void*, size_t)(byteKlass, n) : NULL;
    if (!arr || *(size_t*)((char*)arr + 0x18) != n) return 0;
    memcpy((char*)arr + 0x20, bytes, n);
    uint32_t h_arr = kf_gc_new(arr);
    void* ab = FN(void*, 0x319BCB8u, void*, void*)(arr, NULL);
    kf_gc_free(h_arr);
    void* type = type_of_class(spriteKlass);
    if (!ab || !type) return 0;
    int got = 0;
    for (int i = 0; i < SP_N; i++) {
        char key[128];
        snprintf(key, sizeof key, "assets/colorful/assetbundleresources/ui/koth/%s.png", kSpriteName[i]);
        void* spr = FN(void*, 0x319BDA0u, void*, void*, void*, void*)(ab, kf_il2cpp_str(key), type, NULL);
        if (!spr || klass_of(spr) != spriteKlass || !alive(spr)) continue;
        h_sprite[i] = kf_gc_new(spr);
        got++;
    }
    FN(void, 0x319C500u, void*, int, void*)(ab, 0, NULL);   // Unload(false): keep the loaded sprites
    return got;
}

// ---- uGUI helpers ----

static void* obj(int i) {
    void* o = kf_gc_get(h_obj[i]);
    return alive(o) ? o : NULL;
}
static void* transform_of(void* component) { return component ? FN(void*, 0x29ADE84u, void*, void*)(component, NULL) : NULL; }
static void* go_of(void* component) { return component ? FN(void*, 0x29ADEF0u, void*, void*)(component, NULL) : NULL; }
static void set_active(void* component, int on) {
    void* go = go_of(component);
    if (go) FN(void, 0x23DED74u, void*, int, void*)(go, on, NULL);
}
static void set_pos(void* tr, float x, float y) {
    v2f_t p = {x, y};
    FN(void, 0x2777C80u, void*, v2f_t, void*)(tr, p, NULL);   // anchoredPosition
}
static void set_color(void* img, col_t c) {
    if (img) FN(void, 0x248A810u, void*, col_t, void*)(img, c, NULL);
}
static col_t rgba(uint32_t rgb, float brightness, float a) {
    col_t c = {(float)((rgb >> 16) & 0xFF) / 255.0f * brightness, (float)((rgb >> 8) & 0xFF) / 255.0f * brightness,
               (float)(rgb & 0xFF) / 255.0f * brightness, a};
    return c;
}

// Centre anchors and pivot (top centre for the root), size, position; scale 1.
static void place(void* tr, void* parent, float anchor_y, float x, float y, float w, float h) {
    FN(void, 0x278A224u, void*, void*, int, void*)(tr, parent, 0, NULL);   // SetParent(worldPositionStays: false)
    v2f_t anchor = {0.5f, anchor_y}, pivot = {0.5f, anchor_y}, size = {w, h};
    FN(void, 0x2777A18u, void*, v2f_t, void*)(tr, anchor, NULL);
    FN(void, 0x2777B4Cu, void*, v2f_t, void*)(tr, anchor, NULL);
    FN(void, 0x2777EE8u, void*, v2f_t, void*)(tr, pivot, NULL);
    FN(void, 0x2777DB4u, void*, v2f_t, void*)(tr, size, NULL);
    set_pos(tr, x, y);
    v3_t one = {1.0f, 1.0f, 1.0f};
    FN(void, 0x278A05Cu, void*, v3_t, void*)(tr, one, NULL);
}

// New GameObject on the HUD layer with one component of class `klass` (RectTransform or Image). Returns the component.
static void* new_node(void* viewGo, void* klass, const char* name) {
    void* go = FN(void*, 0x1223ED8u, void*)(klass_of(viewGo));   // object_new(GameObject)
    if (!go) return NULL;
    FN(void, 0x23DE48Cu, void*, void*, void*)(go, kf_il2cpp_str(name), NULL);   // .ctor(name)
    FN(void, 0x23DED00u, void*, int, void*)(go, FN(int, 0x23DEC94u, void*, void*)(viewGo, NULL), NULL);   // layer
    return FN(void*, 0x23DE6D4u, void*, void*, void*)(go, type_of_class(klass), NULL);   // AddComponent
}

typedef struct { void* view_go; void* rect_klass; void* image_klass; } ctx_t;

static void* new_rect(const ctx_t* c, void* parent, const char* name, float anchor_y, float x, float y, float w, float h) {
    void* tr = new_node(c->view_go, c->rect_klass, name);
    if (tr) place(tr, parent, anchor_y, x, y, w, h);
    return tr;
}

// Image with sprite `sp` (plain if missing). Stored as object `slot`; returns its transform.
static void* new_image(const ctx_t* c, void* parent, int slot, const char* name, int sp, float x, float y, float w, float h) {
    void* img = new_node(c->view_go, c->image_klass, name);
    if (!img) return NULL;
    void* sprite = kf_gc_get(h_sprite[sp]);
    if (alive(sprite)) FN(void, 0x2491DB8u, void*, void*, void*)(img, sprite, NULL);
    else warn_once((uint32_t)sp, kSpriteName[sp]);
    FN(void, 0x248A860u, void*, int, void*)(img, 0, NULL);   // raycastTarget = false
    void* tr = transform_of(img);
    if (!tr) return NULL;
    place(tr, parent, 0.5f, x, y, w, h);
    h_obj[slot] = kf_gc_new(img);
    return tr;
}

// Percentage label: a clone of the timer's TextMeshProUGUI (font and material come with it).
static void new_label(void* seconds, void* parent, int slot, float w, float h, float font) {
    void* t = alive(seconds) ? FN(void*, 0x23EF774u, void*, void*, int, void*)(seconds, parent, 0, NULL) : NULL;
    void* tr = transform_of(t);
    if (!tr) { warn_once(20, "percent label (TimeView._seconds)"); return; }
    place(tr, parent, 0.5f, 0.0f, 0.0f, w, h);
    FN(void, 0x248A860u, void*, int, void*)(t, 0, NULL);                      // raycastTarget = false
    FN(void, 0x19AC8F4u, void*, int, void*)(t, 0, NULL);                      // enableAutoSizing
    FN(void, 0x19AC638u, void*, float, void*)(t, font, NULL);         // fontSize
    FN(void, 0x19ACAA0u, void*, int, void*)(t, 514, NULL);                    // alignment: Center
    FN(void, 0x19ACA2Cu, void*, int, void*)(t, 1, NULL);                      // bold
    FN(void, 0x19AC45Cu, void*, uint32_t, void*)(t, 0xFF000000u, NULL);       // outline colour
    FN(void, 0x19AC5B8u, void*, float, void*)(t, 0.25f, NULL);                // outline width
    FN(void, 0x19ABA80u, void*, void*, void*)(t, kf_il2cpp_str(""), NULL);
    set_active(t, 1);
    h_obj[slot] = kf_gc_new(t);
}

// UnityEngine.UI.Mask on the track image: the fill, stripes and glow are clipped to the slanted shape of the fill sprite.
static bool add_mask(void* track) {
    void* klass = find_class("UnityEngine.UI", "Mask");
    void* go = go_of(track);
    void* mask = klass && go ? FN(void*, 0x23DE6D4u, void*, void*, void*)(go, type_of_class(klass), NULL) : NULL;
    if (!mask) { warn_once(21, "UI.Mask (fill ends will not be slanted)"); return false; }
    FN(void, 0x2656B04u, void*, int, void*)(mask, 1, NULL);   // showMaskGraphic: the track stays visible
    return true;
}

static void name_of(void* o, char* out, int cap) {
    void* nm = o ? FN(void*, 0x23EB894u, void*, void*)(o, NULL) : NULL;
    int len = nm ? *(int*)((char*)nm + 0x10) : 0, k = 0;
    for (; k < len && k < cap - 1; k++) out[k] = (char)((const uint16_t*)((char*)nm + 0x14))[k];
    out[k] = 0;
}

// The battle Canvas, and in `under` its direct child that contains the TimeView (the gameplay HUD: popups and results are later
// siblings or other canvases).
static void* find_canvas(void* tr, void** under) {
    *under = NULL;
    for (int i = 0; tr && i < 10; i++) {
        char name[16];
        name_of(tr, name, (int)sizeof name);
        if (strcmp(name, "Canvas") == 0) return tr;
        *under = tr;
        tr = FN(void*, 0x277944Cu, void*, void*)(tr, NULL);
    }
    return NULL;
}

static void log_canvas(void* canvas, void* under) {
    rectf_t r = FN(rectf_t, 0x27778DCu, void*, void*)(canvas, NULL);
    char line[320];
    int n = FN(int, 0x278B11Cu, void*, void*)(canvas, NULL), len = 0;
    line[0] = 0;
    for (int i = 0; i < n && i < 24 && len < (int)sizeof line - 40; i++) {
        void* child = FN(void*, 0x278B6C0u, void*, int, void*)(canvas, i, NULL);
        char name[32];
        name_of(child, name, (int)sizeof name);
        len += snprintf(line + len, sizeof line - (size_t)len, " %s%s", name, child == under ? "*" : "");
    }
    HLOG("canvas %.0fx%.0f children(%d):%s", r.w, r.h, n, line);
}

// ---- flag leftovers ----

// KotH runs on the Flag Flight rule, so the battle HUD still builds its flag widgets. Their objects are switched off (views and
// presenters stay alive and are still called). `field`: 0 = the view's own object, else the field holding the flag part.
// The zone halos are world objects, not under the Canvas: nothing here can touch them.
enum { FK_SCORE, FK_CIRCLE, FK_GOAL, FK_FLAG_ICON, FK_MEMBER, FK_N, FK_LOOK = FK_N };   // FK_LOOK is found by name
static const struct { const char* cls; const char* what; uint32_t field; bool field_is_object; } kFlagKind[FK_N] = {
    {"FlagBattleTeamScoreView", "score root", 0x38, true},        // _scoreRoot: score flags, goal distance line and its G ends
    {"MiniMapFlagCircleIconView", "minimap circle", 0, true},
    {"MiniMapGoalIconView", "minimap goal (G)", 0, true},
    {"MiniMapFlagIconView", "minimap flag and lines", 0, true},
    {"MemberIconView", "portrait flag", 0x78, false},             // Image that SetFlagSprite fills
};
static uint8_t flag_kind[FLAG_MAX];
__attribute__((unused)) static const char* flag_what(int k) { return k == FK_LOOK ? "teammate indicator flag" : kFlagKind[k].what; }

// The flag on the off-screen teammate / enemy indicators: PlayerLookIcon(Clone)/Icon/Flag.
static bool look_icon_flag(void* tr, void* go) {
    char name[24];
    name_of(go, name, (int)sizeof name);
    if (strcmp(name, "Flag") != 0) return false;
    void* up = FN(void*, 0x277944Cu, void*, void*)(tr, NULL);
    name_of(up, name, (int)sizeof name);
    if (strcmp(name, "Icon") != 0) return false;
    up = FN(void*, 0x277944Cu, void*, void*)(up, NULL);
    name_of(up, name, (int)sizeof name);
    return strncmp(name, "PlayerLookIcon", 14) == 0;
}
static int flag_stable;
static uint64_t flag_next;

static void walk_flags(void* tr, void* const types[FK_N], int depth, int* nodes) {
    if (!tr || depth > 14 || ++*nodes > 6000 || flag_count >= FLAG_MAX) return;
    void* go = go_of(tr);
    for (int k = 0; go && k < FK_N && flag_count < FLAG_MAX; k++) {
        void* view = types[k] ? FN(void*, 0x23DE744u, void*, void*, void*)(go, types[k], NULL) : NULL;   // GetComponent(Type)
        if (!view) continue;
        void* target = kFlagKind[k].field ? *(void**)((char*)view + kFlagKind[k].field) : go;
        if (!kFlagKind[k].field_is_object) target = alive(target) ? go_of(target) : NULL;
        if (!alive(target)) continue;
        flag_kind[flag_count] = (uint8_t)k;
        h_flag[flag_count++] = kf_gc_new(target);
    }
    if (go && flag_count < FLAG_MAX && look_icon_flag(tr, go)) {
        flag_kind[flag_count] = FK_LOOK;
        h_flag[flag_count++] = kf_gc_new(go);
    }
#ifdef KF_KOTH_DIAG
    if (go && flag_stable == 2) {   // once: every object named after a flag, to find owners still on screen
        char name[64], parent[64];
        name_of(go, name, (int)sizeof name);
        if (strstr(name, "lag") || strstr(name, "Goal")) {
            char top[2][64];
            void* up = FN(void*, 0x277944Cu, void*, void*)(tr, NULL);
            name_of(up, parent, (int)sizeof parent);
            for (int i = 0; i < 2; i++) {
                up = up ? FN(void*, 0x277944Cu, void*, void*)(up, NULL) : NULL;
                top[i][0] = 0;
                if (up) name_of(up, top[i], (int)sizeof top[i]);
            }
            HLOG("named node %s under %s < %s < %s active=%d", name, parent, top[0], top[1],
                 FN(int, 0x23DEDE8u, void*, void*)(go, NULL) & 1);
        }
    }
#endif
    int n = FN(int, 0x278B11Cu, void*, void*)(tr, NULL);
    for (int i = 0; i < n; i++) walk_flags(FN(void*, 0x278B6C0u, void*, int, void*)(tr, i, NULL), types, depth + 1, nodes);
}

// Re-applied once per second: an object found switched on again is reported once.
static void hide_flags(void) {
    for (int i = 0; i < flag_count; i++) {
        void* go = kf_gc_get(h_flag[i]);
        if (!alive(go)) continue;
        if (FN(int, 0x23DEDE8u, void*, void*)(go, NULL) & 1) {   // GameObject.activeSelf
            FN(void, 0x23DED74u, void*, int, void*)(go, 0, NULL);
#ifdef KF_KOTH_DIAG
            HLOG("switched off: %s", flag_what(flag_kind[i]));
#endif
        }
    }
}

#ifdef KF_KOTH_DIAG
static void log_score_root(const char* when) {
    for (int i = 0; i < flag_count; i++) {
        void* go = kf_gc_get(h_flag[i]);
        if (flag_kind[i] == FK_SCORE && alive(go))
            HLOG("score root %s: activeSelf=%d", when, FN(int, 0x23DEDE8u, void*, void*)(go, NULL) & 1);
    }
}
#endif

// The widgets appear at different moments of the intro: search once per second until the count, score root included, has
// not changed for three searches (30 searches at most).
static void find_flags(void* view) {
    uint64_t now = mono_ms();
    if (flag_stable >= 3 || flag_tries >= 30 || now < flag_next) return;
    flag_next = now + 1000;
    flag_tries++;
    void* under = NULL;
    void* canvas = find_canvas(transform_of(view), &under);
    if (!canvas) return;
    void* types[FK_N];
    for (int k = 0; k < FK_N; k++) {
        void* klass = find_class("Colorful", kFlagKind[k].cls);
        if (!klass) warn_once(26 + (uint32_t)k, kFlagKind[k].cls);
        types[k] = klass ? type_of_class(klass) : NULL;
    }
    int before = flag_count;
    for (int i = 0; i < flag_count; i++) { kf_gc_free(h_flag[i]); h_flag[i] = 0; }
    flag_count = 0;
    int nodes = 0;
    walk_flags(canvas, types, 0, &nodes);
    bool score = false;
    for (int i = 0; i < flag_count; i++) score |= flag_kind[i] == FK_SCORE;
    flag_stable = score && flag_count == before ? flag_stable + 1 : 0;
    HLOG("flag search %d: %d widgets in %d nodes", flag_tries, flag_count, nodes);
    hide_flags();
}

// ---- overtime timer ----

static void* translated(const char* key, const char* fallback);

// During overtime the game hides the timer digits and shows a fixed text (TimeView._extensionText, +0x48). This writes the
// remaining whole seconds there on every SetTime (~1 Hz); the argument is GetExtensionRemainingTime, hooked by slot 41.
// Without that field the digits are shown again. TimeView is per battle; the original text is also put back on reset.
static uint32_t h_ot_text;   // the field written to

// _extensionText is a Colorful.LocalizeText, a subclass of the legacy UnityEngine.UI.Text, not of TextMeshPro (writing it as TMP
// corrupts it and crashes). Returned only if UI.Text is among its classes.
static void* ext_text(void* view) {
    void* text = *(void* volatile*)((char*)view + 0x48);
    void* want = find_class("UnityEngine.UI", "Text");
    if (!want || !alive(text)) return NULL;
    void* klass = klass_of(text);
    for (int i = 0; klass && i < 8; i++, klass = *(void**)((char*)klass + 0x58))   // Il2CppClass.parent
        if (klass == want) return text;
    return NULL;
}
static void set_ui_text(void* text, void* str) { FN(void, 0x266BC94u, void*, void*, void*)(text, str, NULL); }

static void ot_restore(void) {
    void* text = kf_gc_get(h_ot_text);
    if (alive(text)) set_ui_text(text, translated("common.suddenDeath", "SUDDEN DEATH"));
    kf_gc_free(h_ot_text);
    h_ot_text = 0;
}

static void overtime_tick(void* view, int32_t seconds) {
    koth_view_t v;
    if (!kf_koth_view(&v) || v.phase != KOTH_PHASE_OVERTIME || seconds < 0) return;
    void* text = ext_text(view);
    char buf[96];
    if (text) {
        if (!h_ot_text) h_ot_text = kf_gc_new(text);
        void* word = translated("koth.overtime", "OVERTIME");
        int n = *(int*)((char*)word + 0x10), k = 0;
        char name[40];
        for (; k < n && k < (int)sizeof name - 1; k++) {
            uint16_t ch = ((const uint16_t*)((char*)word + 0x14))[k];
            if (ch >= 128) break;
            name[k] = (char)ch;
        }
        name[k] = 0;
        snprintf(buf, sizeof buf, "%s %d:%02d", k == n ? name : "OVERTIME", seconds / 60, seconds % 60);   // no rich text tags
        set_ui_text(text, kf_il2cpp_str(buf));
    } else {
        warn_once(25, "TimeView._extensionText (digits shown instead)");
        void* digits = *(void* volatile*)((char*)view + 0x38);   // _seconds
        if (!alive(digits)) return;
        FN(void, 0x29A8408u, void*, int, void*)(digits, 1, NULL);   // Behaviour.enabled
        snprintf(buf, sizeof buf, "<nobr>%d:%02d</nobr>", seconds / 60, seconds % 60);
        FN(void, 0x19ABA80u, void*, void*, void*)(digits, kf_il2cpp_str(buf), NULL);
    }
#ifdef KF_KOTH_DIAG
    HLOG("overtime text %d", seconds);
#endif
}

// ---- lifetime ----

static void forget(void) {   // handles only; the objects die with their scene or were destroyed by the caller
    for (int i = 0; i < O_N; i++) { kf_gc_free(h_obj[i]); h_obj[i] = 0; }
    for (int i = 0; i < SP_N; i++) { kf_gc_free(h_sprite[i]); h_sprite[i] = 0; }
    built = gave_up = masked = false;
    for (int i = 0; i < FLAG_MAX; i++) { kf_gc_free(h_flag[i]); h_flag[i] = 0; }
    flag_count = flag_tries = flag_stable = 0;
    flag_next = 0;
    warned = 0;
    koth_hud_reset(&hud);
}

void kf_kothhud_reset(void) {
    ot_restore();
    result_shown = false;
    shown_percent[0] = shown_percent[1] = 0;
    void* root = obj(O_ROOT);
    if (built) HLOG("reset: previous HUD %s", root ? "still alive, destroying" : "already gone with its scene");
    if (root) FN(void, 0x23EF9ACu, void*, void*)(go_of(root), NULL);   // Object.Destroy
    forget();
    kf_gc_free(h_time_view);
    h_time_view = 0;
}

// TimeView.SetTime (~1 Hz): remembers the HUD of the running battle. A different TimeView is a different battle.
void kf_kothhud_tick(void* view, int32_t seconds) {
    if (view != kf_gc_get(h_time_view)) {
        kf_kothhud_reset();
        h_time_view = kf_gc_new(view);
    }
#ifndef KF_KOTHHUD_OFF
    if (!kf_koth_active()) return;
    overtime_tick(view, seconds);
    find_flags(view);
    hide_flags();
#endif
}

// The network was lost and recovered: the logic state restarts and every widget is written again.
void kf_kothhud_rejoin(void) { koth_hud_reset(&hud); }

// One team's bar with its number: shared by the battle HUD and the result screen. `side_out` and `art_out` (optional)
// receive the transforms of the whole side and of the mirrored art alone.
static void build_side(const ctx_t* c, void* root, int s, float cx, float y, void* seconds, void** side_out, void** art_out) {
    void* side = new_rect(c, root, "KFKothSide", 0.5f, cx, y, BAR_W, BAR_H);
    void* art = side ? new_rect(c, side, "KFKothArt", 0.5f, 0.0f, 0.0f, BAR_W, BAR_H) : NULL;
    if (side_out) *side_out = side;
    if (art_out) *art_out = art;
    if (!art) return;
    if (s == KOTH_HUD_RIGHT) {   // only the art is mirrored, never the text
        v3_t mirror = {-1.0f, 1.0f, 1.0f};
        FN(void, 0x278A05Cu, void*, v3_t, void*)(art, mirror, NULL);
    }
    void* track = new_image(c, art, O_OF(s, P_MASK), "KFKothTrack", SP_FILL, 0.0f, 0.0f, FILL_W, FILL_H);
    if (track) {
        if (!add_mask(obj(O_OF(s, P_MASK)))) masked = false;
        new_image(c, track, O_OF(s, P_FILL), "KFKothFill", SP_FILL, -FILL_TRAVEL, 0.0f, FILL_W, FILL_H);
        new_image(c, track, O_OF(s, P_STRIPES), "KFKothStripes", SP_CONTESTED, 0.0f, 0.0f, FILL_W, FILL_H);
        new_image(c, track, O_OF(s, P_GLOW), "KFKothGlow", SP_EDGE, 0.0f, 0.0f, EDGE_W, EDGE_H);
    }
    new_image(c, art, O_OF(s, P_FRAME), "KFKothFrame", SP_FRAME, 0.0f, 0.0f, BAR_W, BAR_H);
    new_label(seconds, side, O_OF(s, P_TEXT), BAR_W, BAR_H, PERCENT_FONT);
    float outer = s == KOTH_HUD_LEFT ? -BAR_W / 2.0f : BAR_W / 2.0f;
    new_image(c, side, O_OF(s, P_ICON), "KFKothContested", SP_ICON_CONTESTED, outer, 0.0f, CONTEST_SIZE, CONTEST_SIZE);
    set_active(obj(O_OF(s, P_STRIPES)), 0);
    set_active(obj(O_OF(s, P_GLOW)), 0);
    set_active(obj(O_OF(s, P_ICON)), 0);
}

static bool build(void* view) {
    void* bgImg = *(void* volatile*)((char*)view + 0x60);      // TimeView._bg (Image): template for the Image and Sprite classes
    void* seconds = *(void* volatile*)((char*)view + 0x38);    // TimeView._seconds (TextMeshProUGUI)
    void* bgSprite = alive(bgImg) ? FN(void*, 0x2491DB0u, void*, void*)(bgImg, NULL) : NULL;
    void* viewGo = go_of(view);
    void* viewTr = transform_of(view);
    if (!bgSprite || !viewGo || !viewTr) { HLOG("FAIL: TimeView parts"); return false; }
    void* under = NULL;
    void* canvas = find_canvas(viewTr, &under);
    if (!canvas || !under) { HLOG("FAIL: no Canvas above TimeView"); return false; }
    log_canvas(canvas, under);

    int got = load_sprites(klass_of(bgSprite));
    HLOG("sprites loaded %d/%d", got, SP_N);

    ctx_t c = {viewGo, klass_of(viewTr), klass_of(bgImg)};
    void* root = new_rect(&c, canvas, "KFKothHud", 1.0f, 0.0f, 0.0f, 0.0f, 0.0f);
    if (!root) { HLOG("FAIL: root"); return false; }
    h_obj[O_ROOT] = kf_gc_new(root);
    // Just above the gameplay HUD, below whatever the Canvas draws after it.
    FN(void, 0x278B260u, void*, int, void*)(root, FN(int, 0x278B2D4u, void*, void*)(under, NULL) + 1, NULL);

    // The root is a zero-size point at the Canvas top centre; children are placed from it.
    new_image(&c, root, O_ZONE, "KFKothZone", SP_ICON_ZONE_BOLD, ZONE_X - REF_HALF_W, -ZONE_Y, ZONE_SIZE, ZONE_SIZE);
    new_image(&c, root, O_SLOW, "KFKothSlow", SP_ICON_SLOW, SLOW_X - REF_HALF_W, -ZONE_Y, SLOW_SIZE, SLOW_SIZE);
    set_active(obj(O_SLOW), 0);
    masked = true;
    for (int s = 0; s < KOTH_HUD_TEAMS; s++) {
        float cx = (s == KOTH_HUD_LEFT ? BAR_X_LEFT : BAR_X_RIGHT) + BAR_W / 2.0f - REF_HALF_W;
        build_side(&c, root, s, cx, -(BAR_Y + BAR_H / 2.0f), seconds, NULL, NULL);
    }
    // Announcement, above the bars in draw order; hidden until koth_hud_logic asks for one.
    void* banner = new_image(&c, root, O_BANNER, "KFKothBanner", SP_BANNER, 0.0f, -BANNER_Y, BANNER_W, BANNER_H);
    if (banner) {
        new_label(seconds, banner, O_BANNER_TEXT, BANNER_W, BANNER_H, BANNER_FONT);
        set_active(obj(O_BANNER), 0);
    }
    HLOG("HUD built under Canvas (timeView=%p mask=%d)", view, masked ? 1 : 0);
    return true;
}

// ---- update ----

static float fill_fraction(int32_t percent) { return (float)percent / 100.0f; }

static void apply_fill(int s, int32_t percent) {
    void* fill = transform_of(obj(O_OF(s, P_FILL)));
    if (!fill) return;
    if (masked) {
        set_pos(fill, -(1.0f - fill_fraction(percent)) * FILL_TRAVEL, 0.0f);
    } else {   // no mask: shrink the fill from the outer end instead
        v2f_t size = {FILL_W * fill_fraction(percent), FILL_H};
        FN(void, 0x2777DB4u, void*, v2f_t, void*)(fill, size, NULL);
        set_pos(fill, -(FILL_W - size.x) / 2.0f, 0.0f);
    }
}

// The served Translation text of `key` as a managed string, or the English fallback. GetText answers "-=" style
// placeholders (or the key) for a missing row.
static void* translated(const char* key, const char* fallback) {
    void* text = FN(void*, 0x17900A0u, void*, void*)(kf_il2cpp_str(key), NULL);   // LocalizeManager.GetText(string)
    if (text) {
        int len = *(int*)((char*)text + 0x10);
        const uint16_t* c = (const uint16_t*)((char*)text + 0x14);
        size_t k = strlen(key), i = 0;
        while (i < k && (size_t)len == k && c[i] == (uint16_t)key[i]) i++;
        if (len > 0 && i != k && c[0] != '-') return text;
    }
    warn_once(24, key);
    return kf_il2cpp_str(fallback);
}

static const char* announce_english(koth_hud_announce_t a) {
    return a == KOTH_HUD_ANNOUNCE_CONTESTED ? "CONTESTED" : a == KOTH_HUD_ANNOUNCE_OVERTIME ? "OVERTIME" : "ZONE CAPTURED";
}

static void apply_announce(const koth_hud_view_t* v) {
    void* banner = obj(O_BANNER);
    if (!banner) return;
    const char* key = koth_hud_announce_key(v->announce);
    void* text = obj(O_BANNER_TEXT);
    if (key && text) FN(void, 0x19ABA80u, void*, void*, void*)(text, translated(key, announce_english(v->announce)), NULL);
    void* tr = transform_of(banner);
    if (tr && key) set_pos(tr, 0.0f, v->announce == KOTH_HUD_ANNOUNCE_OVERTIME ? -BANNER_Y_OVERTIME : -BANNER_Y);
    set_active(banner, key != NULL);
#ifdef KF_KOTH_DIAG
    HLOG("banner %s team=%d serial=%u", key ? key : "off", v->announce_team, v->announce_serial);
#endif
}

static void apply(uint32_t dirty, const koth_hud_view_t* v) {
    static const col_t white = {1.0f, 1.0f, 1.0f, 1.0f};
    for (int s = 0; s < KOTH_HUD_TEAMS; s++) {
        const koth_hud_bar_t* b = &v->bar[s];
        bool colour = dirty & (KOTH_HUD_DIRTY_TEAM(s) | KOTH_HUD_DIRTY_STATE(s));
        bool moved = dirty & (KOTH_HUD_DIRTY_TEAM(s) | KOTH_HUD_DIRTY_STATE(s) | KOTH_HUD_DIRTY_PERCENT(s));
        if (colour) {
            bool dim = b->state == KOTH_HUD_BAR_INACTIVE;
            set_color(obj(O_OF(s, P_MASK)), rgba(0x000000u, 1.0f, dim ? 0.35f : 0.55f));
            set_color(obj(O_OF(s, P_FILL)), rgba(b->rgb, dim ? 0.6f : 1.0f, dim ? 0.75f : 1.0f));
            col_t frame = {1.0f, 1.0f, 1.0f, dim ? 0.55f : 1.0f};
            set_color(obj(O_OF(s, P_FRAME)), frame);
            col_t stripes = {1.0f, 1.0f, 1.0f, 0.5f};
            set_color(obj(O_OF(s, P_STRIPES)), stripes);
            set_color(obj(O_OF(s, P_GLOW)), white);
            set_active(obj(O_OF(s, P_STRIPES)), b->state == KOTH_HUD_BAR_CONTESTED);
            set_active(obj(O_OF(s, P_ICON)), b->state == KOTH_HUD_BAR_CONTESTED);
            set_active(obj(O_OF(s, P_GLOW)), masked && (b->state == KOTH_HUD_BAR_CAPTURING || b->state == KOTH_HUD_BAR_COMPLETE));
        }
        if (moved) {
            apply_fill(s, b->percent);
            void* glow = transform_of(obj(O_OF(s, P_GLOW)));
            if (glow && b->state == KOTH_HUD_BAR_CAPTURING) set_pos(glow, (fill_fraction(b->percent) - 0.5f) * FILL_TRAVEL, 0.0f);
        }
        void* text = obj(O_OF(s, P_TEXT));
        if (text && (dirty & (KOTH_HUD_DIRTY_PERCENT(s) | KOTH_HUD_DIRTY_STATE(s) | KOTH_HUD_DIRTY_TEAM(s)))) {
            char buf[48];
            if (b->team >= 0 && b->team < KOTH_HUD_TEAMS && b->percent > shown_percent[b->team])
                shown_percent[b->team] = b->percent;
            snprintf(buf, sizeof buf, "<nobr>%d%%</nobr>", b->percent);
            FN(void, 0x19ABA80u, void*, void*, void*)(text, kf_il2cpp_str(buf), NULL);
            col_t tc = {1.0f, 1.0f, 1.0f, b->state == KOTH_HUD_BAR_INACTIVE ? 0.7f : 1.0f};
            FN(void, 0x19ABF70u, void*, col_t, void*)(text, tc, NULL);
        }
    }
    if (dirty & KOTH_HUD_DIRTY_ANNOUNCE) apply_announce(v);
    if (dirty & KOTH_HUD_DIRTY_SLOW_ICON) {
        set_active(obj(O_SLOW), v->slow_icon);
#ifdef KF_KOTH_DIAG
        HLOG("slow icon %d", v->slow_icon);
#endif
    }
}

// The only animation: the glow sweeping across a completed bar.
static void shine(const koth_hud_view_t* v, uint64_t now) {
    for (int s = 0; s < KOTH_HUD_TEAMS; s++) {
        if (v->bar[s].state != KOTH_HUD_BAR_COMPLETE || !masked) continue;
        void* glow = transform_of(obj(O_OF(s, P_GLOW)));
        if (!glow) continue;
        float t = (float)(now % SHINE_PERIOD_MS) / (float)SHINE_PERIOD_MS;
        set_pos(glow, -(FILL_W + EDGE_W) / 2.0f + t * (FILL_W + EDGE_W), 0.0f);
    }
}

#ifdef KF_KOTHHUD_DEMO
// Synthetic inputs for captures (never in a release): cycles the states and fill levels for both local teams.
#define DEMO_STEP_MS 7000
static bool demo_input(koth_hud_input_t* in) {
    static const struct { const char* name; int32_t p0, p1, st0, st1; } kStep[] = {
        {"inactive", 0, 350, 0, 0},   {"capturing-low", 10, 500, 1, 1},  {"capturing-mid", 500, 250, 1, 1},
        {"capturing-99", 990, 999, 1, 1}, {"contested", 600, 300, 2, 2}, {"complete", 1000, 420, 3, 0},
    };
    const int n = (int)(sizeof kStep / sizeof kStep[0]);
    static uint64_t start;
    static int current = -1;
    uint64_t now = mono_ms();
    if (current < 0 || !built) start = now;
    int step = (int)((now - start) / DEMO_STEP_MS) % (2 * n);
    if (step != current) {
        current = step;
        koth_hud_reset(&hud);
        HLOG("demo step %d local_team=%d %s", step, step / n, kStep[step % n].name);
    }
    int i = step % n;
    int32_t p[2] = {kStep[i].p0, kStep[i].p1}, st[2] = {kStep[i].st0, kStep[i].st1};
    *in = (koth_hud_input_t){.now_ms = (int64_t)now, .local_team = step / n, .goal = 1000, .zone_active = true};
    for (int t = 0; t < KOTH_HUD_TEAMS; t++) {
        in->team[t] = (koth_hud_team_in_t){p[t], st[t] == 1, st[t] == 2, st[t] == 3};
    }
    return true;
}
#endif

// ArchiveData.BattleInfo.MyPlayerBattleInfo.TeamType, with the null checks the managed getter lacks. Unknown = blue (the logic's rule).
static int32_t local_team(void) {
    void* archive = FN(void*, 0x31DC818u, void*)(NULL);                     // ColorfulManager.get_Archive()
    void* info = archive ? FN(void*, 0x31F4DE8u, void*, void*)(archive, NULL) : NULL;   // ArchiveData.get_BattleInfo()
    void* mine = info ? *(void**)((char*)info + 0x40) : NULL;               // <MyPlayerBattleInfo>
    return mine ? *(int32_t*)((char*)mine + 0x58) : KOTH_HUD_TEAM_NONE;     // PlayerBattleInfo._teamType
}

// What koth_hud_logic needs, from the same view the victory decision uses (ms, not shown_ms). Stage 2 fills overtime_remaining_ms,
// local_in_zone and native_slow_icon_visible here.
static int32_t overtime_left_ms(const koth_view_t* v) {
    double left = (double)KOTH_NORMAL_MS + v->cfg.overtime_max_ms - FN(double, 0x156DE78u, void*)(NULL) * 1000.0;
    return v->phase == KOTH_PHASE_OVERTIME && left > 0.0 && left < 1e9 ? (int32_t)left : 0;
}

// local_in_zone: the local player is alive inside a zone that is slowing. native_slow_icon_visible: the game's own slow icon
// is up, which MemberIconView decides from the SpeedRate aggregate without abilities (+0x18, shown when below 1). The zone
// slowdown writes the other aggregate (+0x10), so it never counts here, and a net speed buff does not hide our icon.
static void slow_input(koth_hud_input_t* in) {
    void* p = kf_koth_local_player();
    if (!p || !kf_koth_player_alive(p)) return;
    void* controller = *(void**)((char*)p + 0x68);          // CharacterBase.ConditionActionCtr
    void* aggregate = controller ? *(void**)((char*)controller + 0x18) : NULL;
    float rate = aggregate ? *(float*)((char*)aggregate + 0x18) : 1.0f;
    in->native_slow_icon_visible = rate < 0.999f;
    koth_zones_t z;
    if (kf_koth_zones(&z) && z.speed_permille < 1000) {
        float x, pz;
        kf_koth_foot_position(p, &x, &pz);
        in->local_in_zone = koth_in_any_zone(z.centre, z.radius_cm, x, pz);
    }
#ifdef KF_KOTH_DIAG
    static int seen = -1;
    void* applied = controller ? *(void**)((char*)controller + 0x10) : NULL;
    int now = in->local_in_zone * 2 + in->native_slow_icon_visible;
    if (now != seen) {
        seen = now;
        HLOG("slow in_zone=%d native=%d rate_native=%d rate_applied=%d", in->local_in_zone, in->native_slow_icon_visible,
             (int)(rate * 1000), applied ? (int)(*(float*)((char*)applied + 0x18) * 1000) : -1);
    }
#endif
}

__attribute__((unused)) static bool match_input(koth_hud_input_t* in) {
    koth_view_t v;
    if (!kf_koth_view(&v) && !kf_koth_final_view(&v)) return false;
    *in = (koth_hud_input_t){
        .now_ms = (int64_t)mono_ms(),
        .local_team = (shown_team = local_team()),
        .goal = v.cfg.capture_ms,
        .winner = (int32_t)v.winner,
        .zone_active = v.phase != KOTH_PHASE_DONE,
        .overtime = v.phase == KOTH_PHASE_OVERTIME,
        .overtime_remaining_ms = overtime_left_ms(&v),
    };
    for (int t = 0; t < KOTH_HUD_TEAMS; t++) {
        in->team[t] = (koth_hud_team_in_t){
            .progress = v.ms[t],
            .owner_inside = v.status[t] == KOTH_CAPTURING,
            .enemy_inside = v.status[t] == KOTH_CONTESTED,
            .captured = v.status[t] == KOTH_COMPLETE,
        };
    }
    slow_input(in);
    return true;
}

// ---- result screen: the same bars, then the winner's grows over the loser's ----

#define RVA_DO_SEQUENCE     0x27997ECu   // DOTween.Sequence()
#define RVA_DO_INSERT       0x316E6A4u   // TweenSettingsExtensions.Insert(Sequence, float, Tween)
#define RVA_DO_SCALE_X      0x2648840u   // ShortcutExtensions.DOScaleX(Transform, float, float)
#define RVA_DO_LOCAL_MOVE_X 0x2647AECu   // ShortcutExtensions.DOLocalMoveX(Transform, float, float, bool)

#define RVA_DO_SAFE_PLAY    0x147C2A4u   // Colorful.TweenExtensions.SafePlay(Tween): autoplay is off in this game

#define RESULT_HOLD_S 1.6f     // both final values can be read
#define RESULT_SCALE 2.0f      // HUD bars are small on a screen of their own
#define RESULT_GROW_S 0.8f
#define BARS_W (BAR_X_RIGHT + BAR_W - BAR_X_LEFT)
#define BARS_MID ((BAR_X_LEFT + BAR_X_RIGHT + BAR_W) / 2.0f - REF_HALF_W)

static void insert_at(void* sequence, float at, void* tween) {
    if (sequence && tween) FN(void*, RVA_DO_INSERT, void*, float, void*, void*)(sequence, at, tween, NULL);
}
static void* do_scale_x(void* tr, float to) {
    return tr ? FN(void*, RVA_DO_SCALE_X, void*, float, float, void*)(tr, to, RESULT_GROW_S, NULL) : NULL;
}
static void* do_move_x(void* tr, float to) {
    return tr ? FN(void*, RVA_DO_LOCAL_MOVE_X, void*, float, float, int, void*)(tr, to, RESULT_GROW_S, 0, NULL) : NULL;
}

// `percent` is indexed by side (0 left = local team, `team`); `winner` is the winning side, -1 for a draw. The widgets are
// children of `parent` (a RectTransform) and die with the result scene; a later call or battle drops them first.
bool kf_kothhud_result(void* parent, void* image_template, void* label_template, int32_t team, const int32_t percent[2],
                       int32_t winner) {
    void* old = obj(O_ROOT);
    if (old) FN(void, 0x23EF9ACu, void*, void*)(go_of(old), NULL);   // Object.Destroy
    forget();
    result_shown = true;
    void* sprite = alive(image_template) ? FN(void*, 0x2491DB0u, void*, void*)(image_template, NULL) : NULL;
    void* viewGo = go_of(parent);
    if (!sprite || !viewGo || !alive(label_template)) { HLOG("result bars: templates missing"); return false; }
    load_sprites(klass_of(sprite));
    ctx_t c = {viewGo, klass_of(parent), klass_of(image_template)};
    void* root = new_rect(&c, parent, "KFKothResult", 0.5f, 0.0f, 0.0f, 0.0f, 0.0f);
    if (!root) return false;
    h_obj[O_ROOT] = kf_gc_new(root);
    v3_t scale = {RESULT_SCALE, RESULT_SCALE, 1.0f};
    FN(void, 0x278A05Cu, void*, v3_t, void*)(transform_of(root), scale, NULL);

    koth_hud_view_t v = {0};
    void* side[2] = {0}, * art[2] = {0};
    masked = true;
    for (int s = 0; s < KOTH_HUD_TEAMS; s++) {
        int t = s == KOTH_HUD_LEFT ? team : team ^ 1;
        float cx = (s == KOTH_HUD_LEFT ? BAR_X_LEFT : BAR_X_RIGHT) + BAR_W / 2.0f - REF_HALF_W;
        build_side(&c, root, s, cx, 0.0f, label_template, &side[s], &art[s]);
        v.bar[s] = (koth_hud_bar_t){.team = t, .rgb = t ? KOTH_HUD_RGB_RED : KOTH_HUD_RGB_BLUE, .percent = percent[s],
                                    .state = KOTH_HUD_BAR_CAPTURING, .mirrored = s == KOTH_HUD_RIGHT};
    }
    apply(KOTH_HUD_DIRTY_TEAM(0) | KOTH_HUD_DIRTY_TEAM(1), &v);
    for (int s = 0; s < KOTH_HUD_TEAMS; s++) set_active(obj(O_OF(s, P_GLOW)), 0);
    HLOG("result bars %d %d winner side %d", (int)percent[0], (int)percent[1], (int)winner);
    if (winner != 0 && winner != 1) return true;   // draw: both stay

    void* sequence = FN(void*, RVA_DO_SEQUENCE, void*)(NULL);
    int w = winner, l = winner ^ 1;
    float full = BARS_W / BAR_W * (w == KOTH_HUD_RIGHT ? -1.0f : 1.0f);
    float outer = (l == KOTH_HUD_LEFT ? BAR_X_LEFT : BAR_X_RIGHT + BAR_W) - REF_HALF_W;
    insert_at(sequence, RESULT_HOLD_S, do_scale_x(side[l], 0.0f));     // the loser shrinks to its outer end
    insert_at(sequence, RESULT_HOLD_S, do_move_x(side[l], outer));
    insert_at(sequence, RESULT_HOLD_S, do_move_x(side[w], BARS_MID));
    insert_at(sequence, RESULT_HOLD_S, do_scale_x(art[w], full));
    if (masked) insert_at(sequence, RESULT_HOLD_S, do_move_x(transform_of(obj(O_OF(w, P_FILL))), 0.0f));
    if (sequence) FN(void, RVA_DO_SAFE_PLAY, void*, void*)(sequence, NULL);
    return true;
}

// GameManager.UpdateState, KotH only (the caller checks): every frame.
void kf_kothhud_frame(void) {
#ifndef KF_KOTHHUD_OFF
    void* view = kf_gc_get(h_time_view);
    if (result_shown || gave_up || !alive(view)) return;
    if (built && !obj(O_ROOT)) { HLOG("HUD gone with its scene"); forget(); return; }
    find_flags(view);   // rate limited; SetTime does not run during the intro
    koth_hud_input_t in;
#ifdef KF_KOTHHUD_DEMO
    if (!demo_input(&in)) return;
#else
    if (!match_input(&in)) return;
#endif
    if (!built) {
        if (!build(view)) { gave_up = true; return; }
        built = true;
        koth_hud_reset(&hud);
    }
    uint32_t dirty = koth_hud_update(&hud, &in, &last);
    if (dirty) apply(dirty, &last);
#ifdef KF_KOTH_DIAG
    static int32_t winner_seen;
    if (in.winner != winner_seen) {   // the internal score goes 0 -> 1 with the winner
        winner_seen = in.winner;
        if (in.winner) log_score_root("after the winner was decided");
    }
    if (dirty)   // what is on screen next to the values the victory decision uses
        HLOG("show pct=%d,%d state=%d,%d ms=%d,%d goal=%d winner=%d final=%d", last.bar[0].percent, last.bar[1].percent,
             last.bar[0].state, last.bar[1].state, in.team[in.local_team == 1].progress, in.team[in.local_team != 1].progress,
             in.goal, in.winner, !in.zone_active);
#endif
    shine(&last, (uint64_t)in.now_ms);
#endif
}
