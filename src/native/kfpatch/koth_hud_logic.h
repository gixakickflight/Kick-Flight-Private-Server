// koth_hud_logic: King of the Hill battle HUD presentation logic. No hooks, il2cpp, Unity, allocation,
// globals or logging; time is passed in. See docs/re-notes/koth.md section 8.
//
// Use: koth_hud_reset at match start and end (and on rejoin), then koth_hud_update once per frame with a valid
// snapshot (do not call before the room config is known: the percent shown is held for the whole match).
// The return value says which parts of the view changed; touch only those widgets.
//
// Team ids are the game's: blue 0 (#0080FF), red 1 (#FE0142). Zone `t` is the zone team `t` fills.
//
// Sides: the local team is ALWAYS the left bar, the rival the right bar (mirrored). `fixed_location` is accepted
// and deliberately ignored. A local team other than 0/1 is shown as blue. Colour follows the team, not the side.
//
// Bar state precedence, first match wins:
//   1. COMPLETE   the zone has been captured (held until reset)
//   2. INACTIVE   zones not active, or the match has a winner
//   3. CONTESTED  an enemy of the owner is inside (with or without the owner)
//   4. CAPTURING  the owner is inside
//   5. INACTIVE   nobody
//
// Announcements, one at a time, KOTH_HUD_ANNOUNCE_MS each. Priority: CAPTURED > OVERTIME > CONTESTED. A higher
// priority replaces the current one at once (the replaced one is not resumed); otherwise it waits its turn.
//   CAPTURED   once per zone capture; two captures in the same update share one banner.
//   OVERTIME   once per match; dropped if the match ends before it could be shown.
//   CONTESTED  when a zone becomes contested. A zone re-arms only after KOTH_HUD_CONTESTED_REARM_MS without
//              contest, and two CONTESTED banners start at least KOTH_HUD_CONTESTED_COOLDOWN_MS apart. An edge
//              inside the cooldown is dropped, as is a waiting one whose contest has ended.
#pragma once
#include <stdbool.h>
#include <stdint.h>

#define KOTH_HUD_TEAMS 2
#define KOTH_HUD_TEAM_NONE (-1)
#define KOTH_HUD_TEAM_BLUE 0
#define KOTH_HUD_TEAM_RED 1
#define KOTH_HUD_RGB_BLUE 0x0080FFu
#define KOTH_HUD_RGB_RED 0xFE0142u

#define KOTH_HUD_LEFT 0
#define KOTH_HUD_RIGHT 1

#define KOTH_HUD_ANNOUNCE_MS 2000
#define KOTH_HUD_CONTESTED_REARM_MS 3000
#define KOTH_HUD_CONTESTED_COOLDOWN_MS 10000

// Dirty bits returned by koth_hud_update. A side's bits are KOTH_HUD_DIRTY_*(side).
#define KOTH_HUD_DIRTY_TEAM(side) (1u << (3 * (side)))  // team and colour (and mirroring, on the first update)
#define KOTH_HUD_DIRTY_PERCENT(side) (2u << (3 * (side)))
#define KOTH_HUD_DIRTY_STATE(side) (4u << (3 * (side)))
#define KOTH_HUD_DIRTY_OVERTIME (1u << 6)
#define KOTH_HUD_DIRTY_ANNOUNCE (1u << 7)
#define KOTH_HUD_DIRTY_SLOW_ICON (1u << 8)
#define KOTH_HUD_DIRTY_ALL 0x1FFu

typedef enum {
    KOTH_HUD_BAR_INACTIVE = 0,   // dimmed
    KOTH_HUD_BAR_CAPTURING = 1,  // edge glow
    KOTH_HUD_BAR_CONTESTED = 2,  // stripes and icon; progress still shown
    KOTH_HUD_BAR_COMPLETE = 3    // shine
} koth_hud_bar_state_t;

// The value is the priority.
typedef enum {
    KOTH_HUD_ANNOUNCE_NONE = 0,
    KOTH_HUD_ANNOUNCE_CONTESTED = 1,
    KOTH_HUD_ANNOUNCE_OVERTIME = 2,
    KOTH_HUD_ANNOUNCE_CAPTURED = 3
} koth_hud_announce_t;

typedef struct {
    int32_t progress;   // fill of this team's zone, same unit as `goal` (ms)
    bool owner_inside;  // from a zone status: CAPTURING
    bool enemy_inside;  // from a zone status: CONTESTED
    bool captured;      // zone status COMPLETE: the only thing that allows 100
} koth_hud_team_in_t;

typedef struct {
    int64_t now_ms;      // monotonic
    int32_t local_team;  // 0 blue, 1 red
    int32_t goal;        // capture_ms
    koth_hud_team_in_t team[KOTH_HUD_TEAMS];  // indexed by team id
    int32_t winner;      // 0 none, anything else: the match is decided
    bool zone_active;
    bool overtime;
    int32_t overtime_remaining_ms;
    bool local_in_zone;  // inside either zone
    bool native_slow_icon_visible;
    bool fixed_location;  // ignored, see "Sides"
} koth_hud_input_t;

typedef struct {
    int32_t team;
    uint32_t rgb;  // 0xRRGGBB
    int32_t percent;  // 0..100
    koth_hud_bar_state_t state;
    bool mirrored;  // true for the right bar
} koth_hud_bar_t;

typedef struct {
    koth_hud_bar_t bar[KOTH_HUD_TEAMS];  // KOTH_HUD_LEFT, KOTH_HUD_RIGHT
    koth_hud_announce_t announce;
    int32_t announce_team;     // zone owner of CONTESTED / CAPTURED, else (or if both) KOTH_HUD_TEAM_NONE
    uint32_t announce_serial;  // changes for every new banner, also of the same kind: restart its animation
    bool overtime_visible;
    int32_t overtime_seconds;  // whole seconds left, rounded up; 0 when hidden
    bool slow_icon;
} koth_hud_view_t;

// Caller owned, opaque by convention.
typedef struct {
    bool has_view;
    koth_hud_view_t view;
    int32_t peak_percent[KOTH_HUD_TEAMS];
    bool captured[KOTH_HUD_TEAMS];
    bool contested[KOTH_HUD_TEAMS];
    bool had_contest[KOTH_HUD_TEAMS];
    int64_t clear_since[KOTH_HUD_TEAMS];
    bool pending_contested[KOTH_HUD_TEAMS];
    bool pending_captured[KOTH_HUD_TEAMS];
    bool pending_overtime;
    bool overtime_seen;
    bool contested_shown;
    int64_t last_contested;
    int64_t announce_start;
} koth_hud_t;

void koth_hud_reset(koth_hud_t *hud);
// Fills the whole of `out` and returns the KOTH_HUD_DIRTY_* bits of what differs from the previous call
// (all of them on the first call after a reset).
uint32_t koth_hud_update(koth_hud_t *hud, const koth_hud_input_t *in, koth_hud_view_t *out);
// floor(progress * 100 / goal) clamped to 0..99, or 100 once captured.
int32_t koth_hud_percent(int32_t progress, int32_t goal, bool captured);
// Served Translation key (config/koth_translation.json), NULL for NONE.
const char *koth_hud_announce_key(koth_hud_announce_t announce);
