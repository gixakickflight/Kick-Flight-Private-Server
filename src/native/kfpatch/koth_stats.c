// See koth_stats.h.
#include "koth_stats.h"

#include <stddef.h>

void koth_stats_reset(koth_stats_t *s) {
    *s = (koth_stats_t){0};
}

// Index of the player, added if new; -1 if the table is full.
static int32_t find_or_add(koth_stats_t *s, int32_t id, int32_t team) {
    for (int32_t i = 0; i < s->count; i++)
        if (s->player[i].id == id)
            return i;
    if (s->count >= KOTH_STATS_PLAYERS)
        return -1;
    s->player[s->count] = (koth_stat_t){id, team, 0, 0};
    return s->count++;
}

static void split(koth_stats_t *s, uint32_t mask, int64_t ms, bool blocked) {
    int32_t n = 0;
    for (int32_t i = 0; i < s->count; i++)
        n += (mask >> i) & 1u;
    if (n == 0 || ms <= 0)
        return;
    const int64_t each = ms * KOTH_STATS_UNIT / n;
    for (int32_t i = 0; i < s->count; i++) {
        if (!((mask >> i) & 1u))
            continue;
        if (blocked)
            s->player[i].blocked += each;
        else
            s->player[i].gained += each;
    }
}

void koth_stats_step(koth_stats_t *s, int32_t now, bool running, bool credit, const int32_t ms[KOTH_TEAMS],
                     const koth_stats_sample_t *samples, int32_t count, const koth_point_t centre[KOTH_TEAMS],
                     const koth_config_t *cfg) {
    const int32_t dt = (int32_t)((uint32_t)now - (uint32_t)s->last);
    if (credit && s->observed && dt >= 0) {
        for (int z = 0; z < KOTH_TEAMS; z++) {
            // The score itself is the measure: whatever it rose by belongs to who was capturing.
            split(s, s->gainers[z], (int64_t)ms[z] - s->last_ms[z], false);
            if (running && dt <= KOTH_MAX_OBSERVE_MS) {
                const int64_t left = (int64_t)cfg->capture_ms - ms[z];
                split(s, s->blockers[z], dt < left ? dt : left, true);
            }
        }
    }
    s->observed = true;
    s->last = now;
    for (int z = 0; z < KOTH_TEAMS; z++) {
        s->last_ms[z] = ms[z];
        s->gainers[z] = s->blockers[z] = 0;
    }
    if (!running || samples == NULL)
        return;
    uint32_t owners[KOTH_TEAMS] = {0}, enemies[KOTH_TEAMS] = {0};
    for (int32_t i = 0; i < count; i++) {
        const koth_sample_t *m = &samples[i].at;
        if (m->team < 0 || m->team >= KOTH_TEAMS)
            continue;
        const int32_t p = find_or_add(s, samples[i].id, m->team);
        if (p < 0 || !m->alive)
            continue;
        for (int z = 0; z < KOTH_TEAMS; z++) {
            if (!koth_zone_contains(&centre[z], cfg->radius_cm, m->x, m->z))
                continue;
            if (m->team == z)
                owners[z] |= 1u << p;
            else
                enemies[z] |= 1u << p;
        }
    }
    for (int z = 0; z < KOTH_TEAMS; z++) {
        if (!owners[z])
            continue;
        if (enemies[z])
            s->blockers[z] = enemies[z];
        else
            s->gainers[z] = owners[z];
    }
}

static bool put_char(char *out, int32_t size, int32_t *at, char c) {
    if (*at + 1 >= size)
        return false;
    out[(*at)++] = c;
    return true;
}

static bool put_int(char *out, int32_t size, int32_t *at, int64_t v) {
    char digits[24];
    int n = 0;
    uint64_t u = v < 0 ? 0u - (uint64_t)v : (uint64_t)v;
    do {
        digits[n++] = (char)('0' + u % 10);
        u /= 10;
    } while (u);
    if (v < 0 && !put_char(out, size, at, '-'))
        return false;
    while (n)
        if (!put_char(out, size, at, digits[--n]))
            return false;
    return true;
}

int32_t koth_stats_encode(const koth_stats_t *s, char *out, int32_t size) {
    int32_t at = 0;
    bool ok = put_char(out, size, &at, '1');
    for (int32_t i = 0; ok && i < s->count; i++) {
        const koth_stat_t *p = &s->player[i];
        ok = put_char(out, size, &at, ';') && put_int(out, size, &at, p->id) && put_char(out, size, &at, ',') &&
             put_int(out, size, &at, p->team) && put_char(out, size, &at, ',') &&
             put_int(out, size, &at, p->gained / KOTH_STATS_UNIT) && put_char(out, size, &at, ',') &&
             put_int(out, size, &at, p->blocked / KOTH_STATS_UNIT);
    }
    if (!ok)
        return 0;
    out[at] = '\0';
    return at;
}

static bool get_int(const uint16_t *text, int32_t len, int32_t *at, int32_t *out) {
    int32_t i = *at;
    const bool negative = i < len && text[i] == '-';
    i += negative;
    int64_t v = 0;
    int32_t digits = 0;
    for (; i < len && text[i] >= '0' && text[i] <= '9'; i++, digits++) {
        v = v * 10 + (text[i] - '0');
        if (v > INT32_MAX)
            return false;
    }
    if (!digits)
        return false;
    *out = (int32_t)(negative ? -v : v);
    *at = i;
    return true;
}

bool koth_stats_decode(koth_stats_t *s, const uint16_t *text, int32_t len) {
    if (text == NULL || len < 1 || text[0] != '1')
        return false;
    koth_stat_t player[KOTH_STATS_PLAYERS];
    int32_t count = 0;
    for (int32_t at = 1; at < len;) {
        int32_t v[4];
        if (count >= KOTH_STATS_PLAYERS)
            return false;
        for (int f = 0; f < 4; f++) {
            if (at >= len || text[at] != (f ? ',' : ';'))
                return false;
            at++;
            if (!get_int(text, len, &at, &v[f]))
                return false;
        }
        if (v[1] < 0 || v[1] >= KOTH_TEAMS || v[2] < 0 || v[3] < 0)
            return false;
        player[count++] = (koth_stat_t){v[0], v[1], (int64_t)v[2] * KOTH_STATS_UNIT, (int64_t)v[3] * KOTH_STATS_UNIT};
    }
    // The observation masks are by index: carry them over by id.
    uint32_t gainers[KOTH_TEAMS] = {0}, blockers[KOTH_TEAMS] = {0};
    for (int32_t i = 0; i < count; i++)
        for (int32_t j = 0; j < s->count; j++) {
            if (s->player[j].id != player[i].id)
                continue;
            for (int z = 0; z < KOTH_TEAMS; z++) {
                gainers[z] |= ((s->gainers[z] >> j) & 1u) << i;
                blockers[z] |= ((s->blockers[z] >> j) & 1u) << i;
            }
        }
    for (int32_t i = 0; i < count; i++)
        s->player[i] = player[i];
    s->count = count;
    for (int z = 0; z < KOTH_TEAMS; z++) {
        s->gainers[z] = gainers[z];
        s->blockers[z] = blockers[z];
    }
    return true;
}

bool koth_stats_display(const koth_stats_t *s, int32_t id, int32_t capture_ms, int32_t team_ms, int32_t team_percent,
                        int32_t *gained_percent, int32_t *blocked_percent) {
    int32_t self = -1;
    for (int32_t i = 0; i < s->count; i++)
        if (s->player[i].id == id)
            self = i;
    if (self < 0 || capture_ms <= 0)
        return false;
    const int32_t team = s->player[self].team;
    // Whole ms, as in the room, so the authority and the readers apportion the same numbers.
    int64_t total = 0, ms[KOTH_STATS_PLAYERS];
    for (int32_t i = 0; i < s->count; i++) {
        ms[i] = s->player[i].team == team ? s->player[i].gained / KOTH_STATS_UNIT : 0;
        total += ms[i];
    }
    int64_t target = team_percent;
    // Under one point of the score missing is rounding; more was credited to nobody and is not handed out.
    if ((int64_t)team_ms - total > capture_ms / 100)
        target = total * 100 / capture_ms;
    if (target > team_percent)
        target = team_percent;
    int32_t gained = 0;
    if (total > 0 && target > 0) {
        int64_t left = target;
        for (int32_t i = 0; i < s->count; i++)
            left -= target * ms[i] / total;
        // The `left` largest remainders get one more point; ties go to the lower id.
        int32_t ahead = 0;
        const int64_t mine = target * ms[self] % total;
        for (int32_t i = 0; i < s->count; i++) {
            if (i == self || s->player[i].team != team)
                continue;
            const int64_t other = target * ms[i] % total;
            ahead += other > mine || (other == mine && s->player[i].id < id);
        }
        gained = (int32_t)(target * ms[self] / total) + (ahead < left);
    }
    *gained_percent = gained;
    const int64_t blocked = s->player[self].blocked / KOTH_STATS_UNIT * 100 / capture_ms;
    *blocked_percent = blocked > 100 ? 100 : (int32_t)blocked;
    return true;
}
