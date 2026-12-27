// koth_bots: see koth_bots.h. No libm: this base of libkfpatch does not link it.
#include "koth_bots.h"

#include <stddef.h>

typedef struct {
    const koth_bot_input_t *in;
    koth_bot_config_t cfg;
    int32_t ally_count, enemy_count;
} ctx_t;

static bool finite_f(float v) {
    return v - v == 0.0f;  // false for NaN and infinities
}

static bool finite_pt(koth_point_t p) {
    return finite_f(p.x) && finite_f(p.z);
}

static float setting(const koth_bot_config_t *raw, uint32_t bit, float v, float def, float lo, float hi) {
    if (raw == NULL || !(raw->present & bit) || !finite_f(v))
        return def;
    return v < lo ? lo : v > hi ? hi : v;
}

koth_bot_config_t koth_bot_config_resolve(const koth_bot_config_t *raw) {
    static const koth_bot_config_t none = {0};
    const koth_bot_config_t *r = raw != NULL ? raw : &none;
    koth_bot_config_t c;
    c.present = KOTH_BOT_HAS_CAPTURE | KOTH_BOT_HAS_DEFEND | KOTH_BOT_HAS_BLOCK | KOTH_BOT_HAS_FIGHT |
                KOTH_BOT_HAS_INTERVAL;
#define WEIGHT(field, bit) \
    c.field = setting(r, bit, r->field, KOTH_BOT_WEIGHT_DEFAULT, KOTH_BOT_WEIGHT_MIN, KOTH_BOT_WEIGHT_MAX)
    WEIGHT(capture, KOTH_BOT_HAS_CAPTURE);
    WEIGHT(defend, KOTH_BOT_HAS_DEFEND);
    WEIGHT(block, KOTH_BOT_HAS_BLOCK);
    WEIGHT(fight, KOTH_BOT_HAS_FIGHT);
#undef WEIGHT
    c.decision_interval_ms = setting(r, KOTH_BOT_HAS_INTERVAL, r->decision_interval_ms, KOTH_BOT_INTERVAL_DEFAULT_MS,
                                     KOTH_BOT_INTERVAL_MIN_MS, KOTH_BOT_INTERVAL_MAX_MS);
    return c;
}

uint32_t koth_bot_pack(const koth_bot_packed_t *v) {
#define PACKED(f, max) ((uint32_t)((f) < 0 ? 0 : (f) > (max) ? (max) : (f)))
    return PACKED(v->capture, KOTH_BOT_PACKED_WEIGHT_MAX) | PACKED(v->defend, KOTH_BOT_PACKED_WEIGHT_MAX) << 7 |
           PACKED(v->block, KOTH_BOT_PACKED_WEIGHT_MAX) << 14 | PACKED(v->fight, KOTH_BOT_PACKED_WEIGHT_MAX) << 21 |
           PACKED(v->step, KOTH_BOT_PACKED_STEP_MAX) << 28;
#undef PACKED
}

koth_bot_packed_t koth_bot_unpack(uint32_t value) {
    int32_t w[4];
    for (int i = 0; i < 4; i++) {
        w[i] = (int32_t)(value >> (7 * i) & 0x7Fu);
        if (w[i] > KOTH_BOT_PACKED_WEIGHT_MAX)
            w[i] = KOTH_BOT_PACKED_WEIGHT_MAX;
    }
    return (koth_bot_packed_t){w[0], w[1], w[2], w[3], (int32_t)(value >> 28)};
}

koth_bot_config_t koth_bot_config_unpack(uint32_t value) {
    koth_bot_packed_t p = koth_bot_unpack(value);
    const float unit = (float)KOTH_BOT_PACKED_WEIGHT_DEFAULT;
    koth_bot_config_t raw = {KOTH_BOT_HAS_CAPTURE | KOTH_BOT_HAS_DEFEND | KOTH_BOT_HAS_BLOCK | KOTH_BOT_HAS_FIGHT |
                                 KOTH_BOT_HAS_INTERVAL,
                             (float)p.capture / unit, (float)p.defend / unit, (float)p.block / unit,
                             (float)p.fight / unit, (float)((p.step + 1) * 500)};
    return koth_bot_config_resolve(&raw);
}

koth_bot_config_t koth_bot_config_parse(const uint16_t *text, int32_t len) {
    const koth_bot_packed_t def = {50, 50, 50, 50, KOTH_BOT_PACKED_STEP_DEFAULT};
    if (text == NULL || len <= 0 || len > 10)
        return koth_bot_config_unpack(koth_bot_pack(&def));
    uint64_t v = 0;
    for (int32_t i = 0; i < len; i++) {
        if (text[i] < '0' || text[i] > '9')
            return koth_bot_config_unpack(koth_bot_pack(&def));
        v = v * 10u + (uint64_t)(text[i] - '0');
    }
    return koth_bot_config_unpack(v > UINT32_MAX ? koth_bot_pack(&def) : (uint32_t)v);
}

// ---- Geometry ----

static float dist2(koth_point_t a, koth_point_t b) {
    float dx = a.x - b.x, dz = a.z - b.z;
    float d = dx * dx + dz * dz;
    return finite_f(d) ? d : 1e30f;
}

static float root(float v) {
    if (!(v > 0.0f) || !finite_f(v))
        return 0.0f;
    float r = v > 1.0f ? v : 1.0f;  // starts above the root: Newton decreases monotonically
    for (int i = 0; i < 80; i++) {
        float next = 0.5f * (r + v / r);
        if (!(next < r))
            break;
        r = next;
    }
    return r;
}

static float zone_radius(const koth_bot_zone_t *z) {
    return z->radius_cm > 0 && finite_pt(z->centre) ? (float)z->radius_cm / 100.0f : 0.0f;
}

static float usable_radius(const koth_bot_zone_t *z) {
    float r = zone_radius(z);
    float margin = r * 0.25f;
    return r - (margin < KOTH_BOT_ZONE_MARGIN_M ? margin : KOTH_BOT_ZONE_MARGIN_M);
}

static bool inside(koth_point_t p, const koth_bot_zone_t *z, float scale) {
    float r = zone_radius(z) * scale;
    return r > 0.0f && finite_pt(p) && dist2(p, z->centre) <= r * r;
}

// `p` pulled into the circle of radius r around c.
static koth_point_t clamp_disc(koth_point_t p, koth_point_t c, float r) {
    float d2 = dist2(p, c);
    if (d2 <= r * r)
        return p;
    float s = r / root(d2);
    return (koth_point_t){c.x + (p.x - c.x) * s, c.z + (p.z - c.z) * s};
}

static uint32_t mix(uint32_t h) {
    h ^= h >> 16;
    h *= 0x7feb352du;
    h ^= h >> 15;
    h *= 0x846ca68bu;
    return h ^ (h >> 16);
}

// A point of the zone for this bot and time slot, away from the centre; reachable if the bot is already inside.
static koth_point_t roam_point(const ctx_t *x, const koth_bot_player_t *bot, const koth_bot_zone_t *z) {
    const koth_bot_input_t *in = x->in;
    float r = usable_radius(z);
    if (!(r > 0.0f))
        return finite_pt(z->centre) ? z->centre : (koth_point_t){0.0f, 0.0f};

    uint32_t clock = (uint32_t)in->now_ms + (uint32_t)bot->id * 617u;  // staggers the bots
    uint32_t h = mix(in->seed ^ mix((uint32_t)bot->id) ^ mix(clock / KOTH_BOT_ROAM_MS + 0x9e3779b9u));
    float ux = 0.6f, uz = 0.0f;
    for (int i = 0; i < 16; i++) {  // rejection sampling of the ring 0.3..1
        h = mix(h + 0x9e3779b9u);
        float a = (float)(h & 0xFFFFu) / 32767.5f - 1.0f;
        float b = (float)(h >> 16) / 32767.5f - 1.0f;
        float d = a * a + b * b;
        if (d <= 1.0f && d >= 0.09f) {
            ux = a;
            uz = b;
            break;
        }
    }
    koth_point_t p = {z->centre.x + ux * r, z->centre.z + uz * r};
    if (!inside(bot->pos, z, 1.0f))
        return p;  // travelling there

    float speed = finite_f(in->move_speed_mps) && in->move_speed_mps > 0.0f ? in->move_speed_mps
                                                                            : KOTH_BOT_DEFAULT_SPEED_MPS;
    float mult = finite_f(in->speed_multiplier) && in->speed_multiplier > 0.0f ? in->speed_multiplier : 1.0f;
    mult = mult < 0.1f ? 0.1f : mult > 3.0f ? 3.0f : mult;
    uint32_t left = KOTH_BOT_ROAM_MS - clock % KOTH_BOT_ROAM_MS;
    if (left < 500u)
        left = 500u;
    float reach = speed * mult * (float)left / 1000.0f;

    koth_point_t from = clamp_disc(bot->pos, z->centre, r);
    float d2 = dist2(p, from);
    if (d2 > reach * reach) {
        float s = reach / root(d2);
        p = (koth_point_t){from.x + (p.x - from.x) * s, from.z + (p.z - from.z) * s};
    }
    return p;
}

// ---- Enemies ----

static int32_t find_enemy(const ctx_t *x, int32_t id) {
    if (id == KOTH_BOT_NO_TARGET)
        return -1;
    for (int32_t i = 0; i < x->enemy_count; i++) {
        const koth_bot_player_t *e = &x->in->enemies[i];
        if (e->id == id && e->alive && finite_pt(e->pos))
            return i;
    }
    return -1;
}

// Nearest living enemy to `from` (lowest id on a tie), optionally only those inside `zone` scaled by `scale`.
static int32_t nearest_enemy(const ctx_t *x, koth_point_t from, const koth_bot_zone_t *zone, float scale) {
    int32_t best = -1;
    float best_d = 0.0f;
    for (int32_t i = 0; i < x->enemy_count; i++) {
        const koth_bot_player_t *e = &x->in->enemies[i];
        if (!e->alive || !finite_pt(e->pos) || (zone != NULL && !inside(e->pos, zone, scale)))
            continue;
        float d = dist2(from, e->pos);
        if (best < 0 || d < best_d || (d == best_d && e->id < x->in->enemies[best].id)) {
            best = i;
            best_d = d;
        }
    }
    return best;
}

static int32_t count_enemies(const ctx_t *x, const koth_bot_zone_t *zone, float scale) {
    int32_t n = 0;
    for (int32_t i = 0; i < x->enemy_count; i++)
        n += x->in->enemies[i].alive && inside(x->in->enemies[i].pos, zone, scale);
    return n;
}

// ---- Team ----

// Self (even when also listed in allies) or an allied entry, by position in the id order.
static const koth_bot_player_t *member(const ctx_t *x, int32_t i) {
    if (i < 0)
        return &x->in->self;
    const koth_bot_player_t *a = &x->in->allies[i];
    return a->id == x->in->self.id || !a->alive ? NULL : a;
}

// The living bot with the smallest id above `after` (any if !has_after).
static const koth_bot_player_t *next_bot(const ctx_t *x, bool has_after, int32_t after) {
    const koth_bot_player_t *best = NULL;
    for (int32_t i = -1; i < x->ally_count; i++) {
        const koth_bot_player_t *m = member(x, i);
        if (m == NULL || (i >= 0 && !m->is_bot))
            continue;
        if (has_after && m->id <= after)
            continue;
        if (best == NULL || m->id < best->id)
            best = m;
    }
    return best;
}

// Where humans are standing; their goals are never read.
static void human_claims(const ctx_t *x, int32_t claims[KOTH_BOT_GOAL_COUNT], int32_t *humans_home) {
    const koth_bot_input_t *in = x->in;
    for (int32_t i = 0; i < x->ally_count; i++) {
        const koth_bot_player_t *m = member(x, i);
        if (m == NULL || m->is_bot || !finite_pt(m->pos))
            continue;
        if (inside(m->pos, &in->zones[in->team], 1.0f)) {
            claims[KOTH_BOT_GOAL_CAPTURE]++;
            (*humans_home)++;
        } else if (inside(m->pos, &in->zones[1 - in->team], 1.0f)) {
            claims[KOTH_BOT_GOAL_BLOCK]++;
        } else {
            int32_t e = nearest_enemy(x, m->pos, NULL, 1.0f);
            if (e >= 0 && dist2(m->pos, in->enemies[e].pos) <= KOTH_BOT_ENGAGE_M * KOTH_BOT_ENGAGE_M)
                claims[KOTH_BOT_GOAL_FIGHT]++;
        }
    }
}

// ---- Scoring ----

static float fraction(int32_t percent) {
    return percent <= 0 ? 0.0f : percent >= 100 ? 1.0f : (float)percent / 100.0f;
}

// Score 0 means disabled or not applicable.
static void score_goals(const ctx_t *x, const koth_bot_player_t *bot, const int32_t claims[KOTH_BOT_GOAL_COUNT],
                        int32_t humans_home, float score[KOTH_BOT_GOAL_COUNT]) {
    const koth_bot_input_t *in = x->in;
    const koth_bot_zone_t *own = &in->zones[in->team];
    const koth_bot_zone_t *rival = &in->zones[1 - in->team];
    float own_fill = fraction(own->percent), rival_fill = fraction(rival->percent);
    float lead = own_fill - rival_fill;
    float behind = lead < 0.0f ? -lead : 0.0f;
    float ahead = lead > 0.0f ? lead : 0.0f;
    bool late = in->overtime || (in->remaining_ms >= 0 && in->remaining_ms <= KOTH_BOT_LATE_MS);

    float leash = bot->goal == KOTH_BOT_GOAL_DEFEND ? KOTH_BOT_DEFEND_LEASH : 1.0f;
    int32_t intruders = count_enemies(x, own, leash);
    bool contested = own->contested || intruders > 0;
    if (contested && intruders == 0)
        intruders = 1;

    for (int i = 0; i < KOTH_BOT_GOAL_COUNT; i++)
        score[i] = 0.0f;

    if (zone_radius(own) > 0.0f && own->percent < 100) {
        float s = 1.0f;
        if (late && lead <= 0.0f)
            s += 0.3f;
        if (contested)
            s *= 0.3f;  // nothing fills while an enemy is inside
        // One body fills as fast as four.
        s /= 1.0f + 3.0f * (float)claims[KOTH_BOT_GOAL_CAPTURE] + 1.5f * (float)claims[KOTH_BOT_GOAL_DEFEND];
        score[KOTH_BOT_GOAL_CAPTURE] = x->cfg.capture * s;
    }

    if (zone_radius(own) > 0.0f) {
        int32_t there = claims[KOTH_BOT_GOAL_DEFEND] + humans_home;
        float s;
        if (intruders > 0) {
            // Nothing left to protect once the zone is full.
            s = own->percent < 100 ? 1.6f + 0.4f * own_fill : 0.2f;
            if (there >= intruders)
                s /= 1.0f + 2.0f * (float)(there - intruders + 1);
        } else {
            s = 0.15f + ahead + (late && lead > 0.0f ? 0.4f : 0.0f);
            if (own->percent >= 100)
                s = 0.15f;
            s /= 1.0f + 2.0f * (float)there;
        }
        score[KOTH_BOT_GOAL_DEFEND] = x->cfg.defend * s;
    }

    if (zone_radius(rival) > 0.0f && rival->percent < 100) {
        float s = 0.7f + rival_fill * rival_fill + 0.6f * behind - 0.3f * ahead;
        if (late)
            s += behind > 0.0f ? 0.8f : 0.3f;
        s /= 1.0f + 1.5f * (float)claims[KOTH_BOT_GOAL_BLOCK];
        score[KOTH_BOT_GOAL_BLOCK] = x->cfg.block * s;
    }

    int32_t e = nearest_enemy(x, bot->pos, NULL, 1.0f);
    if (e >= 0) {
        float s = 0.5f;
        if (dist2(bot->pos, in->enemies[e].pos) <= KOTH_BOT_ENGAGE_M * KOTH_BOT_ENGAGE_M)
            s += 0.2f;
        s /= 1.0f + 0.7f * (float)claims[KOTH_BOT_GOAL_FIGHT];
        score[KOTH_BOT_GOAL_FIGHT] = x->cfg.fight * s;
    }
}

static koth_bot_goal_t choose(const ctx_t *x, const koth_bot_player_t *bot,
                              const int32_t claims[KOTH_BOT_GOAL_COUNT], int32_t humans_home) {
    float score[KOTH_BOT_GOAL_COUNT];
    score_goals(x, bot, claims, humans_home, score);

    koth_bot_goal_t best = KOTH_BOT_GOAL_CAPTURE;  // also the fallback when nothing scores
    for (int g = KOTH_BOT_GOAL_CAPTURE + 1; g < KOTH_BOT_GOAL_COUNT; g++)
        if (score[g] > score[best])
            best = (koth_bot_goal_t)g;

    koth_bot_goal_t cur = bot->goal;
    if (cur <= KOTH_BOT_GOAL_NONE || cur >= KOTH_BOT_GOAL_COUNT || !(score[cur] > 0.0f))
        return best;
    if ((cur == KOTH_BOT_GOAL_DEFEND || cur == KOTH_BOT_GOAL_FIGHT) && bot->target_id != KOTH_BOT_NO_TARGET &&
        find_enemy(x, bot->target_id) < 0)
        return best;  // the engaged enemy is gone
    uint32_t held = (uint32_t)x->in->now_ms - (uint32_t)bot->goal_since_ms;
    if (held < (uint32_t)x->cfg.decision_interval_ms)
        return cur;
    return score[best] > score[cur] * KOTH_BOT_SWITCH_RATIO ? best : cur;
}

static void act(const ctx_t *x, koth_bot_goal_t goal, koth_bot_output_t *out) {
    const koth_bot_input_t *in = x->in;
    const koth_bot_player_t *bot = &in->self;
    const koth_bot_zone_t *own = &in->zones[in->team];
    const koth_bot_zone_t *rival = &in->zones[1 - in->team];
    int32_t e = -1;

    if (goal == KOTH_BOT_GOAL_FIGHT) {
        e = find_enemy(x, bot->target_id);
        if (e < 0)
            e = nearest_enemy(x, bot->pos, NULL, 1.0f);
    } else if (goal == KOTH_BOT_GOAL_DEFEND) {
        e = find_enemy(x, bot->target_id);
        if (e < 0 || !inside(in->enemies[e].pos, own, KOTH_BOT_DEFEND_LEASH))
            e = nearest_enemy(x, bot->pos, own, bot->goal == KOTH_BOT_GOAL_DEFEND ? KOTH_BOT_DEFEND_LEASH : 1.0f);
    }

    if (goal == KOTH_BOT_GOAL_FIGHT && e >= 0) {
        out->destination = in->enemies[e].pos;
    } else if (goal == KOTH_BOT_GOAL_DEFEND && e >= 0) {
        out->destination = clamp_disc(in->enemies[e].pos, own->centre, usable_radius(own));
    } else {
        const koth_bot_zone_t *z = goal == KOTH_BOT_GOAL_BLOCK ? rival : own;
        // A fallback goal without a usable zone leaves the bot where it is.
        if (zone_radius(z) > 0.0f || !finite_pt(bot->pos))
            out->destination = roam_point(x, bot, z);
        // Self-defence on the way or inside.
        int32_t n = nearest_enemy(x, bot->pos, NULL, 1.0f);
        if (n >= 0 && dist2(bot->pos, in->enemies[n].pos) <= KOTH_BOT_ENGAGE_M * KOTH_BOT_ENGAGE_M)
            e = n;
    }

    out->enemy_index = e;
    out->target_id = e >= 0 ? in->enemies[e].id : KOTH_BOT_NO_TARGET;
}

static int32_t list_count(const koth_bot_player_t *list, int32_t n) {
    if (list == NULL || n <= 0)
        return 0;
    return n < KOTH_BOT_MAX_PLAYERS ? n : KOTH_BOT_MAX_PLAYERS;
}

koth_bot_output_t koth_bot_decide(const koth_bot_input_t *in, const koth_bot_config_t *cfg) {
    koth_bot_output_t out = {KOTH_BOT_GOAL_NONE, {0.0f, 0.0f}, -1, KOTH_BOT_NO_TARGET, 0};
    if (in == NULL)
        return out;
    if (finite_pt(in->self.pos))
        out.destination = in->self.pos;
    out.goal_since_ms = in->self.goal == KOTH_BOT_GOAL_NONE ? in->self.goal_since_ms : in->now_ms;
    if (!in->self.alive || in->team < 0 || in->team >= KOTH_TEAMS)
        return out;

    ctx_t x = {in, koth_bot_config_resolve(cfg), list_count(in->allies, in->ally_count),
               list_count(in->enemies, in->enemy_count)};

    // Claims: humans by position, lower-id bots as planned now, higher-id bots by their current goal.
    int32_t claims[KOTH_BOT_GOAL_COUNT] = {0};
    int32_t humans_home = 0;
    human_claims(&x, claims, &humans_home);
    for (const koth_bot_player_t *m = next_bot(&x, false, 0); m != NULL; m = next_bot(&x, true, m->id))
        if (m->goal > KOTH_BOT_GOAL_NONE && m->goal < KOTH_BOT_GOAL_COUNT)
            claims[m->goal]++;

    for (const koth_bot_player_t *m = next_bot(&x, false, 0); m != NULL; m = next_bot(&x, true, m->id)) {
        if (m->goal > KOTH_BOT_GOAL_NONE && m->goal < KOTH_BOT_GOAL_COUNT)
            claims[m->goal]--;
        bool is_self = m->id == in->self.id;
        const koth_bot_player_t *bot = is_self ? &in->self : m;
        x.cfg = koth_bot_config_resolve(bot->cfg != NULL ? bot->cfg : cfg);
        koth_bot_goal_t goal = choose(&x, bot, claims, humans_home);
        if (is_self) {
            out.goal = goal;
            out.goal_since_ms = goal == in->self.goal ? in->self.goal_since_ms : in->now_ms;
            act(&x, goal, &out);
            break;
        }
        claims[goal]++;
    }
    return out;
}
