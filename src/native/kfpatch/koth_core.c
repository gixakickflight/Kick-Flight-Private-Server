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

static void credit(koth_t *k, uint32_t bits, int32_t ms) {
    for (int z = 0; z < KOTH_TEAMS; z++) {
        if (zone_capturing(bits, z))
            k->ms[z] = clamp32(k->ms[z] + ms, 0, k->cfg.capture_ms);
    }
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
    case KOTH_KEY_RADIUS_CM: return (range_t){600, 300, 1500};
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

// ---- master ----

void koth_takeover(koth_t *k, int32_t now) {
    if (k->is_master)
        return;
    k->is_master = true;
    k->pending = false;
    k->repair = false;
    k->must_publish = true;
    k->last_tick = now;
    k->last_publish = now;
    // Seed from the room, never from local values, so the gap cannot be credited twice.
    k->ms[KOTH_BLUE] = k->have_room ? k->room.blue_ms : 0;
    k->ms[KOTH_RED] = k->have_room ? k->room.red_ms : 0;
    k->state = k->have_room ? (uint32_t)k->room.state : 0;
    if (k->have_room && phase_of(k->state) != KOTH_PHASE_DONE)
        credit(k, k->state, clamp32(diff32(now, k->room.ts), 0, KOTH_MAX_STEP_MS));
}

void koth_step_down(koth_t *k) {
    k->is_master = false;
    k->pending = false;
    k->must_publish = false;
    k->repair = false;
}

void koth_tick(koth_t *k, int32_t now, const koth_presence_t *presence, bool running) {
    if (!k->is_master)
        return;
    int32_t delta = clamp32(diff32(now, k->last_tick), 0, KOTH_MAX_STEP_MS);
    if (running && k->pending && phase_of(k->state) != KOTH_PHASE_DONE)
        credit(k, k->pending_bits, delta);
    k->last_tick = now;

    // Not running publishes no occupancy, so readers and a new master do not advance either.
    uint32_t bits = 0;
    if (running && presence != NULL) {
        for (int z = 0; z < KOTH_TEAMS; z++) {
            if (presence->owner_inside[z])
                bits |= KOTH_ST_OWNER(z);
            if (presence->enemy_inside[z])
                bits |= KOTH_ST_ENEMY(z);
        }
    }
    k->state = (k->state & ~KOTH_ST_OCCUPANCY) | bits;
    k->pending_bits = bits;
    k->pending = running;
}

bool koth_set_phase(koth_t *k, koth_phase_t phase, koth_winner_t winner) {
    if (!k->is_master || (unsigned)phase > KOTH_PHASE_DONE || (unsigned)winner > KOTH_WIN_DRAW)
        return false;
    k->state = (k->state & KOTH_ST_OCCUPANCY) | ((uint32_t)phase << KOTH_ST_PHASE_SHIFT) |
               ((uint32_t)winner << KOTH_ST_WINNER_SHIFT);
    return true;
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

// The master stays the authority: a foreign write only moves seq forward and never lowers anything.
static koth_rx_t master_receive(koth_t *k, const koth_snapshot_t *s) {
    if (!k->have_room)
        return KOTH_RX_IGNORED;  // the first publish is still due
    if (same_snapshot(s, &k->room))
        return KOTH_RX_IGNORED;
    if (diff32(s->seq, k->room.seq) >= 0) {
        k->room = *s;
        if (s->blue_ms > k->ms[KOTH_BLUE])
            k->ms[KOTH_BLUE] = s->blue_ms;
        if (s->red_ms > k->ms[KOTH_RED])
            k->ms[KOTH_RED] = s->red_ms;
        if (phase_of((uint32_t)s->state) > phase_of(k->state))
            k->state = (k->state & KOTH_ST_OCCUPANCY) | ((uint32_t)s->state & ~KOTH_ST_OCCUPANCY);
    }
    k->repair = true;
    return KOTH_RX_REPAIR;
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
    k->room = s;
    k->have_room = true;
    k->state = (uint32_t)s.state;
    k->ms[KOTH_BLUE] = s.blue_ms;
    k->ms[KOTH_RED] = s.red_ms;
    return result;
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
