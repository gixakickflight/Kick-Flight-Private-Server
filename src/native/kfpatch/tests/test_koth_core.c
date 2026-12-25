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
    CHECK(k.ms[0] == 0);  // a stall was not observed
    koth_tick(&k, 160000 + KOTH_MAX_OBSERVE_MS, &BLUE_CAP, true);
    CHECK(k.ms[0] == 1000);
    koth_tick(&k, 161001 + KOTH_MAX_OBSERVE_MS, &BLUE_CAP, true);  // 1 ms too long
    CHECK(k.ms[0] == 1000);
    koth_tick(&k, 50000, &BLUE_CAP, true);  // backwards
    CHECK(k.ms[0] == 1000);
    koth_tick(&k, 50100, &BLUE_CAP, true);  // re-anchored, not frozen
    CHECK(k.ms[0] == 1100);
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
    koth_tick(&b, 0, &BLUE_CAP, true);
    for (int i = 0; i < 50; i++) {
        now += 100;
        koth_tick(&a, now, &BLUE_CAP, true);
        koth_tick(&b, now, &BLUE_CAP, true);
        if (pump(&a, now, &s))
            koth_on_snapshot(&b, &s);
    }
    CHECK(s.ts == 5000 && s.blue_ms == 5000);
    while (now < 6200) {  // the master is gone: b keeps observing
        now += 100;
        koth_tick(&b, now, &BLUE_CAP, true);
    }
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

// A client with no observation invents nothing, whatever the room occupancy or the gap.
static void test_takeover_without_observation(void) {
    const uint32_t states[] = {0, KOTH_ST_ENEMY(0), KOTH_ST_OWNER(0),
                               KOTH_ST_OWNER(0) | (KOTH_PHASE_DONE << KOTH_ST_PHASE_SHIFT)};
    for (int i = 0; i < 4; i++) {
        koth_t k = make();
        koth_snapshot_t s = {1, (int32_t)states[i], 1000, 5000, 0};
        koth_on_snapshot(&k, &s);
        koth_takeover(&k, 50000);
        koth_tick(&k, 50000, &BLUE_CAP, true);
        CHECK(k.ms[0] == 5000);
    }
}

static void test_master_a_b_a(void) {
    koth_t a = master_at(0, &BLUE_CAP), b = make();
    koth_snapshot_t s;
    koth_tick(&b, 0, &BLUE_CAP, true);
    koth_tick(&b, 1000, &BLUE_CAP, true);
    koth_tick(&a, 1000, &BLUE_CAP, true);
    CHECK(pump(&a, 1000, &s));
    koth_on_snapshot(&b, &s);
    koth_step_down(&a);
    koth_takeover(&b, 1200);
    koth_tick(&b, 1200, &BLUE_CAP, true);
    CHECK(pump(&b, 1200, &s));
    CHECK(koth_on_snapshot(&a, &s) == KOTH_RX_ACCEPTED);
    run(&b, 1200, 1000, 100, &BLUE_CAP);
    run(&b, 2200, 1000, 100, &BLUE_CAP);
    CHECK(pump(&b, 3200, &s));
    CHECK(koth_on_snapshot(&a, &s) == KOTH_RX_ACCEPTED);
    koth_tick(&a, 3300, &BLUE_CAP, true);  // a new observation: only the room value
    koth_step_down(&b);
    koth_takeover(&a, 3300);
    CHECK(a.ms[0] == 3200);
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
        CHECK(pump(&k, t, NULL) == (t == KOTH_HEARTBEAT_MS));  // idle and unchanged: heartbeat only
    }
    koth_tick(&k, 3000, &BLUE_CAP, true);
    CHECK(pump(&k, 3000, &s) && s.seq == 3);  // state change
    int writes = 0;
    for (int32_t t = 3100; t <= 5000; t += 100) {
        koth_tick(&k, t, &BLUE_CAP, true);
        if (pump(&k, t, &s)) {
            writes++;
            CHECK((t - 3000) % 500 == 0 && s.ts == t);
        }
    }
    CHECK(writes == 4 && s.seq == 7);
    koth_tick(&k, 5100, &BLUE_CONTESTED, true);
    CHECK(pump(&k, 5100, &s) && s.seq == 8 && s.blue_ms == 2100);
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
    CHECK(parse_key(KOTH_KEY_RADIUS_CM, "1") == 500 && parse_key(KOTH_KEY_RADIUS_CM, "9999") == 1000);
    CHECK(parse_key(KOTH_KEY_RADIUS_CM, "499") == 500 && parse_key(KOTH_KEY_RADIUS_CM, "500") == 500);
    CHECK(parse_key(KOTH_KEY_RADIUS_CM, "600") == 600 && parse_key(KOTH_KEY_RADIUS_CM, "1000") == 1000);
    CHECK(parse_key(KOTH_KEY_RADIUS_CM, "1001") == 1000 && parse_key(KOTH_KEY_RADIUS_CM, "1500") == 1000);  // old max
    CHECK(parse_key(KOTH_KEY_RADIUS_CM, NULL) == 600 && parse_key(KOTH_KEY_RADIUS_CM, "-=") == 600);  // missing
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
    CHECK(k.cfg.capture_ms == 10000 && k.cfg.radius_cm == 1000 && k.cfg.speed_permille == 300);
    CHECK(k.cfg.lead_percent == 10 && k.cfg.overtime_max_ms == 0);
    koth_view_t v = view(&k, 0);
    const int32_t stored[][2] = {{499, 500}, {500, 500}, {600, 600}, {1000, 1000}, {1001, 1000}, {300, 500}};
    for (size_t i = 0; i < sizeof stored / sizeof stored[0]; i++) {  // the room copy goes through the same clamp
        koth_config_t room = koth_config_default();
        room.radius_cm = stored[i][0];
        koth_config_clamp(&room);
        CHECK(room.radius_cm == stored[i][1]);
    }
    CHECK(!v.valid && v.cfg.radius_cm == 1000 && v.centre[1].x == 10.0f && v.status[0] == KOTH_IDLE);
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
    CHECK(KOTH_HALO_R0_CM == 333);
    CHECK(fabsf(koth_halo_scale(500) - 1.501502f) < 1e-5f);
    CHECK(fabsf(koth_halo_scale(600) - 1.801802f) < 1e-5f);
    CHECK(fabsf(koth_halo_scale(1000) - 3.003003f) < 1e-5f);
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

// ---- phase 4: end rules ----

static const koth_presence_t RED_CAP = {{false, true}, {false, false}};

static koth_config_t config(int32_t capture, int32_t lead, int32_t overtime) {
    koth_config_t c = koth_config_default();
    c.capture_ms = capture;
    c.lead_percent = lead;
    c.overtime_max_ms = overtime;
    return c;
}

static void step_at(koth_t *k, int32_t ts, int32_t elapsed, const koth_presence_t *p) {
    const koth_input_t in = {ts, elapsed, true, true, p};
    koth_step(k, &in);
}

static void decides(int32_t capture, int32_t lead, int32_t overtime, koth_phase_t from, int32_t a, int32_t b,
                    int32_t elapsed, koth_phase_t phase, koth_winner_t winner, int line) {
    koth_config_t c = config(capture, lead, overtime);
    koth_decision_t d = koth_decide(&c, from, a, b, elapsed);
    g_checks++;
    if (d.phase != phase || d.winner != winner) {
        g_failures++;
        printf("FAIL decides:%d got phase=%d winner=%d\n", line, d.phase, d.winner);
    }
}
#define DECIDES(...) decides(__VA_ARGS__, __LINE__)

#define NO KOTH_PHASE_NORMAL
#define OT KOTH_PHASE_OVERTIME
#define DN KOTH_PHASE_DONE

static void test_decide_table(void) {
    DECIDES(90000, 1, 60000, NO, 90000, 0, 1000, DN, KOTH_WIN_BLUE);
    DECIDES(90000, 1, 60000, NO, 89999, 90000, 1000, DN, KOTH_WIN_RED);
    DECIDES(90000, 1, 60000, NO, 90000, 90000, 1000, DN, KOTH_WIN_DRAW);
    DECIDES(90000, 1, 60000, OT, 90000, 90000, 200000, DN, KOTH_WIN_DRAW);
    DECIDES(90000, 1, 60000, NO, 900, 0, 179999, NO, KOTH_WIN_NONE);
    DECIDES(90000, 1, 60000, NO, 900, 899, 180000, DN, KOTH_WIN_BLUE);  // pct 1 vs 0, 1 ms apart
    DECIDES(90000, 1, 60000, NO, 899, 900, 180000, DN, KOTH_WIN_RED);
    DECIDES(90000, 1, 60000, NO, 899, 0, 180000, OT, KOTH_WIN_NONE);  // both 0 %, different ms
    DECIDES(90000, 1, 60000, NO, 1799, 900, 180000, OT, KOTH_WIN_NONE);  // both 1 %, 899 apart
    DECIDES(90000, 1, 60000, OT, 1899, 1000, 190000, OT, KOTH_WIN_NONE);  // lead 899
    DECIDES(90000, 1, 60000, OT, 1900, 1000, 190000, DN, KOTH_WIN_BLUE);  // lead 900
    DECIDES(90000, 1, 60000, OT, 1000, 1900, 190000, DN, KOTH_WIN_RED);
    DECIDES(90000, 10, 60000, OT, 9999, 1000, 190000, OT, KOTH_WIN_NONE);
    DECIDES(90000, 10, 60000, OT, 10000, 1000, 190000, DN, KOTH_WIN_BLUE);
    DECIDES(10050, 1, 60000, OT, 100, 0, 190000, OT, KOTH_WIN_NONE);  // threshold 100.5 ms
    DECIDES(10050, 1, 60000, OT, 101, 0, 190000, DN, KOTH_WIN_BLUE);
    DECIDES(100003, 3, 60000, OT, 0, 3000, 190000, OT, KOTH_WIN_NONE);
    DECIDES(100003, 3, 60000, OT, 0, 3001, 190000, DN, KOTH_WIN_RED);
    DECIDES(90000, 1, 60000, OT, 1500, 1000, 239999, OT, KOTH_WIN_NONE);
    DECIDES(90000, 1, 60000, OT, 1500, 1000, 240000, DN, KOTH_WIN_DRAW);  // small lead: still a draw
    DECIDES(90000, 1, 60000, OT, 1500, 1000, 240001, DN, KOTH_WIN_DRAW);
    DECIDES(90000, 1, 60000, OT, 1900, 1000, 240000, DN, KOTH_WIN_BLUE);  // lead before the limit
    DECIDES(90000, 1, 0, NO, 500, 400, 180000, DN, KOTH_WIN_DRAW);        // no overtime
    DECIDES(90000, 1, 60000, NO, 500, 400, 240000, DN, KOTH_WIN_DRAW);    // never saw either boundary
    DECIDES(90000, 1, 60000, NO, 90000, 0, KOTH_NO_ELAPSED, NO, KOTH_WIN_NONE);
    DECIDES(90000, 1, 60000, DN, 90000, 0, 190000, DN, KOTH_WIN_NONE);  // nothing to change
}

static void test_decide_no_overflow(void) {
    koth_config_t c = {INT32_MAX, 600, 700, 10, INT32_MAX};
    koth_decision_t d = koth_decide(&c, OT, INT32_MAX - 1, 0, INT32_MAX);
    CHECK(d.phase == DN && d.winner == KOTH_WIN_BLUE);
    d = koth_decide(&c, OT, INT32_MAX - 1, INT32_MAX - 2, INT32_MAX);
    CHECK(d.phase == OT);  // the limit is past int32
    d = koth_decide(&c, NO, INT32_MAX - 1, INT32_MAX - 2, INT32_MAX);
    CHECK(d.phase == OT);
    CHECK(koth_percent(INT32_MAX - 1, INT32_MAX) == 99);
}

// One authority with chosen values at server time `ts` and elapsed `elapsed`, both zones as given.
static koth_t seeded(koth_config_t c, int32_t ts, int32_t elapsed, int32_t blue, int32_t red, koth_phase_t phase,
                     const koth_presence_t *p) {
    koth_t k;
    koth_init(&k, &c, CENTRES);
    koth_snapshot_t s = {1, (int32_t)((uint32_t)phase << KOTH_ST_PHASE_SHIFT), ts, blue, red};
    koth_on_snapshot(&k, &s);
    koth_takeover(&k, ts);
    step_at(&k, ts, elapsed, p);
    return k;
}

static void expect_end(koth_t *k, int32_t ts, koth_phase_t phase, koth_winner_t winner, int32_t blue, int32_t red,
                       int line) {
    koth_view_t v = view(k, ts);
    g_checks++;
    if (v.phase != phase || v.winner != winner || v.ms[0] != blue || v.ms[1] != red) {
        g_failures++;
        printf("FAIL expect_end:%d phase=%d winner=%d ms=%d,%d\n", line, v.phase, v.winner, v.ms[0], v.ms[1]);
    }
}
#define EXPECT_END(...) expect_end(__VA_ARGS__, __LINE__)

static void test_boundary_split(void) {
    koth_config_t c = config(90000, 1, 60000);
    // Red would be ahead at the end of the tick, blue is ahead at 180 s.
    koth_t k = seeded(c, 0, 179999, 1801, 900, NO, &RED_CAP);
    step_at(&k, 1000, 180999, &RED_CAP);
    EXPECT_END(&k, 1000, DN, KOTH_WIN_BLUE, 1801, 901);
    // Equal at 180 s: overtime, and the rest of the tick runs under overtime rules.
    k = seeded(c, 0, 179500, 1000, 500, NO, &RED_CAP);
    step_at(&k, 1000, 180500, &RED_CAP);
    EXPECT_END(&k, 1000, OT, KOTH_WIN_NONE, 1000, 1500);
    // Overtime limit inside a tick: progress after it does not count.
    k = seeded(c, 0, 239500, 1000, 700, OT, &BLUE_CAP);
    step_at(&k, 1000, 240500, &BLUE_CAP);
    EXPECT_END(&k, 1000, DN, KOTH_WIN_DRAW, 1500, 700);
    // Lead reached exactly at the limit wins; 1 ms short of it does not.
    k = seeded(c, 0, 239500, 1400, 1000, OT, &BLUE_CAP);
    step_at(&k, 1000, 240500, &BLUE_CAP);
    EXPECT_END(&k, 1000, DN, KOTH_WIN_BLUE, 1900, 1000);
    k = seeded(c, 0, 239500, 1399, 1000, OT, &BLUE_CAP);
    step_at(&k, 1000, 240500, &BLUE_CAP);
    EXPECT_END(&k, 1000, DN, KOTH_WIN_DRAW, 1899, 1000);
    // Both boundaries inside one tick (overtime shorter than the step).
    k = seeded(config(90000, 1, 200), 0, 179800, 500, 500, NO, &BOTH_CAP);
    step_at(&k, 1000, 180800, &BOTH_CAP);
    EXPECT_END(&k, 1000, DN, KOTH_WIN_DRAW, 900, 900);
    k = seeded(config(90000, 1, 0), 0, 179800, 500, 400, NO, &BOTH_CAP);
    step_at(&k, 1000, 180800, &BOTH_CAP);
    EXPECT_END(&k, 1000, DN, KOTH_WIN_DRAW, 700, 600);
}

static void test_capture_against_limits(void) {
    koth_config_t c = config(10000, 1, 60000);
    koth_t k = seeded(c, 0, 5000, 9900, 0, NO, &BLUE_CAP);
    step_at(&k, 100, 5100, &BLUE_CAP);
    EXPECT_END(&k, 100, DN, KOTH_WIN_BLUE, 10000, 0);
    k = seeded(c, 0, 5000, 0, 9900, NO, &RED_CAP);
    step_at(&k, 100, 5100, &RED_CAP);
    EXPECT_END(&k, 100, DN, KOTH_WIN_RED, 0, 10000);
    k = seeded(c, 0, 5000, 9990, 9950, NO, &BOTH_CAP);
    step_at(&k, 100, 5100, &BOTH_CAP);
    EXPECT_END(&k, 100, DN, KOTH_WIN_DRAW, 10000, 10000);
    // Full exactly at 180 s: the capture decides. Full 1 ms later: the percentages did.
    k = seeded(c, 0, 179900, 9900, 9000, NO, &BLUE_CAP);
    step_at(&k, 100, 180000, &BLUE_CAP);
    EXPECT_END(&k, 100, DN, KOTH_WIN_BLUE, 10000, 9000);
    k = seeded(c, 0, 179900, 9000, 9899, NO, &BOTH_CAP);
    step_at(&k, 200, 180100, &BOTH_CAP);
    EXPECT_END(&k, 200, DN, KOTH_WIN_RED, 9100, 9999);
    // At the overtime limit, both full in that tick: draw by capture.
    k = seeded(c, 0, 239900, 9900, 9900, OT, &BOTH_CAP);
    step_at(&k, 100, 240000, &BOTH_CAP);
    EXPECT_END(&k, 100, DN, KOTH_WIN_DRAW, 10000, 10000);
    k = seeded(c, 0, 239900, 9900, 9850, OT, &BOTH_CAP);
    step_at(&k, 100, 240000, &BOTH_CAP);
    EXPECT_END(&k, 100, DN, KOTH_WIN_BLUE, 10000, 9950);
}

static void test_done_is_final(void) {
    koth_t k = seeded(config(10000, 1, 60000), 0, 5000, 9900, 0, NO, &BLUE_CAP);
    CHECK(!view(&k, 0).published);
    step_at(&k, 100, 5100, &BLUE_CAP);
    CHECK(view(&k, 100).phase == DN && !view(&k, 100).published);  // decided, not yet written
    koth_snapshot_t s;
    CHECK(pump(&k, 100, &s));
    CHECK(koth_decision_published(&k) && view(&k, 100).published);
    CHECK(koth_published(&k).phase == DN && koth_published(&k).winner == KOTH_WIN_BLUE);
    for (int32_t t = 200; t <= 10000; t += 100) {
        step_at(&k, t, 5000 + t, &RED_CAP);
        koth_snapshot_t later;  // occupancy may still be written; result and progress may not change
        if (pump(&k, t, &later))
            CHECK((later.state & ~KOTH_ST_OCCUPANCY) == (s.state & ~KOTH_ST_OCCUPANCY) && later.blue_ms == 10000 &&
                  later.red_ms == 0);
        s.seq = k.room.seq;
    }
    EXPECT_END(&k, 10000, DN, KOTH_WIN_BLUE, 10000, 0);
    CHECK(!koth_set_phase(&k, NO, KOTH_WIN_NONE) && !koth_set_phase(&k, OT, KOTH_WIN_NONE));
    CHECK(!koth_set_phase(&k, DN, KOTH_WIN_RED) && koth_set_phase(&k, DN, KOTH_WIN_BLUE));
    // Foreign writes: another winner, or back to normal. The result stays.
    koth_snapshot_t other = {s.seq + 3, (int32_t)((DN << KOTH_ST_PHASE_SHIFT) | (2u << KOTH_ST_WINNER_SHIFT)), 10000, 0,
                             10000};
    CHECK(koth_on_snapshot(&k, &other) == KOTH_RX_REPAIR);
    koth_snapshot_t back = {s.seq + 4, 0, 10001, 100, 100};
    CHECK(koth_on_snapshot(&k, &back) == KOTH_RX_REPAIR);
    CHECK(view(&k, 10001).winner == KOTH_WIN_BLUE && view(&k, 10001).ms[0] == 10000);
    CHECK(pump(&k, 10600, &s) && (uint32_t)s.state >> KOTH_ST_WINNER_SHIFT == KOTH_WIN_BLUE);
    // A reader keeps the first DONE too.
    koth_t r = make();
    koth_on_snapshot(&r, &s);
    other.seq = s.seq + 1;
    koth_on_snapshot(&r, &other);
    back.seq = s.seq + 2;
    koth_on_snapshot(&r, &back);
    CHECK(view(&r, 10001).phase == DN && view(&r, 10001).winner == KOTH_WIN_BLUE && view(&r, 10001).published);
    koth_reset(&r);
    CHECK(!koth_decision_published(&r) && view(&r, 0).phase == NO && koth_sim_ms(&r, 0) == 0);
}

static void test_candidate_is_hidden_and_overridden(void) {
    koth_config_t c = config(10000, 1, 60000);
    koth_t r;
    koth_init(&r, &c, CENTRES);
    koth_snapshot_t s = {1, KOTH_ST_OWNER(0), 0, 9000, 0};
    koth_on_snapshot(&r, &s);
    for (int32_t t = 0; t <= 2000; t += 100)
        step_at(&r, t, 5000 + t, &BLUE_CAP);
    CHECK(r.cand.phase == DN && r.cand.winner == KOTH_WIN_BLUE && r.cand_ts == 1000);
    koth_view_t v = view(&r, 2000);
    CHECK(v.phase == NO && v.winner == KOTH_WIN_NONE && !v.published && v.ms[0] == 9000);
    // A sample older than the candidate keeps it; a newer one that disagrees drops it.
    s = (koth_snapshot_t){2, KOTH_ST_OWNER(0), 500, 9100, 0};
    koth_on_snapshot(&r, &s);
    CHECK(r.cand.phase == DN);
    s = (koth_snapshot_t){3, 0, 1500, 9100, 0};
    koth_on_snapshot(&r, &s);
    CHECK(r.cand.phase == NO && koth_sim_ms(&r, 0) == 9600);  // 9100 + observed since 1500

    // Room overtime beats a DONE candidate taken from normal time, however old the sample is.
    koth_init(&r, &c, CENTRES);
    s = (koth_snapshot_t){1, KOTH_ST_OWNER(0), 0, 9000, 0};
    koth_on_snapshot(&r, &s);
    for (int32_t t = 0; t <= 2000; t += 100)
        step_at(&r, t, 5000 + t, &BLUE_CAP);
    s = (koth_snapshot_t){2, (int32_t)(OT << KOTH_ST_PHASE_SHIFT), 500, 9000, 0};
    koth_on_snapshot(&r, &s);
    CHECK(view(&r, 2000).phase == OT && r.cand.phase == NO);
}

static void test_unpublished_decision_step_down(void) {
    koth_t k = seeded(config(10000, 1, 60000), 0, 5000, 9900, 0, NO, &BLUE_CAP);
    step_at(&k, 100, 5100, &BLUE_CAP);
    koth_step_down(&k);  // the write never happened
    koth_view_t v = view(&k, 100);
    CHECK(v.phase == NO && v.winner == KOTH_WIN_NONE && !v.published && v.ms[0] == 9900);
    step_at(&k, 200, 5200, &NOBODY);
    koth_takeover(&k, 200);
    EXPECT_END(&k, 200, DN, KOTH_WIN_BLUE, 10000, 0);
    koth_snapshot_t s;
    CHECK(pump(&k, 200, &s) && s.seq == 2 && s.blue_ms == 10000);
}

static void test_no_elapsed_no_decision(void) {
    koth_t k = seeded(config(10000, 1, 60000), 0, KOTH_NO_ELAPSED, 9900, 0, NO, &BLUE_CAP);
    step_at(&k, 500, KOTH_NO_ELAPSED, &BLUE_CAP);
    CHECK(k.ms[0] == 10000 && view(&k, 500).phase == NO);
}

static void test_history_overflow(void) {
    koth_t r = make();
    koth_snapshot_t s = {1, 0, 0, 1000, 0};
    int32_t t = 0, observed = 0;
    step_at(&r, 0, 1000, &BLUE_CAP);
    for (int i = 0; i < 3 * KOTH_HISTORY; i++) {
        t += 100;
        const koth_presence_t *p = i % 2 ? &BLUE_CAP : &NOBODY;
        step_at(&r, t, 1000 + t, p);
        observed += i % 2 ? 0 : 100;  // the previous tick's occupancy
    }
    CHECK(r.history_len == KOTH_HISTORY && r.fill[0] == observed);
    koth_on_snapshot(&r, &s);  // older than the history: the oldest point is used
    const int64_t kept = r.fill[0] - r.history[0].fill[0];
    CHECK(koth_sim_ms(&r, 0) == 1000 + kept && kept < observed);
    s = (koth_snapshot_t){2, 0, t - 1000, 3000, 0};  // inside the history: exact
    koth_on_snapshot(&r, &s);
    CHECK(koth_sim_ms(&r, 0) == 3500);
}

// ---- phase 4: several clients, network delay, migrations ----

#define CLIENTS 3
#define STEP 50
#define QUEUE 4096

typedef struct {
    int32_t until;  // presence holds while t < until
    koth_presence_t p;
} phase_span_t;

typedef struct {
    koth_snapshot_t snap;
    int32_t at;
    int to;
} message_t;

typedef struct {
    koth_t k[CLIENTS];
    bool up[CLIENTS];
    int32_t delay[CLIENTS], offset[CLIENTS];
    int authority;  // -1: nobody
    const phase_span_t *spans;
    int span_count;
    uint32_t base_ts;
    int32_t t;
    message_t queue[QUEUE];
    int queued;
    koth_snapshot_t room;
    bool have_room;
    koth_phase_t published_phase;
    // Invariants.
    int done_writes;
    bool one_result, hidden, forward;
    koth_snapshot_t first_done;
} world_t;

static world_t W;

static const koth_presence_t *span_at(const world_t *w, int32_t t) {
    for (int i = 0; i < w->span_count; i++)
        if (t < w->spans[i].until)
            return &w->spans[i].p;
    return &NOBODY;
}

static int32_t ts_of(const world_t *w, int32_t t) {
    return (int32_t)(w->base_ts + (uint32_t)t);
}

static void world_init(world_t *w, koth_config_t c, const phase_span_t *spans, int count, uint32_t base_ts) {
    memset(w, 0, sizeof *w);
    for (int i = 0; i < CLIENTS; i++) {
        koth_init(&w->k[i], &c, CENTRES);
        w->up[i] = true;
        w->delay[i] = 100 + 75 * i;
    }
    w->spans = spans;
    w->span_count = count;
    w->base_ts = base_ts;
    w->t = -STEP;
    w->one_result = w->hidden = w->forward = true;
}

static void world_write(world_t *w, int from, const koth_snapshot_t *s) {
    w->room = *s;
    w->have_room = true;
    const koth_phase_t phase = (koth_phase_t)(((uint32_t)s->state >> KOTH_ST_PHASE_SHIFT) & 3u);
    w->forward = w->forward && phase >= w->published_phase;
    w->published_phase = phase;
    if (phase == DN) {
        if (w->done_writes++ == 0)
            w->first_done = *s;
        w->one_result = w->one_result &&
                        (s->state & ~KOTH_ST_OCCUPANCY) == (w->first_done.state & ~KOTH_ST_OCCUPANCY) &&
                        s->blue_ms == w->first_done.blue_ms && s->red_ms == w->first_done.red_ms;
    }
    for (int i = 0; i < CLIENTS; i++)
        if (i != from && w->queued < QUEUE)
            w->queue[w->queued++] = (message_t){*s, w->t + w->delay[i], i};
}

static void world_step(world_t *w) {
    w->t += STEP;
    int kept = 0;
    for (int i = 0; i < w->queued; i++) {
        const message_t m = w->queue[i];
        if (m.at > w->t)
            w->queue[kept++] = m;
        else if (w->up[m.to])
            koth_on_snapshot(&w->k[m.to], &m.snap);
    }
    w->queued = kept;
    for (int i = 0; i < CLIENTS; i++) {
        if (!w->up[i])
            continue;
        koth_t *k = &w->k[i];
        const int32_t local = w->t + w->offset[i], ts = ts_of(w, local);
        if (w->authority == i) {
            if (!k->is_master && w->have_room)
                koth_on_snapshot(k, &w->room);  // the glue reads the room before taking over
            koth_takeover(k, ts);
        } else {
            koth_step_down(k);
        }
        step_at(k, ts, local < 0 ? 0 : local, span_at(w, local));
        koth_snapshot_t s;
        if (w->authority == i && pump(k, ts, &s))
            world_write(w, i, &s);
        koth_view_t v = view(k, ts);
        if (w->authority != i)
            w->hidden = w->hidden && v.phase <= w->published_phase && (v.winner == KOTH_WIN_NONE || w->done_writes > 0);
    }
}

static void world_run(world_t *w, int32_t until) {
    while (w->t < until)
        world_step(w);
}

static void world_drop(world_t *w, int i) {
    w->up[i] = false;
    if (w->authority == i)
        w->authority = -1;
}

static void world_rejoin(world_t *w, int i) {
    w->up[i] = true;
    koth_reset(&w->k[i]);
    if (w->have_room)
        koth_on_snapshot(&w->k[i], &w->room);
}

// Independent reference: one uninterrupted observer on a 50 ms grid.
typedef struct {
    int32_t ms[2];
    int phase, winner;
} ref_t;

static ref_t reference(koth_config_t c, const world_t *w, int32_t until) {
    ref_t r = {{0, 0}, 0, 0};
    for (int32_t t = STEP; t <= until && r.phase != 2; t += STEP) {
        const koth_presence_t *p = span_at(w, t - STEP);
        for (int z = 0; z < 2; z++)
            if (p->owner_inside[z] && !p->enemy_inside[z])
                r.ms[z] = r.ms[z] + STEP < c.capture_ms ? r.ms[z] + STEP : c.capture_ms;
        const int64_t diff = (int64_t)r.ms[0] - r.ms[1];
        const int lead = (diff < 0 ? -diff : diff) * 100 >= (int64_t)c.capture_ms * c.lead_percent;
        const int ahead = diff > 0 ? 1 : 2;
        if (r.ms[0] == c.capture_ms || r.ms[1] == c.capture_ms) {
            r.winner = r.ms[0] == r.ms[1] ? 3 : r.ms[0] == c.capture_ms ? 1 : 2;
            r.phase = 2;
            continue;
        }
        if (r.phase == 0 && t >= 180000) {
            if ((int64_t)r.ms[0] * 100 / c.capture_ms != (int64_t)r.ms[1] * 100 / c.capture_ms) {
                r.winner = ahead;
                r.phase = 2;
                continue;
            }
            r.phase = 1;
        }
        if (r.phase == 1) {
            if (lead) {
                r.winner = ahead;
                r.phase = 2;
            } else if (t >= 180000 + c.overtime_max_ms) {
                r.winner = 3;
                r.phase = 2;
            }
        }
    }
    return r;
}

// Exactly one result, equal to the reference, seen by every connected client.
static void world_check_end(world_t *w, koth_config_t c, int line) {
    const ref_t r = reference(c, w, w->t);
    g_checks++;
    bool ok = w->one_result && w->hidden && w->forward && (r.phase == 2) == (w->done_writes > 0);
    if (ok && r.phase == 2) {
        const uint32_t st = (uint32_t)w->first_done.state;
        ok = (int)((st >> KOTH_ST_WINNER_SHIFT) & 3u) == r.winner && w->first_done.blue_ms == r.ms[0] &&
             w->first_done.red_ms == r.ms[1];
        for (int i = 0; ok && i < CLIENTS; i++) {
            if (!w->up[i])
                continue;
            koth_view_t v = view(&w->k[i], ts_of(w, w->t));
            ok = v.phase == DN && (int)v.winner == r.winner && v.published && v.ms[0] == r.ms[0] && v.ms[1] == r.ms[1];
        }
    }
    if (!ok) {
        g_failures++;
        printf("FAIL world:%d ref phase=%d winner=%d ms=%d,%d got done=%d state=%d ms=%d,%d one=%d hidden=%d fwd=%d\n",
               line, r.phase, r.winner, r.ms[0], r.ms[1], w->done_writes, w->first_done.state, w->first_done.blue_ms,
               w->first_done.red_ms, w->one_result, w->hidden, w->forward);
    }
}
#define WORLD_END(w, c) world_check_end(w, c, __LINE__)

#define GAP 34500

// Client 0 is the authority, dies at `die`; client 1 takes over GAP ms later.
static void migration(const phase_span_t *spans, int count, int32_t die, koth_winner_t winner, uint32_t base_ts,
                      int line) {
    const koth_config_t c = config(90000, 1, 60000);
    world_init(&W, c, spans, count, base_ts);
    W.authority = 0;
    world_run(&W, die);
    world_drop(&W, 0);
    world_run(&W, die + GAP);
    W.authority = 1;
    world_run(&W, 270000);
    world_check_end(&W, c, line);
    g_checks++;
    if ((((uint32_t)W.first_done.state >> KOTH_ST_WINNER_SHIFT) & 3u) != (uint32_t)winner) {
        g_failures++;
        printf("FAIL migration:%d winner\n", line);
    }
}
#define MIGRATION(spans, die, winner, ts) \
    migration(spans, (int)(sizeof spans / sizeof spans[0]), die, winner, ts, __LINE__)

#define NOB {{false, false}, {false, false}}
#define BLU {{true, false}, {false, false}}
#define RED {{false, true}, {false, false}}
#define BTH {{true, true}, {false, false}}

// Blue leads at 180 s; red overtakes before the successor arrives.
static const phase_span_t CROSS_180[] = {{30000, BLU}, {40000, NOB}, {65000, RED}, {182000, NOB}, {199000, RED}};
// Equal at 180 s; red takes the overtime lead while there is no authority.
static const phase_span_t CROSS_OT_LEAD[] = {{20000, BTH}, {181000, NOB}, {183000, RED}, {260000, BLU}};
// Overtime, nobody moves until blue does.
static const phase_span_t IN_OVERTIME[] = {{20000, BTH}, {222000, NOB}, {230000, BLU}};
// Blue is 500 ms ahead at the overtime limit and keeps capturing after it.
static const phase_span_t CROSS_LIMIT[] = {{20000, BTH}, {239500, NOB}, {260000, BLU}};
static const phase_span_t EARLY[] = {{40000, BLU}, {55000, NOB}, {95000, BTH}, {110000, RED}, {150000, BLU}};
// Blue wins at 180 s, red captures afterwards.
static const phase_span_t AFTER_DONE[] = {{30000, BLU}, {181000, NOB}, {260000, RED}};

static void test_migrations(void) {
    // Around wrap: during play (base 0x7FFF0000), in the gap and in overtime.
    const uint32_t bases[] = {0u, 0x7FFFFFFFu - 60000u, 0x7FFFFFFFu - 175000u, 0x7FFFFFFFu - 215000u,
                              0xFFFFFFFFu - 200000u};
    for (int i = 0; i < 5; i++) {
        MIGRATION(EARLY, 50000, KOTH_WIN_BLUE, bases[i]);
        MIGRATION(CROSS_180, 165000, KOTH_WIN_BLUE, bases[i]);
        MIGRATION(CROSS_OT_LEAD, 165000, KOTH_WIN_RED, bases[i]);
        MIGRATION(IN_OVERTIME, 195000, KOTH_WIN_BLUE, bases[i]);
        MIGRATION(CROSS_LIMIT, 225000, KOTH_WIN_DRAW, bases[i]);
        MIGRATION(AFTER_DONE, 181000, KOTH_WIN_BLUE, bases[i]);
        MIGRATION(AFTER_DONE, 180000, KOTH_WIN_BLUE, bases[i]);  // decided, maybe not delivered
    }
}

static void test_gap_progress_exact_and_repeated(void) {
    const koth_config_t c = config(90000, 1, 60000);
    world_init(&W, c, EARLY, 5, 0);
    W.authority = 0;
    world_run(&W, 20000);
    for (int i = 1; i < 4; i++) {
        const int next = i % CLIENTS;
        world_drop(&W, W.authority);
        world_run(&W, W.t + GAP);
        W.authority = next;
        world_step(&W);
        const ref_t r = reference(c, &W, W.t);
        CHECK(W.k[next].ms[0] == r.ms[0] && W.k[next].ms[1] == r.ms[1]);  // tolerance 0 ms
        world_rejoin(&W, (next + CLIENTS - 1) % CLIENTS);
    }
    world_run(&W, 200000);
    WORLD_END(&W, c);
}

// Clients tick out of phase (0, +17, +33 ms) with different delays: each occupancy change may be seen up to one
// step apart. Tolerance 250 ms (five changes).
static void test_gap_progress_jittered(void) {
    const koth_config_t c = config(90000, 1, 60000);
    world_init(&W, c, EARLY, 5, 0);
    W.offset[1] = 17;
    W.offset[2] = 33;
    W.delay[1] = 310;
    W.authority = 0;
    world_run(&W, 50000);
    world_drop(&W, 0);
    world_run(&W, 50000 + GAP);
    W.authority = 1;
    world_run(&W, 160000);
    const ref_t r = reference(c, &W, W.t);
    for (int i = 1; i < CLIENTS; i++)
        for (int z = 0; z < 2; z++) {
            const int32_t diff = koth_sim_ms(&W.k[i], z) - r.ms[z];
            CHECK(diff >= -250 && diff <= 250);
        }
    CHECK(W.hidden && W.forward);
}

static void test_old_master_returns(void) {
    const koth_config_t c = config(90000, 1, 60000);
    world_init(&W, c, EARLY, 5, 0);
    W.authority = 0;
    world_run(&W, 30000);
    const koth_snapshot_t stale = W.room;
    world_drop(&W, 0);
    world_run(&W, 30000 + GAP);
    W.authority = 1;
    world_run(&W, 100000);
    // Its old write reaches the room late.
    koth_snapshot_t late = stale;
    CHECK(koth_on_snapshot(&W.k[2], &late) == KOTH_RX_IGNORED);
    CHECK(koth_on_snapshot(&W.k[1], &late) == KOTH_RX_REPAIR);
    late.seq = W.room.seq + 4;  // or with a higher seq and old progress
    CHECK(koth_on_snapshot(&W.k[1], &late) == KOTH_RX_REPAIR);
    world_step(&W);
    world_run(&W, 101000);
    CHECK(W.room.seq > late.seq);
    world_rejoin(&W, 0);
    world_run(&W, 200000);
    WORLD_END(&W, c);
    // After DONE, its stale write changes nothing.
    late.seq = W.room.seq + 1;
    koth_on_snapshot(&W.k[1], &late);
    koth_on_snapshot(&W.k[2], &late);
    world_run(&W, 201000);
    WORLD_END(&W, c);
}

static void test_rejoin_invents_nothing(void) {
    const koth_config_t c = config(90000, 1, 60000);
    static const phase_span_t ALWAYS[] = {{170000, BLU}};
    world_init(&W, c, ALWAYS, 1, 0);
    W.authority = 0;
    W.up[2] = false;
    world_run(&W, 20000);
    world_drop(&W, 0);
    world_drop(&W, 1);
    world_run(&W, 30000);
    const int32_t room_ms = W.room.blue_ms;
    world_rejoin(&W, 2);  // alone, after 10 s nobody observed
    W.authority = 2;
    world_step(&W);
    CHECK(W.k[2].ms[0] == room_ms);
    world_run(&W, W.t + 1000);
    CHECK(W.k[2].ms[0] == room_ms + 1000);
}

static void test_partial_observation(void) {
    const koth_config_t c = config(90000, 1, 60000);
    static const phase_span_t ALWAYS[] = {{170000, BLU}};
    // Joins in the middle of the gap: credits only its own part.
    world_init(&W, c, ALWAYS, 1, 0);
    W.authority = 0;
    W.up[1] = W.up[2] = false;
    world_run(&W, 20000);
    const int32_t room_ms = W.room.blue_ms;
    world_drop(&W, 0);
    world_run(&W, 40000);
    world_rejoin(&W, 1);
    world_run(&W, 50000);
    W.authority = 1;
    world_step(&W);
    CHECK(W.k[1].ms[0] == room_ms + (W.t - 40050));
    // Suspended 5 s inside the gap: exactly that interval is missing.
    world_init(&W, c, ALWAYS, 1, 0);
    W.authority = 0;
    world_run(&W, 20000);
    world_drop(&W, 0);
    world_run(&W, 30000);
    W.up[1] = false;
    world_run(&W, 35000);
    W.up[1] = true;  // same client, no reset
    world_run(&W, 50000);
    W.authority = 1;
    world_step(&W);
    CHECK(W.k[1].ms[0] == W.t - 5050);
}

static void test_disconnected_step(void) {
    koth_t k = make();
    step_at(&k, 0, 0, &BLUE_CAP);
    step_at(&k, 500, 500, &BLUE_CAP);
    const koth_input_t off = {700, 700, false, true, &BLUE_CAP};
    koth_step(&k, &off);
    step_at(&k, 900, 900, &BLUE_CAP);  // not connected at the start of this interval
    step_at(&k, 1000, 1000, &BLUE_CAP);
    CHECK(koth_sim_ms(&k, 0) == 600);
}

// Random matches with random migrations; every client observes the same presence on the same grid.
static void test_random_matches(void) {
    uint32_t seed = 0xC0FFEE11u;
    static phase_span_t spans[400];
    int done = 0, overtime = 0;
    for (int match = 0; match < 300; match++) {
        const koth_config_t c = config(10000 + (int32_t)(rnd(&seed) % 140) * 1000 + (int32_t)(rnd(&seed) % 2) * 37,
                                       1 + (int32_t)(rnd(&seed) % 10), (int32_t)(rnd(&seed) % 7) * 10000);
        const bool symmetric = match % 3 == 0;  // reaches overtime often
        int count = 0;
        for (int32_t until = 0; until < 300000 && count < 400;) {
            const uint32_t x = rnd(&seed);
            until += 1000 * (1 + (int32_t)(x % 8));
            koth_presence_t p = {{(x >> 4 & 1) != 0, (x >> 5 & 1) != 0}, {(x >> 6 & 3) == 0, (x >> 8 & 3) == 0}};
            if (symmetric && until < 180000 + (int32_t)(x % 20000))
                p = x >> 4 & 1 ? BOTH_CAP : NOBODY;
            spans[count++] = (phase_span_t){until, p};
        }
        world_init(&W, c, spans, count, rnd(&seed));
        for (int i = 0; i < CLIENTS; i++)
            W.delay[i] = (int32_t)(rnd(&seed) % 700);
        W.authority = 0;
        while (W.t < 260000) {
            world_step(&W);
            if (W.authority >= 0 && rnd(&seed) % 600 == 0) {
                const int old = W.authority, next = (old + 1) % CLIENTS;
                const int32_t gap = (int32_t)(rnd(&seed) % (GAP / STEP + 1)) * STEP;
                W.authority = -1;
                if (rnd(&seed) % 2)
                    W.up[old] = false;
                const int32_t back = W.t + gap;
                world_run(&W, back);
                W.authority = next;
                world_step(&W);
                if (!W.up[old])
                    world_rejoin(&W, old);
            }
        }
        world_run(&W, W.t + 2000);  // let the last write arrive
        WORLD_END(&W, c);
        done += W.done_writes > 0;
        overtime += W.first_done.ts != 0 && reference(c, &W, 180000).phase == 1;
    }
    CHECK(done == 300);
    CHECK(overtime > 20);
}

// ---- one Photon room, two consecutive battles ----

typedef struct {
    bool has;
    koth_snapshot_t snap;
    koth_config_t cfg;
} room_t;

// Mirrors poll_room in hooks_koth.c (not host-buildable): nothing from the room unless it is this battle's.
static bool room_poll(const room_t *r, koth_t *k, int32_t start) {
    if (!r->has || !koth_room_current(r->snap.ts, start))
        return false;
    k->cfg = r->cfg;
    koth_on_snapshot(k, &r->snap);
    return true;
}

// Mirrors the write: the config goes along only when the room holds none of this battle's.
static void room_write(room_t *r, koth_t *k, int32_t now, bool cfg_in_room) {
    koth_snapshot_t s;
    if (!koth_publish_prepare(k, now, &s))
        return;
    r->has = true;
    r->snap = s;
    if (!cfg_in_room)
        r->cfg = k->cfg;
    koth_publish_commit(k, &s);
}

static void test_room_current(void) {
    CHECK(koth_room_current(1000, 1000) && koth_room_current(1000000, 1000));
    CHECK(koth_room_current(8000, 10000) && !koth_room_current(7999, 10000));
    CHECK(koth_room_current(INT32_MIN + 10, INT32_MAX - 10));  // the server clock wraps
}

static void test_two_battles_one_room(void) {
    room_t room = {0};
    koth_config_t first = koth_config_default(), second = koth_config_default();
    first.capture_ms = 10000;
    first.radius_cm = 1000;
    first.speed_permille = 300;

    // Battle 1: blue wins and leaves a DONE snapshot and its config in the room.
    koth_t a;
    koth_init(&a, &first, CENTRES);
    koth_takeover(&a, 1000);
    for (int32_t now = 1000; now <= 13000; now += 500) {
        const koth_input_t in = {now, now - 1000, true, true, &BLUE_CAP};
        koth_step(&a, &in);
        room_write(&room, &a, now, room.has);
    }
    CHECK(view(&a, 13000).winner == KOTH_WIN_BLUE && view(&a, 13000).published);
    CHECK(!koth_zones_live(&a));

    // Battle 2 starts a minute later in the same room.
    const int32_t start = 70000;
    koth_t reader, master;
    koth_init(&reader, &second, CENTRES);
    koth_init(&master, &second, CENTRES);
    koth_t unguarded = reader;  // what reading the leftovers would have done
    koth_on_snapshot(&unguarded, &room.snap);
    CHECK(view(&unguarded, start).winner == KOTH_WIN_BLUE);
    CHECK(!room_poll(&room, &reader, start) && !room_poll(&room, &master, start));
    CHECK(view(&reader, start).winner == KOTH_WIN_NONE && !view(&reader, start).valid);
    CHECK(koth_published(&reader).phase == KOTH_PHASE_NORMAL && koth_zones_live(&reader));

    koth_takeover(&master, start);
    const koth_input_t go = {start, 0, true, true, &NOBODY};
    koth_step(&master, &go);
    room_write(&room, &master, start, false);
    CHECK(room.snap.ts == start && room.snap.state == 0 && room.snap.blue_ms == 0 && room.snap.red_ms == 0);
    CHECK(room.cfg.radius_cm == 600 && room.cfg.speed_permille == 700 && room.cfg.capture_ms == 90000);
    CHECK(room_poll(&room, &reader, start));
    CHECK(view(&reader, start).winner == KOTH_WIN_NONE && view(&reader, start).cfg.radius_cm == 600);

    // Mid-battle handover and a late joiner: the room is current, so nothing is reset.
    int32_t now = start;
    for (int i = 0; i < 20; i++) {
        now += 500;
        const koth_input_t in = {now, now - start, true, true, &BLUE_CAP};
        koth_step(&master, &in);
        koth_step(&reader, &in);
        room_write(&room, &master, now, true);
        CHECK(room_poll(&room, &reader, start));
    }
    const int32_t before = room.snap.blue_ms, seq = room.snap.seq;
    CHECK(before > 0);
    koth_step_down(&master);
    koth_t late;
    koth_init(&late, &second, CENTRES);
    CHECK(room_poll(&room, &late, start) && view(&late, now).ms[0] == before);
    now += 500;
    CHECK(room_poll(&room, &reader, start));
    koth_takeover(&reader, now);
    const koth_input_t in = {now, now - start, true, true, &BLUE_CAP};
    koth_step(&reader, &in);
    room_write(&room, &reader, now, true);
    CHECK(room.snap.blue_ms >= before && room.snap.blue_ms <= before + 500 && room.snap.seq == seq + 1);
    CHECK(room.snap.state >> KOTH_ST_PHASE_SHIFT == 0 && koth_zones_live(&reader));
}

static void test_zones_stop_on_every_client_when_done(void) {
    koth_config_t c = config(10000, 1, 60000);
    koth_t master = seeded(c, 0, 0, 0, 0, NO, &BLUE_CAP);
    koth_t reader;
    koth_init(&reader, &c, CENTRES);
    koth_snapshot_t s;
    CHECK(koth_publish_prepare(&master, 0, &s));
    koth_publish_commit(&master, &s);
    koth_on_snapshot(&reader, &s);
    CHECK(koth_zones_live(&master) && koth_zones_live(&reader));
    for (int32_t now = 500; now <= 11000; now += 500) {
        step_at(&master, now, now, &BLUE_CAP);
        if (pump(&master, now, &s))
            koth_on_snapshot(&reader, &s);
    }
    CHECK(!koth_zones_live(&master) && !koth_zones_live(&reader));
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
    RUN(test_takeover_without_observation);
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
    RUN(test_decide_table);
    RUN(test_decide_no_overflow);
    RUN(test_boundary_split);
    RUN(test_capture_against_limits);
    RUN(test_done_is_final);
    RUN(test_candidate_is_hidden_and_overridden);
    RUN(test_unpublished_decision_step_down);
    RUN(test_no_elapsed_no_decision);
    RUN(test_history_overflow);
    RUN(test_room_current);
    RUN(test_two_battles_one_room);
    RUN(test_zones_stop_on_every_client_when_done);
    RUN(test_migrations);
    RUN(test_gap_progress_exact_and_repeated);
    RUN(test_gap_progress_jittered);
    RUN(test_old_master_returns);
    RUN(test_rejoin_invents_nothing);
    RUN(test_partial_observation);
    RUN(test_disconnected_step);
    RUN(test_random_matches);
    printf("koth_core: %d tests, %d checks, %d failures\n", g_tests, g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
