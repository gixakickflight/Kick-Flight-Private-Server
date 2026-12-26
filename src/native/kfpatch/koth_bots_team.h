// koth_bots_team: turns one list of battle actors into a koth_bot_decide snapshot per owned bot and keeps each
// bot's goal between steps. Pure like koth_bots (the state is the caller's).
#pragma once
#include "koth_bots.h"

#define KOTH_BOT_STEP_MS 200  // decisions run at most this often
#define KOTH_BOT_APPROACH_M 7.5f  // start walking to an engaged enemy beyond this; stop within KOTH_BOT_ENGAGE_M

typedef struct {
    int32_t id;       // PlayerCharacter object id
    int32_t team;     // KOTH_BLUE or KOTH_RED
    koth_point_t pos;
    bool alive;
    bool is_bot;
    bool owned;       // simulated by this client
    const koth_bot_config_t *cfg;  // bot settings; NULL: defaults
} koth_bot_actor_t;

typedef struct {
    const koth_bot_actor_t *actors;
    int32_t count;
    koth_bot_zone_t zones[KOTH_TEAMS];
    int32_t now_ms;
    int32_t remaining_ms;  // negative: unknown
    bool overtime;
    uint32_t seed;
    float speed_mps;         // <= 0: default
    float speed_multiplier;  // while inside a zone
} koth_bot_world_t;

typedef struct {
    bool used;
    bool adopted;  // first decision for this bot (new battle, respawn, or gained from another client)
    bool changed;  // goal or engaged enemy differs from the previous step
    int32_t id;
    koth_bot_goal_t goal;
    int32_t goal_since_ms;
    int32_t target_id;
    koth_point_t destination;
} koth_bot_slot_t;

typedef struct {
    koth_bot_slot_t bot[KOTH_BOT_MAX_PLAYERS];
    int32_t last_step_ms;
    bool stepped;
} koth_bot_team_t;

void koth_bot_team_reset(koth_bot_team_t *t);
// Whether a bot with an engaged enemy should walk to `destination` instead of leaving it to the native selection.
bool koth_bot_approach(bool approaching, koth_point_t pos, koth_point_t destination);
// True if a step is due at `now_ms` (first call, or KOTH_BOT_STEP_MS elapsed, or the clock went back).
bool koth_bot_team_due(const koth_bot_team_t *t, int32_t now_ms);
// Decides every living owned bot from the same snapshot. Bots that are gone, dead or no longer owned are dropped.
void koth_bot_team_step(koth_bot_team_t *t, const koth_bot_world_t *w);
const koth_bot_slot_t *koth_bot_team_find(const koth_bot_team_t *t, int32_t id);  // NULL if not decided
