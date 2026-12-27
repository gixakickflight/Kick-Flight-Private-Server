// koth_bots: pure decision logic for bots in King of the Hill (rules 9/10). No hooks, il2cpp, Android, libm,
// allocation, globals, I/O or clock reads: time and seed are inputs, equal inputs give equal outputs.
//
// Units as in koth_core: positions are world metres on XZ, zone radius in centimetres, zones indexed by team
// (zones[t] is the zone team t fills). Times are ms on the room server clock (int32, may wrap).
//
// Team consistency: koth_bot_decide replays the choices of the allied bots with a lower id, so every bot's goal,
// goal_since_ms and target_id must be in the snapshot. Feed koth_bot_output_t back into them on the next call.
#pragma once
#include "koth_core.h"

#define KOTH_BOT_MAX_PLAYERS 16        // entries read from allies / enemies
#define KOTH_BOT_NO_TARGET (-1)

// Settings limits.
#define KOTH_BOT_WEIGHT_DEFAULT 1.0f
#define KOTH_BOT_WEIGHT_MIN 0.0f
#define KOTH_BOT_WEIGHT_MAX 10.0f
#define KOTH_BOT_INTERVAL_DEFAULT_MS 1500.0f
#define KOTH_BOT_INTERVAL_MIN_MS 250.0f
#define KOTH_BOT_INTERVAL_MAX_MS 10000.0f

// Tuning constants (design choices, not measured in game).
#define KOTH_BOT_SWITCH_RATIO 1.2f     // another goal must score this many times the current one
#define KOTH_BOT_DEFEND_LEASH 1.2f     // a defender still chases intruders up to this multiple of the radius
#define KOTH_BOT_ZONE_MARGIN_M 0.75f   // points stay this far inside the circle (at most 1/4 of the radius)
#define KOTH_BOT_ROAM_MS 2500u         // a point inside a zone is held this long
#define KOTH_BOT_ENGAGE_M 5.0f         // enemy this close is worth engaging
#define KOTH_BOT_LATE_MS 30000         // "near time-out"

// Unverified in game: bot movement speed has not been measured.
#define KOTH_BOT_DEFAULT_SPEED_MPS 5.0f

typedef enum {
    KOTH_BOT_GOAL_NONE = 0,  // input: no goal yet; output: only for a dead or teamless bot
    KOTH_BOT_GOAL_CAPTURE,   // stand in the own zone
    KOTH_BOT_GOAL_DEFEND,    // expel enemies from the own zone, or guard it
    KOTH_BOT_GOAL_BLOCK,     // stand in the rival zone
    KOTH_BOT_GOAL_FIGHT,     // chase an enemy
    KOTH_BOT_GOAL_COUNT
} koth_bot_goal_t;

// Bits of koth_bot_config_t.present. A clear bit means "missing" (default), so a zeroed struct is all defaults
// while a set bit with value 0 is a real 0.
#define KOTH_BOT_HAS_CAPTURE (1u << 0)
#define KOTH_BOT_HAS_DEFEND (1u << 1)
#define KOTH_BOT_HAS_BLOCK (1u << 2)
#define KOTH_BOT_HAS_FIGHT (1u << 3)
#define KOTH_BOT_HAS_INTERVAL (1u << 4)

typedef struct {
    uint32_t present;
    float capture, defend, block, fight;  // weights; 0 disables the behaviour
    float decision_interval_ms;           // minimum time a valid goal is held
} koth_bot_config_t;

// The weights as one unsigned 32-bit number (Translation row koth.bot.<kickerId>): bits 0-6 capture,
// 7-13 defend, 14-20 block, 21-27 fight (0..100 each, 50 = logic weight 1.0), bits 28-31 interval step s with
// decision interval (s + 1) * 500 ms.
#define KOTH_BOT_PACKED_WEIGHT_DEFAULT 50
#define KOTH_BOT_PACKED_WEIGHT_MAX 100
#define KOTH_BOT_PACKED_STEP_DEFAULT 2
#define KOTH_BOT_PACKED_STEP_MAX 15

typedef struct {
    int32_t capture, defend, block, fight;  // 0..100
    int32_t step;                           // 0..15
} koth_bot_packed_t;

uint32_t koth_bot_pack(const koth_bot_packed_t *v);          // fields are clamped
koth_bot_packed_t koth_bot_unpack(uint32_t value);           // weights above 100 become 100
koth_bot_config_t koth_bot_config_unpack(uint32_t value);
// Parses the row text (UTF-16 code units, decimal digits only). Missing or unparsable: all 50, step 2.
koth_bot_config_t koth_bot_config_parse(const uint16_t *text, int32_t len);

typedef struct {
    int32_t id;              // unique; bots are planned in ascending id order
    koth_point_t pos;
    bool alive;
    bool is_bot;             // ignored for self and enemies
    koth_bot_goal_t goal;    // self and allied bots only
    int32_t goal_since_ms;   // time of the last goal change
    int32_t target_id;       // engaged enemy id, or KOTH_BOT_NO_TARGET
    const koth_bot_config_t *cfg;  // this allied bot's own settings; NULL: the ones passed to koth_bot_decide
} koth_bot_player_t;

typedef struct {
    koth_point_t centre;
    int32_t radius_cm;       // <= 0: no usable zone
    int32_t percent;         // 0..100, koth_view_t.percent
    bool contested;          // koth_view_t.status == KOTH_CONTESTED
} koth_bot_zone_t;

typedef struct {
    int32_t team;                     // KOTH_BLUE or KOTH_RED
    koth_bot_player_t self;           // self.is_bot is ignored
    const koth_bot_player_t *allies;  // may include self (skipped by id); NULL = none
    int32_t ally_count;
    const koth_bot_player_t *enemies;  // NULL = none
    int32_t enemy_count;
    koth_bot_zone_t zones[KOTH_TEAMS];
    int32_t now_ms;
    int32_t remaining_ms;    // regular time left; negative: unknown
    bool overtime;
    uint32_t seed;           // same for all bots of a match
    float move_speed_mps;    // unslowed speed of this bot; <= 0 or not finite: KOTH_BOT_DEFAULT_SPEED_MPS
    float speed_multiplier;  // e.g. 0.7 while slowed; <= 0 or not finite: 1; clamped to 0.1..3
} koth_bot_input_t;

typedef struct {
    koth_bot_goal_t goal;
    koth_point_t destination;  // always finite
    int32_t enemy_index;       // index into input.enemies, or -1
    int32_t target_id;         // id of that enemy, or KOTH_BOT_NO_TARGET
    int32_t goal_since_ms;
} koth_bot_output_t;

// Every field filled in and in range, all present bits set. NULL = all defaults. Not finite: default;
// out of range: clamped.
koth_bot_config_t koth_bot_config_resolve(const koth_bot_config_t *raw);

// `cfg` is resolved internally (NULL allowed) and applies to every bot without its own.
koth_bot_output_t koth_bot_decide(const koth_bot_input_t *in, const koth_bot_config_t *cfg);
