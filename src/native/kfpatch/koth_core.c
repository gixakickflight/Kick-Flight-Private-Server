// koth_core: see koth_core.h.
#include "koth_core.h"

#include <stddef.h>

// Wrap-safe a - b for timestamps and sequence numbers.
static int32_t diff32(int32_t a, int32_t b) {
    return (int32_t)((uint32_t)a - (uint32_t)b);
}

static int32_t clamp32(int32_t v, int32_t lo, int32_t hi) {
    return v < lo ? lo : v > hi ? hi : v;
}

static koth_phase_t phase_of(uint32_t state) {
    return (koth_phase_t)((state >> KOTH_ST_PHASE_SHIFT) & 3u);
}

static koth_winner_t winner_of(uint32_t state) {
    return (koth_winner_t)((state >> KOTH_ST_WINNER_SHIFT) & 3u);
}

static bool zone_capturing(uint32_t bits, int zone) {
    return (bits & KOTH_ST_OWNER(zone)) != 0 && (bits & KOTH_ST_ENEMY(zone)) == 0;
}

static int32_t max32(int32_t a, int32_t b) {
    return a > b ? a : b;
}

#define RESULT_BITS (KOTH_ST_MASK & ~KOTH_ST_OCCUPANCY)

static uint32_t result_bits(koth_phase_t phase, koth_winner_t winner) {
    return ((uint32_t)phase << KOTH_ST_PHASE_SHIFT) | ((uint32_t)winner << KOTH_ST_WINNER_SHIFT);
}

bool koth_is_koth(int32_t rule_id) {
    return rule_id == KOTH_RULE_CASUAL || rule_id == KOTH_RULE_RANKED;
}

// ---- config ----

typedef struct {
    int32_t def, lo, hi;
} range_t;

static range_t range_of(koth_key_t key) {
    switch (key) {
    case KOTH_KEY_CAPTURE_MS: return (range_t){90000, 10000, 150000};
    case KOTH_KEY_RADIUS_CM: return (range_t){600, 500, 1000};
    case KOTH_KEY_SPEED_PERMILLE: return (range_t){700, 300, 1000};
    case KOTH_KEY_LEAD_PERCENT: return (range_t){1, 1, 10};
    case KOTH_KEY_OVERTIME_MAX_MS: return (range_t){60000, 0, 120000};
    default: return (range_t){0, 0, 0};
    }
}

static int32_t *field_of(koth_config_t *cfg, koth_key_t key) {
    switch (key) {
    case KOTH_KEY_CAPTURE_MS: return &cfg->capture_ms;
    case KOTH_KEY_RADIUS_CM: return &cfg->radius_cm;
    case KOTH_KEY_SPEED_PERMILLE: return &cfg->speed_permille;
    case KOTH_KEY_LEAD_PERCENT: return &cfg->lead_percent;
    case KOTH_KEY_OVERTIME_MAX_MS: return &cfg->overtime_max_ms;
    default: return NULL;
    }
}

koth_config_t koth_config_default(void) {
    koth_config_t cfg = {0};
    for (int i = 0; i < KOTH_KEY_COUNT; i++)
        *field_of(&cfg, (koth_key_t)i) = range_of((koth_key_t)i).def;
    return cfg;
}

void koth_config_clamp(koth_config_t *cfg) {
    for (int i = 0; i < KOTH_KEY_COUNT; i++) {
        range_t r = range_of((koth_key_t)i);
        int32_t *f = field_of(cfg, (koth_key_t)i);
        *f = clamp32(*f, r.lo, r.hi);
    }
}

static bool is_space(uint16_t c) {
    return c == ' ' || (c >= '\t' && c <= '\r');
}

int32_t koth_parse_int(const uint16_t *text, int32_t len, int32_t def, int32_t lo, int32_t hi) {
    if (text == NULL || len <= 0)
        return def;
    int32_t i = 0;
    while (i < len && is_space(text[i]))
        i++;
    while (len > i && is_space(text[len - 1]))
        len--;
    bool negative = false;
    if (i < len && (text[i] == '+' || text[i] == '-'))
        negative = text[i++] == '-';
    if (i >= len)
        return def;
    // Saturates far outside int32, so the clamp below still picks the right end.
    const int64_t cap = INT64_C(1) << 40;
    int64_t value = 0;
    for (; i < len; i++) {
        if (text[i] < '0' || text[i] > '9')
            return def;
        if (value < cap)
            value = value * 10 + (text[i] - '0');
    }
    if (negative)
        value = -value;
    return value < lo ? lo : value > hi ? hi : (int32_t)value;
}

void koth_config_parse(koth_config_t *cfg, koth_key_t key, const uint16_t *text, int32_t len) {
    int32_t *f = field_of(cfg, key);
    if (f == NULL)
        return;
    range_t r = range_of(key);
    *f = koth_parse_int(text, len, r.def, r.lo, r.hi);
}

// ---- presence ----

static bool finite_f(float v) {
    return v - v == 0.0f;  // false for NaN and infinities
}

bool koth_zone_contains(const koth_point_t *centre, int32_t radius_cm, float x, float z) {
    if (radius_cm < 0 || !finite_f(x) || !finite_f(z))
        return false;
    const float r = (float)radius_cm;
    float dx = (x - centre->x) * 100.0f;
    float dz = (z - centre->z) * 100.0f;
    return dx * dx + dz * dz <= r * r;
}

bool koth_in_any_zone(const koth_point_t centre[KOTH_TEAMS], int32_t radius_cm, float x, float z) {
    for (int i = 0; i < KOTH_TEAMS; i++)
        if (koth_zone_contains(&centre[i], radius_cm, x, z))
            return true;
    return false;
}

float koth_speed_factor(int32_t speed_permille) { return (float)speed_permille / 1000.0f; }

float koth_halo_scale(int32_t radius_cm) { return (float)radius_cm / (float)KOTH_HALO_R0_CM; }

static bool near_f(float a, float b) { return a - b <= KOTH_HALO_MATCH_M && b - a <= KOTH_HALO_MATCH_M; }

bool koth_halo_match(const koth_vec3_t *position, int32_t count, const koth_vec3_t centre[KOTH_TEAMS], bool overflow,
                     koth_halo_match_t *out) {
    *out = (koth_halo_match_t){{0, 0}, {-1, -1}};
    for (int32_t i = 0; i < count; i++)
        for (int t = 0; t < KOTH_TEAMS; t++)
            if (near_f(position[i].x, centre[t].x) && near_f(position[i].y, centre[t].y) && near_f(position[i].z, centre[t].z)) {
                out->matches[t]++;
                out->pick[t] = i;
            }
    return !overflow && out->matches[KOTH_BLUE] == 1 && out->matches[KOTH_RED] == 1;
}

void koth_presence_compute(const koth_sample_t *samples, int32_t count, const koth_point_t centre[KOTH_TEAMS],
                           int32_t radius_cm, koth_presence_t *out) {
    *out = (koth_presence_t){0};
    if (samples == NULL || radius_cm < 0)
        return;
    for (int32_t i = 0; i < count; i++) {
        const koth_sample_t *s = &samples[i];
        if (!s->alive || s->team < 0 || s->team >= KOTH_TEAMS)
            continue;
        for (int z = 0; z < KOTH_TEAMS; z++) {
            if (!koth_zone_contains(&centre[z], radius_cm, s->x, s->z))
                continue;
            if (s->team == z)
                out->owner_inside[z] = true;
            else
                out->enemy_inside[z] = true;
        }
    }
}

// ---- end rules ----

koth_decision_t koth_decide(const koth_config_t *cfg, koth_phase_t phase, int32_t blue_ms, int32_t red_ms,
                            int32_t elapsed_ms) {
    koth_decision_t d = {phase, KOTH_WIN_NONE};
    if (phase >= KOTH_PHASE_DONE || elapsed_ms < 0)
        return d;
    const int64_t c = cfg->capture_ms, a = blue_ms, b = red_ms;
    const bool blue = a >= c, red = b >= c;
    if (blue || red) {
        d.phase = KOTH_PHASE_DONE;
        d.winner = blue && red ? KOTH_WIN_DRAW : blue ? KOTH_WIN_BLUE : KOTH_WIN_RED;
        return d;
    }
    if (d.phase == KOTH_PHASE_NORMAL) {
        if (elapsed_ms < KOTH_NORMAL_MS)
            return d;
        const int32_t pa = koth_percent(blue_ms, cfg->capture_ms), pb = koth_percent(red_ms, cfg->capture_ms);
        if (pa != pb) {
            d.phase = KOTH_PHASE_DONE;
            d.winner = pa > pb ? KOTH_WIN_BLUE : KOTH_WIN_RED;
            return d;
        }
        d.phase = KOTH_PHASE_OVERTIME;
    }
    const int64_t lead = a > b ? a - b : b - a;
    if (lead * 100 >= c * cfg->lead_percent) {
        d.phase = KOTH_PHASE_DONE;
        d.winner = a > b ? KOTH_WIN_BLUE : KOTH_WIN_RED;
    } else if ((int64_t)elapsed_ms >= (int64_t)KOTH_NORMAL_MS + cfg->overtime_max_ms) {
        d.phase = KOTH_PHASE_DONE;
        d.winner = KOTH_WIN_DRAW;
    }
    return d;
}

// ---- observation and simulation ----

// Observed fill at server time `ts`, clamped to the current observation. Each segment of the history has slope
// 0 or 1 per zone.
static int64_t fill_at(const koth_t *k, int32_t ts, int z) {
    const koth_point_fill_t *h = k->history;
    const int32_t n = k->history_len;
    if (n == 0)
        return k->fill[z];
    if (diff32(ts, h[0].ts) <= 0)
        return h[0].fill[z];
    for (int32_t i = n - 1; i >= 0; i--) {
        if (diff32(ts, h[i].ts) >= 0) {
            if (i == n - 1 || h[i + 1].fill[z] == h[i].fill[z])
                return h[i].fill[z];
            return h[i].fill[z] + diff32(ts, h[i].ts);
        }
    }
    return h[0].fill[z];
}

static void history_push(koth_t *k, int32_t ts) {
    koth_point_fill_t *h = k->history;
    int32_t n = k->history_len;
    if (n > 0 && h[n - 1].ts == ts)
        return;
    bool same_slopes = n >= 2;
    for (int z = 0; same_slopes && z < KOTH_TEAMS; z++)
        same_slopes = (h[n - 1].fill[z] == h[n - 2].fill[z]) == (k->fill[z] == h[n - 1].fill[z]);
    if (same_slopes) {
        n--;
    } else if (n == KOTH_HISTORY) {
        for (int32_t i = 1; i < n; i++)
            h[i - 1] = h[i];
        n--;
    }
    h[n].ts = ts;
    for (int z = 0; z < KOTH_TEAMS; z++)
        h[n].fill[z] = k->fill[z];
    k->history_len = n + 1;
}

// Fixes the anchor once the observation has reached its timestamp.
static void settle_anchor(koth_t *k) {
    if (!k->anchor_open || k->history_len == 0 || diff32(k->history[k->history_len - 1].ts, k->anchor_ts) < 0)
        return;
    for (int z = 0; z < KOTH_TEAMS; z++)
        k->anchor[z] = fill_at(k, k->anchor_ts, z);
    k->anchor_open = false;
}

// A room value `ms` valid at `ts`: the simulation continues from it.
static void set_anchor(koth_t *k, const int32_t ms[KOTH_TEAMS], int32_t ts) {
    for (int z = 0; z < KOTH_TEAMS; z++)
        k->base[z] = ms[z];
    k->anchor_ts = ts;
    k->anchor_open = true;
    settle_anchor(k);
}

// Stops the simulation at `ms` (DONE: progress no longer moves).
static void freeze(koth_t *k, const int32_t ms[KOTH_TEAMS]) {
    for (int z = 0; z < KOTH_TEAMS; z++) {
        k->base[z] = ms[z];
        k->anchor[z] = k->fill[z];
    }
    k->anchor_open = false;
}

int32_t koth_sim_ms(const koth_t *k, int32_t zone) {
    if (zone < 0 || zone >= KOTH_TEAMS)
        return 0;
    int64_t ms = k->base[zone];
    if (!k->anchor_open)
        ms += k->fill[zone] - k->anchor[zone];
    return ms < 0 ? 0 : ms > k->cfg.capture_ms ? k->cfg.capture_ms : (int32_t)ms;
}

static void sim_all(const koth_t *k, int32_t out[KOTH_TEAMS]) {
    for (int z = 0; z < KOTH_TEAMS; z++)
        out[z] = koth_sim_ms(k, z);
}

// Moves the observation to `to`. The interval counts, with the occupancy of the previous step, if the battle was
// running at both ends.
static void advance(koth_t *k, int32_t to, bool running) {
    const int32_t ms = diff32(to, k->last_tick);
    if (k->pending && running && phase_of(k->state) != KOTH_PHASE_DONE) {
        for (int z = 0; z < KOTH_TEAMS; z++) {
            if (zone_capturing(k->pending_bits, z))
                k->fill[z] += ms;
        }
    }
    k->last_tick = to;
    history_push(k, to);
    settle_anchor(k);
}

// Runs the end rules at server time `ts`. The authority applies the result; another client keeps a candidate,
// and only for a boundary it observed.
static void evaluate(koth_t *k, int32_t ts, int32_t elapsed, bool observed) {
    if (elapsed < 0)
        return;
    int32_t ms[KOTH_TEAMS];
    sim_all(k, ms);
    koth_phase_t phase = phase_of(k->state);
    if (k->is_master) {
        koth_decision_t d = koth_decide(&k->cfg, phase, ms[KOTH_BLUE], ms[KOTH_RED], elapsed);
        if (d.phase <= phase)
            return;
        k->state = (k->state & KOTH_ST_OCCUPANCY) | result_bits(d.phase, d.winner);
        k->decided_ts = ts;
        if (d.phase == KOTH_PHASE_DONE) {
            freeze(k, ms);
            k->ms[KOTH_BLUE] = ms[KOTH_BLUE];
            k->ms[KOTH_RED] = ms[KOTH_RED];
        }
        return;
    }
    if (!observed || phase == KOTH_PHASE_DONE)
        return;
    if (k->cand.phase > phase)
        phase = k->cand.phase;
    const int64_t boundary =
        phase == KOTH_PHASE_NORMAL ? KOTH_NORMAL_MS : (int64_t)KOTH_NORMAL_MS + k->cfg.overtime_max_ms;
    if (elapsed >= boundary) {
        const int32_t at = (int32_t)((uint32_t)ts - (uint32_t)(elapsed - (int32_t)boundary));
        if (diff32(at, k->observe_start) < 0)
            return;
    }
    koth_decision_t d = koth_decide(&k->cfg, phase, ms[KOTH_BLUE], ms[KOTH_RED], elapsed);
    if (d.phase <= phase)
        return;
    k->cand = d;
    k->cand_from = phase;
    k->cand_ts = ts;
    k->cand_ms[KOTH_BLUE] = ms[KOTH_BLUE];
    k->cand_ms[KOTH_RED] = ms[KOTH_RED];
}

static void clear_candidate(koth_t *k) {
    k->cand = (koth_decision_t){KOTH_PHASE_NORMAL, KOTH_WIN_NONE};
}

// ---- lifecycle ----

void koth_init(koth_t *k, const koth_config_t *cfg, const koth_point_t centre[KOTH_TEAMS]) {
    *k = (koth_t){0};
    k->cfg = *cfg;
    koth_config_clamp(&k->cfg);
    for (int z = 0; z < KOTH_TEAMS; z++)
        k->centre[z] = centre[z];
}

void koth_reset(koth_t *k) {
    koth_config_t cfg = k->cfg;
    koth_point_t centre[KOTH_TEAMS] = {k->centre[KOTH_BLUE], k->centre[KOTH_RED]};
    koth_init(k, &cfg, centre);
}

// ---- step ----

void koth_step(koth_t *k, const koth_input_t *in) {
    if (!in->connected) {
        k->observing = false;
        k->pending = false;
        return;
    }
    const int32_t now = in->now, elapsed = in->elapsed_ms;
    const int32_t dt = diff32(now, k->last_tick);
    const bool observed = k->observing && dt >= 0 && dt <= KOTH_MAX_OBSERVE_MS;
    if (!observed) {  // a new observation: what happened before `now` adds nothing
        k->observing = true;
        k->observe_start = now;
        k->history_len = 0;
        k->last_tick = now;
        history_push(k, now);
        settle_anchor(k);
    } else if (dt > 0) {
        // Split at the time limits, so progress after a limit does not affect the decision at it.
        const int64_t limits[2] = {KOTH_NORMAL_MS, (int64_t)KOTH_NORMAL_MS + k->cfg.overtime_max_ms};
        for (int i = 0; i < 2 && elapsed >= 0; i++) {
            const int64_t offset = limits[i] - ((int64_t)elapsed - dt);  // from last step's time
            const int64_t left = (int64_t)elapsed - limits[i];
            const int32_t at = (int32_t)((uint32_t)now - (uint32_t)(int32_t)left);
            if (offset <= 0 || left <= 0 || diff32(at, k->last_tick) <= 0)
                continue;
            advance(k, at, in->running);
            if (k->pending && in->running)
                evaluate(k, at, (int32_t)limits[i], true);
        }
        advance(k, now, in->running);
    }
    if (in->running)
        evaluate(k, now, elapsed, observed);

    // Not running publishes no occupancy, so readers and a new master do not advance either.
    uint32_t bits = 0;
    if (in->running && in->presence != NULL) {
        for (int z = 0; z < KOTH_TEAMS; z++) {
            if (in->presence->owner_inside[z])
                bits |= KOTH_ST_OWNER(z);
            if (in->presence->enemy_inside[z])
                bits |= KOTH_ST_ENEMY(z);
        }
    }
    k->pending_bits = bits;
    k->pending = in->running;
    if (k->is_master) {
        k->state = (k->state & ~KOTH_ST_OCCUPANCY) | bits;
        sim_all(k, k->ms);
    }
}

// ---- master ----

void koth_takeover(koth_t *k, int32_t now) {
    if (k->is_master)
        return;
    k->is_master = true;
    k->repair = false;
    k->must_publish = true;
    k->last_publish = now;
    // Continue from the simulation: the room value plus what this client observed since.
    k->state = ((k->have_room ? (uint32_t)k->room.state : 0u) & KOTH_ST_OCCUPANCY) | k->room_result;
    sim_all(k, k->ms);
    if (k->cand.phase > phase_of(k->state)) {  // decided during the gap
        k->state = (k->state & KOTH_ST_OCCUPANCY) | result_bits(k->cand.phase, k->cand.winner);
        k->decided_ts = k->cand_ts;
        if (k->cand.phase == KOTH_PHASE_DONE) {
            k->ms[KOTH_BLUE] = max32(k->cand_ms[KOTH_BLUE], k->have_room ? k->room.blue_ms : 0);
            k->ms[KOTH_RED] = max32(k->cand_ms[KOTH_RED], k->have_room ? k->room.red_ms : 0);
            freeze(k, k->ms);
        }
    }
    clear_candidate(k);
}

void koth_step_down(koth_t *k) {
    if (!k->is_master)
        return;
    k->is_master = false;
    k->must_publish = false;
    k->repair = false;
    const int32_t room_ms[KOTH_TEAMS] = {k->have_room ? k->room.blue_ms : 0, k->have_room ? k->room.red_ms : 0};
    const koth_phase_t phase = phase_of(k->state), published = phase_of(k->room_result);
    if (phase > published) {  // never written: back to a hidden candidate
        k->cand = (koth_decision_t){phase, winner_of(k->state)};
        k->cand_from = published;
        k->cand_ts = k->decided_ts;
        k->cand_ms[KOTH_BLUE] = k->ms[KOTH_BLUE];
        k->cand_ms[KOTH_RED] = k->ms[KOTH_RED];
        if (phase == KOTH_PHASE_DONE)
            set_anchor(k, room_ms, k->have_room ? k->room.ts : k->last_tick);
    }
    k->state = ((k->have_room ? (uint32_t)k->room.state : 0u) & KOTH_ST_OCCUPANCY) | k->room_result;
    k->ms[KOTH_BLUE] = room_ms[KOTH_BLUE];
    k->ms[KOTH_RED] = room_ms[KOTH_RED];
}

void koth_tick(koth_t *k, int32_t now, const koth_presence_t *presence, bool running) {
    const koth_input_t in = {now, KOTH_NO_ELAPSED, true, running, presence};
    koth_step(k, &in);
}

bool koth_set_phase(koth_t *k, koth_phase_t phase, koth_winner_t winner) {
    if (!k->is_master || (unsigned)phase > KOTH_PHASE_DONE || (unsigned)winner > KOTH_WIN_DRAW)
        return false;
    const koth_phase_t current = phase_of(k->state);
    if (phase < current || (current == KOTH_PHASE_DONE && winner != winner_of(k->state)))
        return false;
    if (phase > current)
        k->decided_ts = k->last_tick;
    k->state = (k->state & KOTH_ST_OCCUPANCY) | result_bits(phase, winner);
    if (phase == KOTH_PHASE_DONE)
        freeze(k, k->ms);
    return true;
}

koth_decision_t koth_published(const koth_t *k) {
    return (koth_decision_t){phase_of(k->room_result), winner_of(k->room_result)};
}

bool koth_decision_published(const koth_t *k) {
    return phase_of(k->room_result) == KOTH_PHASE_DONE;
}

static bool publish_due(const koth_t *k, int32_t now) {
    if (k->must_publish || !k->have_room || k->state != (uint32_t)k->room.state)
        return true;
    const int32_t room_ms[KOTH_TEAMS] = {k->room.blue_ms, k->room.red_ms};
    bool moved = false;
    for (int z = 0; z < KOTH_TEAMS; z++) {
        if (k->ms[z] >= k->cfg.capture_ms && room_ms[z] < k->cfg.capture_ms)
            return true;
        moved = moved || k->ms[z] != room_ms[z];
    }
    // A negative age means the clock went back: publish rather than stall.
    int32_t age = diff32(now, k->room.ts);
    if (moved && (age >= KOTH_PUBLISH_MS || age < 0))
        return true;
    if (phase_of(k->state) != KOTH_PHASE_DONE && age >= KOTH_HEARTBEAT_MS)
        return true;
    int32_t since = diff32(now, k->last_publish);
    return k->repair && (since >= KOTH_PUBLISH_MS || since < 0);
}

bool koth_publish_prepare(const koth_t *k, int32_t now, koth_snapshot_t *out) {
    if (!k->is_master || !publish_due(k, now))
        return false;
    out->seq = (int32_t)((uint32_t)k->room.seq + 1u);
    out->state = (int32_t)k->state;
    out->ts = now;
    out->blue_ms = k->ms[KOTH_BLUE];
    out->red_ms = k->ms[KOTH_RED];
    return true;
}

void koth_publish_commit(koth_t *k, const koth_snapshot_t *written) {
    if (!k->is_master || (k->have_room && diff32(written->seq, k->room.seq) <= 0))
        return;
    k->room = *written;
    k->have_room = true;
    k->room_result = (uint32_t)written->state & RESULT_BITS;
    const int32_t ms[KOTH_TEAMS] = {written->blue_ms, written->red_ms};
    if (phase_of(k->state) == KOTH_PHASE_DONE)
        freeze(k, ms);
    else
        set_anchor(k, ms, written->ts);
    k->last_publish = written->ts;
    k->must_publish = false;
    k->repair = false;
}

// ---- snapshots ----

static koth_snapshot_t sanitize(const koth_t *k, const koth_snapshot_t *in) {
    koth_snapshot_t s = *in;
    uint32_t state = (uint32_t)in->state & KOTH_ST_MASK;
    if (phase_of(state) > KOTH_PHASE_DONE)  // undefined value 3
        state = (state & ~(3u << KOTH_ST_PHASE_SHIFT)) | ((uint32_t)KOTH_PHASE_DONE << KOTH_ST_PHASE_SHIFT);
    s.state = (int32_t)state;
    s.blue_ms = clamp32(in->blue_ms, 0, k->cfg.capture_ms);
    s.red_ms = clamp32(in->red_ms, 0, k->cfg.capture_ms);
    return s;
}

static bool same_snapshot(const koth_snapshot_t *a, const koth_snapshot_t *b) {
    return a->seq == b->seq && a->state == b->state && a->ts == b->ts && a->blue_ms == b->blue_ms &&
           a->red_ms == b->red_ms;
}

// Phases only go forward and a DONE result is never rewritten.
static void note_room_result(koth_t *k, const koth_snapshot_t *s) {
    const koth_phase_t phase = phase_of((uint32_t)s->state), known = phase_of(k->room_result);
    if (phase > known || (phase == known && known != KOTH_PHASE_DONE))
        k->room_result = (uint32_t)s->state & RESULT_BITS;
}

// The master stays the authority: a foreign write only moves seq forward and never lowers anything.
static koth_rx_t master_receive(koth_t *k, const koth_snapshot_t *s) {
    if (!k->have_room)
        return KOTH_RX_IGNORED;  // the first publish is still due
    if (same_snapshot(s, &k->room))
        return KOTH_RX_IGNORED;
    if (diff32(s->seq, k->room.seq) >= 0) {
        k->room = *s;
        note_room_result(k, s);
        const bool was_done = phase_of(k->state) == KOTH_PHASE_DONE;
        if (phase_of(k->room_result) >= phase_of(k->state))
            k->state = (k->state & KOTH_ST_OCCUPANCY) | k->room_result;
        const bool done = phase_of(k->state) == KOTH_PHASE_DONE;
        if (!was_done && (s->blue_ms > k->ms[KOTH_BLUE] || s->red_ms > k->ms[KOTH_RED] || done)) {
            k->ms[KOTH_BLUE] = max32(k->ms[KOTH_BLUE], s->blue_ms);
            k->ms[KOTH_RED] = max32(k->ms[KOTH_RED], s->red_ms);
            if (done)
                freeze(k, k->ms);
            else
                set_anchor(k, k->ms, k->last_tick);
        }
    }
    k->repair = true;
    return KOTH_RX_REPAIR;
}

// Drops a candidate the room contradicts.
static void check_candidate(koth_t *k, const koth_snapshot_t *s) {
    if (k->cand.phase == KOTH_PHASE_NORMAL)
        return;
    const koth_phase_t room = phase_of(k->room_result);
    if (room == KOTH_PHASE_DONE || (room == KOTH_PHASE_OVERTIME && k->cand_from == KOTH_PHASE_NORMAL) ||
        (diff32(s->ts, k->cand_ts) > 0 && phase_of((uint32_t)s->state) != k->cand.phase))
        clear_candidate(k);
}

koth_rx_t koth_on_snapshot(koth_t *k, const koth_snapshot_t *snap) {
    koth_snapshot_t s = sanitize(k, snap);
    if (k->is_master)
        return master_receive(k, &s);
    koth_rx_t result = KOTH_RX_ACCEPTED;
    if (k->have_room && diff32(s.seq, k->room.seq) <= 0) {
        if (s.seq == k->room.seq || diff32(s.ts, k->room.ts) <= KOTH_RESYNC_MS)
            return KOTH_RX_IGNORED;
        result = KOTH_RX_RESYNC;
        k->shown_ms[KOTH_BLUE] = 0;
        k->shown_ms[KOTH_RED] = 0;
    }
    const bool was_done = phase_of(k->room_result) == KOTH_PHASE_DONE;
    k->room = s;
    k->have_room = true;
    note_room_result(k, &s);
    k->state = ((uint32_t)s.state & KOTH_ST_OCCUPANCY) | k->room_result;
    if (!was_done) {
        k->ms[KOTH_BLUE] = s.blue_ms;
        k->ms[KOTH_RED] = s.red_ms;
        if (phase_of(k->room_result) == KOTH_PHASE_DONE)
            freeze(k, k->ms);
        else
            set_anchor(k, k->ms, s.ts);
    }
    check_candidate(k, &s);
    return result;
}

bool koth_room_current(int32_t snap_ts, int32_t start) {
    return diff32(snap_ts, start) >= -KOTH_STALE_SLACK_MS;
}

bool koth_zones_live(const koth_t *k) {
    return phase_of(k->state) != KOTH_PHASE_DONE;
}

// ---- view ----

int32_t koth_percent(int32_t ms, int32_t capture_ms) {
    if (capture_ms <= 0 || ms <= 0)
        return 0;
    int64_t pct = (int64_t)ms * 100 / capture_ms;
    return pct > 100 ? 100 : (int32_t)pct;
}

void koth_view(koth_t *k, int32_t now, koth_view_t *out) {
    *out = (koth_view_t){0};
    out->valid = k->is_master || k->have_room;
    out->cfg = k->cfg;
    out->phase = phase_of(k->state);
    out->winner = winner_of(k->state);
    out->seq = k->room.seq;
    out->published = koth_decision_published(k);
    for (int z = 0; z < KOTH_TEAMS; z++) {
        int32_t ms = k->ms[z];
        if (ms >= k->cfg.capture_ms && out->valid)
            out->status[z] = KOTH_COMPLETE;
        else if (k->state & KOTH_ST_ENEMY(z))
            out->status[z] = KOTH_CONTESTED;
        else if (k->state & KOTH_ST_OWNER(z))
            out->status[z] = KOTH_CAPTURING;
        else
            out->status[z] = KOTH_IDLE;

        // Display only: never written back to ms.
        int32_t shown = ms;
        if (!k->is_master && out->status[z] == KOTH_CAPTURING && out->phase != KOTH_PHASE_DONE)
            shown = clamp32(ms + clamp32(diff32(now, k->room.ts), 0, KOTH_EXTRAPOLATE_MS), 0, k->cfg.capture_ms);
        if (shown > k->shown_ms[z])
            k->shown_ms[z] = shown;

        out->centre[z] = k->centre[z];
        out->ms[z] = ms;
        out->shown_ms[z] = k->shown_ms[z];
        out->percent[z] = koth_percent(ms, k->cfg.capture_ms);
        out->shown_percent[z] = koth_percent(k->shown_ms[z], k->cfg.capture_ms);
    }
}
