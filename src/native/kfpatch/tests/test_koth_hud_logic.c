// Host tests for koth_hud_logic. Run scripts/test-kfpatch-hud.sh.
#include <stdio.h>
#include <string.h>

#include "../koth_hud_logic.h"

static int failures;
#define CHECK(cond)                                                \
    do {                                                           \
        if (!(cond)) {                                             \
            printf("FAIL %s:%d: %s\n", __func__, __LINE__, #cond); \
            failures++;                                            \
        }                                                          \
    } while (0)

#define BLUE KOTH_HUD_TEAM_BLUE
#define RED KOTH_HUD_TEAM_RED
#define L KOTH_HUD_LEFT
#define R KOTH_HUD_RIGHT
#define NONE KOTH_HUD_ANNOUNCE_NONE
#define CONTESTED KOTH_HUD_ANNOUNCE_CONTESTED
#define OVERTIME KOTH_HUD_ANNOUNCE_OVERTIME
#define CAPTURED KOTH_HUD_ANNOUNCE_CAPTURED
#define GOAL 90000

static koth_hud_t hud;
static koth_hud_input_t in;
static koth_hud_view_t v;

static void begin(void) {
    memset(&hud, 0xA5, sizeof hud);  // reset must not depend on the previous content
    koth_hud_reset(&hud);
    in = (koth_hud_input_t){.now_ms = 1000, .local_team = BLUE, .goal = GOAL, .zone_active = true};
}

static uint32_t step(int64_t now) {
    in.now_ms = now;
    return koth_hud_update(&hud, &in, &v);
}

static void test_percent(void) {
    CHECK(koth_hud_percent(0, GOAL, false) == 0);
    CHECK(koth_hud_percent(899, GOAL, false) == 0);
    CHECK(koth_hud_percent(900, GOAL, false) == 1);
    CHECK(koth_hud_percent(GOAL - 1, GOAL, false) == 99);
    CHECK(koth_hud_percent(GOAL, GOAL, false) == 99);  // not yet complete
    CHECK(koth_hud_percent(GOAL, GOAL, true) == 100);
    CHECK(koth_hud_percent(-5, GOAL, false) == 0);
    CHECK(koth_hud_percent(INT32_MIN, GOAL, false) == 0);
    CHECK(koth_hud_percent(INT32_MAX, 1, false) == 99);
    CHECK(koth_hud_percent(INT32_MAX - 1, INT32_MAX, false) == 99);
    CHECK(koth_hud_percent(50, 0, false) == 0);
    CHECK(koth_hud_percent(50, -10, false) == 0);
    CHECK(koth_hud_percent(0, 0, true) == 100);
    // Same floor as the end rules below the cap, at the edges of every percent.
    for (int p = 1; p < 100; p++) {
        CHECK(koth_hud_percent(p * 900, GOAL, false) == p);
        CHECK(koth_hud_percent(p * 900 - 1, GOAL, false) == p - 1);
    }
}

static void test_percent_never_decreases(void) {
    begin();
    in.team[BLUE].progress = 45000;
    step(1000);
    CHECK(v.bar[L].percent == 50);
    in.team[BLUE].progress = 9000;
    CHECK(step(1100) == 0);
    CHECK(v.bar[L].percent == 50);
    in.goal = 0;
    CHECK(step(1200) == 0);
    CHECK(v.bar[L].percent == 50);
    in.goal = GOAL;
    in.team[BLUE].progress = GOAL;
    step(1300);
    CHECK(v.bar[L].percent == 99);
    in.team[BLUE].captured = true;
    step(1400);
    CHECK(v.bar[L].percent == 100 && v.bar[L].state == KOTH_HUD_BAR_COMPLETE);
    in.team[BLUE].captured = false;
    step(1500);
    CHECK(v.bar[L].percent == 100 && v.bar[L].state == KOTH_HUD_BAR_COMPLETE);
}

static void test_states(void) {
    begin();
    step(1000);
    CHECK(v.bar[L].state == KOTH_HUD_BAR_INACTIVE && v.bar[R].state == KOTH_HUD_BAR_INACTIVE);
    in.team[BLUE].owner_inside = true;
    CHECK(step(1100) == KOTH_HUD_DIRTY_STATE(L));
    CHECK(v.bar[L].state == KOTH_HUD_BAR_CAPTURING);
    in.team[BLUE].enemy_inside = true;  // contested beats capturing
    in.team[BLUE].progress = 9000;
    step(1200);
    CHECK(v.bar[L].state == KOTH_HUD_BAR_CONTESTED && v.bar[L].percent == 10);
    in.team[BLUE].owner_inside = false;  // enemy alone
    step(1300);
    CHECK(v.bar[L].state == KOTH_HUD_BAR_CONTESTED);
    in.zone_active = false;  // inactive beats contested
    step(1400);
    CHECK(v.bar[L].state == KOTH_HUD_BAR_INACTIVE);
    in.zone_active = true;
    in.winner = 2;  // decided beats contested
    step(1500);
    CHECK(v.bar[L].state == KOTH_HUD_BAR_INACTIVE);
    in.team[BLUE].captured = true;  // complete beats everything
    in.zone_active = false;
    step(1600);
    CHECK(v.bar[L].state == KOTH_HUD_BAR_COMPLETE && v.bar[R].state == KOTH_HUD_BAR_INACTIVE);
}

static void test_sides(void) {
    for (int32_t local = BLUE; local <= RED; local++) {
        for (int fixed = 0; fixed <= 1; fixed++) {
            begin();
            in.local_team = local;
            in.fixed_location = fixed;
            in.team[BLUE].progress = 9000;
            in.team[RED].progress = 18000;
            in.team[RED].owner_inside = true;
            CHECK(step(1000) == KOTH_HUD_DIRTY_ALL);
            int32_t rival = 1 - local;
            CHECK(v.bar[L].team == local && v.bar[R].team == rival);
            CHECK(!v.bar[L].mirrored && v.bar[R].mirrored);
            CHECK(v.bar[L].rgb == (local == BLUE ? 0x0080FFu : 0xFE0142u));
            CHECK(v.bar[R].rgb == (local == BLUE ? 0xFE0142u : 0x0080FFu));
            CHECK(v.bar[local == RED ? L : R].percent == 20);
            CHECK(v.bar[local == RED ? L : R].state == KOTH_HUD_BAR_CAPTURING);
            CHECK(v.bar[local == BLUE ? L : R].percent == 10);
        }
    }
    begin();
    in.local_team = 7;
    step(1000);
    CHECK(v.bar[L].team == BLUE && v.bar[R].team == RED);
}

static void test_no_change(void) {
    begin();
    in.team[BLUE].progress = 100;
    in.team[RED].owner_inside = true;
    in.local_in_zone = true;
    in.overtime = true;
    in.overtime_remaining_ms = 30000;
    CHECK(step(1000) == KOTH_HUD_DIRTY_ALL);
    CHECK(step(1000) == 0);
    CHECK(step(1500) == 0);
    CHECK(v.announce == OVERTIME);
    CHECK(step(3000) == KOTH_HUD_DIRTY_ANNOUNCE);
    CHECK(step(3000) == 0);
    in.team[BLUE].progress = 899;  // same percent
    CHECK(step(9000) == 0);
    in.team[BLUE].progress = 900;
    CHECK(step(9100) == KOTH_HUD_DIRTY_PERCENT(L));
    in.team[RED].progress = 900;
    CHECK(step(9200) == KOTH_HUD_DIRTY_PERCENT(R));
    in.local_team = RED;  // the bars swap
    CHECK(step(9300) & KOTH_HUD_DIRTY_TEAM(L));
}

static void test_contested_announcement(void) {
    begin();
    step(1000);
    CHECK(v.announce == NONE && v.announce_team == KOTH_HUD_TEAM_NONE);
    in.team[RED].enemy_inside = true;
    CHECK(step(2000) & KOTH_HUD_DIRTY_ANNOUNCE);
    CHECK(v.announce == CONTESTED && v.announce_team == RED);
    uint32_t serial = v.announce_serial;
    CHECK(step(2000 + KOTH_HUD_ANNOUNCE_MS - 1) == 0);
    step(2000 + KOTH_HUD_ANNOUNCE_MS);
    CHECK(v.announce == NONE);  // once, although still contested
    // Flapping: never re-armed.
    for (int64_t t = 5000; t < 40000; t += 500) {
        in.team[RED].enemy_inside = !in.team[RED].enemy_inside;
        step(t);
        CHECK(v.announce == NONE && v.announce_serial == serial);
    }
    // Clear for long enough: armed again.
    in.team[RED].enemy_inside = false;
    step(40000);
    step(40000 + KOTH_HUD_CONTESTED_REARM_MS);
    in.team[RED].enemy_inside = true;
    step(40001 + KOTH_HUD_CONTESTED_REARM_MS);
    CHECK(v.announce == CONTESTED && v.announce_serial == serial + 1);
}

static void test_contested_rearm_and_cooldown_boundaries(void) {
    begin();
    in.team[BLUE].enemy_inside = true;
    step(1000);
    CHECK(v.announce == CONTESTED);
    in.team[BLUE].enemy_inside = false;
    step(20000);
    in.team[BLUE].enemy_inside = true;
    step(20000 + KOTH_HUD_CONTESTED_REARM_MS - 1);
    CHECK(v.announce == NONE);  // clear gap too short, cooldown long over
    in.team[BLUE].enemy_inside = false;
    step(30000);
    in.team[BLUE].enemy_inside = true;
    step(30000 + KOTH_HUD_CONTESTED_REARM_MS);
    CHECK(v.announce == CONTESTED);

    // Cooldown is shared by both zones; an edge inside it is dropped, not delayed.
    begin();
    in.team[BLUE].enemy_inside = true;
    step(1000);
    in.team[RED].enemy_inside = true;
    step(1000 + KOTH_HUD_CONTESTED_COOLDOWN_MS - 1);
    CHECK(v.announce == NONE);
    step(1000 + KOTH_HUD_CONTESTED_COOLDOWN_MS + 5000);
    CHECK(v.announce == NONE);

    begin();
    in.team[BLUE].enemy_inside = true;
    step(1000);
    in.team[RED].enemy_inside = true;
    step(1000 + KOTH_HUD_CONTESTED_COOLDOWN_MS);
    CHECK(v.announce == CONTESTED && v.announce_team == RED);

    // Both at once: one banner.
    begin();
    in.team[BLUE].enemy_inside = true;
    in.team[RED].enemy_inside = true;
    step(1000);
    CHECK(v.announce == CONTESTED && v.announce_team == BLUE);
    step(1000 + KOTH_HUD_ANNOUNCE_MS);
    CHECK(v.announce == NONE);
}

static void test_priority(void) {
    begin();
    in.team[BLUE].enemy_inside = true;
    step(1000);
    in.overtime = true;  // overtime replaces contested
    in.overtime_remaining_ms = 60000;
    step(1500);
    CHECK(v.announce == OVERTIME && v.announce_team == KOTH_HUD_TEAM_NONE);
    in.team[RED].captured = true;  // captured replaces overtime
    in.winner = 2;
    step(1600);
    CHECK(v.announce == CAPTURED && v.announce_team == RED);
    step(1600 + KOTH_HUD_ANNOUNCE_MS);
    CHECK(v.announce == NONE);  // nothing replaced is resumed
    CHECK(step(60000) == 0);

    // Contested waits behind overtime and is shown while it still holds.
    begin();
    in.overtime = true;
    step(1000);
    in.team[BLUE].enemy_inside = true;
    step(1500);
    CHECK(v.announce == OVERTIME);
    step(1000 + KOTH_HUD_ANNOUNCE_MS);
    CHECK(v.announce == CONTESTED);

    // ... and is dropped if it ended meanwhile.
    begin();
    in.overtime = true;
    step(1000);
    in.team[BLUE].enemy_inside = true;
    step(1500);
    in.team[BLUE].enemy_inside = false;
    step(1600);
    step(1000 + KOTH_HUD_ANNOUNCE_MS);
    CHECK(v.announce == NONE);

    // All three in one update.
    begin();
    in.overtime = true;
    in.team[BLUE].enemy_inside = true;
    in.team[RED].captured = true;
    step(1000);
    CHECK(v.announce == CAPTURED);
    step(1000 + KOTH_HUD_ANNOUNCE_MS);
    CHECK(v.announce == OVERTIME);  // still waiting, match not decided
}

static void test_once_only(void) {
    begin();
    in.overtime = true;
    in.overtime_remaining_ms = 60000;
    step(1000);
    CHECK(v.announce == OVERTIME);
    in.overtime = false;
    step(10000);
    in.overtime = true;
    step(20000);
    CHECK(v.announce == NONE);

    in.team[BLUE].captured = true;
    step(21000);
    CHECK(v.announce == CAPTURED && v.announce_team == BLUE);
    uint32_t serial = v.announce_serial;
    in.team[BLUE].captured = false;
    step(30000);
    in.team[BLUE].captured = true;
    step(40000);
    CHECK(v.announce == NONE && v.announce_serial == serial);
    in.team[RED].captured = true;  // another capture event
    step(50000);
    CHECK(v.announce == CAPTURED && v.announce_team == RED);

    begin();
    in.team[BLUE].captured = true;
    in.team[RED].captured = true;
    step(1000);
    CHECK(v.announce == CAPTURED && v.announce_team == KOTH_HUD_TEAM_NONE);

    // Decided without a capture: no banner, and a showing contest banner is removed.
    begin();
    in.team[BLUE].enemy_inside = true;
    step(1000);
    in.winner = 1;
    CHECK(step(1100) & KOTH_HUD_DIRTY_ANNOUNCE);
    CHECK(v.announce == NONE);
}

static void test_overtime_seconds(void) {
    begin();
    in.overtime_remaining_ms = 60000;
    step(1000);
    CHECK(!v.overtime_visible && v.overtime_seconds == 0);
    in.overtime = true;
    CHECK(step(1100) & KOTH_HUD_DIRTY_OVERTIME);
    CHECK(v.overtime_visible && v.overtime_seconds == 60);
    in.overtime_remaining_ms = 59001;
    CHECK(!(step(1200) & KOTH_HUD_DIRTY_OVERTIME));
    CHECK(v.overtime_seconds == 60);
    in.overtime_remaining_ms = 59000;
    CHECK(step(1300) & KOTH_HUD_DIRTY_OVERTIME);
    CHECK(v.overtime_seconds == 59);
    in.overtime_remaining_ms = 1;
    step(1400);
    CHECK(v.overtime_seconds == 1);
    in.overtime_remaining_ms = 0;
    step(1500);
    CHECK(v.overtime_seconds == 0 && v.overtime_visible);
    in.overtime_remaining_ms = -4000;
    CHECK(!(step(1600) & KOTH_HUD_DIRTY_OVERTIME));
    in.overtime_remaining_ms = INT32_MAX;
    step(1700);
    CHECK(v.overtime_seconds == 2147484);
    in.winner = 3;
    step(1800);
    CHECK(!v.overtime_visible && v.overtime_seconds == 0);
}

static void test_slow_icon(void) {
    begin();
    step(1000);
    CHECK(!v.slow_icon);
    in.local_in_zone = true;
    CHECK(step(1100) == KOTH_HUD_DIRTY_SLOW_ICON);
    CHECK(v.slow_icon);
    CHECK(step(1200) == 0);
    in.native_slow_icon_visible = true;
    CHECK(step(1300) == KOTH_HUD_DIRTY_SLOW_ICON);
    CHECK(!v.slow_icon);
    in.native_slow_icon_visible = false;
    step(1400);
    CHECK(v.slow_icon);
    in.zone_active = false;
    step(1500);
    CHECK(!v.slow_icon);
    in.zone_active = true;
    in.winner = 1;
    step(1600);
    CHECK(!v.slow_icon);
}

static void test_reset(void) {
    begin();
    in.team[BLUE].progress = GOAL;
    in.team[BLUE].captured = true;
    in.team[RED].progress = 45000;
    in.team[RED].enemy_inside = true;
    in.overtime = true;
    in.local_in_zone = true;
    step(1000);

    koth_hud_reset(&hud);
    in = (koth_hud_input_t){.local_team = BLUE, .goal = GOAL, .zone_active = true};
    CHECK(step(1100) == KOTH_HUD_DIRTY_ALL);
    for (int side = 0; side < KOTH_HUD_TEAMS; side++)
        CHECK(v.bar[side].percent == 0 && v.bar[side].state == KOTH_HUD_BAR_INACTIVE);
    CHECK(v.announce == NONE && v.announce_serial == 0 && !v.overtime_visible && !v.slow_icon);
    CHECK(step(1100 + KOTH_HUD_ANNOUNCE_MS) == 0);  // nothing was waiting

    // No cooldown, re-arm, overtime or capture history survives.
    in.team[RED].enemy_inside = true;
    step(4000);
    CHECK(v.announce == CONTESTED);
    in.overtime = true;
    step(4100);
    CHECK(v.announce == OVERTIME);
    in.team[BLUE].captured = true;
    step(4200);
    CHECK(v.announce == CAPTURED);
}

static void test_keys(void) {
    CHECK(koth_hud_announce_key(NONE) == NULL);
    CHECK(strcmp(koth_hud_announce_key(CONTESTED), "koth.contested") == 0);
    CHECK(strcmp(koth_hud_announce_key(OVERTIME), "koth.overtime") == 0);
    CHECK(strcmp(koth_hud_announce_key(CAPTURED), "koth.captured") == 0);
}

int main(void) {
    test_percent();
    test_percent_never_decreases();
    test_states();
    test_sides();
    test_no_change();
    test_contested_announcement();
    test_contested_rearm_and_cooldown_boundaries();
    test_priority();
    test_once_only();
    test_overtime_seconds();
    test_slow_icon();
    test_reset();
    test_keys();
    printf(failures ? "koth_hud_logic: %d FAILED\n" : "koth_hud_logic: all tests passed\n", failures);
    return failures != 0;
}
