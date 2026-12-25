// KotH measuring aids (KF_KOTH_DIAG only, no hook of its own: driven by the existing KotH hooks). Tag KFDIAG.
//   v=12400 circles projected to camera pixels, origin bottom left: capture zone (kind=z) and goal disc rim (kind=r, the
//           control) at the disc top, and a reference circle in the halo's plane (kind=h) for measuring the halo edge
//   v=12500 speed sample of the local player (who=L) and of one bot (who=B)
//   v=12600..12603 overrides
#include "koth_diag.h"
#ifdef KF_KOTH_DIAG
#include <math.h>
#include <stdio.h>
#include <string.h>
#include <time.h>

#include "kfpatch.h"
#include "koth_api.h"

typedef struct { float x, y, z; } v3_t;  // HFA
extern uintptr_t g_base;

#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))
#define AT(type, p, off) (*(type*)((uint8_t*)(p) + (off)))
#define KLOG(...) __android_log_print(ANDROID_LOG_INFO, "KFDIAG", __VA_ARGS__)

#define RVA_CAMERA_MAIN 0x29ABBD0u
#define RVA_WORLD_TO_SCREEN 0x29AB5C0u  // Camera.WorldToScreenPoint(Vector3)
#define RVA_CAMERA_PIXEL_W 0x29AADE4u
#define RVA_CAMERA_PIXEL_H 0x29AAE50u
#define RVA_SCREEN_W 0x277F7A0u
#define RVA_SCREEN_H 0x277F7F8u
#define RVA_FRAME_COUNT 0x2788690u
#define RVA_IS_SYNCHRONIZED 0x16B6A94u
#define OFF_PLAYER_TYPE 0x188  // 1 user, 2 AI
#define OFF_STATE 0x1C8        // state routine; current state at +0x10
#define OFF_CONDITIONS 0x68    // CharacterBase.ConditionActionCtr

#define OVERRIDE_FILE "/data/data/world.global.fenix/files/koth_diag.txt"
#define SPEED_MS 100
#define PROJECT_MS 500
#define POINTS 32
#define DISC_RIM_M 3.75f   // gimmick/gm_001 rim radius (mesh bounds); the control circle
#define DISC_TOP_M 0.174f  // its top face above the goal centre

static koth_override_t over;
static v3_t real_centre[KOTH_TEAMS];  // from FieldData, never moved
static struct {
    void* player;  // compared only, never dereferenced
    float x, z;
    uint64_t t;
} last[2];  // local, bot

static uint64_t mono_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000u + (uint64_t)t.tv_nsec / 1000000u;
}

void kf_kdiag_battle_start(koth_point_t zone[KOTH_TEAMS], const void* field_data) {
    real_centre[KOTH_BLUE] = AT(v3_t, field_data, 0x50);
    real_centre[KOTH_RED] = AT(v3_t, field_data, 0x5C);
    memset(last, 0, sizeof last);
    memset(&over, 0, sizeof over);
#ifdef KF_KOTH_CENTRE
    if (!koth_override_line(&over, "centre=" KF_KOTH_CENTRE)) KLOG("v=12602 bad build-time centre %s", KF_KOTH_CENTRE);
#endif
#ifdef KF_KOTH_HALO_FORCE
    static const float force[3] = {KF_KOTH_HALO_FORCE};
    memcpy(over.force, force, sizeof force);
    over.has_force = true;
#endif
    FILE* f = fopen(OVERRIDE_FILE, "r");
    if (f) {
        char line[128];
        while (fgets(line, sizeof line, f)) {
            line[strcspn(line, "\r\n")] = 0;
            if (line[0] && line[0] != '#' && !koth_override_line(&over, line)) KLOG("v=12602 ignored line: %s", line);
        }
        fclose(f);
    }
    for (int z = 0; z < over.centres; z++) zone[z] = over.centre[z];
    KLOG("v=12600 overrides file=%d force=%d(%.3f,%.3f,%.3f) permille=%d", f != NULL, over.has_force, over.force[0],
         over.force[1], over.force[2], over.has_permille ? over.permille : -1);
    if (over.centres)
        KLOG("v=12601 *** ZONE CENTRE OVERRIDE ON *** blue=%.2f,%.2f red=%.2f,%.2f (halo and goal keep the real centres)",
             zone[0].x, zone[0].z, zone[1].x, zone[1].z);
}

int32_t kf_kdiag_permille(int32_t permille) { return over.has_permille ? over.permille : permille; }

void kf_kdiag_halo_force(float multipliers[3]) {
    if (over.has_force) memcpy(multipliers, over.force, sizeof over.force);
}

static void sample(int who, void* p, const koth_zones_t* z, uint64_t now) {
    float x, pz;
    kf_koth_foot_position(p, &x, &pz);
    int speed = -1;  // first sample of this player, or after a gap
    if (last[who].player == p && now > last[who].t && now - last[who].t < 1000)
        speed = (int)(hypotf(x - last[who].x, pz - last[who].z) * 100000.0f / (float)(now - last[who].t));
    last[who].player = p;
    last[who].x = x;
    last[who].z = pz;
    last[who].t = now;
    void* controller = AT(void*, p, OFF_CONDITIONS);
    void* parameter = controller ? AT(void*, controller, 0x10) : NULL;
    void* state = AT(void*, p, OFF_STATE);
    KLOG("v=12500 t=%llu who=%c x=%d z=%d spd=%d rate=%d inside=%d sync=%d alive=%d state=%d pm=%d r=%d",
         (unsigned long long)now, who ? 'B' : 'L', (int)(x * 100), (int)(pz * 100), speed,
         parameter ? (int)(AT(float, parameter, 0x18) * 1000) : -1,
         koth_in_any_zone(z->centre, z->radius_cm, x, pz), FN(bool, RVA_IS_SYNCHRONIZED, void*, void*)(p, NULL),
         kf_koth_player_alive(p), state ? AT(int32_t, state, 0x10) : -1, z->speed_permille, z->radius_cm);
}

static void sample_players(const koth_zones_t* z, uint64_t now) {
    void* local = NULL;
    void* bot = NULL;
    for (int32_t i = 0; i < kf_koth_player_count(); i++) {
        void* p = kf_koth_player_at(i);
        if (!p) continue;
        int32_t type = AT(int32_t, p, OFF_PLAYER_TYPE);
        if (type == 1 && !local && !FN(bool, RVA_IS_SYNCHRONIZED, void*, void*)(p, NULL)) local = p;
        if (type == 2 && (!bot || p == last[1].player)) bot = p;
    }
    if (local) sample(0, local, z, now);
    if (bot) sample(1, bot, z, now);
}

static void project(const koth_zones_t* z, uint64_t now) {
    void* camera = FN(void*, RVA_CAMERA_MAIN, void*)(NULL);
    if (!camera || !AT(void*, camera, 0x10)) return;  // destroyed Unity object
    int frame = FN(int, RVA_FRAME_COUNT, void*)(NULL);
    int sw = FN(int, RVA_SCREEN_W, void*)(NULL), sh = FN(int, RVA_SCREEN_H, void*)(NULL);
    int cw = FN(int, RVA_CAMERA_PIXEL_W, void*, void*)(camera, NULL);
    int ch = FN(int, RVA_CAMERA_PIXEL_H, void*, void*)(camera, NULL);
    for (int zone = 0; zone < KOTH_TEAMS; zone++) {
        for (int k = 0; k < 3; k++) {  // z, r, h
            // r and h are always on the real goal. The zone follows an override. All at the goal's height.
            bool rim = k != 0;
            float cx = rim ? real_centre[zone].x : z->centre[zone].x;
            float cz = rim ? real_centre[zone].z : z->centre[zone].z;
            float cy = real_centre[zone].y + (k == 2 ? 0.0f : DISC_TOP_M);
            float r = rim ? DISC_RIM_M : (float)z->radius_cm / 100.0f;
            char points[1024];
            int used = 0, front = 0;
            for (int i = 0; i < POINTS && used < (int)sizeof points - 32; i++) {
                float a = 6.2831853f * (float)i / POINTS;
                v3_t world = {cx + r * cosf(a), cy, cz + r * sinf(a)};
                v3_t s = FN(v3_t, RVA_WORLD_TO_SCREEN, void*, v3_t, void*)(camera, world, NULL);
                bool behind = !(s.z > 0.0f);
                front += !behind;
                used += snprintf(points + used, sizeof points - used, "%s%.1f,%.1f,%d", i ? ";" : "", s.x, s.y, behind);
            }
            if (!front) continue;
            KLOG("v=12400 frame=%d t=%llu screen=%d,%d camera=%d,%d zone=%d kind=%c centre=%.3f,%.3f,%.3f radius=%.3f pts=%s",
                 frame, (unsigned long long)now, sw, sh, cw, ch, zone, "zrh"[k], cx, cy, cz, r, points);
        }
    }
}

void kf_kdiag_update(void) {
    static uint64_t sampled, projected;
    uint64_t now = mono_ms();
    if (now - sampled < SPEED_MS) return;
    sampled = now;
    koth_zones_t z;
    if (!kf_koth_zones(&z)) return;
    sample_players(&z, now);
    if (now - projected < PROJECT_MS) return;
    projected = now;
    project(&z, now);
}
#endif
