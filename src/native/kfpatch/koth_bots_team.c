// koth_bots_team: see koth_bots_team.h.
#include "koth_bots_team.h"

#include <stddef.h>

void koth_bot_team_reset(koth_bot_team_t *t) {
    *t = (koth_bot_team_t){0};
}

bool koth_bot_team_due(const koth_bot_team_t *t, int32_t now_ms) {
    return !t->stepped || (uint32_t)now_ms - (uint32_t)t->last_step_ms >= KOTH_BOT_STEP_MS;
}

const koth_bot_slot_t *koth_bot_team_find(const koth_bot_team_t *t, int32_t id) {
    for (int i = 0; i < KOTH_BOT_MAX_PLAYERS; i++)
        if (t->bot[i].used && t->bot[i].id == id)
            return &t->bot[i];
    return NULL;
}

bool koth_bot_approach(bool approaching, koth_point_t pos, koth_point_t destination) {
    float dx = destination.x - pos.x, dz = destination.z - pos.z;
    float limit = approaching ? KOTH_BOT_ENGAGE_M : KOTH_BOT_APPROACH_M;
    return dx * dx + dz * dz > limit * limit;
}

static bool decides(const koth_bot_actor_t *a) {
    return a->is_bot && a->owned && a->alive && a->team >= 0 && a->team < KOTH_TEAMS;
}

static koth_bot_player_t as_player(const koth_bot_team_t *old, const koth_bot_actor_t *a) {
    koth_bot_player_t p = {a->id, a->pos, a->alive, a->is_bot, KOTH_BOT_GOAL_NONE, 0, KOTH_BOT_NO_TARGET, a->cfg};
    const koth_bot_slot_t *s = a->is_bot && a->owned ? koth_bot_team_find(old, a->id) : NULL;
    if (s != NULL) {
        p.goal = s->goal;
        p.goal_since_ms = s->goal_since_ms;
        p.target_id = s->target_id;
    }
    return p;
}

void koth_bot_team_step(koth_bot_team_t *t, const koth_bot_world_t *w) {
    const koth_bot_team_t old = *t;
    int32_t count = w->actors == NULL || w->count < 0 ? 0 : w->count;
    int32_t used = 0;
    koth_bot_team_reset(t);
    t->last_step_ms = w->now_ms;
    t->stepped = true;

    for (int32_t i = 0; i < count && used < KOTH_BOT_MAX_PLAYERS; i++) {
        const koth_bot_actor_t *me = &w->actors[i];
        if (!decides(me) || koth_bot_team_find(t, me->id) != NULL)
            continue;
        koth_bot_player_t allies[KOTH_BOT_MAX_PLAYERS], enemies[KOTH_BOT_MAX_PLAYERS];
        int32_t na = 0, ne = 0;
        for (int32_t j = 0; j < count; j++) {
            const koth_bot_actor_t *a = &w->actors[j];
            if (a->team == me->team && na < KOTH_BOT_MAX_PLAYERS)
                allies[na++] = as_player(&old, a);
            else if (a->team != me->team && a->team >= 0 && a->team < KOTH_TEAMS && ne < KOTH_BOT_MAX_PLAYERS)
                enemies[ne++] = as_player(&old, a);
        }
        koth_bot_input_t in = {0};
        in.team = me->team;
        in.self = as_player(&old, me);
        in.allies = allies;
        in.ally_count = na;
        in.enemies = enemies;
        in.enemy_count = ne;
        in.zones[KOTH_BLUE] = w->zones[KOTH_BLUE];
        in.zones[KOTH_RED] = w->zones[KOTH_RED];
        in.now_ms = w->now_ms;
        in.remaining_ms = w->remaining_ms;
        in.overtime = w->overtime;
        in.seed = w->seed;
        in.move_speed_mps = w->speed_mps;
        in.speed_multiplier = w->speed_multiplier;

        koth_bot_output_t out = koth_bot_decide(&in, me->cfg);
        const koth_bot_slot_t *before = koth_bot_team_find(&old, me->id);
        koth_bot_slot_t *s = &t->bot[used++];
        s->used = true;
        s->adopted = before == NULL;
        s->changed = before == NULL || before->goal != out.goal || before->target_id != out.target_id;
        s->id = me->id;
        s->goal = out.goal;
        s->goal_since_ms = out.goal_since_ms;
        s->target_id = out.target_id;
        s->destination = out.destination;
    }
}
