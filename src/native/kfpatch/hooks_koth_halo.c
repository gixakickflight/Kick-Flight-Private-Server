// King of the Hill, phase 3: the two goal halo effects are scaled horizontally to the zone radius (slot 10).
// localScale = prefab scale * (k, 1, k), k = room radius / KOTH_HALO_R0_CM. The goal model (gimmick/gm_001) is not touched and
// the shared effect bundle is unchanged: only these two instances. Outside KotH: the original only.
// FieldManager.CreateGoalEffect keeps no reference to the effects, so they are found in the EffectManager pool: the live
// non-cached entries that are new after the call and sit exactly on a zone centre, one per team, else nothing is changed.
// The room radius may not be known yet (it never is on a new battle): then they are found again by position from the KotH
// update. No Unity pointer is kept between calls. Main thread only.
#include <string.h>

#include "kfpatch.h"
#include "koth_api.h"
#include "koth_diag.h"

typedef int64_t i64;
extern uintptr_t g_base;

#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))
#define AT(type, p, off) (*(type*)((uint8_t*)(p) + (off)))

#define RVA_SINGLETON_INSTANCE 0x2920B7Cu  // Singleton<T>.get_Instance(MethodInfo*)
#define RVA_EFFECT_MANAGER_MI 0x4420D88u   // .got: address of the Singleton<EffectManager>.get_Instance MethodInfo* cell
#define RVA_GET_TRANSFORM 0x29ADE84u       // Component.get_transform
#define RVA_GET_POSITION 0x2789584u        // Transform.get_position
#define RVA_GET_LOCAL_SCALE 0x2789FB8u
#define RVA_SET_LOCAL_SCALE 0x278A05Cu
#define MAX_EFFECTS 256

#ifdef KF_KOTH_DIAG
#define HDIAG(fmt, ...) __android_log_print(ANDROID_LOG_INFO, "KFDIAG", fmt, __VA_ARGS__)
#else
#define HDIAG(fmt, ...) ((void)0)
#endif

static struct {
    bool pending;  // created, not yet scaled
    koth_vec3_t centre[KOTH_TEAMS];
} h;

// Active, non-cached, live SPFXInstance pointers in EffectManager._effects. -1 if the pool cannot be read.
static int32_t pooled_effects(void** out, bool* overflow) {
    void** cell = *(void***)(g_base + RVA_EFFECT_MANAGER_MI);
    if (!cell || !*cell) return -1;
    void* manager = FN(void*, RVA_SINGLETON_INSTANCE, void*)(*cell);
    void* pool = manager ? AT(void*, manager, 0x30) : NULL;  // ModulePool<EffectInfo>
    void* list = pool ? AT(void*, pool, 0x10) : NULL;        // List<EffectInfo>
    void* items = list ? AT(void*, list, 0x10) : NULL;
    if (!items) return -1;
    int32_t size = AT(int32_t, list, 0x18);
    uint64_t capacity = AT(uint64_t, items, 0x18);
    int32_t count = 0;
    for (int32_t i = 0; i < size && (uint64_t)i < capacity; i++) {
        void* info = ((void**)((uint8_t*)items + 0x20))[i];
        if (!info || AT(uint8_t, info, 0x34) || !AT(uint8_t, info, 0x35)) continue;  // IsCache, IsActive
        void* spfx = AT(void*, info, 0x10);
        if (!spfx || !AT(void*, spfx, 0x10)) continue;  // destroyed Unity object (m_CachedPtr)
        if (count == MAX_EFFECTS) {
            *overflow = true;
            break;
        }
        out[count++] = spfx;
    }
    return count;
}

static void scale_one(void* transform, float k, int team) {
    float m[3] = {k, 1.0f, k};
#ifdef KF_KOTH_DIAG
    kf_kdiag_halo_force(m);  // measurement: multipliers of the prefab scale
#endif
    koth_vec3_t prefab = FN(koth_vec3_t, RVA_GET_LOCAL_SCALE, void*, void*)(transform, NULL);
    koth_vec3_t scaled = {prefab.x * m[0], prefab.y * m[1], prefab.z * m[2]};
    FN(void, RVA_SET_LOCAL_SCALE, void*, koth_vec3_t, void*)(transform, scaled, NULL);
    HDIAG("v=12302 team=%d prefab_x1000=%d,%d,%d applied_x1000=%d,%d,%d", team, (int)(prefab.x * 1000),
          (int)(prefab.y * 1000), (int)(prefab.z * 1000), (int)(scaled.x * 1000), (int)(scaled.y * 1000),
          (int)(scaled.z * 1000));
    (void)team;
}

// Matches `effects` to the centres; with `zones` set and exactly one per team, scales the two. False: nothing was changed.
static bool match_and_scale(void* const* effects, int32_t count, bool overflow, const koth_zones_t* zones,
                            bool late) {
    void* transform[MAX_EFFECTS];
    koth_vec3_t position[MAX_EFFECTS];
    int32_t n = 0;
    for (int32_t i = 0; i < count; i++) {
        void* t = FN(void*, RVA_GET_TRANSFORM, void*, void*)(effects[i], NULL);
        if (!t) continue;
        transform[n] = t;
        position[n++] = FN(koth_vec3_t, RVA_GET_POSITION, void*, void*)(t, NULL);
    }
    koth_halo_match_t m;
    bool ok = koth_halo_match(position, n, h.centre, overflow, &m);
    HDIAG("v=12301 candidates=%d matches=%d,%d overflow=%d ok=%d apply=%d", n, m.matches[0], m.matches[1], overflow, ok,
          zones != NULL);
    (void)late;
#ifdef KF_KOTH_DIAG
    for (int t = 0; t < KOTH_TEAMS; t++)
        if (m.pick[t] >= 0)
            HDIAG("v=12303 team=%d pos_cm=%d,%d,%d", t, (int)(position[m.pick[t]].x * 100),
                  (int)(position[m.pick[t]].y * 100), (int)(position[m.pick[t]].z * 100));
#endif
    if (m.matches[KOTH_BLUE] > 1 || m.matches[KOTH_RED] > 1)  // e.g. old halos surviving a reconnect
        HDIAG("v=12305 duplicate halos blue=%d red=%d late=%d", m.matches[KOTH_BLUE], m.matches[KOTH_RED], late);
    if (!ok || !zones) return ok;
    float k = koth_halo_scale(zones->radius_cm);
    for (int t = 0; t < KOTH_TEAMS; t++) scale_one(transform[m.pick[t]], k, t);
    return true;
}

void kf_koth_halo_reset(void) { memset(&h, 0, sizeof h); }

void kf_koth_halo_update(void) {
    if (!h.pending) return;
    koth_zones_t zones;
    if (!kf_koth_zones(&zones) || !zones.from_room) return;
    h.pending = false;  // one attempt per creation
    void* effects[MAX_EFFECTS];
    bool overflow = false;
    int32_t count = pooled_effects(effects, &overflow);
    if (count < 0) {
        HDIAG("v=%d effect pool unreadable", 12304);
        return;
    }
    match_and_scale(effects, count, overflow, &zones, true);
}

static bool field_centres(void* field_manager) {
    void* info = field_manager ? AT(void*, field_manager, 0x28) : NULL;  // FieldObjectInfo
    void* data = info ? AT(void*, info, 0x10) : NULL;                    // FieldData
    if (!data) return false;
    h.centre[KOTH_BLUE] = AT(koth_vec3_t, data, 0x50);
    h.centre[KOTH_RED] = AT(koth_vec3_t, data, 0x5C);
    return true;
}

KF_ORIG_STUB1(koth_halo, 0xfc1c0fea)  // str d10,[sp,#-0x40]!

// FieldManager.CreateGoalEffect(): at battle creation (after CreateGoalObject) and again on reconnect.
i64 hook_koth_halo(i64 a, i64 b, i64 c, i64 e, i64 f, i64 g, i64 x, i64 i) {
    if (!kf_koth_active()) return koth_halo_orig(a, b, c, e, f, g, x, i);
    h.pending = false;
    void* before[MAX_EFFECTS];
    bool overflow = false;
    int32_t old = pooled_effects(before, &overflow);
    i64 r = koth_halo_orig(a, b, c, e, f, g, x, i);
    void* effects[MAX_EFFECTS];
    int32_t count = pooled_effects(effects, &overflow);
    if (count < 0 || !field_centres((void*)a)) {
        HDIAG("v=%d effect pool or field unreadable", 12304);
        return r;
    }
    int32_t added = 0;  // entries that did not exist before the call
    for (int32_t j = 0; j < count; j++) {
        bool known = false;
        for (int32_t p = 0; p < old && !known; p++) known = before[p] == effects[j];
        if (!known) effects[added++] = effects[j];
    }
    koth_zones_t zones;  // already known from the room: a reconnect, the CreateGoalObject hook did not reset it
    bool now = kf_koth_zones(&zones) && zones.from_room;
    HDIAG("v=12300 halo created pool_before=%d pool_after=%d new=%d", old, count, added);
    if (match_and_scale(effects, added, overflow, now ? &zones : NULL, false) && !now) h.pending = true;
    return r;
}
