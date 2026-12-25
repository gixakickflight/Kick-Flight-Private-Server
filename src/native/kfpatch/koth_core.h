// koth_core: pure King of the Hill capture and room-sync logic (phase 2). No hooks, il2cpp,
// Android, allocation, globals or logging. See docs/koth-contract.md and docs/re-notes/koth.md 4-5.
//
// Time: every `now` / `ts` is the room server timestamp in ms (int32, may wrap).
// Distances: world units are metres on XZ; the configured radius is in centimetres.
//
// Use: koth_init once per battle. Every client feeds room snapshots to koth_on_snapshot.
// The master calls koth_takeover (first start and migration), then per update
// koth_tick -> koth_publish_prepare -> room write -> koth_publish_commit (same `now`).
// A client that stops being master calls koth_step_down.
#pragma once
#include <stdbool.h>
#include <stdint.h>

#define KOTH_TEAMS 2
#define KOTH_BLUE 0
#define KOTH_RED 1

#define KOTH_RULE_CASUAL 9
#define KOTH_RULE_RANKED 10

#define KOTH_MAX_STEP_MS 2000      // most one tick or takeover gap can credit
#define KOTH_PUBLISH_MS 500        // heartbeat while progress moves
#define KOTH_RESYNC_MS 3000        // older seq accepted if its ts is this much newer (strictly more)
#define KOTH_EXTRAPOLATE_MS 2000   // display only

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

// Opaque by convention: read it through koth_view.
typedef struct {
    koth_config_t cfg;
    koth_point_t centre[KOTH_TEAMS];  // zone centres, blue then red
    koth_snapshot_t room;             // last accepted or committed snapshot
    int32_t ms[KOTH_TEAMS];           // authoritative progress
    int32_t shown_ms[KOTH_TEAMS];     // monotonic display progress
    uint32_t state;                   // current packed state
    uint32_t pending_bits;            // occupancy at the previous tick
    int32_t last_tick;
    int32_t last_publish;
    bool have_room;
    bool is_master;
    bool pending;                     // an interval since last_tick can be credited
    bool must_publish;                // takeover or first start
    bool repair;                      // republish after a foreign overwrite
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
// New battle or rejoin: forgets snapshots, progress and role; keeps config and centres.
void koth_reset(koth_t *k);

// Master.
void koth_takeover(koth_t *k, int32_t now);  // no-op if already master
void koth_step_down(koth_t *k);
void koth_tick(koth_t *k, int32_t now, const koth_presence_t *presence, bool running);
// Phase 4. False if not master or out of range.
bool koth_set_phase(koth_t *k, koth_phase_t phase, koth_winner_t winner);
// True if a write is due; `out` is what to write. Changes nothing.
bool koth_publish_prepare(const koth_t *k, int32_t now, koth_snapshot_t *out);
// Call only after the room write succeeded.
void koth_publish_commit(koth_t *k, const koth_snapshot_t *written);

// Any client.
koth_rx_t koth_on_snapshot(koth_t *k, const koth_snapshot_t *snap);
int32_t koth_percent(int32_t ms, int32_t capture_ms);
// Updates the monotonic display values for `now`, then fills `out`.
void koth_view(koth_t *k, int32_t now, koth_view_t *out);
