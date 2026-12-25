// King of the Hill, phase 2 (docs/re-notes/koth.md, koth-phase2.md): glue between the pure core (koth_core.c) and the game.
// Every hook is a `b` + fail-safe veneer wrapper (slots 28-34; hooks_koth_speed.c: 9, hooks_koth_halo.c: 10). Outside KotH (kotH_active() false) each one behaves exactly like
// the original. All managed calls are method pointers (base + RVA, MethodInfo* = NULL) on the Unity main thread.
// Static memory holds no managed pointer: only copied values and GC handles for the key strings.
#include <string.h>
#include <time.h>

#include "kfpatch.h"
#include "koth_api.h"
#include "koth_diag.h"

typedef int64_t i64;
typedef struct { float x, y, z; } v3_t;  // HFA: returned in s0, s1, s2
extern uintptr_t g_base;
void* kf_il2cpp_str(const char* s);  // hooks_pinghud.c
uint32_t kf_gc_new(void* o);
void* kf_gc_get(uint32_t h);

#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))
#define AT(type, p, off) (*(type*)((uint8_t*)(p) + (off)))

// il2cpp exports
#define RVA_DOMAIN_GET 0x120A008u
#define RVA_DOMAIN_ASSEMBLIES 0x120A014u
#define RVA_ASSEMBLY_IMAGE 0x1208C84u
#define RVA_CLASS_FROM_NAME 0x1208CACu
#define RVA_OBJECT_NEW 0x120A214u
#define RVA_VALUE_BOX 0x120A23Cu
// game
#define RVA_GET_ARCHIVE 0x31DC818u    // static ArchiveData
#define RVA_GETTEXT 0x17900A0u        // LocalizeManager.GetText(string), static
#define RVA_HT_CTOR 0x24270D4u        // ExitGames Hashtable..ctor()
#define RVA_HT_SET 0x24271F4u
#define RVA_HT_GET 0x2427184u
#define RVA_CURRENT_ROOM 0x18D771Cu   // PhotonUtil.GetCurrentRoom(), static
#define RVA_ROOM_PROPS 0x2913BA8u     // get_CustomProperties
#define RVA_SET_ROOM_PROPS 0x18E16BCu // PhotonUtil.SetRoomProperties(Hashtable), static
#define RVA_SERVER_TS 0x236DF74u      // PhotonNetwork.ServerTimestamp, static int
#define RVA_IN_ROOM 0x2368080u        // PhotonNetwork.InRoom, static
#define RVA_IS_MASTER 0x156EC24u      // GameManager.IsRoomLocalPlayerMaster
#define RVA_IS_STARTED 0x156DA9Cu     // GameManager.IsGameStarted, static
#define RVA_IS_FINISHED 0x156DB74u    // GameManager.IsFinishedGame, static; asks the rule controller
#define RVA_ELAPSED 0x156DE78u        // GameManager.GameElapsedTime, static double, seconds (ServerTimestamp based)
#define RVA_GET_PLAYERS 0x1400348u    // ObjectManager.GetPlayers(), static
#define RVA_FOOT_POS 0x13C6EF0u
#define RVA_TEAM_TYPE 0x13C61F8u
#define RVA_IS_DEAD 0x13C69E0u
#define RVA_IS_STATE 0x13BDFF0u
#define OFF_IS_PAUSE 0x61             // GameManager._isPause

#define TICK_MS 50
#define POLL_MS 100
#define STALE_SLACK_MS 2000
#define MAX_PLAYERS 32
#define MAX_ELAPSED_S 900.0  // above this GameStartTime is not set (-1) and elapsed is meaningless

#ifdef KF_KOTH_DIAG
#define KDIAG(fmt, ...) __android_log_print(ANDROID_LOG_INFO, "KFDIAG", fmt, __VA_ARGS__)
#else
#define KDIAG(fmt, ...) ((void)0)
#endif

static struct {
    koth_t core;
    koth_point_t centre[KOTH_TEAMS];
    bool have_centre;
    bool core_ready;   // koth_init done
    bool cfg_in_room;  // core.cfg is the complete room copy
    bool left_room;    // out of the room since the last step: reset the reader on return
    bool force;        // run the next step without waiting for the rate limit
    uint64_t last_step, last_poll;
} s;

#ifdef KF_KOTH_DIAG
static struct {
    uint64_t last_line;
    int calls, rx_new, rx_stale, writes;
    int players, blue, red, alive_blue, alive_red;
    int occupancy, phase_winner, master;
} d;
#endif

static uint64_t mono_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000u + (uint64_t)t.tv_nsec / 1000000u;
}

// ---- battle rule ----

static int32_t koth_rule_id(void) {  // 0 = not KotH (or anything missing)
    void* archive = FN(void*, RVA_GET_ARCHIVE, void*)(NULL);
    if (!archive) return 0;
    void* info = AT(void*, archive, 0x230);  // BattleRuleInfo
    if (!info) return 0;
    int32_t id = AT(int32_t, info, 0x14), type = AT(int32_t, info, 0x18);
    return koth_is_koth(id) && type == 2 ? id : 0;
}

bool kf_koth_active(void) { return koth_rule_id() != 0; }

static int32_t server_ts(void) { return FN(int32_t, RVA_SERVER_TS, void*)(NULL); }

// ---- strings, classes, room properties ----

enum { K_CFG0 = 0, K_SEQ = KOTH_KEY_COUNT, K_STATE, K_TS, K_BLUE, K_RED, K_TEXT0, K_COUNT = K_TEXT0 + KOTH_KEY_COUNT };
static const char* const key_names[K_COUNT] = {
    "KothCfgCaptureMs", "KothCfgRadiusCm", "KothCfgSpeedPm", "KothCfgLeadPct", "KothCfgOtMaxMs",
    "KothSeq", "KothState", "KothTs", "KothBlueMs", "KothRedMs",
    "koth.capture_ms", "koth.radius_cm", "koth.speed_permille", "koth.lead_percent", "koth.overtime_max_ms",
};
static uint32_t key_handles[K_COUNT];

static void* key_str(int i) {  // process-lifetime GC handle
    if (!key_handles[i]) key_handles[i] = kf_gc_new(kf_il2cpp_str(key_names[i]));
    return kf_gc_get(key_handles[i]);
}

static void* find_class(const char* ns, const char* name) {  // Il2CppClass* (metadata, not a managed object)
    void* domain = FN(void*, RVA_DOMAIN_GET, void)();
    size_t n = 0;
    void** assemblies = FN(void**, RVA_DOMAIN_ASSEMBLIES, void*, size_t*)(domain, &n);
    if (!assemblies) return NULL;
    for (size_t i = 0; i < n; i++) {
        void* image = FN(void*, RVA_ASSEMBLY_IMAGE, void*)(assemblies[i]);
        if (!image) continue;
        void* cls = FN(void*, RVA_CLASS_FROM_NAME, void*, const char*, const char*)(image, ns, name);
        if (cls) return cls;
    }
    return NULL;
}

static void* int32_class(void) {
    static void* cls;
    if (!cls) cls = find_class("System", "Int32");
    return cls;
}

static void* hashtable_class(void) {
    static void* cls;
    if (!cls) cls = find_class("ExitGames.Client.Photon", "Hashtable");
    return cls;
}

// NULL unless this client is joined to a room (an offline ex-master must not keep publishing). get_InRoom is
// NetworkClientState == Joined, false after a drop; CurrentRoom alone stays set while disconnected.
static void* connected_room(void) {
    if (!FN(bool, RVA_IN_ROOM, void*)(NULL)) return NULL;
    return FN(void*, RVA_CURRENT_ROOM, void*)(NULL);
}

static bool table_int(void* table, int key, int32_t* out) {
    void* cls = int32_class();
    void* name = key_str(key);
    if (!cls || !name) return false;
    void* boxed = FN(void*, RVA_HT_GET, void*, void*, void*)(table, name, NULL);
    if (!boxed || AT(void*, boxed, 0) != cls) return false;
    *out = AT(int32_t, boxed, 0x10);
    return true;
}

static bool table_put(void* table, int key, int32_t value) {
    void* cls = int32_class();
    void* name = key_str(key);
    if (!cls || !name) return false;
    void* boxed = FN(void*, RVA_VALUE_BOX, void*, void*)(cls, &value);
    if (!boxed) return false;
    FN(void, RVA_HT_SET, void*, void*, void*, void*)(table, name, boxed, NULL);
    return true;
}

static void cfg_to_array(const koth_config_t* c, int32_t v[KOTH_KEY_COUNT]) {
    v[KOTH_KEY_CAPTURE_MS] = c->capture_ms;
    v[KOTH_KEY_RADIUS_CM] = c->radius_cm;
    v[KOTH_KEY_SPEED_PERMILLE] = c->speed_permille;
    v[KOTH_KEY_LEAD_PERCENT] = c->lead_percent;
    v[KOTH_KEY_OVERTIME_MAX_MS] = c->overtime_max_ms;
}

static bool room_config(void* table, koth_config_t* cfg) {  // all five or nothing
    int32_t v[KOTH_KEY_COUNT];
    for (int i = 0; i < KOTH_KEY_COUNT; i++)
        if (!table_int(table, K_CFG0 + i, &v[i])) return false;
    *cfg = (koth_config_t){v[KOTH_KEY_CAPTURE_MS], v[KOTH_KEY_RADIUS_CM], v[KOTH_KEY_SPEED_PERMILLE],
                           v[KOTH_KEY_LEAD_PERCENT], v[KOTH_KEY_OVERTIME_MAX_MS]};
    koth_config_clamp(cfg);
    return true;
}

// The served Translation master (the balance page). Missing, "-=" and garbage fall back to the core defaults.
static koth_config_t translation_config(void) {
    koth_config_t cfg = koth_config_default();
    for (int i = 0; i < KOTH_KEY_COUNT; i++) {
        void* name = key_str(K_TEXT0 + i);
        if (!name) continue;
        void* text = FN(void*, RVA_GETTEXT, void*, void*)(name, NULL);
        if (!text) continue;
        koth_config_parse(&cfg, (koth_key_t)i, (const uint16_t*)((uint8_t*)text + 0x14), AT(int32_t, text, 0x10));
    }
    return cfg;
}

static bool room_snapshot(void* table, koth_snapshot_t* snap) {
    return table_int(table, K_SEQ, &snap->seq) && table_int(table, K_STATE, &snap->state) &&
           table_int(table, K_TS, &snap->ts) && table_int(table, K_BLUE, &snap->blue_ms) &&
           table_int(table, K_RED, &snap->red_ms);
}

// One Hashtable, one write. True only after SetRoomProperties returned.
static bool write_room(const koth_snapshot_t* snap, const koth_config_t* cfg) {
    void* cls = hashtable_class();
    if (!cls) return false;
    void* table = FN(void*, RVA_OBJECT_NEW, void*)(cls);
    if (!table) return false;
    FN(void, RVA_HT_CTOR, void*, void*)(table, NULL);
    bool ok = table_put(table, K_SEQ, snap->seq) && table_put(table, K_STATE, snap->state) &&
              table_put(table, K_TS, snap->ts) && table_put(table, K_BLUE, snap->blue_ms) &&
              table_put(table, K_RED, snap->red_ms);
    if (ok && cfg) {
        int32_t v[KOTH_KEY_COUNT];
        cfg_to_array(cfg, v);
        for (int i = 0; ok && i < KOTH_KEY_COUNT; i++) ok = table_put(table, K_CFG0 + i, v[i]);
    }
    if (!ok) return false;
    FN(void, RVA_SET_ROOM_PROPS, void*, void*)(table, NULL);
    return true;
}

// ---- players ----

// ObjectManager.GetPlayers(): number of readable elements, 0 if anything is missing.
static int32_t player_list(void*** elements) {
    void* list = FN(void*, RVA_GET_PLAYERS, void*)(NULL);
    void* items = list ? AT(void*, list, 0x10) : NULL;
    if (!items) return 0;
    int32_t size = AT(int32_t, list, 0x18);
    uint64_t capacity = AT(uint64_t, items, 0x18);
    if (size < 0) return 0;
    *elements = (void**)((uint8_t*)items + 0x20);
    return (uint64_t)size < capacity ? size : (int32_t)capacity;
}

// Model and parameter present: safe for the calls below (null hazards in docs/re-notes/koth-phase2.md).
static bool player_ready(void* p) { return p && AT(void*, p, 0x168) && AT(void*, p, 0x180); }

int32_t kf_koth_player_index(void* character) {
    void** elements = NULL;
    int32_t size = player_list(&elements);
    for (int32_t i = 0; i < size && i < MAX_PLAYERS; i++)
        if (elements[i] == character) return player_ready(character) ? i : -1;
    return -1;
}

bool kf_koth_player_alive(void* p) {
    return AT(void*, p, 0x1C8) && !FN(bool, RVA_IS_STATE, void*, int, void*)(p, 9, NULL) &&
           !FN(bool, RVA_IS_STATE, void*, int, void*)(p, 10, NULL) && !FN(bool, RVA_IS_DEAD, void*, void*)(p, NULL);
}

void kf_koth_foot_position(void* p, float* x, float* z) {
    v3_t pos = FN(v3_t, RVA_FOOT_POS, void*, void*)(p, NULL);
    *x = pos.x;
    *z = pos.z;
}

#ifdef KF_KOTH_DIAG
int32_t kf_koth_player_count(void) {
    void** elements = NULL;
    int32_t size = player_list(&elements);
    return size < MAX_PLAYERS ? size : MAX_PLAYERS;
}

void* kf_koth_player_at(int32_t index) {
    void** elements = NULL;
    int32_t size = player_list(&elements);
    return index >= 0 && index < size && player_ready(elements[index]) ? elements[index] : NULL;
}
#endif

// ---- presence ----

// Calls only what is safe for this object: see the null hazards in docs/re-notes/koth-phase2.md.
static void presence(koth_presence_t* out) {
    koth_sample_t samples[MAX_PLAYERS];
    int count = 0;
    void** elements = NULL;
    int32_t size = player_list(&elements);
    for (int32_t i = 0; i < size && count < MAX_PLAYERS; i++) {
        void* p = elements[i];
        if (!player_ready(p)) continue;
        koth_sample_t* m = &samples[count++];
        m->team = FN(int32_t, RVA_TEAM_TYPE, void*, void*)(p, NULL);
        m->alive = kf_koth_player_alive(p);
        kf_koth_foot_position(p, &m->x, &m->z);
    }
#ifdef KF_KOTH_DIAG
    d.players = count;
    d.blue = d.red = d.alive_blue = d.alive_red = 0;
    for (int i = 0; i < count; i++) {
        if (samples[i].team == KOTH_BLUE) { d.blue++; d.alive_blue += samples[i].alive; }
        if (samples[i].team == KOTH_RED) { d.red++; d.alive_red += samples[i].alive; }
    }
    static uint64_t last_pos;  // one position dump per second, to check occupancy against the zones
    uint64_t pos_now = mono_ms();
    if (pos_now - last_pos >= 1000) {
        last_pos = pos_now;
        for (int i = 0; i < count; i++)
            KDIAG("v=12101 i=%d team=%d alive=%d x=%d z=%d", i, samples[i].team, samples[i].alive,
                  (int)(samples[i].x * 100), (int)(samples[i].z * 100));
    }
#endif
    koth_presence_compute(samples, count, s.centre, s.core.cfg.radius_cm, out);
}

// ---- per-update step ----

static void init_core(const koth_config_t* cfg, bool from_room) {
    koth_init(&s.core, cfg, s.centre);
    s.core_ready = true;
    s.cfg_in_room = from_room;
    KDIAG("v=12002 cfg cap=%d radius=%d speed=%d lead=%d ot=%d from_room=%d", s.core.cfg.capture_ms, s.core.cfg.radius_cm,
          s.core.cfg.speed_permille, s.core.cfg.lead_percent, s.core.cfg.overtime_max_ms, from_room);
}

// Server timestamp at which this battle started. False until the game clock is usable.
static bool battle_start(int32_t now, int32_t* start) {
    if (now == 0 || !FN(bool, RVA_IS_STARTED, void*)(NULL)) return false;
    double elapsed = FN(double, RVA_ELAPSED, void*)(NULL);
    if (!(elapsed >= 0.0 && elapsed <= MAX_ELAPSED_S)) return false;
    *start = (int32_t)((uint32_t)now - (uint32_t)(int32_t)(elapsed * 1000.0));
    return true;
}

// Reads the room copy of the config, then (once the battle started) the snapshot.
static void poll_room(void* room, bool started, int32_t start) {
    void* table = FN(void*, RVA_ROOM_PROPS, void*, void*)(room, NULL);
    if (!table) return;
    koth_config_t cfg;
    if (room_config(table, &cfg)) {
        if (!s.core_ready || memcmp(&cfg, &s.core.cfg, sizeof cfg) != 0) init_core(&cfg, true);
        s.cfg_in_room = true;
    } else {
        s.cfg_in_room = false;
    }
    koth_snapshot_t snap;
    if (!s.core_ready || !started || !room_snapshot(table, &snap)) return;
    // A reused room may still hold the previous battle's progress.
    if ((int32_t)((uint32_t)snap.ts - (uint32_t)start) < -STALE_SLACK_MS) {
#ifdef KF_KOTH_DIAG
        d.rx_stale++;
#endif
        return;
    }
    koth_rx_t rx = koth_on_snapshot(&s.core, &snap);
#ifdef KF_KOTH_DIAG
    if (rx != KOTH_RX_IGNORED) d.rx_new++;
    if (rx == KOTH_RX_RESYNC || rx == KOTH_RX_REPAIR) KDIAG("v=12009 rx=%d seq=%d", rx, snap.seq);
#else
    (void)rx;
#endif
}

#ifdef KF_KOTH_DIAG
static void diag_status(uint64_t t) {
    koth_view_t v;
    koth_view(&s.core, server_ts(), &v);
    int occupancy = (int)(s.core.state & KOTH_ST_OCCUPANCY), phase_winner = v.phase * 10 + v.winner;
    if (s.core.is_master != d.master) {
        KDIAG("v=%d seq=%d blue=%d red=%d", s.core.is_master ? 12006 : 12007, v.seq, v.ms[0], v.ms[1]);
        d.master = s.core.is_master;
    }
    if (occupancy != d.occupancy) {
        KDIAG("v=12004 occ=%d status_blue=%d status_red=%d", occupancy, v.status[0], v.status[1]);
        d.occupancy = occupancy;
    }
    if (phase_winner != d.phase_winner) {
        KDIAG("v=12005 phase=%d winner=%d", v.phase, v.winner);
        d.phase_winner = phase_winner;
    }
    if (t - d.last_line >= 1000) {
        KDIAG("v=12100 rule=%d master=%d valid=%d players=%d blue=%d/%d red=%d/%d occ=%d ms=%d,%d pct=%d,%d seq=%d writes=%d rx=%d "
              "stale=%d calls=%d dt=%d",
              koth_rule_id(), s.core.is_master, v.valid && s.cfg_in_room, d.players, d.alive_blue, d.blue, d.alive_red, d.red,
              occupancy, v.ms[0], v.ms[1], v.percent[0], v.percent[1], v.seq, d.writes, d.rx_new, d.rx_stale, d.calls,
              (int)(t - d.last_line));
        d.last_line = t;
        d.calls = d.writes = d.rx_new = d.rx_stale = 0;
    }
}
#endif

static void step(void* gm) {
    if (!s.have_centre) return;
    uint64_t t = mono_ms();
    if (!s.force && t - s.last_step < TICK_MS) return;
    s.last_step = t;
    bool force = s.force;
    s.force = false;

    void* room = connected_room();
    if (!room) {
        if (!s.left_room) KDIAG("v=12011 left room, master=%d", s.core.is_master);
        s.left_room = true;
        if (s.core_ready) koth_step_down(&s.core);
        return;
    }
    if (s.left_room) {  // reconnected: forget what we had and reseed from the room
        s.left_room = false;
        if (s.core_ready) koth_reset(&s.core);
        s.cfg_in_room = false;
        force = true;
        KDIAG("v=%d back in room", 12012);
    }

    int32_t now = server_ts();
    int32_t start = 0;
    bool started = battle_start(now, &start);  // nothing is read back or written before this
    bool master = FN(bool, RVA_IS_MASTER, void*, void*)(gm, NULL);
    // A client about to take over (or without config) reads the room first, so it never restarts from zero.
    if (force || (master && !s.core.is_master) || t - s.last_poll >= POLL_MS) {
        s.last_poll = t;
        poll_room(room, started, start);
    }

    if (!master) {
        if (s.core_ready) koth_step_down(&s.core);
    } else if (started) {
        bool running = !FN(bool, RVA_IS_FINISHED, void*)(NULL) && !AT(uint8_t, gm, OFF_IS_PAUSE);
        if (!s.core_ready && running) {
            koth_config_t cfg = translation_config();  // once per battle, only when the room has none
            init_core(&cfg, false);
        }
        if (s.core_ready && (s.core.is_master || s.core.have_room || running)) {
            koth_takeover(&s.core, now);
            koth_presence_t p = {0};
            if (running) presence(&p);
            koth_tick(&s.core, now, &p, running);
            koth_snapshot_t out;
            if (koth_publish_prepare(&s.core, now, &out) && write_room(&out, s.cfg_in_room ? NULL : &s.core.cfg)) {
                koth_publish_commit(&s.core, &out);
#ifdef KF_KOTH_DIAG
                d.writes++;
#endif
            }
        }
    }
#ifdef KF_KOTH_DIAG
    diag_status(t);  // also without a config, to show why nothing happens
#endif
}

// ---- interface for later phases ----

bool kf_koth_view(koth_view_t* out) {
    *out = (koth_view_t){0};
    if (!s.have_centre || !s.core_ready || !s.cfg_in_room || !kf_koth_active()) return false;
    int32_t now = server_ts();
    koth_view(&s.core, now != 0 ? now : s.core.room.ts, out);
    if (!out->valid) *out = (koth_view_t){0};
    return out->valid;
}

bool kf_koth_zones(koth_zones_t* out) {
    if (!s.have_centre || !s.core_ready) return false;
    if (((s.core.state >> KOTH_ST_PHASE_SHIFT) & 3u) == KOTH_PHASE_DONE) return false;
    out->centre = s.centre;
    out->radius_cm = s.core.cfg.radius_cm;
    out->speed_permille = s.core.cfg.speed_permille;
    out->from_room = s.cfg_in_room;
#ifdef KF_KOTH_DIAG
    out->speed_permille = kf_kdiag_permille(out->speed_permille);
#endif
    return true;
}

bool kf_koth_is_authority(void) { return s.core_ready && s.core.is_master && kf_koth_active(); }

bool kf_koth_set_phase(koth_phase_t phase, koth_winner_t winner) {
    if (!kf_koth_is_authority() || !koth_set_phase(&s.core, phase, winner)) return false;
    s.force = true;
    return true;
}

// ---- hooks ----

KF_ORIG_STUB1(koth_goal, 0xfc1c0fea)     // str d10,[sp,#-0x40]!
KF_ORIG_STUB1(koth_update, 0xd10103ff)   // sub sp,sp,#0x40
KF_ORIG_STUB1(koth_master, 0xa9ba6ffc)   // stp x28,x27,[sp,#-0x60]!
KF_ORIG_STUB1(koth_canget, 0xa9be4ff4)   // stp x20,x19,[sp,#-0x20]!
KF_ORIG_STUB1(koth_visible, 0xa9be4ff4)  // stp x20,x19,[sp,#-0x20]!
KF_ORIG_STUB1(koth_minimap, 0xf81d0ff5)  // str x21,[sp,#-0x30]!
KF_ORIG_STUB1(koth_marker, 0xa9bd57f6)   // stp x22,x21,[sp,#-0x30]!

#define ARGS i64 a, i64 b, i64 c, i64 e, i64 f, i64 g, i64 h, i64 i
#define PASS a, b, c, e, f, g, h, i

// FieldManager.CreateGoalObject: once per battle. Copies the two goal centres and resets the battle state.
i64 hook_koth_goal(ARGS) {
    i64 r = koth_goal_orig(PASS);
    s.have_centre = false;  // never carry another battle's state
    int32_t rule = koth_rule_id();
    if (!rule) return r;
    memset(&s, 0, sizeof s);
    void* info = a ? AT(void*, (void*)a, 0x28) : NULL;  // FieldInfo
    void* data = info ? AT(void*, info, 0x10) : NULL;   // FieldData
    if (!data) return r;
    s.centre[KOTH_BLUE] = (koth_point_t){AT(float, data, 0x50), AT(float, data, 0x58)};
    s.centre[KOTH_RED] = (koth_point_t){AT(float, data, 0x5C), AT(float, data, 0x64)};
    s.have_centre = true;
#ifdef KF_KOTH_DIAG
    memset(&d, 0, sizeof d);
    kf_kdiag_battle_start(s.centre, data);
#endif
    KDIAG("v=12000 rule=%d blue_cm=%d,%d red_cm=%d,%d", rule, (int)(s.centre[0].x * 100), (int)(s.centre[0].z * 100),
          (int)(s.centre[1].x * 100), (int)(s.centre[1].z * 100));
    return r;
}

// GameManager.UpdateState: tick (authority) or read (everyone else).
i64 hook_koth_update(ARGS) {
    i64 r = koth_update_orig(PASS);
    if (a && kf_koth_active()) {
#ifdef KF_KOTH_DIAG
        d.calls++;
#endif
        step((void*)a);
        kf_koth_halo_update();
#ifdef KF_KOTH_DIAG
        kf_kdiag_update();
#endif
    }
    return r;
}

// FlagFlightRuleController.OnChangeMasterClient: take over or step down on the next update.
i64 hook_koth_master(ARGS) {
    i64 r = koth_master_orig(PASS);
    if (kf_koth_active()) {
        s.force = true;
        KDIAG("v=%d master switched", 12013);
    }
    return r;
}

// FlagFlightRuleController.CanGettingItem: flags cannot be picked up.
i64 hook_koth_canget(ARGS) {
    if (kf_koth_active()) {
#ifdef KF_KOTH_DIAG
        static uint64_t last;  // called often: one line per second
        uint64_t t = mono_ms();
        if (t - last >= 1000) { last = t; KDIAG("v=%d flag pickup refused", 12014); }
#endif
        return 0;
    }
    return koth_canget_orig(PASS);
}

// FlagModelController.SetVisible(bool): the 3D flag stays hidden. Not Flag.SetVisible: Flag.Initialize shows the model by calling
// the controller directly, so a hook on Flag.SetVisible never sees it.
i64 hook_koth_visible(ARGS) {
    if (kf_koth_active()) {
        if (b) KDIAG("v=%d flag kept hidden", 12015);
        b = 0;
    }
    return koth_visible_orig(PASS);
}

// FlagFlightRuleController.<BindMiniMapFlagModel>b__1(bool): forwards the bool to MiniMapView.SetIconVisible. Flag icons only.
i64 hook_koth_minimap(ARGS) {
    if (kf_koth_active()) {
        if (b & 1) KDIAG("v=%d flag minimap icon hidden", 12016);
        b = 0;
    }
    return koth_minimap_orig(PASS);
}

// FlagPositionIconView.SetVisible(bool, team): the on/off-screen flag marker with its distance. false only deactivates it.
i64 hook_koth_marker(ARGS) {
    if (kf_koth_active()) {
        if (b & 1) KDIAG("v=%d flag marker hidden", 12017);
        b = 0;
    }
    return koth_marker_orig(PASS);
}
