// Host tests for koth_stats (per-player contribution). Run: scripts/test-kfpatch-core.sh
#include "../koth_stats.h"

#include <stdio.h>
#include <string.h>

static int g_checks, g_failures, g_tests;

#define CHECK(cond)                                       \
    do {                                                  \
        g_checks++;                                       \
        if (!(cond)) {                                    \
            g_failures++;                                 \
            printf("FAIL %s:%d %s\n", __func__, __LINE__, #cond); \
        }                                                 \
    } while (0)
#define RUN(test)  \
    do {           \
        g_tests++; \
        test();    \
    } while (0)

static const koth_point_t CENTRES[2] = {{-10.0f, 0.0f}, {10.0f, 0.0f}};

// A player in the blue zone (-10), the red zone (+10) or between them (0).
static koth_stats_sample_t P(int32_t id, int32_t team, float x) {
    return (koth_stats_sample_t){id, {x, 0.0f, team, true}};
}

typedef struct {
    koth_t core;
    koth_stats_t stats;
    int32_t now;
} sim_t;

static sim_t start(void) {
    sim_t s = {0};
    koth_config_t cfg = koth_config_default();
    koth_init(&s.core, &cfg, CENTRES);
    koth_takeover(&s.core, 0);
    return s;
}

// Core and stats together, as the hook drives them.
static void step(sim_t *s, const koth_stats_sample_t *players, int32_t count) {
    koth_sample_t samples[KOTH_STATS_PLAYERS];
    for (int32_t i = 0; i < count; i++)
        samples[i] = players[i].at;
    koth_presence_t p;
    koth_presence_compute(samples, count, CENTRES, s->core.cfg.radius_cm, &p);
    koth_tick(&s->core, s->now, &p, true);
    koth_stats_step(&s->stats, s->now, true, true, s->core.ms, players, count, CENTRES, &s->core.cfg);
}

static void run(sim_t *s, int32_t ms, const koth_stats_sample_t *players, int32_t count) {
    step(s, players, count);
    for (int32_t t = 0; t < ms; t += 100) {
        s->now += 100;
        step(s, players, count);
    }
}

static void show(const sim_t *s, int32_t id, int32_t team, int32_t *gained, int32_t *blocked) {
    const int32_t capture = s->core.cfg.capture_ms, ms = s->core.ms[team];
    CHECK(koth_stats_display(&s->stats, id, capture, ms, koth_percent(ms, capture), gained, blocked));
}

static void test_solo(void) {
    sim_t s = start();
    const koth_stats_sample_t who[] = {P(1, 0, -10), P(2, 1, 0)};
    run(&s, 45000, who, 2);
    int32_t g, b;
    show(&s, 1, 0, &g, &b);
    CHECK(s.core.ms[0] == 45000 && g == 50 && b == 0);
    show(&s, 2, 1, &g, &b);
    CHECK(g == 0 && b == 0);
}

static void test_shared_adds_up(void) {
    sim_t s = start();
    const koth_stats_sample_t who[] = {P(1, 0, -10), P(2, 0, -9), P(3, 0, -11)};
    run(&s, 30000, who, 3);  // 33% split in three
    int32_t g1, g2, g3, b;
    show(&s, 1, 0, &g1, &b);
    show(&s, 2, 0, &g2, &b);
    show(&s, 3, 0, &g3, &b);
    CHECK(koth_percent(s.core.ms[0], s.core.cfg.capture_ms) == 33);
    CHECK(g1 + g2 + g3 == 33);
    CHECK(g1 == 11 && g2 == 11 && g3 == 11);
    run(&s, 900, who, 3);  // 34%: the remainder goes somewhere, the sum still matches
    show(&s, 1, 0, &g1, &b);
    show(&s, 2, 0, &g2, &b);
    show(&s, 3, 0, &g3, &b);
    CHECK(g1 + g2 + g3 == 34);
}

static void test_contested(void) {
    sim_t s = start();
    const koth_stats_sample_t free_[] = {P(1, 0, -10), P(2, 1, 0), P(3, 1, 0)};
    const koth_stats_sample_t two[] = {P(1, 0, -10), P(2, 1, -10), P(3, 1, -9)};
    run(&s, 9000, free_, 3);
    run(&s, 18000, two, 3);
    int32_t g, b;
    show(&s, 1, 0, &g, &b);
    CHECK(g == 10 && b == 0);
    show(&s, 2, 1, &g, &b);
    CHECK(b == 9 || b == 10);  // 18 s of 90 s is 20%, shared by two
    CHECK(g == 0);
}

static void test_lone_enemy_blocks_nothing(void) {
    sim_t s = start();
    const koth_stats_sample_t who[] = {P(1, 0, 0), P(2, 1, -10)};
    run(&s, 9000, who, 2);
    int32_t g, b;
    show(&s, 2, 1, &g, &b);
    CHECK(g == 0 && b == 0);
}

static void test_leaver_keeps_share(void) {
    sim_t s = start();
    const koth_stats_sample_t both[] = {P(1, 0, -10), P(2, 0, -9)};
    const koth_stats_sample_t one[] = {P(1, 0, -10)};
    run(&s, 18000, both, 2);
    run(&s, 9000, one, 1);
    int32_t g1, g2, b;
    show(&s, 1, 0, &g1, &b);
    show(&s, 2, 0, &g2, &b);
    CHECK(g1 + g2 == 30);
    CHECK(g2 == 10 && g1 == 20);
}

static void test_capture_totals(void) {
    sim_t s = start();
    const koth_stats_sample_t who[] = {P(1, 0, -10), P(2, 0, -9), P(3, 1, 10)};
    run(&s, 100000, who, 3);  // past full
    int32_t g1, g2, g3, b;
    show(&s, 1, 0, &g1, &b);
    show(&s, 2, 0, &g2, &b);
    show(&s, 3, 1, &g3, &b);
    CHECK(g1 + g2 == 100 && g3 == 100);
}

static void test_unattributed_score_is_not_handed_out(void) {
    sim_t s = start();
    const koth_stats_sample_t who[] = {P(1, 0, -10)};
    run(&s, 9000, who, 1);
    int32_t g, b;
    CHECK(koth_stats_display(&s.stats, 1, 90000, 45000, 50, &g, &b));  // the team has 50%, only 10% is known
    CHECK(g == 10);
    CHECK(!koth_stats_display(&s.stats, 99, 90000, 45000, 50, &g, &b));
}

static void test_room_roundtrip_and_takeover(void) {
    sim_t s = start();
    const koth_stats_sample_t who[] = {P(7, 0, -10), P(2147483647, 0, -9), P(3, 1, 10)};
    run(&s, 18000, who, 3);
    char text[KOTH_STATS_TEXT];
    const int32_t len = koth_stats_encode(&s.stats, text, sizeof text);
    CHECK(len > 0);
    uint16_t wide[KOTH_STATS_TEXT];
    for (int32_t i = 0; i < len; i++)
        wide[i] = (uint16_t)text[i];
    koth_stats_t reader = {0};
    CHECK(koth_stats_decode(&reader, wide, len));
    int32_t g, b, g2, b2;
    CHECK(koth_stats_display(&s.stats, 7, 90000, s.core.ms[0], 20, &g, &b));
    CHECK(koth_stats_display(&reader, 7, 90000, s.core.ms[0], 20, &g2, &b2));
    CHECK(g == g2 && b == b2 && g == 10);
    // Reader observes, then becomes authority: the score gained since the room value goes to who it saw there.
    const int32_t room_ms[2] = {s.core.ms[0], s.core.ms[1]};
    koth_stats_step(&reader, 18000, true, false, room_ms, who, 3, CENTRES, &s.core.cfg);
    CHECK(koth_stats_decode(&reader, wide, len));  // a later poll keeps the masks
    const int32_t later[2] = {room_ms[0] + 9000, room_ms[1] + 9000};
    koth_stats_step(&reader, 18100, true, true, later, who, 3, CENTRES, &s.core.cfg);
    CHECK(koth_stats_display(&reader, 7, 90000, later[0], 30, &g, &b) && g == 15);
    CHECK(koth_stats_display(&reader, 3, 90000, later[1], 30, &g, &b) && g == 30);
    CHECK(!koth_stats_decode(&reader, wide, 3));
    wide[0] = '9';
    CHECK(!koth_stats_decode(&reader, wide, len));
}

static void test_full_table_fits(void) {
    koth_stats_t s = {0};
    for (int i = 0; i < KOTH_STATS_PLAYERS; i++)
        s.player[i] = (koth_stat_t){2147483647 - i, 1, (int64_t)INT32_MAX * KOTH_STATS_UNIT, (int64_t)INT32_MAX * KOTH_STATS_UNIT};
    s.count = KOTH_STATS_PLAYERS;
    char text[KOTH_STATS_TEXT];
    CHECK(koth_stats_encode(&s, text, sizeof text) > 0);
    CHECK(koth_stats_encode(&s, text, 32) == 0);
}

int main(void) {
    RUN(test_solo);
    RUN(test_shared_adds_up);
    RUN(test_contested);
    RUN(test_lone_enemy_blocks_nothing);
    RUN(test_leaver_keeps_share);
    RUN(test_capture_totals);
    RUN(test_unattributed_score_is_not_handed_out);
    RUN(test_room_roundtrip_and_takeover);
    RUN(test_full_table_fits);
    printf("test_koth_stats: %d tests, %d checks, %d failures\n", g_tests, g_checks, g_failures);
    return g_failures != 0;
}
