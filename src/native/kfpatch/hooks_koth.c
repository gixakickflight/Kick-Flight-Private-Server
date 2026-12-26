// King of the Hill, phases 2, 3 and 4 (docs/re-notes/koth.md, koth-phase2.md, koth-slots.md): glue between the pure
// core (koth_core.c) and the game. Every hook is a `b` + fail-safe veneer wrapper (slots 28-34 and 39-43 here;
// hooks_koth_speed.c: 9, hooks_koth_halo.c: 10). Outside KotH (kf_koth_active() false) each one behaves exactly like
// the original. All managed calls are method pointers (base + RVA, MethodInfo* = NULL) on the Unity main thread.
// Static memory holds no managed pointer: only copied values and GC handles for the key strings.
#include <string.h>
#include <time.h>

#include "kfpatch.h"
#include "koth_api.h"
#include "koth_diag.h"
#include "koth_stats.h"
#include "koth_hud_logic.h"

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
#define RVA_ELAPSED 0x156DE78u        // GameManager.GameElapsedTime, static double, seconds (NetworkTime - GameStartTime)
#define RVA_CONNECTED_READY 0x236CB60u  // PhotonNetwork.IsConnectedAndReady, static
#define RVA_OFFLINE_MODE 0x236CAF8u   // PhotonNetwork.OfflineMode, static
#define RVA_ROOM_STATE 0x18E1700u     // PhotonUtil.GetRoomState(default), static int
#define RVA_GET_EXTENSION 0x156CC48u  // GameManager.IsExtension, static
#define RVA_SET_EXTENSION 0x156E264u  // GameManager.set_IsExtension(bool), static
#define RVA_PLAYBACK 0x17738F0u       // ReplayManager.IsPlaybackSession, static
#define RVA_GET_PLAYERS 0x1400348u    // ObjectManager.GetPlayers(), static
#define RVA_FOOT_POS 0x13C6EF0u
#define RVA_TEAM_TYPE 0x13C61F8u
#define RVA_IS_DEAD 0x13C69E0u
#define RVA_IS_STATE 0x13BDFF0u
#define OFF_IS_PAUSE 0x61             // GameManager._isPause
#define OFF_UNITY_PTR 0x10            // UnityEngine.Object.m_CachedPtr: 0 once destroyed
#define OFF_USER_ID 0x1A0             // PlayerCharacter.UserId (string)
#define ROOM_STATE_PLAY 6
#define ROOM_STATE_END 7              // 7 time up, 8 result, 9 error

#define TICK_MS 50
#define POLL_MS 100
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
    bool cfg_in_room;  // the room holds a complete config (else the authority writes ours)
    bool cfg_from_room;  // core.cfg came from the room
    bool was_online;   // joined an online room in this match
    bool over;         // battle finished (published DONE or RoomState 7+): no more stepping, only the published result
    bool end_seen;     // RoomState 7+ seen since `over`
    koth_decision_t result;  // the phase/winner in the room, kept as plain values for the end hooks
    int32_t room_state;
    int role;          // 0 unknown, 1 authority, 2 reader
    uint32_t seen;     // diagnostics: bit per event already logged
    bool left_room;    // out of the room since the last step: reset the reader on return
    bool force;        // run the next step without waiting for the rate limit
    uint64_t last_step, last_poll;
    koth_view_t final;  // the view when the battle finished, for the HUD
    koth_stats_t stats;  // per-player contribution (result screen)
} s;
static int last_hook;  // diagnostics: kept across the per-match reset

#define SEEN_DECIDED 1u
#define SEEN_PUBLISHED_OT 2u
#define SEEN_PUBLISHED_DONE 4u
#define SEEN_FINISHED 8u
#define SEEN_STATE7 16u
#define SEEN_STATE8 32u
#define SEEN_DEAD_PLAYER 64u
#define SEEN_END_HOOK 0x100u  // << (slot - 39)

static bool once(uint32_t bit) {
    if (s.seen & bit) return false;
    s.seen |= bit;
    return true;
}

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

enum { K_CFG0 = 0, K_SEQ = KOTH_KEY_COUNT, K_STATE, K_TS, K_BLUE, K_RED, K_TEXT0, K_STATS = K_TEXT0 + KOTH_KEY_COUNT, K_COUNT };
static const char* const key_names[K_COUNT] = {
    "KothCfgCaptureMs", "KothCfgRadiusCm", "KothCfgSpeedPm", "KothCfgLeadPct", "KothCfgOtMaxMs",
    "KothSeq", "KothState", "KothTs", "KothBlueMs", "KothRedMs",
    "koth.capture_ms", "koth.radius_cm", "koth.speed_permille", "koth.lead_percent", "koth.overtime_max_ms",
    "KothStats",  // per-player contribution (koth_stats.h), written with the snapshot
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

static void* string_class(void) {
    static void* cls;
    if (!cls) cls = find_class("System", "String");
    return cls;
}

// Stable per-player key: PlayerCharacter.UserId and PlayerBattleInfo.UserId are the same string (bots: "AI<n>").
static int32_t user_key(const void* str) {
    if (!str) return 0;
    int32_t len = AT(int32_t, str, 0x10);
    const uint16_t* c = (const uint16_t*)((const uint8_t*)str + 0x14);
    uint32_t h = 2166136261u;
    for (int32_t i = 0; i < len && i < 128; i++) h = (h ^ c[i]) * 16777619u;
    return (int32_t)(h & 0x7FFFFFFF);
}

static void* hashtable_class(void) {
    static void* cls;
    if (!cls) cls = find_class("ExitGames.Client.Photon", "Hashtable");
    return cls;
}

// NULL unless this client is joined to a room (an offline ex-master must not keep publishing). get_InRoom is
// NetworkClientState == Joined, false after a drop; CurrentRoom alone stays set while disconnected.
// Offline mode counts as master: after an online match it is a disconnect, never an authority.
static void* connected_room(void) {
    if (!FN(bool, RVA_IN_ROOM, void*)(NULL) || !FN(bool, RVA_CONNECTED_READY, void*)(NULL)) return NULL;
    bool offline = FN(bool, RVA_OFFLINE_MODE, void*)(NULL);
    if (offline && s.was_online) return NULL;
    if (!offline) s.was_online = true;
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

// The table travels as one string: clients without this code ignore the unknown property.
static void table_put_stats(void* table) {
    static char text[KOTH_STATS_TEXT];
    if (!koth_stats_encode(&s.stats, text, sizeof text)) return;
    void* name = key_str(K_STATS);
    void* value = kf_il2cpp_str(text);
    if (name && value) FN(void, RVA_HT_SET, void*, void*, void*, void*)(table, name, value, NULL);
}

static void room_stats(void* table) {
    void* cls = string_class();
    void* name = key_str(K_STATS);
    if (!cls || !name) return;
    void* value = FN(void*, RVA_HT_GET, void*, void*, void*)(table, name, NULL);
    if (!value || AT(void*, value, 0) != cls) return;
    koth_stats_decode(&s.stats, (const uint16_t*)((const uint8_t*)value + 0x14), AT(int32_t, value, 0x10));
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
    table_put_stats(table);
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

// Model and parameter present and both Unity objects alive: safe for the calls below (null hazards in
// docs/re-notes/koth-phase2.md). Suspect S2, not a proven crash cause: a destroyed Unity object keeps its managed
// fields, so no managed call is made on it.
static bool player_ready(void* p) {
    if (!p) return false;
    if (AT(void*, p, OFF_UNITY_PTR)) {
        void* model = AT(void*, p, 0x168);  // PlayerModelController, the other Unity object FOOT_POS reads
        if (!model || !AT(void*, p, 0x180)) return false;
        if (AT(void*, model, OFF_UNITY_PTR)) return true;
    }
    if (once(SEEN_DEAD_PLAYER)) KFLOG("koth skipped player with dead native pointer");
    return false;
}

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

void* kf_koth_local_player(void) {
    void** elements = NULL;
    int32_t size = player_list(&elements);
    for (int32_t i = 0; i < size && i < MAX_PLAYERS; i++) {
        void* p = elements[i];
        if (player_ready(p) && AT(int32_t, p, 0x188) == 1 && !FN(bool, 0x16B6A94u, void*, void*)(p, NULL)) return p;
    }
    return NULL;
}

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

#ifdef KF_KOTH_CENTRE_ON_ME
// Capture test aid (needs KF_KOTH_DIAG, never in a release): once per battle, moves the zone the local player's team fills to
// where that player stands. Only the centre moves; presence, timing, decision and publishing are untouched. Meant for a local
// match with one human client (the authority): the centre is not sent to the room.
static bool centred_on_me;   // cleared by hook_koth_goal
static void centre_on_me(void) {
    if (centred_on_me) return;
    void* p = kf_koth_local_player();
    if (!p || !kf_koth_player_alive(p)) return;
    int32_t team = FN(int32_t, RVA_TEAM_TYPE, void*, void*)(p, NULL);
    if (team != KOTH_BLUE && team != KOTH_RED) return;
    koth_point_t at;
    kf_koth_foot_position(p, &at.x, &at.z);
    s.centre[team] = s.core.centre[team] = at;
    centred_on_me = true;
    KDIAG("v=12603 *** ZONE CENTRE ON LOCAL PLAYER *** team=%d x_cm=%d z_cm=%d", team, (int)(at.x * 100), (int)(at.z * 100));
}
#endif

// ---- presence ----

// Calls only what is safe for this object: see the null hazards in docs/re-notes/koth-phase2.md.
static void presence(koth_presence_t* out, koth_stats_sample_t* players, int32_t* player_count) {
    koth_sample_t samples[MAX_PLAYERS];
    int count = 0;
    *player_count = 0;
    void** elements = NULL;
    int32_t size = player_list(&elements);
    for (int32_t i = 0; i < size && count < MAX_PLAYERS; i++) {
        void* p = elements[i];
        if (!player_ready(p)) continue;
        koth_sample_t* m = &samples[count++];
        m->team = FN(int32_t, RVA_TEAM_TYPE, void*, void*)(p, NULL);
        m->alive = kf_koth_player_alive(p);
        kf_koth_foot_position(p, &m->x, &m->z);
        int32_t id = user_key(AT(void*, p, OFF_USER_ID));
        if (id) players[(*player_count)++] = (koth_stats_sample_t){id, *m};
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
    s.cfg_from_room = from_room;
    KFLOG("koth start rule=%d C=%d O=%d L=%d from_room=%d", koth_rule_id(), s.core.cfg.capture_ms, s.core.cfg.overtime_max_ms,
          s.core.cfg.lead_percent, from_room);
}

// Server timestamp at which this battle started. False until the game clock is usable.
static bool battle_start(int32_t now, int32_t* start) {
    if (now == 0 || !FN(bool, RVA_IS_STARTED, void*)(NULL)) return false;
    double elapsed = FN(double, RVA_ELAPSED, void*)(NULL);
    if (!(elapsed >= 0.0 && elapsed <= MAX_ELAPSED_S)) return false;
    *start = (int32_t)((uint32_t)now - (uint32_t)(int32_t)(elapsed * 1000.0));
    return true;
}

// Reads the room snapshot and its config, only once the battle started and only if they are this battle's: the room may
// still hold the previous one's (progress, winner, radius, speed). Until then the authority runs on the served config,
// and its first publish overwrites every key.
static void poll_room(void* room, bool started, int32_t start) {
    void* table = FN(void*, RVA_ROOM_PROPS, void*, void*)(room, NULL);
    if (!table || !started) return;
    koth_snapshot_t snap;
    bool have = room_snapshot(table, &snap);
    if (!have || !koth_room_current(snap.ts, start)) {
#ifdef KF_KOTH_DIAG
        d.rx_stale += have;
#endif
        s.cfg_in_room = false;
        return;
    }
    koth_config_t cfg;
    s.cfg_in_room = room_config(table, &cfg);
    if (s.cfg_in_room) {
        if (!s.core_ready) {
            init_core(&cfg, true);
        } else if (!s.cfg_from_room) {  // in place: observation and progress stay
            s.core.cfg = cfg;
            s.cfg_from_room = true;
        }  // else: a config change after the start is ignored
    }
    if (!s.core_ready) return;
    if (!s.core.is_master) room_stats(table);  // the authority's table is its own; a reader copies it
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

// Keeps the published result in plain values: the end hooks read only these.
static void latch_result(void) {
    if (!s.core_ready) return;
    koth_decision_t p = koth_published(&s.core);
    if (p.phase > s.result.phase) s.result = p;
    if (s.result.phase == KOTH_PHASE_OVERTIME && once(SEEN_PUBLISHED_OT))
        KFLOG("koth published overtime elapsed=%d ms=%d,%d", (int)(FN(double, RVA_ELAPSED, void*)(NULL) * 1000.0),
              s.core.ms[0], s.core.ms[1]);
    if (s.result.phase == KOTH_PHASE_DONE && once(SEEN_PUBLISHED_DONE))
        KFLOG("koth published done winner=%d elapsed=%d ms=%d,%d", s.result.winner,
              (int)(FN(double, RVA_ELAPSED, void*)(NULL) * 1000.0), s.core.ms[0], s.core.ms[1]);
}

// Non-authority and rejoiners learn overtime from the room phase (the RoomIsExtension callback is not proven to reach a
// rejoiner). The authority's IsExtension is set by the game after IsExtensionCheck.
static void follow_extension(void) {
    if (s.room_state != ROOM_STATE_PLAY || s.result.phase == KOTH_PHASE_DONE) return;
    bool overtime = s.result.phase == KOTH_PHASE_OVERTIME;
    if (FN(bool, RVA_GET_EXTENSION, void*)(NULL) != overtime) {
        FN(void, RVA_SET_EXTENSION, bool, void*)(overtime, NULL);
        KFLOG("koth extension set=%d", overtime);
    }
}

// Suspects S1/S3, not proven crash causes: once the battle is over nothing may reach ObjectManager (its accessor may
// re-create the singleton), players or fields, and no authority or view stays live. s.result stays for the end hooks.
static void finish_battle(const char* why) {
    kf_koth_bots_reset();
    if (s.core_ready) {
        if (s.cfg_in_room) {  // the HUD keeps showing how the battle ended (kf_koth_final_view)
            int32_t now = server_ts();
            koth_view(&s.core, now != 0 ? now : s.core.room.ts, &s.final);
            if (s.final.valid) {
                s.final.winner = s.result.winner;
                s.final.phase = KOTH_PHASE_DONE;
            }
        }
        koth_step_down(&s.core);
        koth_reset(&s.core);  // keeps the config (overtime length)
    }
    s.have_centre = false;
    s.over = true;
    KFLOG("koth reset match end (%s) phase=%d winner=%d last_hook=%d", why, s.result.phase, s.result.winner, last_hook);
}

// After the battle: only the room state, for the diagnostics and to notice that the room plays again.
static void step_over(uint64_t t) {
    if (t - s.last_step < TICK_MS) return;
    s.last_step = t;
    if (!connected_room()) return;
    int32_t state = FN(int32_t, RVA_ROOM_STATE, int32_t, void*)(0, NULL);
    s.room_state = state;
    if (state >= ROOM_STATE_END) {
        s.end_seen = true;
        if (once(SEEN_STATE7)) KFLOG("koth room_state=%d last_hook=%d", state, last_hook);
        if (state == 8 && once(SEEN_STATE8)) KFLOG("koth room_state=8 last_hook=%d", last_hook);
    } else if (s.end_seen) {  // a new match that has not built its goals yet: forget the old result
        s.over = s.end_seen = false;
        s.result = (koth_decision_t){0};
        s.seen = 0;
    }
}

static void step(void* gm) {
    if (FN(bool, RVA_PLAYBACK, void*)(NULL)) return;  // a replay shows what was recorded
    uint64_t t = mono_ms();
    if (s.over) {
        step_over(t);
        return;
    }
    if (!s.have_centre) return;
    if (!s.force && t - s.last_step < TICK_MS) return;
    s.last_step = t;
    bool force = s.force;
    s.force = false;

    void* room = connected_room();
    if (!room) {
        if (!s.left_room) KDIAG("v=12011 left room, master=%d", s.core.is_master);
        s.left_room = true;
        if (s.core_ready) {
            const koth_input_t off = {0, KOTH_NO_ELAPSED, false, false, NULL};
            koth_step_down(&s.core);
            koth_step(&s.core, &off);
        }
        return;
    }
    if (s.left_room) {  // reconnected: forget what we had and reseed from the room
        s.left_room = false;
        if (s.core_ready) koth_reset(&s.core);
        s.cfg_in_room = false;
        kf_kothhud_rejoin();
        force = true;
        KDIAG("v=%d back in room", 12012);
    }

    int32_t room_state = FN(int32_t, RVA_ROOM_STATE, int32_t, void*)(0, NULL);
    if (room_state != s.room_state) force = true;
    s.room_state = room_state;

    int32_t now = server_ts();
    int32_t start = 0;
    bool started = battle_start(now, &start);  // nothing is read back or written before this
    bool master = FN(bool, RVA_IS_MASTER, void*, void*)(gm, NULL);
    // A client about to take over (or without config) reads the room first, so it never restarts from zero.
    if (force || (master && !s.core.is_master) || t - s.last_poll >= POLL_MS) {
        s.last_poll = t;
        poll_room(room, started, start);
    }
    latch_result();

    // A new master that finds DONE with the room still playing closes it through IsFinishedGame, without deciding.
    if (s.result.phase == KOTH_PHASE_DONE) {
        finish_battle("published");
        return;
    }
    if (room_state >= ROOM_STATE_END) {
        s.end_seen = true;
        if (once(SEEN_STATE7)) KFLOG("koth room_state=%d last_hook=%d", room_state, last_hook);
        finish_battle("room state");
        return;
    }

    bool running = started && room_state == ROOM_STATE_PLAY && !AT(uint8_t, gm, OFF_IS_PAUSE);
    if (master && !s.core_ready && running) {
        koth_config_t cfg = translation_config();  // once per battle, only when the room has none
        init_core(&cfg, false);
    }
    int role = master ? 1 : 2;
    if (role != s.role) {
        KFLOG("koth role=%s seq=%d", master ? "authority" : "reader", s.core.room.seq);
        s.role = role;
    }
    if (s.core_ready) {
        bool takeover = false;
        if (!master) {
            koth_step_down(&s.core);
        } else if (started && !s.core.is_master && (s.core.have_room || running)) {
            takeover = s.core.have_room;
            koth_takeover(&s.core, now);
        }
        if (started) {
            koth_snapshot_t before = s.core.room;
            koth_presence_t p = {0};
#ifdef KF_KOTH_CENTRE_ON_ME
            if (running) centre_on_me();
#endif
            koth_stats_sample_t players[MAX_PLAYERS];
            int32_t player_count = 0;
            if (running) presence(&p, players, &player_count);
            int32_t elapsed = (int32_t)(FN(double, RVA_ELAPSED, void*)(NULL) * 1000.0);
            const koth_input_t in = {now, elapsed, true, running, &p};
            koth_step(&s.core, &in);
            // After the step, so a final (frozen) score is credited before it is published.
            const int32_t score[KOTH_TEAMS] = {s.core.is_master ? s.core.ms[KOTH_BLUE] : s.core.room.blue_ms,
                                               s.core.is_master ? s.core.ms[KOTH_RED] : s.core.room.red_ms};
            koth_stats_step(&s.stats, now, running, s.core.is_master, score, players, player_count, s.centre, &s.core.cfg);
            if (takeover)
                KFLOG("koth takeover gap=%d credit=%d,%d elapsed=%d", (int32_t)((uint32_t)now - (uint32_t)before.ts),
                      s.core.ms[0] - before.blue_ms, s.core.ms[1] - before.red_ms, elapsed);
            koth_view_t v;
            koth_view(&s.core, now, &v);
            if (running && v.valid && v.phase != KOTH_PHASE_DONE) kf_koth_bots_tick(&v, now, elapsed);
            if (s.core.is_master && v.phase != KOTH_PHASE_NORMAL && !v.published && once(SEEN_DECIDED))
                KFLOG("koth decided phase=%d winner=%d elapsed=%d ms=%d,%d", v.phase, v.winner, elapsed, v.ms[0], v.ms[1]);
            koth_snapshot_t out;
            if (s.core.is_master && koth_publish_prepare(&s.core, now, &out) &&
                write_room(&out, s.cfg_in_room ? NULL : &s.core.cfg)) {
                koth_publish_commit(&s.core, &out);
#ifdef KF_KOTH_DIAG
                d.writes++;
#endif
            }
        }
        latch_result();
        if (!master) follow_extension();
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

bool kf_koth_final_view(koth_view_t* out) {
    *out = s.over && kf_koth_active() ? s.final : (koth_view_t){0};
    return out->valid;
}

// Result screen: s.final and s.stats stay until the next battle builds its goals.
bool kf_koth_result_team(int32_t team, int32_t* percent) {
    if (!s.over || !s.final.valid || team < 0 || team >= KOTH_TEAMS) return false;
    int32_t value = koth_hud_percent(s.final.ms[team], s.final.cfg.capture_ms, s.final.status[team] == KOTH_COMPLETE);
    int32_t shown = kf_kothhud_percent(team);
    *percent = shown > value ? shown : value;
    return true;
}

int kf_koth_result_winner(void) {
    if (!s.over || !s.final.valid) return -1;
    return s.final.winner == KOTH_WIN_BLUE ? 0 : s.final.winner == KOTH_WIN_RED ? 1 : -1;
}

bool kf_koth_result_player(const void* user_id, int32_t team, int32_t* gained, int32_t* blocked) {
    int32_t percent;
    if (!kf_koth_result_team(team, &percent)) return false;
    return koth_stats_display(&s.stats, user_key(user_id), s.final.cfg.capture_ms, s.final.ms[team], percent, gained, blocked);
}

bool kf_koth_zones(koth_zones_t* out) {
    if (!s.have_centre || !s.core_ready) return false;
    if (!koth_zones_live(&s.core)) return false;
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
KF_ORIG_STUB1(koth_finished, 0xa9be4ff4)  // stp x20,x19,[sp,#-0x20]!
KF_ORIG_STUB1(koth_extcheck, 0xd10283ff)  // sub sp,sp,#0xa0
KF_ORIG_STUB1(koth_exttime, 0xfc1e0fe8)   // str d8,[sp,#-0x20]!
KF_ORIG_STUB1(koth_score, 0xf81b0ff9)     // str x25,[sp,#-0x50]!
KF_ORIG_STUB1(koth_distance, 0xd101c3ff)  // sub sp,sp,#0x70

#define ARGS i64 a, i64 b, i64 c, i64 e, i64 f, i64 g, i64 h, i64 i
#define PASS a, b, c, e, f, g, h, i

// FieldManager.CreateGoalObject: once per battle. Copies the two goal centres and resets the battle state.
i64 hook_koth_goal(ARGS) {
    i64 r = koth_goal_orig(PASS);
    // Suspect S4, not a proven crash cause: every new battle starts clean, KotH or not. (Only flag rules build goals.)
    memset(&s, 0, sizeof s);
    kf_koth_halo_reset();
    kf_kothhud_reset();
    kf_koth_bots_reset();
    int32_t rule = koth_rule_id();
    if (!rule) return r;
    KFLOG("koth reset match start last_hook=%d", last_hook);
    last_hook = 0;
    void* info = a ? AT(void*, (void*)a, 0x28) : NULL;  // FieldInfo
    void* data = info ? AT(void*, info, 0x10) : NULL;   // FieldData
    if (!data) return r;
    s.centre[KOTH_BLUE] = (koth_point_t){AT(float, data, 0x50), AT(float, data, 0x58)};
    s.centre[KOTH_RED] = (koth_point_t){AT(float, data, 0x5C), AT(float, data, 0x64)};
    s.have_centre = true;
#ifdef KF_KOTH_DIAG
    memset(&d, 0, sizeof d);
    kf_kdiag_battle_start(s.centre, data);
#ifdef KF_KOTH_CENTRE_ON_ME
    centred_on_me = false;
#endif
#endif
    KDIAG("v=12000 rule=%d blue_cm=%d,%d red_cm=%d,%d", rule, (int)(s.centre[0].x * 100), (int)(s.centre[0].z * 100),
          (int)(s.centre[1].x * 100), (int)(s.centre[1].z * 100));
    return r;
}

// GameManager.UpdateState (every frame, every client; the native body is master only): observe, decide and publish BEFORE
// the original, so the winner is in the room before IsFinishedGame can end the match. It also means nothing here uses gm
// after the original, which may end the match (suspect S5, not a proven crash cause).
i64 hook_koth_update(ARGS) {
    if (a && AT(void*, (void*)a, OFF_UNITY_PTR) && kf_koth_active()) {
#ifdef KF_KOTH_DIAG
        d.calls++;
#endif
        step((void*)a);
        kf_koth_halo_update();
        kf_kothhud_frame();
#ifdef KF_KOTH_DIAG
        kf_kdiag_update();
#endif
    }
    return koth_update_orig(PASS);
}

// FlagFlightRuleController.OnChangeMasterClient: take over or step down on the next update. In overtime the new master
// would call SetExtensionInfo, which needs the flag objects and throws without them. Its base copies IsExtension into the
// controller's flag (+0x11) that guards that call, so IsExtension is false for the duration of the original. The only other
// caller of SetExtensionInfo is the native IsExtensionCheck, which KotH never runs.
// Suspect S7: a Photon callback. The only managed calls here are static reads/writes on the thread that is already running
// the original managed method; all other work is left to UpdateState through s.force.
i64 hook_koth_master(ARGS) {
    if (!kf_koth_active()) return koth_master_orig(PASS);
    bool overtime = FN(bool, RVA_GET_EXTENSION, void*)(NULL);
    if (overtime) FN(void, RVA_SET_EXTENSION, bool, void*)(false, NULL);
    i64 r = koth_master_orig(PASS);
    if (overtime) FN(void, RVA_SET_EXTENSION, bool, void*)(true, NULL);
    s.force = true;
    KFLOG("koth master switched overtime=%d", overtime);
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
        if (b & 1) KDIAG("v=%d flag kept hidden", 12015);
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

// ---- end rules (slots 39-43) ----
// KotH positively established and not a replay (the recorded room and result are shown natively there). Without a config or
// a published result these answer "not finished, no overtime, score 0": the native flag rules never run inside KotH.

static bool end_rules(int slot) {
    if (!kf_koth_active() || FN(bool, RVA_PLAYBACK, void*)(NULL)) return false;
    last_hook = slot;
    if (s.room_state >= ROOM_STATE_END && once(SEEN_END_HOOK << (slot - 39)))  // trail up to a crash at teardown
        KFLOG("koth end hook=%d", slot);
    return true;
}

// FlagFlightRuleController.IsFinishedGame
i64 hook_koth_finished(ARGS) {
    if (!end_rules(39)) return koth_finished_orig(PASS);
    bool done = s.result.phase == KOTH_PHASE_DONE;
    if (done && once(SEEN_FINISHED)) KFLOG("koth finished winner=%d", s.result.winner);
    return done;
}

// FlagFlightRuleController.IsExtensionCheck: true only for the step into a published overtime. The latch and flag
// (+0x10/+0x11) stay untouched and SetExtensionInfo is never reached.
i64 hook_koth_extcheck(ARGS) {
    if (!end_rules(40)) return koth_extcheck_orig(PASS);
    return s.result.phase == KOTH_PHASE_OVERTIME && !FN(bool, RVA_GET_EXTENSION, void*)(NULL);
}

// FlagFlightRuleController.GetExtensionRemainingTime: whole seconds up to 180 s + the room's overtime.
i64 hook_koth_exttime(ARGS) {
    if (!end_rules(41)) return koth_exttime_orig(PASS);
    if (!s.core_ready || s.over) return 0;  // the game timer may be gone after the battle
    int64_t elapsed = (int64_t)(FN(double, RVA_ELAPSED, void*)(NULL) * 1000.0);
    int64_t left = (int64_t)KOTH_NORMAL_MS + s.core.cfg.overtime_max_ms - elapsed;
    return left > 0 ? (left + 999) / 1000 : 0;
}

// PhotonUtil.GetRoomTotalPlayerScore(team), static: 1-0 for the published winner, 0-0 otherwise.
i64 hook_koth_score(ARGS) {
    if (!end_rules(42)) return koth_score_orig(PASS);
    int32_t team = (int32_t)a;
    return s.result.phase == KOTH_PHASE_DONE &&
           ((team == KOTH_BLUE && s.result.winner == KOTH_WIN_BLUE) || (team == KOTH_RED && s.result.winner == KOTH_WIN_RED));
}

// FlagFlightRuleController.GetTeamMinRemainingDistance: the same for both teams, so equal scores are a draw.
i64 hook_koth_distance(ARGS) {
    if (!end_rules(43)) return koth_distance_orig(PASS);
    return 0;
}
