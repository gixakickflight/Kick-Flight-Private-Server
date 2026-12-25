// koth_core: pure King of the Hill capture, end rules and room-sync logic. No hooks, il2cpp,
// Android, allocation, globals or logging. See docs/koth-contract.md and docs/re-notes/koth.md 4-5.
//
// Time: every `now` / `ts` is the room server timestamp in ms (int32, may wrap). `elapsed_ms` is time since
// battle start on the same clock (negative: unknown, no end decision is taken).
// Distances: world units are metres on XZ; the configured radius is in centimetres.
//
// Use: koth_init once per battle, koth_reset at match start and end and on rejoin.
// Every client feeds room snapshots to koth_on_snapshot and calls koth_step each update: it observes the zones
// and accumulates its own fill, so a new authority continues from room value + what it observed since.
// The authority calls koth_takeover (first start and migration), then per update
// koth_step -> koth_publish_prepare -> room write -> koth_publish_commit (same `now`).
// A client that is not the authority calls koth_step_down (no-op if it never was). Its own end decision stays a
// hidden candidate, published only if it takes over and the room has nothing that contradicts it.
#pragma once
#include <stdbool.h>
#include <stdint.h>

#define KOTH_TEAMS 2
#define KOTH_BLUE 0
#define KOTH_RED 1

#define KOTH_RULE_CASUAL 9
#define KOTH_RULE_RANKED 10

#define KOTH_MAX_OBSERVE_MS 1000   // a longer interval was not observed: it adds nothing
#define KOTH_PUBLISH_MS 500        // heartbeat while progress moves
#define KOTH_HEARTBEAT_MS 2000     // heartbeat while idle and not done: keeps readers' anchors fresh
#define KOTH_NORMAL_MS 180000      // regular time
#define KOTH_HISTORY 64            // change points of the observed fill
#define KOTH_NO_ELAPSED (-1)
#define KOTH_RESYNC_MS 3000        // older seq accepted if its ts is this much newer (strictly more)
#define KOTH_EXTRAPOLATE_MS 2000   // display only
#define KOTH_STALE_SLACK_MS 2000   // a room snapshot this much older than the battle start still belongs to it

// Packed room state.
#define KOTH_ST_OWNER(team) (1u << (2 * (team)))  // living owner inside zone `team`
#define KOTH_ST_ENEMY(team) (2u << (2 * (team)))  // living enemy inside zone `team`
#define KOTH_ST_OCCUPANCY 0x0Fu
#define KOTH_ST_PHASE_SHIFT 4
#define KOTH_ST_WINNER_SHIFT 6
#define KOTH_ST_MASK 0xFFu

typedef enum { KOTH_PHASE_NORMAL = 0, KOTH_PHASE_OVERTIME = 1, KOTH_PHASE_DONE = 2 } koth_phase_t;
typedef enum { KOTH_WIN_NONE = 0, KOTH_WIN_BLUE = 1, KOTH_WIN_RED = 2, KOTH_WIN_DRAW = 3 } koth_winner_t;
typedef enum { KOTH_IDLE = 0, KOTH_CAPTURING = 1, KOTH_CONTESTED = 2, KOTH_COMPLETE = 3 } koth_status_t;

typedef struct {
    int32_t capture_ms;
    int32_t radius_cm;
    int32_t speed_permille;
    int32_t lead_percent;
    int32_t overtime_max_ms;
} koth_config_t;

typedef enum {
    KOTH_KEY_CAPTURE_MS = 0,
    KOTH_KEY_RADIUS_CM,
    KOTH_KEY_SPEED_PERMILLE,
    KOTH_KEY_LEAD_PERCENT,
    KOTH_KEY_OVERTIME_MAX_MS,
    KOTH_KEY_COUNT
} koth_key_t;

typedef struct {
    float x, z;
} koth_point_t;

typedef struct {
    float x, z;
    int32_t team;  // 0 blue, 1 red; anything else is ignored
    bool alive;
} koth_sample_t;

typedef struct {
    bool owner_inside[KOTH_TEAMS];  // indexed by zone
    bool enemy_inside[KOTH_TEAMS];
} koth_presence_t;

// The five room values, written together.
typedef struct {
    int32_t seq;
    int32_t state;
    int32_t ts;
    int32_t blue_ms;
    int32_t red_ms;
} koth_snapshot_t;

typedef enum {
    KOTH_RX_IGNORED = 0,   // duplicate, stale, or own echo
    KOTH_RX_ACCEPTED = 1,  // newer snapshot taken
    KOTH_RX_RESYNC = 2,    // older seq, much newer ts: taken, display restarts
    KOTH_RX_REPAIR = 3     // master only: the room was overwritten, own state will be republished
} koth_rx_t;

typedef struct {
    koth_phase_t phase;
    koth_winner_t winner;
} koth_decision_t;

// Everything a client supplies each update.
typedef struct {
    int32_t now;         // room server timestamp
    int32_t elapsed_ms;  // since battle start at `now`, or KOTH_NO_ELAPSED
    bool connected;      // connected and in the room
    bool running;        // battle running: not countdown, paused or finished
    const koth_presence_t *presence;  // from this client's own player list; NULL = nobody
} koth_input_t;

// Observed fill L at one server time.
typedef struct {
    int32_t ts;
    int64_t fill[KOTH_TEAMS];
} koth_point_fill_t;

// Opaque by convention: read it through koth_view.
typedef struct {
    koth_config_t cfg;
    koth_point_t centre[KOTH_TEAMS];  // zone centres, blue then red
    koth_snapshot_t room;             // last accepted or committed snapshot
    int32_t ms[KOTH_TEAMS];           // authority: own progress; readers: last accepted sample
    int32_t shown_ms[KOTH_TEAMS];     // monotonic display progress
    uint32_t state;                   // current packed state
    uint32_t pending_bits;            // occupancy at the previous tick
    int32_t last_tick;
    int32_t last_publish;
    bool have_room;
    bool is_master;
    bool observing;                   // last_tick ends an interval this client saw
    bool pending;                     // an interval since last_tick can be credited
    bool must_publish;                // takeover or first start
    bool repair;                      // republish after a foreign overwrite
    // Observation.
    int64_t fill[KOTH_TEAMS];         // observed fill L, never decreases
    koth_point_fill_t history[KOTH_HISTORY];
    int32_t history_len;
    int32_t observe_start;
    // Simulation = base + fill - anchor, where (base, anchor_ts) is the last room value.
    int32_t base[KOTH_TEAMS];
    int64_t anchor[KOTH_TEAMS];
    int32_t anchor_ts;
    bool anchor_open;                 // anchor_ts is ahead of the observation
    // End rules.
    uint32_t room_result;             // highest phase/winner bits read from or written to the room
    int32_t decided_ts;               // authority: when its phase last advanced
    koth_decision_t cand;             // non-authority candidate; phase NORMAL = none
    koth_phase_t cand_from;
    int32_t cand_ts;
    int32_t cand_ms[KOTH_TEAMS];
} koth_t;

typedef struct {
    bool valid;  // false until this client is master or has accepted a snapshot
    koth_config_t cfg;
    koth_point_t centre[KOTH_TEAMS];
    int32_t ms[KOTH_TEAMS];  // authoritative (readers: last accepted sample)
    int32_t shown_ms[KOTH_TEAMS];
    int32_t percent[KOTH_TEAMS];  // from ms: use for decisions
    int32_t shown_percent[KOTH_TEAMS];  // from shown_ms: use for the HUD
    koth_status_t status[KOTH_TEAMS];
    koth_phase_t phase;
    koth_winner_t winner;
    int32_t seq;  // last accepted or committed
    bool published;  // the DONE state has been written to the room by this client or read from it
} koth_view_t;

bool koth_is_koth(int32_t rule_id);

// Config. `text` is UTF-16 code units without terminator (il2cpp string chars).
koth_config_t koth_config_default(void);
void koth_config_clamp(koth_config_t *cfg);
int32_t koth_parse_int(const uint16_t *text, int32_t len, int32_t def, int32_t lo, int32_t hi);
// Parses one value into cfg (default if unreadable, clamped if out of range).
void koth_config_parse(koth_config_t *cfg, koth_key_t key, const uint16_t *text, int32_t len);

// Zone test shared by capture and slowdown: XZ distance to the centre against the radius, the boundary is inside.
bool koth_zone_contains(const koth_point_t *centre, int32_t radius_cm, float x, float z);
bool koth_in_any_zone(const koth_point_t centre[KOTH_TEAMS], int32_t radius_cm, float x, float z);
// SpeedRate multiplier for a character inside a zone (cfg.speed_permille / 1000).
float koth_speed_factor(int32_t speed_permille);

// Goal halo (the two halo effects, not the goal model): horizontal scale = zone radius / the prefab's own radius.
// Measured on the emulator (field 901): outer edge of the visible ring, 3.33 m (sd 0.05 m over 8 views, forced scales 1 and 2).
// The ring mesh rim is 3.7 m (ef_cm_026), but its texture stops being visible inside that.
#define KOTH_HALO_R0_CM 333
#define KOTH_HALO_MATCH_M 0.01f  // position tolerance against a zone centre, per axis

typedef struct {
    float x, y, z;
} koth_vec3_t;

typedef struct {
    int32_t matches[KOTH_TEAMS];  // candidates found at each centre
    int32_t pick[KOTH_TEAMS];     // index of the candidate, -1 if none
} koth_halo_match_t;

float koth_halo_scale(int32_t radius_cm);
// True only with exactly one candidate at each centre and a complete candidate list (no overflow).
bool koth_halo_match(const koth_vec3_t *position, int32_t count, const koth_vec3_t centre[KOTH_TEAMS], bool overflow,
                     koth_halo_match_t *out);

void koth_presence_compute(const koth_sample_t *samples, int32_t count, const koth_point_t centre[KOTH_TEAMS],
                           int32_t radius_cm, koth_presence_t *out);

void koth_init(koth_t *k, const koth_config_t *cfg, const koth_point_t centre[KOTH_TEAMS]);
// Match start and end, or rejoin: forgets snapshots, observation, progress, candidate and role; keeps config and
// centres.
void koth_reset(koth_t *k);

// Master.
void koth_takeover(koth_t *k, int32_t now);  // no-op if already master
void koth_step_down(koth_t *k);
// koth_step with connected = true and no elapsed time (no end decision).
void koth_tick(koth_t *k, int32_t now, const koth_presence_t *presence, bool running);
// False if not master, out of range, going back, or changing a DONE result.
bool koth_set_phase(koth_t *k, koth_phase_t phase, koth_winner_t winner);
// True if a write is due; `out` is what to write. Changes nothing.
bool koth_publish_prepare(const koth_t *k, int32_t now, koth_snapshot_t *out);
// Call only after the room write succeeded.
void koth_publish_commit(koth_t *k, const koth_snapshot_t *written);

// Any client.
void koth_step(koth_t *k, const koth_input_t *in);
// The end rules. Returns `phase` with winner NONE if nothing changes; A DONE input never changes.
koth_decision_t koth_decide(const koth_config_t *cfg, koth_phase_t phase, int32_t blue_ms, int32_t red_ms,
                            int32_t elapsed_ms);
// This client's simulated progress: last room value plus what it observed since.
int32_t koth_sim_ms(const koth_t *k, int32_t zone);
// The phase and winner that are in the room (written by this client or read from it).
koth_decision_t koth_published(const koth_t *k);
// True once the DONE state is in the room.
bool koth_decision_published(const koth_t *k);
koth_rx_t koth_on_snapshot(koth_t *k, const koth_snapshot_t *snap);
int32_t koth_percent(int32_t ms, int32_t capture_ms);
// Room properties outlive a battle. All of them (snapshot and config) belong to the battle that started at server time
// `start` only if the snapshot's ts does. Otherwise a client uses none of them, and the authority's first publish
// (snapshot and its own config in one write) replaces them all.
bool koth_room_current(int32_t snap_ts, int32_t start);
// False once this client's state is DONE: the zones stop slowing.
bool koth_zones_live(const koth_t *k);
// Updates the monotonic display values for `now`, then fills `out`.
void koth_view(koth_t *k, int32_t now, koth_view_t *out);
