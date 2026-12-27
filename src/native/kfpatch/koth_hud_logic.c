// See koth_hud_logic.h.
#include "koth_hud_logic.h"

#include <stddef.h>

void koth_hud_reset(koth_hud_t *hud) {
    *hud = (koth_hud_t){0};
}

// Same number as the end rules: koth_percent in koth_core.c (integer floor of ms * 100 / capture_ms). There
// 100 means captured; here it is withheld until the caller says so, because `progress` may be extrapolated.
int32_t koth_hud_percent(int32_t progress, int32_t goal, bool captured) {
    if (captured)
        return 100;
    if (goal <= 0 || progress <= 0)
        return 0;
    int64_t percent = (int64_t)progress * 100 / goal;
    return percent > 99 ? 99 : (int32_t)percent;
}

const char *koth_hud_announce_key(koth_hud_announce_t announce) {
    switch (announce) {
    case KOTH_HUD_ANNOUNCE_CONTESTED:
        return "koth.contested";
    case KOTH_HUD_ANNOUNCE_OVERTIME:
        return "koth.overtime";
    case KOTH_HUD_ANNOUNCE_CAPTURED:
        return "koth.captured";
    default:
        return NULL;
    }
}

static koth_hud_bar_state_t bar_state(const koth_hud_input_t *in, int32_t team, bool captured) {
    if (captured)
        return KOTH_HUD_BAR_COMPLETE;
    if (!in->zone_active || in->winner != 0)
        return KOTH_HUD_BAR_INACTIVE;
    if (in->team[team].enemy_inside)
        return KOTH_HUD_BAR_CONTESTED;
    if (in->team[team].owner_inside)
        return KOTH_HUD_BAR_CAPTURING;
    return KOTH_HUD_BAR_INACTIVE;
}

static void track_contest(koth_hud_t *hud, int32_t team, bool contested, int64_t now) {
    if (contested && !hud->contested[team]) {
        bool armed = !hud->had_contest[team] || now - hud->clear_since[team] >= KOTH_HUD_CONTESTED_REARM_MS;
        bool cooled = !hud->contested_shown || now - hud->last_contested >= KOTH_HUD_CONTESTED_COOLDOWN_MS;
        if (armed && cooled)
            hud->pending_contested[team] = true;
        hud->had_contest[team] = true;
    } else if (!contested) {
        if (hud->contested[team])
            hud->clear_since[team] = now;
        hud->pending_contested[team] = false;
    }
    hud->contested[team] = contested;
}

static void start_banner(koth_hud_t *hud, koth_hud_announce_t announce, int32_t team, int64_t now) {
    hud->view.announce = announce;
    hud->view.announce_team = team;
    hud->view.announce_serial++;
    hud->announce_start = now;
}

// Ends the current banner if due, then starts the highest waiting one that may replace it.
static void run_announcements(koth_hud_t *hud, int64_t now) {
    koth_hud_view_t *v = &hud->view;
    if (v->announce != KOTH_HUD_ANNOUNCE_NONE && now - hud->announce_start >= KOTH_HUD_ANNOUNCE_MS) {
        v->announce = KOTH_HUD_ANNOUNCE_NONE;
        v->announce_team = KOTH_HUD_TEAM_NONE;
    }

    bool blue = hud->pending_captured[KOTH_HUD_TEAM_BLUE];
    bool red = hud->pending_captured[KOTH_HUD_TEAM_RED];
    if (blue || red) {
        // A capture does not wait behind an earlier capture banner either.
        int32_t team = blue && red ? KOTH_HUD_TEAM_NONE : blue ? KOTH_HUD_TEAM_BLUE : KOTH_HUD_TEAM_RED;
        start_banner(hud, KOTH_HUD_ANNOUNCE_CAPTURED, team, now);
        hud->pending_captured[KOTH_HUD_TEAM_BLUE] = false;
        hud->pending_captured[KOTH_HUD_TEAM_RED] = false;
    } else if (hud->pending_overtime && v->announce < KOTH_HUD_ANNOUNCE_OVERTIME) {
        start_banner(hud, KOTH_HUD_ANNOUNCE_OVERTIME, KOTH_HUD_TEAM_NONE, now);
        hud->pending_overtime = false;
    }

    for (int32_t t = 0; t < KOTH_HUD_TEAMS; t++) {
        if (!hud->pending_contested[t] || v->announce != KOTH_HUD_ANNOUNCE_NONE)
            continue;
        if (!hud->contested_shown || now - hud->last_contested >= KOTH_HUD_CONTESTED_COOLDOWN_MS) {
            start_banner(hud, KOTH_HUD_ANNOUNCE_CONTESTED, t, now);
            hud->contested_shown = true;
            hud->last_contested = now;
        }
        hud->pending_contested[t] = false;
    }
}

static uint32_t diff_view(const koth_hud_view_t *a, const koth_hud_view_t *b) {
    uint32_t dirty = 0;
    for (int side = 0; side < KOTH_HUD_TEAMS; side++) {
        if (a->bar[side].team != b->bar[side].team)
            dirty |= KOTH_HUD_DIRTY_TEAM(side);
        if (a->bar[side].percent != b->bar[side].percent)
            dirty |= KOTH_HUD_DIRTY_PERCENT(side);
        if (a->bar[side].state != b->bar[side].state)
            dirty |= KOTH_HUD_DIRTY_STATE(side);
    }
    if (a->overtime_visible != b->overtime_visible || a->overtime_seconds != b->overtime_seconds)
        dirty |= KOTH_HUD_DIRTY_OVERTIME;
    // A new serial covers a new banner; the kind covers its end.
    if (a->announce != b->announce || a->announce_serial != b->announce_serial)
        dirty |= KOTH_HUD_DIRTY_ANNOUNCE;
    if (a->slow_icon != b->slow_icon)
        dirty |= KOTH_HUD_DIRTY_SLOW_ICON;
    return dirty;
}

uint32_t koth_hud_update(koth_hud_t *hud, const koth_hud_input_t *in, koth_hud_view_t *out) {
    koth_hud_view_t previous = hud->view;
    koth_hud_view_t *v = &hud->view;
    int64_t now = in->now_ms;
    bool over = in->winner != 0;
    if (!hud->has_view)
        v->announce_team = KOTH_HUD_TEAM_NONE;

    int32_t own = in->local_team == KOTH_HUD_TEAM_RED ? KOTH_HUD_TEAM_RED : KOTH_HUD_TEAM_BLUE;
    for (int32_t t = 0; t < KOTH_HUD_TEAMS; t++) {
        if (in->team[t].captured && !hud->captured[t]) {
            hud->captured[t] = true;
            hud->pending_captured[t] = true;
        }
        int32_t percent = koth_hud_percent(in->team[t].progress, in->goal, hud->captured[t]);
        if (percent > hud->peak_percent[t])
            hud->peak_percent[t] = percent;

        int side = t == own ? KOTH_HUD_LEFT : KOTH_HUD_RIGHT;
        koth_hud_bar_t *bar = &v->bar[side];
        bar->team = t;
        bar->rgb = t == KOTH_HUD_TEAM_BLUE ? KOTH_HUD_RGB_BLUE : KOTH_HUD_RGB_RED;
        bar->percent = hud->peak_percent[t];
        bar->state = bar_state(in, t, hud->captured[t]);
        bar->mirrored = side == KOTH_HUD_RIGHT;

        track_contest(hud, t, bar->state == KOTH_HUD_BAR_CONTESTED, now);
    }

    if (in->overtime && !over && !hud->overtime_seen) {
        hud->overtime_seen = true;
        hud->pending_overtime = true;
    }
    if (over) {
        hud->pending_overtime = false;
        if (v->announce == KOTH_HUD_ANNOUNCE_CONTESTED) {
            v->announce = KOTH_HUD_ANNOUNCE_NONE;
            v->announce_team = KOTH_HUD_TEAM_NONE;
        }
    }
    run_announcements(hud, now);

    v->overtime_visible = in->overtime && !over;
    int64_t left = in->overtime_remaining_ms > 0 ? in->overtime_remaining_ms : 0;
    v->overtime_seconds = v->overtime_visible ? (int32_t)((left + 999) / 1000) : 0;

    v->slow_icon = in->zone_active && !over && in->local_in_zone && !in->native_slow_icon_visible;

    uint32_t dirty = hud->has_view ? diff_view(&previous, v) : KOTH_HUD_DIRTY_ALL;
    hud->has_view = true;
    *out = *v;
    return dirty;
}
