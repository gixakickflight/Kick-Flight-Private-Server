// Host tests for koth_bots. Run: scripts/test-kfpatch-core.sh
#include "../koth_bots_team.h"

#include <stdio.h>
#include <string.h>

static int g_checks, g_failures, g_tests;

#define CHECK(cond)                                                        \
    do {                                                                   \
        g_checks++;                                                        \
        if (!(cond)) {                                                     \
            g_failures++;                                                  \
            printf("FAIL %s:%d %s\n", __func__, __LINE__, #cond);          \
        }                                                                  \
    } while (0)

#define RUN(test)     \
    do {              \
        g_tests++;    \
        test();       \
    } while (0)

#define CAP KOTH_BOT_GOAL_CAPTURE
#define DEF KOTH_BOT_GOAL_DEFEND
#define BLK KOTH_BOT_GOAL_BLOCK
#define FGT KOTH_BOT_GOAL_FIGHT

// Blue bots 1..4 around the middle, four red enemies far to the side; zones at x = -30 and +30, radius 6 m.
typedef struct {
    koth_bot_player_t allies[KOTH_BOT_MAX_PLAYERS], enemies[KOTH_BOT_MAX_PLAYERS];
    koth_bot_input_t in;
} world_t;

static koth_bot_player_t player(int32_t id, float x, float z) {
    koth_bot_player_t p = {id, {x, z}, true, true, KOTH_BOT_GOAL_NONE, 0, KOTH_BOT_NO_TARGET, NULL};
    return p;
}

static void make(world_t *w, int allies, int enemies) {
    memset(w, 0, sizeof *w);
    for (int i = 0; i < allies; i++)
        w->allies[i] = player(i + 1, 0.0f, (float)i);
    for (int i = 0; i < enemies; i++)
        w->enemies[i] = player(101 + i, 30.0f, 20.0f + (float)i);
    w->in.allies = w->allies;
    w->in.ally_count = allies;
    w->in.enemies = w->enemies;
    w->in.enemy_count = enemies;
    w->in.zones[KOTH_BLUE] = (koth_bot_zone_t){{-30.0f, 0.0f}, 600, 0, false};
    w->in.zones[KOTH_RED] = (koth_bot_zone_t){{30.0f, 0.0f}, 600, 0, false};
    w->in.team = KOTH_BLUE;
    w->in.now_ms = 10000;
    w->in.remaining_ms = 150000;
    w->in.seed = 1234;
    w->in.move_speed_mps = 5.0f;
    w->in.speed_multiplier = 1.0f;
}

static koth_bot_output_t decide(world_t *w, int i, const koth_bot_config_t *cfg) {
    w->in.self = w->allies[i];
    return koth_bot_decide(&w->in, cfg);
}

// All bots evaluate the same snapshot, then their outputs are applied together.
static void tick(world_t *w, const koth_bot_config_t *cfg, koth_bot_output_t *out) {
    for (int i = 0; i < w->in.ally_count; i++)
        out[i] = decide(w, i, cfg);
    for (int i = 0; i < w->in.ally_count; i++) {
        w->allies[i].goal = out[i].goal;
        w->allies[i].goal_since_ms = out[i].goal_since_ms;
        w->allies[i].target_id = out[i].target_id;
    }
}

static int count(const koth_bot_output_t *out, int n, koth_bot_goal_t g) {
    int c = 0;
    for (int i = 0; i < n; i++)
        c += out[i].goal == g;
    return c;
}

static float d2(koth_point_t a, koth_point_t b) {
    return (a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z);
}

static bool finite_pt(koth_point_t p) {
    return p.x - p.x == 0.0f && p.z - p.z == 0.0f;
}

static koth_bot_config_t weights(float c, float d, float b, float f) {
    koth_bot_config_t cfg = {KOTH_BOT_HAS_CAPTURE | KOTH_BOT_HAS_DEFEND | KOTH_BOT_HAS_BLOCK | KOTH_BOT_HAS_FIGHT,
                             c, d, b, f, 0.0f};
    return cfg;
}

static void test_distribution_and_same_tick(void) {
    world_t w;
    make(&w, 4, 4);
    koth_bot_output_t out[4];
    tick(&w, NULL, out);
    CHECK(count(out, 4, CAP) == 1);  // the empty zone gets exactly one capturer
    CHECK(count(out, 4, BLK) >= 1);
    CHECK(count(out, 4, FGT) >= 1);
    CHECK(out[0].goal == CAP);  // lowest id first
    koth_bot_output_t again[4];
    tick(&w, NULL, again);  // ids decide the same way with goals applied
    for (int i = 0; i < 4; i++)
        CHECK(again[i].goal == out[i].goal);

    // Order of the allies array does not matter.
    make(&w, 4, 4);
    koth_bot_player_t t = w.allies[0];
    w.allies[0] = w.allies[3];
    w.allies[3] = t;
    koth_bot_output_t swapped[4];
    tick(&w, NULL, swapped);
    CHECK(swapped[3].goal == out[0].goal);
    CHECK(swapped[0].goal == out[3].goal);
}

static void test_determinism(void) {
    world_t w;
    make(&w, 4, 4);
    for (int i = 0; i < 4; i++) {
        koth_bot_output_t a = decide(&w, i, NULL), b = decide(&w, i, NULL);
        CHECK(a.goal == b.goal && a.destination.x == b.destination.x && a.destination.z == b.destination.z);
        CHECK(a.enemy_index == b.enemy_index && a.goal_since_ms == b.goal_since_ms);
    }
}

static void test_humans(void) {
    world_t w;
    make(&w, 2, 0);
    w.allies[1].is_bot = false;
    w.allies[1].pos = (koth_point_t){-30.0f, 0.0f};  // human already capturing
    CHECK(decide(&w, 0, NULL).goal == BLK);
    w.allies[1].pos = (koth_point_t){0.0f, 0.0f};
    w.allies[1].goal = CAP;  // a human's goal is never trusted
    CHECK(decide(&w, 0, NULL).goal == CAP);
}

static void test_contested_own_zone(void) {
    world_t w;
    make(&w, 4, 4);
    w.enemies[0].pos = (koth_point_t){-28.0f, 1.0f};
    w.in.zones[KOTH_BLUE].contested = true;
    koth_bot_output_t out[4];
    tick(&w, NULL, out);
    CHECK(out[0].goal == DEF);
    CHECK(out[0].target_id == 101 && out[0].enemy_index == 0);
    CHECK(d2(out[0].destination, w.in.zones[KOTH_BLUE].centre) <= 36.0f);
    CHECK(count(out, 4, DEF) >= 1 && count(out, 4, DEF) < 4);

    // Intruders gone and the interval over: somebody captures again.
    w.enemies[0].pos = (koth_point_t){30.0f, 20.0f};
    w.in.zones[KOTH_BLUE].contested = false;
    w.in.now_ms += 1600;
    tick(&w, NULL, out);
    CHECK(count(out, 4, CAP) >= 1);
}

static void test_rival_contest_and_full_zones(void) {
    world_t w;
    make(&w, 1, 4);
    w.in.zones[KOTH_RED].percent = 90;
    CHECK(decide(&w, 0, NULL).goal == BLK);
    koth_bot_output_t o = decide(&w, 0, NULL);
    CHECK(d2(o.destination, w.in.zones[KOTH_RED].centre) <= 36.0f);
    w.in.zones[KOTH_RED].percent = 100;
    CHECK(decide(&w, 0, NULL).goal != BLK);
    w.in.zones[KOTH_BLUE].percent = 100;
    CHECK(decide(&w, 0, NULL).goal != CAP);
}

static void test_ahead_behind(void) {
    world_t w;
    koth_bot_output_t out[4];
    make(&w, 4, 4);
    w.in.zones[KOTH_BLUE].percent = 20;
    w.in.zones[KOTH_RED].percent = 80;
    tick(&w, NULL, out);
    CHECK(out[0].goal == BLK);
    CHECK(count(out, 4, CAP) >= 1);
    CHECK(count(out, 4, DEF) == 0);

    make(&w, 4, 4);
    w.in.zones[KOTH_BLUE].percent = 80;
    w.in.zones[KOTH_RED].percent = 20;
    tick(&w, NULL, out);
    CHECK(count(out, 4, DEF) >= 1);
    CHECK(count(out, 4, CAP) >= 1);
}

static void test_time_out_and_overtime(void) {
    world_t w;
    koth_bot_config_t cfg = weights(1.0f, 0.0f, 0.8f, 0.0f);
    make(&w, 1, 4);
    w.in.zones[KOTH_BLUE].percent = 45;
    w.in.zones[KOTH_RED].percent = 50;
    CHECK(decide(&w, 0, &cfg).goal == CAP);
    w.in.remaining_ms = 10000;
    CHECK(decide(&w, 0, &cfg).goal == BLK);
    w.in.remaining_ms = -1;
    w.in.overtime = true;
    CHECK(decide(&w, 0, &cfg).goal == BLK);
    w.in.overtime = false;
    CHECK(decide(&w, 0, &cfg).goal == CAP);  // unknown time is not "late"
}

static void test_hysteresis(void) {
    world_t w;
    make(&w, 1, 1);
    koth_bot_output_t out[1];
    tick(&w, NULL, out);
    CHECK(out[0].goal == CAP && out[0].goal_since_ms == 10000);

    w.enemies[0].pos = (koth_point_t){-30.0f, 2.0f};
    w.in.now_ms = 10500;
    tick(&w, NULL, out);
    CHECK(out[0].goal == CAP);  // held for the interval
    w.in.now_ms = 11500;
    tick(&w, NULL, out);
    CHECK(out[0].goal == DEF && out[0].goal_since_ms == 11500);

    // Intruder stepping across the boundary does not flap the defender.
    int changes = 0;
    for (int i = 0; i < 100; i++) {
        w.in.now_ms += 200;
        w.enemies[0].pos = (koth_point_t){-30.0f, i & 1 ? 5.8f : 6.2f};
        tick(&w, NULL, out);
        changes += out[0].goal != DEF;
    }
    CHECK(changes == 0);

    // Scores within the margin never switch, however long.
    make(&w, 1, 1);
    w.allies[0].goal = CAP;
    w.in.zones[KOTH_BLUE].percent = 60;
    changes = 0;
    for (int i = 0; i < 100; i++) {
        w.in.now_ms += 2000;
        w.in.zones[KOTH_RED].percent = i & 1 ? 58 : 62;  // block 1.03..1.10 against capture 1.0
        tick(&w, NULL, out);
        changes += out[0].goal != CAP;
    }
    CHECK(changes == 0);
}

static void test_target_died(void) {
    world_t w;
    make(&w, 1, 2);
    w.allies[0].goal = FGT;
    w.allies[0].goal_since_ms = 9900;
    w.allies[0].target_id = 102;
    koth_bot_output_t o = decide(&w, 0, NULL);
    CHECK(o.goal == FGT && o.target_id == 102 && o.enemy_index == 1);
    w.enemies[1].alive = false;
    o = decide(&w, 0, NULL);
    CHECK(o.goal == CAP && o.goal_since_ms == 10000);  // immediate override
}

static void test_bad_config(void) {
    float nan = 0.0f, inf;
    nan /= nan;
    inf = 1.0f;
    inf /= 0.0f;

    koth_bot_config_t r = koth_bot_config_resolve(NULL);
    CHECK(r.capture == 1.0f && r.defend == 1.0f && r.block == 1.0f && r.fight == 1.0f);
    CHECK(r.decision_interval_ms == 1500.0f);
    koth_bot_config_t zeroed = {0};
    r = koth_bot_config_resolve(&zeroed);
    CHECK(r.capture == 1.0f && r.decision_interval_ms == 1500.0f);  // missing

    koth_bot_config_t c = weights(0.0f, nan, inf, -3.0f);
    c.present |= KOTH_BOT_HAS_INTERVAL;
    c.decision_interval_ms = 1.0f;
    r = koth_bot_config_resolve(&c);
    CHECK(r.capture == 0.0f);  // present 0 stays 0
    CHECK(r.defend == 1.0f && r.block == 1.0f && r.fight == 0.0f);
    CHECK(r.decision_interval_ms == 250.0f);
    c.capture = 1e9f;
    c.decision_interval_ms = 1e9f;
    r = koth_bot_config_resolve(&c);
    CHECK(r.capture == 10.0f && r.decision_interval_ms == 10000.0f);
    c.capture = -inf;
    c.decision_interval_ms = nan;
    r = koth_bot_config_resolve(&c);
    CHECK(r.capture == 1.0f && r.decision_interval_ms == 1500.0f);
}

static void test_zero_weights(void) {
    world_t w;
    koth_bot_output_t out[4];
    make(&w, 4, 4);
    koth_bot_config_t none = weights(0.0f, 0.0f, 0.0f, 0.0f);
    tick(&w, &none, out);
    CHECK(count(out, 4, CAP) == 4);  // documented fallback
    for (int i = 0; i < 4; i++)
        CHECK(d2(out[i].destination, w.in.zones[KOTH_BLUE].centre) <= 36.0f);

    const koth_bot_goal_t goals[4] = {CAP, DEF, BLK, FGT};
    for (int off = 0; off < 4; off++) {
        float v[4] = {1.0f, 1.0f, 1.0f, 1.0f};
        v[off] = 0.0f;
        make(&w, 4, 4);
        w.enemies[0].pos = (koth_point_t){-30.0f, 2.0f};
        koth_bot_config_t c = weights(v[0], v[1], v[2], v[3]);
        tick(&w, &c, out);
        CHECK(count(out, 4, goals[off]) == 0);
    }
}

static void test_dead_and_absent(void) {
    world_t w;
    make(&w, 4, 4);
    w.allies[0].alive = false;
    koth_bot_output_t o = decide(&w, 0, NULL);
    CHECK(o.goal == KOTH_BOT_GOAL_NONE && o.enemy_index == -1);
    CHECK(o.destination.x == 0.0f && o.destination.z == 0.0f);
    CHECK(decide(&w, 1, NULL).goal == CAP);  // a dead bot claims nothing

    for (int i = 0; i < 4; i++)
        w.enemies[i].alive = false;
    o = decide(&w, 1, NULL);
    CHECK(o.enemy_index == -1 && o.goal != FGT && o.goal != KOTH_BOT_GOAL_NONE);

    make(&w, 1, 0);
    w.in.allies = NULL;
    w.in.enemies = NULL;
    w.in.ally_count = -5;
    w.in.enemy_count = 7;
    o = decide(&w, 0, NULL);
    CHECK(o.goal == CAP && o.enemy_index == -1);

    make(&w, 1, 0);
    w.in.team = 7;
    CHECK(decide(&w, 0, NULL).goal == KOTH_BOT_GOAL_NONE);
    CHECK(koth_bot_decide(NULL, NULL).goal == KOTH_BOT_GOAL_NONE);
}

static void test_zero_radius_and_bad_numbers(void) {
    world_t w;
    make(&w, 1, 0);
    w.in.zones[KOTH_BLUE].radius_cm = 0;
    w.in.zones[KOTH_RED].radius_cm = -10;
    koth_bot_output_t o = decide(&w, 0, NULL);
    CHECK(o.goal == CAP && finite_pt(o.destination));
    CHECK(o.destination.x == w.allies[0].pos.x && o.destination.z == w.allies[0].pos.z);

    float nan = 0.0f;
    nan /= nan;
    make(&w, 2, 2);
    w.allies[0].pos.x = nan;
    w.allies[1].pos.z = nan;
    w.enemies[0].pos.x = nan;
    w.in.zones[KOTH_RED].centre.x = nan;
    w.in.move_speed_mps = nan;
    w.in.speed_multiplier = nan;
    for (int i = 0; i < 2; i++)
        CHECK(finite_pt(decide(&w, i, NULL).destination));
}

static void test_points_inside_zone(void) {
    const int32_t radii[] = {1, 50, 300, 600, 1500};
    for (int k = 0; k < 5; k++) {
        world_t w;
        make(&w, 4, 0);
        w.in.zones[KOTH_BLUE].radius_cm = radii[k];
        float r = (float)radii[k] / 100.0f;
        float margin = r * 0.25f < 0.75f ? r * 0.25f : 0.75f;
        float limit = (r - margin) * 1.001f;
        koth_bot_config_t c = weights(1.0f, 0.0f, 0.0f, 0.0f);
        int moved = 0, differ = 0;
        koth_point_t last = {0.0f, 0.0f};
        for (int t = 0; t < 400; t++) {
            w.in.now_ms += 333;
            koth_point_t first = {0.0f, 0.0f};
            for (int i = 0; i < 4; i++) {
                // Alternate between far away and near the rim of the zone.
                w.allies[i].pos = t & 1 ? (koth_point_t){-30.0f + r, 0.0f} : (koth_point_t){0.0f, 0.0f};
                koth_bot_output_t o = decide(&w, i, &c);
                CHECK(d2(o.destination, w.in.zones[KOTH_BLUE].centre) <= limit * limit + 1e-6f);
                if (i == 0) {
                    first = o.destination;
                    moved += d2(first, last) > 0.0f;
                    last = first;
                } else {
                    differ += d2(first, o.destination) > 0.0f;
                }
            }
        }
        if (radii[k] >= 300)
            CHECK(moved > 40 && differ > 100);  // 400 ticks span 53 slots
    }
}

static void test_slow_multiplier(void) {
    world_t w;
    make(&w, 1, 0);
    w.allies[0].pos = (koth_point_t){-30.0f, 0.0f};
    w.in.zones[KOTH_BLUE].radius_cm = 1500;
    koth_bot_config_t c = weights(1.0f, 0.0f, 0.0f, 0.0f);
    w.in.move_speed_mps = 2.0f;
    int shorter = 0;
    for (int t = 0; t < 200; t++) {
        w.in.now_ms += 173;
        uint32_t clock = (uint32_t)w.in.now_ms + 617u;
        uint32_t left = KOTH_BOT_ROAM_MS - clock % KOTH_BOT_ROAM_MS;
        float seconds = (float)(left < 500u ? 500u : left) / 1000.0f;
        w.in.speed_multiplier = 1.0f;
        float full = d2(decide(&w, 0, &c).destination, w.allies[0].pos);
        w.in.speed_multiplier = 0.7f;
        float slow = d2(decide(&w, 0, &c).destination, w.allies[0].pos);
        float reach = 2.0f * 0.7f * seconds * 1.001f;
        CHECK(slow <= reach * reach);
        CHECK(slow <= full * 1.001f);
        shorter += slow < full * 0.99f;
    }
    CHECK(shorter > 0);
}

static void test_clock_wrap(void) {
    world_t w;
    make(&w, 1, 1);
    w.allies[0].goal = CAP;
    w.allies[0].goal_since_ms = INT32_MAX - 100;
    w.enemies[0].pos = (koth_point_t){-30.0f, 2.0f};
    w.in.now_ms = INT32_MIN + 400;  // 501 ms later
    CHECK(decide(&w, 0, NULL).goal == CAP);
    w.in.now_ms = INT32_MIN + 1500;
    CHECK(decide(&w, 0, NULL).goal == DEF);
}

static koth_bot_config_t parse(const char *s) {
    uint16_t u[32];
    int n = 0;
    while (s[n] != 0) {
        u[n] = (uint16_t)s[n];
        n++;
    }
    return koth_bot_config_parse(u, n);
}

static bool is_default(koth_bot_config_t c) {
    return c.capture == 1.0f && c.defend == 1.0f && c.block == 1.0f && c.fight == 1.0f &&
           c.decision_interval_ms == 1500.0f;
}

static void test_pack_unpack(void) {
    koth_bot_packed_t v = {1, 2, 3, 4, 5};
    CHECK(koth_bot_pack(&v) == (1u | 2u << 7 | 3u << 14 | 4u << 21 | 5u << 28));
    koth_bot_packed_t back = koth_bot_unpack(koth_bot_pack(&v));
    CHECK(back.capture == 1 && back.defend == 2 && back.block == 3 && back.fight == 4 && back.step == 5);
    koth_bot_packed_t big = {500, -1, 100, 101, 99};
    back = koth_bot_unpack(koth_bot_pack(&big));
    CHECK(back.capture == 100 && back.defend == 0 && back.block == 100 && back.fight == 100 && back.step == 15);
    back = koth_bot_unpack(UINT32_MAX);
    CHECK(back.capture == 100 && back.defend == 100 && back.block == 100 && back.fight == 100 && back.step == 15);

    koth_bot_config_t c = koth_bot_config_unpack(0);
    CHECK(c.capture == 0.0f && c.fight == 0.0f && c.decision_interval_ms == 500.0f);  // a real 0
    c = koth_bot_config_unpack(100u | 25u << 7 | 15u << 28);
    CHECK(c.capture == 2.0f && c.defend == 0.5f && c.decision_interval_ms == 8000.0f);

    koth_bot_packed_t def = {50, 50, 50, 50, 2};
    char text[16];
    snprintf(text, sizeof text, "%u", koth_bot_pack(&def));
    CHECK(is_default(parse(text)));
    CHECK(is_default(koth_bot_config_parse(NULL, 0)));
    CHECK(is_default(parse("")));
    CHECK(is_default(parse("-1")));
    CHECK(is_default(parse("12a")));
    CHECK(is_default(parse("4294967296")));
    CHECK(is_default(parse("99999999999")));
    CHECK(parse("100").capture == 2.0f);
    CHECK(parse("4294967295").fight == 2.0f);
}

typedef struct {
    koth_bot_actor_t a[8];
    koth_bot_world_t w;
    koth_bot_team_t t;
} match_t;

// Four blue bots (ids 1..4) and four red humans (ids 101..104).
static void match(match_t *m) {
    memset(m, 0, sizeof *m);
    for (int i = 0; i < 8; i++) {
        bool blue = i < 4;
        m->a[i] = (koth_bot_actor_t){blue ? i + 1 : 101 + i - 4, blue ? KOTH_BLUE : KOTH_RED,
                                     {blue ? 0.0f : 30.0f, blue ? (float)i : 20.0f + (float)i},
                                     true, blue, blue, NULL};
    }
    m->w.actors = m->a;
    m->w.count = 8;
    m->w.zones[KOTH_BLUE] = (koth_bot_zone_t){{-30.0f, 0.0f}, 600, 0, false};
    m->w.zones[KOTH_RED] = (koth_bot_zone_t){{30.0f, 0.0f}, 600, 0, false};
    m->w.now_ms = 10000;
    m->w.remaining_ms = 150000;
    m->w.seed = 7;
    m->w.speed_multiplier = 0.7f;
    koth_bot_team_reset(&m->t);
}

static koth_bot_goal_t goal_of(const match_t *m, int32_t id) {
    const koth_bot_slot_t *s = koth_bot_team_find(&m->t, id);
    return s != NULL ? s->goal : KOTH_BOT_GOAL_NONE;
}

static void test_team_adapter(void) {
    match_t m;
    match(&m);
    CHECK(koth_bot_team_due(&m.t, 10000));
    koth_bot_team_step(&m.t, &m.w);
    CHECK(!koth_bot_team_due(&m.t, 10100));
    CHECK(koth_bot_team_due(&m.t, 10200));
    int cap = 0;
    for (int id = 1; id <= 4; id++) {
        const koth_bot_slot_t *s = koth_bot_team_find(&m.t, id);
        CHECK(s != NULL && s->adopted && s->changed && s->goal != KOTH_BOT_GOAL_NONE);
        cap += s != NULL && s->goal == CAP;
    }
    CHECK(cap == 1);
    CHECK(koth_bot_team_find(&m.t, 101) == NULL);  // humans are not decided

    koth_bot_goal_t first[4];
    for (int i = 0; i < 4; i++)
        first[i] = goal_of(&m, i + 1);
    m.w.now_ms += 200;
    koth_bot_team_step(&m.t, &m.w);
    for (int i = 0; i < 4; i++) {
        const koth_bot_slot_t *s = koth_bot_team_find(&m.t, i + 1);
        CHECK(s != NULL && s->goal == first[i] && !s->adopted && !s->changed && s->goal_since_ms == 10000);
    }

    // Death and loss of ownership drop the bot; regaining it adopts it again.
    m.a[0].alive = false;
    m.a[1].owned = false;
    m.w.now_ms += 200;
    koth_bot_team_step(&m.t, &m.w);
    CHECK(koth_bot_team_find(&m.t, 1) == NULL && koth_bot_team_find(&m.t, 2) == NULL);
    m.a[1].owned = true;
    m.w.now_ms += 200;
    koth_bot_team_step(&m.t, &m.w);
    CHECK(koth_bot_team_find(&m.t, 2) != NULL && koth_bot_team_find(&m.t, 2)->adopted);

    koth_bot_team_reset(&m.t);
    CHECK(koth_bot_team_find(&m.t, 2) == NULL && koth_bot_team_due(&m.t, 0));
    m.w.actors = NULL;
    koth_bot_team_step(&m.t, &m.w);
    CHECK(koth_bot_team_find(&m.t, 1) == NULL);
}

static void test_per_bot_config(void) {
    match_t m;
    match(&m);
    koth_bot_config_t blocker = koth_bot_config_unpack(100u << 14), capturer = koth_bot_config_unpack(100u);
    m.a[0].cfg = &blocker;
    m.a[1].cfg = &capturer;
    koth_bot_team_step(&m.t, &m.w);
    CHECK(goal_of(&m, 1) == BLK);
    CHECK(goal_of(&m, 2) == CAP);
    CHECK(goal_of(&m, 3) != KOTH_BOT_GOAL_NONE);
}

static void test_approach(void) {
    const koth_point_t at = {0.0f, 0.0f};
    CHECK(!koth_bot_approach(false, at, (koth_point_t){7.0f, 0.0f}));  // near enough for the native selection
    CHECK(koth_bot_approach(false, at, (koth_point_t){0.0f, 8.0f}));
    CHECK(koth_bot_approach(true, at, (koth_point_t){6.0f, 0.0f}));    // hysteresis: keeps walking
    CHECK(!koth_bot_approach(true, at, (koth_point_t){3.0f, 4.0f}));   // arrived at engage range
}

int main(void) {
    RUN(test_distribution_and_same_tick);
    RUN(test_determinism);
    RUN(test_humans);
    RUN(test_contested_own_zone);
    RUN(test_rival_contest_and_full_zones);
    RUN(test_ahead_behind);
    RUN(test_time_out_and_overtime);
    RUN(test_hysteresis);
    RUN(test_target_died);
    RUN(test_bad_config);
    RUN(test_zero_weights);
    RUN(test_dead_and_absent);
    RUN(test_zero_radius_and_bad_numbers);
    RUN(test_points_inside_zone);
    RUN(test_slow_multiplier);
    RUN(test_clock_wrap);
    RUN(test_pack_unpack);
    RUN(test_team_adapter);
    RUN(test_approach);
    RUN(test_per_bot_config);
    printf("koth_bots: %d tests, %d checks, %d failures\n", g_tests, g_checks, g_failures);
    return g_failures != 0;
}
