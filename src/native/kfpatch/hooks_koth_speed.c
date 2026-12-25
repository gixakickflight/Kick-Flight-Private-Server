// King of the Hill, phase 3: zone slowdown (slot 9). Any living player of either team inside either zone has SpeedRate
// multiplied by cfg.speed_permille / 1000. The hooked ConditionActionController.UpdateConditionParameter resets SpeedRate to 1
// and rebuilds it on every call, so one multiply after it combines with the other conditions and never accumulates.
// Applied only by the client that simulates the character (IsSynchronized false). Outside KotH: the original only.
// Runs for every character, probably every frame: checks are ordered cheapest first and nothing is logged in production.
#include "kfpatch.h"
#include "koth_api.h"

typedef int64_t i64;
extern uintptr_t g_base;

#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))
#define AT(type, p, off) (*(type*)((uint8_t*)(p) + (off)))
#define RVA_IS_SYNCHRONIZED 0x16B6A94u  // CharacterBase.IsSynchronized: replay or !IsMine

#ifdef KF_KOTH_DIAG
#include <math.h>
#include <time.h>
#define DIAG_PLAYERS 8
// One line per player per second (v=12200), i = index in GetPlayers(). calls = hook calls in the window; rate = SpeedRate before and
// after, x1000; speed = horizontal distance from position deltas, cm/s. Also runs at 1000 permille, to measure the baseline.
static void diag_speed(int32_t i, void* player, float before, float after, bool synced, const koth_zones_t* z) {
    static struct {
        uint64_t since;
        int32_t calls;
        float x, z, dist;
    } d[DIAG_PLAYERS];
    if (i >= DIAG_PLAYERS) return;
    float x, pz;
    kf_koth_foot_position(player, &x, &pz);
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    uint64_t now = (uint64_t)ts.tv_sec * 1000u + (uint64_t)ts.tv_nsec / 1000000u;
    if (!d[i].since || now - d[i].since > 3000) {  // first call or a gap (new battle)
        d[i].since = now;
        d[i].calls = 0;
        d[i].dist = 0;
    } else {
        d[i].dist += hypotf(x - d[i].x, pz - d[i].z);
    }
    d[i].x = x;
    d[i].z = pz;
    d[i].calls++;
    uint64_t window = now - d[i].since;
    if (window < 1000) return;
    __android_log_print(ANDROID_LOG_INFO, "KFDIAG",
                        "v=12200 i=%d calls_s=%d before=%d after=%d inside=%d sync=%d alive=%d speed_cm_s=%d x=%d z=%d pm=%d r=%d",
                        i, (int)((uint64_t)d[i].calls * 1000u / window), (int)(before * 1000), (int)(after * 1000),
                        koth_in_any_zone(z->centre, z->radius_cm, x, pz), synced, kf_koth_player_alive(player),
                        (int)(d[i].dist * 100000.0f / (float)window), (int)(x * 100), (int)(pz * 100), z->speed_permille,
                        z->radius_cm);
    d[i].since = now;
    d[i].calls = 0;
    d[i].dist = 0;
}
#endif

static void slow_in_zone(void* controller) {
    koth_zones_t z;
    if (!kf_koth_zones(&z)) return;  // static reads
#ifndef KF_KOTH_DIAG
    if (z.speed_permille == 1000) return;  // no write at all
#endif
    if (!kf_koth_active()) return;
    void* owner = AT(void*, controller, 0x30);      // CharacterBase
    void* parameter = AT(void*, controller, 0x10);  // holder of SpeedRate
    if (!owner || !parameter) return;
    int32_t index = kf_koth_player_index(owner);  // NPCs share this code
    if (index < 0) return;
    float* rate = &AT(float, parameter, 0x18);
    float before = *rate;
    bool synced = FN(bool, RVA_IS_SYNCHRONIZED, void*, void*)(owner, NULL);
    if (!synced && z.speed_permille != 1000 && kf_koth_player_alive(owner)) {
        float x, pz;
        kf_koth_foot_position(owner, &x, &pz);
        if (koth_in_any_zone(z.centre, z.radius_cm, x, pz)) *rate = before * koth_speed_factor(z.speed_permille);
    }
#ifdef KF_KOTH_DIAG
    diag_speed(index, owner, before, *rate, synced, &z);
#else
    (void)index;
#endif
}

KF_ORIG_STUB1(koth_speed, 0xd10143ff)  // sub sp,sp,#0x50

// ConditionActionController.UpdateConditionParameter()
i64 hook_koth_speed(i64 a, i64 b, i64 c, i64 e, i64 f, i64 g, i64 h, i64 i) {
    i64 r = koth_speed_orig(a, b, c, e, f, g, h, i);
    if (a) slow_in_zone((void*)a);
    return r;
}
