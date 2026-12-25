// Host tests for koth_core (simulated clock). Run: scripts/test-kfpatch-core.sh
#include "../koth_diag.h"
#include "../koth_core.h"

#include <math.h>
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

static const koth_point_t CENTRES[2] = {{-10.0f, 0.0f}, {10.0f, 0.0f}};

static const koth_presence_t NOBODY = {{false, false}, {false, false}};
static const koth_presence_t BLUE_CAP = {{true, false}, {false, false}};
static const koth_presence_t BOTH_CAP = {{true, true}, {false, false}};
static const koth_presence_t BLUE_CONTESTED = {{true, false}, {true, false}};

static koth_t make(void) {
    koth_t k;
    koth_config_t cfg = koth_config_default();
    koth_init(&k, &cfg, CENTRES);
    return k;
}

static int32_t add(int32_t a, int32_t b) {
    return (int32_t)((uint32_t)a + (uint32_t)b);
}

// Publishes if due and confirms; returns whether a write happened.
static bool pump(koth_t *k, int32_t now, koth_snapshot_t *out) {
    koth_snapshot_t s;
    if (!koth_publish_prepare(k, now, &s))
        return false;
    koth_publish_commit(k, &s);
    if (out != NULL)
        *out = s;
    return true;
}

static koth_view_t view(koth_t *k, int32_t now) {
    koth_view_t v;
    koth_view(k, now, &v);
    return v;
}

// Ticks every `step` ms from `from` for `duration` ms (from already ticked by the caller).
static int32_t run(koth_t *k, int32_t from, int32_t duration, int32_t step, const koth_presence_t *p) {
    int32_t now = from;
    for (int32_t t = 0; t < duration;) {
        int32_t d = duration - t < step ? duration - t : step;
        t += d;
        now = add(now, d);
        koth_tick(k, now, p, true);
    }
    return now;
}

static koth_t master_at(int32_t now, const koth_presence_t *p) {
    koth_t k = make();
    koth_takeover(&k, now);
    koth_tick(&k, now, p, true);
    pump(&k, now, NULL);
    return k;
}

static void test_fill_time_independent_of_tick_rate(void) {
    const int32_t steps[] = {16, 33, 250, 1000};
    for (int i = 0; i < 4; i++) {
        koth_t k = master_at(1000, &BLUE_CAP);
        int32_t now = 1000;
        while (k.ms[KOTH_BLUE] < 90000 && now < 200000) {
            now += steps[i];
            koth_tick(&k, now, &BLUE_CAP, true);
        }
        int32_t elapsed = now - 1000;
        CHECK(elapsed >= 90000 && elapsed < 90000 + steps[i]);
        CHECK(k.ms[KOTH_BLUE] == 90000);
        CHECK(k.ms[KOTH_RED] == 0);
    }
}

static void test_allies_do_not_stack(void) {
    koth_sample_t one[] = {{-10, 0, 0, true}};
    koth_sample_t two[] = {{-10, 0, 0, true}, {-9, 1, 0, true}};
    koth_presence_t p1, p2;
    koth_presence_compute(one, 1, CENTRES, 600, &p1);
    koth_presence_compute(two, 2, CENTRES, 600, &p2);
    koth_t a = master_at(0, &p1), b = master_at(0, &p2);
    run(&a, 0, 10000, 33, &p1);
    run(&b, 0, 10000, 33, &p2);
    CHECK(a.ms[0] == 10000);
    CHECK(b.ms[0] == a.ms[0]);
}

static void test_contested_stops_and_resumes(void) {
    koth_t k = master_at(0, &BLUE_CAP);
    int32_t now = run(&k, 0, 5000, 100, &BLUE_CAP);
    koth_tick(&k, now, &BLUE_CONTESTED, true);
    CHECK(view(&k, now).status[0] == KOTH_CONTESTED);
    now = run(&k, now, 8000, 100, &BLUE_CONTESTED);
    CHECK(k.ms[0] == 5000);
    koth_tick(&k, now, &BLUE_CAP, true);
    CHECK(view(&k, now).status[0] == KOTH_CAPTURING);
    run(&k, now, 3000, 100, &BLUE_CAP);
    CHECK(k.ms[0] == 8000);
}

static void test_lone_enemy_contests(void) {
    koth_sample_t enemy[] = {{-10, 0, 1, true}};
    koth_presence_t p;
    koth_presence_compute(enemy, 1, CENTRES, 600, &p);
    CHECK(!p.owner_inside[0] && p.enemy_inside[0]);
    CHECK(!p.owner_inside[1] && !p.enemy_inside[1]);
    koth_t k = master_at(0, &p);
    run(&k, 0, 3000, 100, &p);
    CHECK(k.ms[0] == 0 && k.ms[1] == 0);
    CHECK(view(&k, 3000).status[0] == KOTH_CONTESTED);
}

static void test_dead_and_foreign_ignored(void) {
    koth_sample_t s[] = {
        {-10, 0, 0, true}, {-10, 0, 1, false},            // living owner, dead enemy
        {10, 0, 1, false},                                // dead owner of red
        {10, 0, 2, true},  {10, 0, -1, true},             // other teams
        {NAN, 0, 0, true}, {10, INFINITY, 0, true},       // non-finite
        {-INFINITY, NAN, 1, true},
    };
    koth_presence_t p;
    koth_presence_compute(s, (int32_t)(sizeof s / sizeof s[0]), CENTRES, 600, &p);
    CHECK(p.owner_inside[0] && !p.enemy_inside[0]);
    CHECK(!p.owner_inside[1] && !p.enemy_inside[1]);
    koth_presence_compute(NULL, 4, CENTRES, 600, &p);
    CHECK(!p.owner_inside[0]);
}

static void test_radius_boundary(void) {
    const koth_point_t c[2] = {{0, 0}, {100, 0}};
    koth_presence_t p;
    koth_sample_t on_edge = {6.0f, 0.0f, 0, true};
    koth_presence_compute(&on_edge, 1, c, 600, &p);
    CHECK(p.owner_inside[0]);
    koth_sample_t on_edge_z = {0.0f, -6.0f, 0, true};
    koth_presence_compute(&on_edge_z, 1, c, 600, &p);
    CHECK(p.owner_inside[0]);
    koth_sample_t outside = {6.01f, 0.0f, 0, true};
    koth_presence_compute(&outside, 1, c, 600, &p);
    CHECK(!p.owner_inside[0]);
    koth_sample_t diagonal = {4.3f, 4.3f, 0, true};  // inside the square, outside the circle
    koth_presence_compute(&diagonal, 1, c, 600, &p);
    CHECK(!p.owner_inside[0]);
    // Height does not exist in the sample type: only x and z are inputs.
    CHECK(sizeof(koth_point_t) == 2 * sizeof(float));
}

static void test_zones_independent(void) {
    koth_t k = master_at(0, &BOTH_CAP);
    run(&k, 0, 4000, 100, &BOTH_CAP);
    CHECK(k.ms[0] == 4000 && k.ms[1] == 4000);
    koth_presence_t red_only = {{false, true}, {true, false}};  // blue contested, red capturing
    koth_tick(&k, 4000, &red_only, true);
    run(&k, 4000, 2000, 100, &red_only);
    CHECK(k.ms[0] == 4000 && k.ms[1] == 6000);
}

static uint32_t rnd(uint32_t *s) {
    *s ^= *s << 13;
    *s ^= *s >> 17;
    *s ^= *s << 5;
    return *s;
}

static void test_never_decreases_random(void) {
    uint32_t seed = 0x1234567u;
    koth_t m = master_at(0, &NOBODY), r = make();
    int32_t now = 0, prev[2] = {0, 0}, prev_shown[2] = {0, 0};
    bool monotonic = true, bounded = true;
    for (int i = 0; i < 100000; i++) {
        now = add(now, (int32_t)(rnd(&seed) % 700) - 100);
        uint32_t x = rnd(&seed);
        koth_presence_t p = {{(x & 1) != 0, (x & 2) != 0}, {(x & 28) == 0, (x & 224) == 0}};
        if (x % 997 == 0) {
            koth_step_down(&m);
            koth_takeover(&m, now);
        }
        koth_tick(&m, now, &p, (x >> 8) % 10 != 0);
        koth_snapshot_t s;
        if (pump(&m, now, &s) && x % 3 != 0)
            koth_on_snapshot(&r, &s);
        koth_view_t v = view(&r, now);
        for (int z = 0; z < 2; z++) {
            monotonic = monotonic && m.ms[z] >= prev[z] && v.shown_ms[z] >= prev_shown[z];
            bounded = bounded && m.ms[z] <= 90000 && v.shown_ms[z] <= 90000;
            prev[z] = m.ms[z];
            prev_shown[z] = v.shown_ms[z];
        }
    }
    CHECK(monotonic);
    CHECK(bounded);
    CHECK(prev[0] > 0 && prev[1] > 0);
}

static void test_clamp_complete(void) {
    koth_t k = master_at(0, &BLUE_CAP);
    run(&k, 0, 200000, 1000, &BLUE_CAP);
    koth_view_t v = view(&k, 200000);
    CHECK(v.ms[0] == 90000 && v.percent[0] == 100 && v.shown_percent[0] == 100);
    CHECK(v.status[0] == KOTH_COMPLETE);
    CHECK(koth_percent(89999, 90000) == 99);
    CHECK(koth_percent(899, 90000) == 0);
    CHECK(koth_percent(900, 90000) == 1);
    CHECK(koth_percent(2000000000, 90000) == 100);
    CHECK(koth_percent(-5, 90000) == 0);
    CHECK(koth_percent(5, 0) == 0);
}

static void test_pause(void) {
    koth_t k = make();
    koth_takeover(&k, 0);
    koth_tick(&k, 0, &BLUE_CAP, false);  // countdown
    koth_tick(&k, 1000, &BLUE_CAP, false);
    koth_tick(&k, 1500, &BLUE_CAP, true);  // nothing pending from the countdown
    CHECK(k.ms[0] == 0);
    koth_tick(&k, 2000, &BLUE_CAP, true);
    CHECK(k.ms[0] == 500);
    koth_tick(&k, 2400, &BLUE_CAP, false);
    CHECK(k.ms[0] == 500);
    CHECK(view(&k, 2400).status[0] == KOTH_IDLE);
    koth_tick(&k, 3000, &BLUE_CAP, true);
    CHECK(k.ms[0] == 500);
    koth_tick(&k, 3100, &BLUE_CAP, true);
    CHECK(k.ms[0] == 600);
}

static void test_clock_jumps(void) {
    koth_t k = master_at(100000, &BLUE_CAP);
    koth_tick(&k, 160000, &BLUE_CAP, true);
    CHECK(k.ms[0] == KOTH_MAX_STEP_MS);
    koth_tick(&k, 50000, &BLUE_CAP, true);  // backwards
    CHECK(k.ms[0] == 2000);
    koth_tick(&k, 50100, &BLUE_CAP, true);  // re-anchored, not frozen
    CHECK(k.ms[0] == 2100);
    koth_snapshot_t s;
    CHECK(pump(&k, 50100, &s) && s.ts == 50100);  // publish does not stall either
}

static void test_timestamp_wrap(void) {
    int32_t start = INT32_MAX - 1000;
    koth_t k = master_at(start, &BLUE_CAP);
    int32_t now = start;
    int writes = 0;
    koth_t r = make();
    for (int i = 0; i < 40; i++) {
        now = add(now, 100);
        koth_tick(&k, now, &BLUE_CAP, true);
        koth_snapshot_t s;
        if (pump(&k, now, &s)) {
            writes++;
            CHECK(koth_on_snapshot(&r, &s) == KOTH_RX_ACCEPTED);
        }
    }
    CHECK(now < 0);
    CHECK(k.ms[0] == 4000);
    CHECK(writes == 8);
    CHECK(view(&r, add(now, 300)).shown_ms[0] == 4300);
}

static void test_seq_wrap(void) {
    koth_t r = make();
    koth_snapshot_t s = {INT32_MAX, 0, 1000, 10, 0};
    CHECK(koth_on_snapshot(&r, &s) == KOTH_RX_ACCEPTED);
    s.seq = INT32_MIN;
    s.blue_ms = 20;
    CHECK(koth_on_snapshot(&r, &s) == KOTH_RX_ACCEPTED);
    s.seq = INT32_MAX;
    CHECK(koth_on_snapshot(&r, &s) == KOTH_RX_IGNORED);
    koth_takeover(&r, 1000);
    koth_snapshot_t out;
    CHECK(pump(&r, 1000, &out) && out.seq == INT32_MIN + 1);
}

static void test_stale_duplicate_resync(void) {
    koth_t r = make();
    CHECK(!view(&r, 0).valid);
    koth_snapshot_t s = {10, KOTH_ST_OWNER(0), 5000, 3000, 100};
    CHECK(koth_on_snapshot(&r, &s) == KOTH_RX_ACCEPTED);
    CHECK(view(&r, 5000).valid && view(&r, 5000).seq == 10);
    CHECK(koth_on_snapshot(&r, &s) == KOTH_RX_IGNORED);
    koth_snapshot_t stale = {9, 0, 5000, 0, 0};
    CHECK(koth_on_snapshot(&r, &stale) == KOTH_RX_IGNORED);
    stale.ts = 8000;  // exactly 3000 newer
    CHECK(koth_on_snapshot(&r, &stale) == KOTH_RX_IGNORED);
    koth_snapshot_t equal = {10, 0, 60000, 0, 0};
    CHECK(koth_on_snapshot(&r, &equal) == KOTH_RX_IGNORED);
    CHECK(view(&r, 5000).ms[0] == 3000);
    koth_snapshot_t resync = {4, 0, 8001, 1000, 50};
    CHECK(koth_on_snapshot(&r, &resync) == KOTH_RX_RESYNC);
    koth_view_t v = view(&r, 8001);
    CHECK(v.ms[0] == 1000 && v.shown_ms[0] == 1000 && v.seq == 4);
    koth_reset(&r);
    CHECK(!view(&r, 0).valid && view(&r, 0).shown_ms[0] == 0);
    CHECK(koth_on_snapshot(&r, &stale) == KOTH_RX_ACCEPTED);
}

static void test_snapshot_validation(void) {
    koth_t r = make();
    koth_snapshot_t s = {1, (int32_t)0xFFFFFFFFu, 0, -50, 2000000000};
    koth_on_snapshot(&r, &s);
    koth_view_t v = view(&r, 0);
    CHECK(v.ms[0] == 0 && v.ms[1] == 90000);
    CHECK(v.phase == KOTH_PHASE_DONE && v.winner == KOTH_WIN_DRAW);
}

static void test_display_extrapolation(void) {
    koth_t r = make();
    koth_snapshot_t s = {1, KOTH_ST_OWNER(0) | KOTH_ST_OWNER(1) | KOTH_ST_ENEMY(1), 1000, 5000, 5000};
    koth_on_snapshot(&r, &s);
    koth_view_t v = view(&r, 1400);
    CHECK(v.shown_ms[0] == 5400 && v.shown_ms[1] == 5000);
    CHECK(v.ms[0] == 5000);  // never fed back
    CHECK(view(&r, 60000).shown_ms[0] == 7000);
    CHECK(view(&r, 1100).shown_ms[0] == 7000);  // never goes down
    s.seq = 2;
    s.ts = 2000;
    s.blue_ms = 6000;
    koth_on_snapshot(&r, &s);
    CHECK(view(&r, 2000).shown_ms[0] == 7000 && view(&r, 2000).ms[0] == 6000);
    koth_takeover(&r, 2000);
    CHECK(r.ms[0] == 6000);  // takeover ignores the display value
    koth_t end = make();
    koth_snapshot_t near = {1, KOTH_ST_OWNER(0), 0, 89900, 0};
    koth_on_snapshot(&end, &near);
    CHECK(view(&end, 1000).shown_ms[0] == 90000);
}

static void test_takeover_no_loss_no_double(void) {
    koth_t a = master_at(0, &BLUE_CAP), b = make();
    int32_t now = 0;
    koth_snapshot_t s = {0};
    for (int i = 0; i < 50; i++) {
        now += 100;
        koth_tick(&a, now, &BLUE_CAP, true);
        if (pump(&a, now, &s))
            koth_on_snapshot(&b, &s);
    }
    CHECK(s.ts == 5000 && s.blue_ms == 5000);
    now = 6200;
    koth_takeover(&b, now);
    CHECK(b.ms[0] == 6200);
    koth_takeover(&b, now);
    koth_takeover(&b, now + 500);
    CHECK(b.ms[0] == 6200);
    koth_step_down(&b);  // unconfirmed, then master again
    koth_takeover(&b, now);
    CHECK(b.ms[0] == 6200);
    koth_snapshot_t first;
    CHECK(pump(&b, now, &first) && first.seq == s.seq + 1 && first.blue_ms == 6200);
    koth_step_down(&b);
    koth_takeover(&b, now);
    CHECK(b.ms[0] == 6200);
    koth_tick(&b, now, &BLUE_CAP, true);
    koth_tick(&b, now + 800, &BLUE_CAP, true);
    CHECK(b.ms[0] == 7000);
}

static void test_takeover_gap_rules(void) {
    const uint32_t states[] = {0, KOTH_ST_ENEMY(0), KOTH_ST_OWNER(0) | KOTH_ST_ENEMY(0),
                               KOTH_ST_OWNER(0) | (KOTH_PHASE_DONE << KOTH_ST_PHASE_SHIFT)};
    for (int i = 0; i < 4; i++) {
        koth_t k = make();
        koth_snapshot_t s = {1, (int32_t)states[i], 1000, 5000, 0};
        koth_on_snapshot(&k, &s);
        koth_takeover(&k, 2000);
        CHECK(k.ms[0] == 5000);
    }
    koth_t k = make();
    koth_snapshot_t s = {1, KOTH_ST_OWNER(0), 1000, 5000, 0};
    koth_on_snapshot(&k, &s);
    koth_takeover(&k, 50000);
    CHECK(k.ms[0] == 7000);
}

static void test_master_a_b_a(void) {
    koth_t a = master_at(0, &BLUE_CAP), b = make();
    koth_snapshot_t s;
    koth_tick(&a, 1000, &BLUE_CAP, true);
    CHECK(pump(&a, 1000, &s));
    koth_on_snapshot(&b, &s);
    koth_step_down(&a);
    koth_takeover(&b, 1200);
    koth_tick(&b, 1200, &BLUE_CAP, true);
    CHECK(pump(&b, 1200, &s));
    CHECK(koth_on_snapshot(&a, &s) == KOTH_RX_ACCEPTED);
    koth_tick(&b, 3200, &BLUE_CAP, true);
    CHECK(pump(&b, 3200, &s));
    CHECK(koth_on_snapshot(&a, &s) == KOTH_RX_ACCEPTED);
    koth_step_down(&b);
    koth_takeover(&a, 3300);
    CHECK(a.ms[0] == 3300);
    koth_snapshot_t back;
    CHECK(pump(&a, 3300, &back) && back.seq == s.seq + 1);
    CHECK(koth_on_snapshot(&b, &back) == KOTH_RX_ACCEPTED);
}

// A disconnected master keeps advancing its local copy, then returns as a reader.
static void test_ex_master_resync(void) {
    koth_t a = master_at(0, &BLUE_CAP), b = make();
    koth_snapshot_t shared = a.room, s;
    koth_on_snapshot(&b, &shared);
    for (int32_t t = 500; t <= 5000; t += 500) {
        koth_tick(&a, t, &BLUE_CAP, true);
        pump(&a, t, NULL);  // never reaches the room
    }
    koth_step_down(&a);
    koth_takeover(&b, 5000);
    CHECK(pump(&b, 5000, &s));
    CHECK(koth_on_snapshot(&a, &s) == KOTH_RX_IGNORED);
    koth_tick(&b, 9000, &NOBODY, true);
    CHECK(pump(&b, 9000, &s));
    CHECK(koth_on_snapshot(&a, &s) == KOTH_RX_RESYNC);
    CHECK(view(&a, 9000).ms[0] == s.blue_ms);
}

static void test_master_repairs_overwrite(void) {
    koth_t k = master_at(0, &NOBODY);
    koth_snapshot_t first = k.room, s;
    koth_tick(&k, 1000, &BLUE_CAP, true);
    CHECK(pump(&k, 1000, &s));
    CHECK(koth_on_snapshot(&k, &s) == KOTH_RX_IGNORED);  // own echo
    koth_tick(&k, 1000, &NOBODY, true);
    CHECK(pump(&k, 1000, &s));
    CHECK(!pump(&k, 2000, NULL));  // idle
    CHECK(koth_on_snapshot(&k, &first) == KOTH_RX_REPAIR);
    koth_snapshot_t repaired;
    CHECK(pump(&k, 2000, &repaired) && repaired.seq == s.seq + 1 && repaired.blue_ms == s.blue_ms);
    CHECK(!pump(&k, 2600, NULL));
    // A foreign write with a higher seq: overtake it, and lose no progress.
    koth_snapshot_t foreign = {repaired.seq + 5, 0, 2600, 4000, 0};
    CHECK(koth_on_snapshot(&k, &foreign) == KOTH_RX_REPAIR);
    koth_snapshot_t next;
    CHECK(pump(&k, 3200, &next) && next.seq == foreign.seq + 1 && next.blue_ms == 4000);
}

static void test_publish_cadence(void) {
    koth_t k = make();
    koth_snapshot_t s;
    CHECK(!pump(&k, 0, NULL));  // not master
    koth_takeover(&k, 0);
    koth_tick(&k, 0, &NOBODY, true);
    CHECK(pump(&k, 0, &s) && s.seq == 1 && s.ts == 0);  // first start
    for (int32_t t = 100; t <= 3000; t += 100) {
        koth_tick(&k, t, &NOBODY, true);
        CHECK(!pump(&k, t, NULL));  // idle and unchanged
    }
    koth_tick(&k, 3000, &BLUE_CAP, true);
    CHECK(pump(&k, 3000, &s) && s.seq == 2);  // state change
    int writes = 0;
    for (int32_t t = 3100; t <= 5000; t += 100) {
        koth_tick(&k, t, &BLUE_CAP, true);
        if (pump(&k, t, &s)) {
            writes++;
            CHECK((t - 3000) % 500 == 0 && s.ts == t);
        }
    }
    CHECK(writes == 4 && s.seq == 6);
    koth_tick(&k, 5100, &BLUE_CONTESTED, true);
    CHECK(pump(&k, 5100, &s) && s.seq == 7 && s.blue_ms == 2100);
}

static void test_publish_on_complete(void) {
    koth_t k = make();
    koth_snapshot_t seed = {1, KOTH_ST_OWNER(0), 0, 89900, 0}, s;
    koth_on_snapshot(&k, &seed);
    koth_takeover(&k, 0);
    koth_tick(&k, 0, &BLUE_CAP, true);
    CHECK(pump(&k, 0, &s));
    koth_tick(&k, 100, &BLUE_CAP, true);
    CHECK(pump(&k, 100, &s) && s.blue_ms == 90000);
    koth_tick(&k, 1000, &BLUE_CAP, true);
    CHECK(!pump(&k, 1000, NULL));
}

static void test_unconfirmed_write(void) {
    koth_t k = make();
    koth_takeover(&k, 0);
    koth_tick(&k, 0, &BLUE_CAP, true);
    koth_snapshot_t a, b;
    CHECK(koth_publish_prepare(&k, 0, &a));
    CHECK(!view(&k, 0).seq);
    CHECK(koth_publish_prepare(&k, 16, &b));
    CHECK(b.seq == a.seq && b.ts == 16);
    koth_publish_commit(&k, &b);
    CHECK(view(&k, 16).seq == 1);
    koth_publish_commit(&k, &a);  // late confirmation of the same seq changes nothing
    CHECK(k.room.ts == 16);
    CHECK(!koth_publish_prepare(&k, 32, &b));
}

static void test_phase_winner_preserved(void) {
    koth_t k = master_at(0, &BLUE_CAP);
    koth_snapshot_t s;
    CHECK(koth_set_phase(&k, KOTH_PHASE_OVERTIME, KOTH_WIN_NONE));
    CHECK(pump(&k, 0, &s));
    run(&k, 0, 1000, 100, &BLUE_CAP);
    CHECK(k.ms[0] == 1000);
    CHECK(view(&k, 1000).phase == KOTH_PHASE_OVERTIME);
    koth_t r = make();
    CHECK(!koth_set_phase(&r, KOTH_PHASE_DONE, KOTH_WIN_BLUE));
    CHECK(!koth_set_phase(&k, (koth_phase_t)3, KOTH_WIN_BLUE));
    CHECK(koth_set_phase(&k, KOTH_PHASE_DONE, KOTH_WIN_RED));
    CHECK(pump(&k, 1000, &s));
    run(&k, 1000, 3000, 100, &BLUE_CAP);
    CHECK(k.ms[0] == 1000);  // frozen
    koth_on_snapshot(&r, &s);
    CHECK(view(&r, 2500).shown_ms[0] == 1000);
    koth_takeover(&r, 2500);
    koth_tick(&r, 2500, &NOBODY, true);
    koth_view_t v = view(&r, 2500);
    CHECK(v.phase == KOTH_PHASE_DONE && v.winner == KOTH_WIN_RED);
}

static int32_t parse_key(koth_key_t key, const char *ascii) {
    uint16_t buf[64];
    int32_t n = 0;
    for (; ascii != NULL && ascii[n] != '\0' && n < 64; n++)
        buf[n] = (uint16_t)(unsigned char)ascii[n];
    koth_config_t cfg = {-7, -7, -7, -7, -7};
    koth_config_parse(&cfg, key, ascii ? buf : NULL, n);
    const int32_t values[] = {cfg.capture_ms, cfg.radius_cm, cfg.speed_permille, cfg.lead_percent,
                              cfg.overtime_max_ms};
    return values[key];
}

static void test_config(void) {
    koth_config_t d = koth_config_default();
    CHECK(d.capture_ms == 90000 && d.radius_cm == 600 && d.speed_permille == 700);
    CHECK(d.lead_percent == 1 && d.overtime_max_ms == 60000);

    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, "120000") == 120000);
    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, " \t+45000\r\n") == 45000);
    const char *bad[] = {NULL, "", "   ", "abc", "12a", "1 2", "1.5", "+", "-", "--1", "+-1", "0x10",
                         "99999999999999999999999x"};
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++)
        CHECK(parse_key(KOTH_KEY_CAPTURE_MS, bad[i]) == 90000);
    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, "-1") == 10000);
    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, "99999999999999999999999999") == 150000);
    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, "-99999999999999999999999999") == 10000);
    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, "18446744073709551617") == 150000);
    CHECK(parse_key(KOTH_KEY_CAPTURE_MS, "000000000000000000000000050000") == 50000);
    CHECK(parse_key(KOTH_KEY_RADIUS_CM, "1") == 300 && parse_key(KOTH_KEY_RADIUS_CM, "9999") == 1500);
    CHECK(parse_key(KOTH_KEY_SPEED_PERMILLE, "0") == 300 && parse_key(KOTH_KEY_SPEED_PERMILLE, "2000") == 1000);
    CHECK(parse_key(KOTH_KEY_LEAD_PERCENT, "0") == 1 && parse_key(KOTH_KEY_LEAD_PERCENT, "11") == 10);
    CHECK(parse_key(KOTH_KEY_OVERTIME_MAX_MS, "0") == 0);
    CHECK(parse_key(KOTH_KEY_OVERTIME_MAX_MS, "180000") == 120000);
    CHECK(parse_key(KOTH_KEY_OVERTIME_MAX_MS, "junk") == 60000);

    const uint16_t wide[] = {'1', 0x0660};
    CHECK(koth_parse_int(wide, 2, 5, 0, 100) == 5);
    const uint16_t nul[] = {'1', 0};
    CHECK(koth_parse_int(nul, 2, 5, 0, 100) == 5);
    CHECK(koth_parse_int(nul, 1, 5, 0, 100) == 1);  // length bounds the read
    CHECK(koth_parse_int(nul, -1, 5, 0, 100) == 5);

    koth_config_t wild = {0, 99999, -1, 50, -1};
    koth_t k;
    koth_init(&k, &wild, CENTRES);
    CHECK(k.cfg.capture_ms == 10000 && k.cfg.radius_cm == 1500 && k.cfg.speed_permille == 300);
    CHECK(k.cfg.lead_percent == 10 && k.cfg.overtime_max_ms == 0);
    koth_view_t v = view(&k, 0);
    CHECK(!v.valid && v.cfg.radius_cm == 1500 && v.centre[1].x == 10.0f && v.status[0] == KOTH_IDLE);
}

static void test_zone_helper(void) {
    const koth_point_t c[KOTH_TEAMS] = {{-10.0f, 0.0f}, {10.0f, 2.0f}};
    CHECK(koth_zone_contains(&c[0], 600, -10.0f, 0.0f));
    CHECK(koth_zone_contains(&c[0], 600, -4.0f, 0.0f));    // exactly on the boundary
    CHECK(!koth_zone_contains(&c[0], 600, -3.99f, 0.0f));
    CHECK(koth_zone_contains(&c[1], 600, 10.0f, -4.0f));   // boundary along z
    CHECK(!koth_zone_contains(&c[1], 600, 10.0f, -4.01f));
    CHECK(!koth_zone_contains(&c[0], -1, -10.0f, 0.0f));
    CHECK(!koth_zone_contains(&c[0], 600, NAN, 0.0f) && !koth_zone_contains(&c[0], 600, -10.0f, INFINITY));
    CHECK(koth_in_any_zone(c, 600, -10.0f, 0.0f) && koth_in_any_zone(c, 600, 10.0f, 2.0f));
    CHECK(!koth_in_any_zone(c, 600, 0.0f, 0.0f));
}

static void test_speed_factor(void) {
    CHECK(koth_speed_factor(300) == 0.3f);
    CHECK(koth_speed_factor(700) == 0.7f);
    CHECK(koth_speed_factor(1000) == 1.0f);
}

static void test_halo_scale(void) {
    CHECK(KOTH_HALO_R0_CM == 330);
    CHECK(fabsf(koth_halo_scale(300) - 0.909091f) < 1e-5f);
    CHECK(fabsf(koth_halo_scale(600) - 1.818182f) < 1e-5f);
    CHECK(fabsf(koth_halo_scale(1500) - 4.545455f) < 1e-5f);
}

static void test_halo_match(void) {
    const koth_vec3_t c[KOTH_TEAMS] = {{-10.0f, 1.0f, 0.0f}, {10.0f, 1.0f, 2.0f}};
    const koth_vec3_t both[] = {{0.0f, 0.0f, 0.0f}, c[1], c[0]};
    koth_halo_match_t m;
    CHECK(!koth_halo_match(both, 0, c, false, &m) && m.matches[0] == 0 && m.matches[1] == 0 && m.pick[0] == -1);
    CHECK(!koth_halo_match(both, 2, c, false, &m) && m.matches[0] == 0 && m.matches[1] == 1);  // one match only
    CHECK(koth_halo_match(both, 3, c, false, &m) && m.pick[0] == 2 && m.pick[1] == 1);        // one per team
    const koth_vec3_t three[] = {c[0], c[1], c[0]};
    CHECK(!koth_halo_match(three, 3, c, false, &m) && m.matches[0] == 2 && m.matches[1] == 1);
    CHECK(!koth_halo_match(both, 3, c, true, &m));  // overflow: nothing is changed
    const koth_vec3_t high[] = {c[1], {-10.0f, 1.5f, 0.0f}};
    CHECK(!koth_halo_match(high, 2, c, false, &m) && m.matches[0] == 0);  // height counts
}

static void test_override_lines(void) {
    koth_override_t o = {0};
    CHECK(koth_override_line(&o, "force=1.5,1,1.5") && o.has_force && o.force[0] == 1.5f && o.force[1] == 1.0f);
    CHECK(koth_override_line(&o, "centre=1.5,-2") && o.centres == 1 && o.centre[0].z == -2.0f);
    CHECK(koth_override_line(&o, "centre=1,2,3,4") && o.centres == 2 && o.centre[1].x == 3.0f);
    CHECK(koth_override_line(&o, "permille=300") && o.has_permille && o.permille == 300);
    CHECK(!koth_override_line(&o, "force=1,2") && !koth_override_line(&o, "centre=1,2,3") && o.centres == 2);
    CHECK(!koth_override_line(&o, "permille=0") && !koth_override_line(&o, "permille=2000") && o.permille == 300);
    CHECK(!koth_override_line(&o, "centre=nan,0") && !koth_override_line(&o, "radius=3"));
}

static void test_rule_ids(void) {
    CHECK(!koth_is_koth(0) && !koth_is_koth(2) && !koth_is_koth(8) && !koth_is_koth(11));
    CHECK(koth_is_koth(9) && koth_is_koth(10));
}

int main(void) {
    RUN(test_fill_time_independent_of_tick_rate);
    RUN(test_allies_do_not_stack);
    RUN(test_contested_stops_and_resumes);
    RUN(test_lone_enemy_contests);
    RUN(test_dead_and_foreign_ignored);
    RUN(test_radius_boundary);
    RUN(test_zones_independent);
    RUN(test_never_decreases_random);
    RUN(test_clamp_complete);
    RUN(test_pause);
    RUN(test_clock_jumps);
    RUN(test_timestamp_wrap);
    RUN(test_seq_wrap);
    RUN(test_stale_duplicate_resync);
    RUN(test_snapshot_validation);
    RUN(test_display_extrapolation);
    RUN(test_takeover_no_loss_no_double);
    RUN(test_takeover_gap_rules);
    RUN(test_master_a_b_a);
    RUN(test_ex_master_resync);
    RUN(test_master_repairs_overwrite);
    RUN(test_publish_cadence);
    RUN(test_publish_on_complete);
    RUN(test_unconfirmed_write);
    RUN(test_phase_winner_preserved);
    RUN(test_config);
    RUN(test_zone_helper);
    RUN(test_speed_factor);
    RUN(test_halo_scale);
    RUN(test_halo_match);
    RUN(test_override_lines);
    RUN(test_rule_ids);
    printf("koth_core: %d tests, %d checks, %d failures\n", g_tests, g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
