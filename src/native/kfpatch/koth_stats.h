// koth_stats: per-player King of the Hill contribution, pure like koth_core (no il2cpp, allocation or globals).
// It only reads the score koth_core produces; it never changes scoring or end rules.
//
// Definition (working, pending user confirmation):
//   gained  = score of the player's team credited while the player was alive in their own zone and capturing,
//             split equally among the teammates there. A team's gained values add up to its score.
//   blocked = score the enemy would have made while the player contested their zone (owner inside), split equally
//             among the contesting players. Never more than what the enemy still had left.
//
// Only the authority credits. It publishes the table with its room writes; every other client copies it, so all
// clients end with the same values and a new authority continues from them.
#pragma once
#include "koth_core.h"

#define KOTH_STATS_PLAYERS 16
#define KOTH_STATS_UNIT 720720  // units per ms: divisible by every split up to KOTH_STATS_PLAYERS
#define KOTH_STATS_TEXT 1024    // encode buffer, enough for a full table

typedef struct {
    int32_t id;  // stable per player for the whole battle
    int32_t team;
    int64_t gained;   // units of score ms
    int64_t blocked;  // units of score ms
} koth_stat_t;

typedef struct {
    int32_t id;
    koth_sample_t at;
} koth_stats_sample_t;

typedef struct {
    koth_stat_t player[KOTH_STATS_PLAYERS];
    int32_t count;
    // Previous observation.
    bool observed;
    int32_t last;
    int32_t last_ms[KOTH_TEAMS];
    uint32_t gainers[KOTH_TEAMS];   // bit i: player[i] was capturing zone z
    uint32_t blockers[KOTH_TEAMS];  // bit i: player[i] was blocking zone z
} koth_stats_t;

void koth_stats_reset(koth_stats_t *s);

// One authority or reader update. `ms` is the current score (authority: after koth_step, including a final one;
// reader: the last room value). `credit` is true on the authority only. `samples` may be NULL (nobody observed).
void koth_stats_step(koth_stats_t *s, int32_t now, bool running, bool credit, const int32_t ms[KOTH_TEAMS],
                     const koth_stats_sample_t *samples, int32_t count, const koth_point_t centre[KOTH_TEAMS],
                     const koth_config_t *cfg);

// Room value: "1" then ";id,team,gained_ms,blocked_ms" per player. Returns the length, 0 if it does not fit.
int32_t koth_stats_encode(const koth_stats_t *s, char *out, int32_t size);
// Replaces the table from UTF-16 room text; false (table unchanged) if malformed.
bool koth_stats_decode(koth_stats_t *s, const uint16_t *text, int32_t len);

// Displayed percentage points. Gained values of one team are apportioned (largest remainder) so that they add up
// to `team_percent`, the number shown for the team, unless part of the score was credited to nobody; then they add
// up to the credited part only. Blocked is the floor of each player's own share. Returns false for an unknown id.
bool koth_stats_display(const koth_stats_t *s, int32_t id, int32_t capture_ms, int32_t team_ms, int32_t team_percent,
                        int32_t *gained_percent, int32_t *blocked_percent);
