// King of the Hill bots (docs/re-notes/koth-bot-targeting.md): glue between koth_bots(_team) and the game.
// The decision runs in the KotH step (kf_koth_bots_tick); two wrappers only read the cached result:
//   slot 35  AIFlagBattleGameHelper.CollectTargets: adds this bot's own zone target to its candidates
//   slot 36  AIEvaluationEngine.Evaluate: makes that target win under the score engine
//   slot 37  PlayerCharacter.PerformDeposit: moves the bot to its zone target. A target with a route of two points or fewer
//            goes to PerformDeposit, which returns without moving a bot that carries no crystals.
// Movement: one clone per bot of a goal's GenericSearchTarget, whose Transform is moved inside the zone. The clone is only
// ever put in that bot's candidate list; the game's goals are never written. Outside KotH, or for any bot without a fresh
// decision, both hooks behave exactly like the original. Unity main thread only.
#include <stdio.h>
#include <string.h>
#include <time.h>

#include "kfpatch.h"
#include "koth_api.h"
#include "koth_bots_team.h"

typedef int64_t i64;
typedef struct { float x, y, z; } v3_t;  // HFA: s0, s1, s2
extern uintptr_t g_base;
void *kf_il2cpp_str(const char *s);  // hooks_pinghud.c
uint32_t kf_gc_new(void *o);
void *kf_gc_get(uint32_t h);
void kf_gc_free(uint32_t h);

#define FN(ret, rva, ...) ((ret (*)(__VA_ARGS__))(g_base + (rva)))
#define AT(type, p, off) (*(type *)((uint8_t *)(p) + (off)))

#define RVA_GETTEXT 0x17900A0u        // LocalizeManager.GetText(string), static
#define RVA_TEAM_TYPE 0x13C61F8u
#define RVA_IS_AI 0x13BDE64u          // PlayerCharacter.IsAiPlayer()
#define RVA_IS_SYNCED 0x16B6A94u      // CharacterBase.get_IsSynchronized: replay or not mine
#define RVA_CLEAR_TARGET 0x1804EC4u   // AIPlayerEngine.ClearTarget()
#define RVA_GET_PURPOSE 0x1801110u    // AIEvaluationEngine.get_Purpose
#define RVA_LIST_ADD 0x2EE6A34u       // shared List<ref>.Add(item, MethodInfo*)
#define RVA_LIST_ADD_MI 0x4449CD0u    // slot: -> List<ISearchTarget>.Add MethodInfo* (as loaded by CollectTargets)
#define RVA_INSTANTIATE 0x23EF634u    // static Object.Instantiate(Object)
#define RVA_GET_TRANSFORM 0x29ADE84u  // Component.get_transform
#define RVA_GET_POSITION 0x2789584u   // Transform.get_position
#define RVA_SET_POSITION 0x2789628u   // Transform.set_position(Vector3)
#define RVA_PERFORM_MOVE 0x13BF83Cu   // bool PlayerCharacter.PerformMove(SearchTargetInfo, AIPurpose)
#define RVA_SET_CONNECTED 0x15D6260u  // SearchTargetInfo.SetConnectedRoute(List<Vector3>), copies

#define RVA_GET_STATE 0x13CAB6Cu      // PlayerStateType PlayerCharacter.GetCurrentState()
#define RVA_GET_SPEED_RATE 0x18E8F20u  // float CharacterBase.get_SpeedRate()

#define OFF_UNITY_PTR 0x10
#define OFF_OBJECT_ID 0x28      // ObjectBase.ObjectId
#define OFF_AI_MASTER 0xC8      // PlayerCharacter._aiParameterMaster
#define OFF_MASTER_KICKER 0x14  // KickerAiParameterMasterData.kickerId
#define OFF_AI_ENGINE 0xD8      // PlayerCharacter._aiPlayerEngine
#define OFF_ENGINE_SEARCHER 0x48
#define OFF_ENGINE_PERFORMER 0x50
#define OFF_ENGINE_TRACER 0x58
#define OFF_ENGINE_LOCK 0x74    // _nextChangeTargetTime, compared with Time.time in Execute
#define OFF_ENGINE_TARGET 0x80
#define OFF_EVALUATOR 0x18      // AIEvaluationEngine._evaluator (the owner PlayerCharacter)
#define OFF_INFO_TARGET 0x10    // SearchTargetInfo._target
#define OFF_INFO_SCORE 0x30     // float[] indexed by purpose
#define OFF_INFO_ROUTES 0x38    // List<Vector3>
#define OFF_GOAL_MAP 0x98       // AIFlagBattleGameHelper._goalMap
#define OFF_INFO_CONNECTED 0x40  // List<Vector3>: the points PerformMove steers along
#define OFF_GST_RADIUS 0x34      // TargetRadius: PerformGetScore copies it into AutoMoveGoalDistance
#define OFF_GST_FIRST 0x28      // GenericSearchTarget: _targetActive .. _targetScoreMotivation
#define OFF_GST_END 0x50
#define OFF_GST_ACTIVE 0x28
#define OFF_GST_HIDDEN 0x29
#define OFF_GST_ATTRIBUTE 0x2C
#define OFF_GST_TEAM 0x30

#define PURPOSE_SCORE 2
#define ATTR_DEPOSIT_PLACE 0x10
#define ZONE_SCORE 1000000.0f  // far above any native score (sums of 0..1 terms times motivations)
#define ARRIVE_RADIUS 1.5f     // the goal's own radius is the zone's, which would stop the bot outside it
#define ENEMY_PREFERENCE 2.0f  // the logic's enemy under normal scoring
#define STALE_MS 1000          // no KotH step for this long: the hooks pass through
#define KICKERS 16

#ifdef KF_KOTH_DIAG
#define BDIAG(fmt, ...) __android_log_print(ANDROID_LOG_INFO, "KFDIAG", fmt, __VA_ARGS__)
#else
#define BDIAG(fmt, ...) ((void)0)
#endif

// One per bot seen in this battle.
typedef struct {
    int32_t id;
    void *pc;             // identity only, refreshed every step; never dereferenced from here
    uint32_t clone;       // GC handle of this bot's GenericSearchTarget clone; 0 = none
    int64_t decision;     // goal and engaged enemy, to notice a change
    int32_t zone;         // zone_target in use (the zone whose goal it was cloned from), or -1: native selection
    bool approaching;     // the engaged enemy is too far for the native selection: move towards it
#ifdef KF_KOTH_DIAG
    int32_t route_count;
    int32_t in_zone_ms[KOTH_TEAMS];
    uint64_t last_line, last_collect, last_move;
#endif
} node_t;

static struct {
    koth_bot_team_t team;
    node_t node[KOTH_BOT_MAX_PLAYERS];
    int32_t nodes;
    void *goal[KOTH_TEAMS];  // the game's goal targets: identity, and the source of each clone
    float height[KOTH_TEAMS];  // goal target y per zone
    koth_point_t centre[KOTH_TEAMS];
    struct {
        int32_t id;
        koth_bot_config_t cfg;
    } kicker[KICKERS];
    int32_t kickers;
    uint32_t seed;
    int32_t last_step_ms;
    uint64_t last_tick;  // monotonic; 0 = no decision this battle
} b;

static uint64_t mono_ms(void) {
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000u + (uint64_t)t.tv_nsec / 1000000u;
}

static bool unity_alive(void *o) {
    return o && AT(void *, o, OFF_UNITY_PTR);
}

void kf_koth_bots_reset(void) {
    for (int32_t i = 0; i < b.nodes; i++)
        if (b.node[i].clone)
            kf_gc_free(b.node[i].clone);
    memset(&b, 0, sizeof b);
}

static node_t *node_by_id(int32_t id, bool create) {
    for (int32_t i = 0; i < b.nodes; i++)
        if (b.node[i].id == id)
            return &b.node[i];
    if (!create || b.nodes >= KOTH_BOT_MAX_PLAYERS)
        return NULL;
    node_t *n = &b.node[b.nodes++];
    n->id = id;
    n->decision = INT64_MIN;
    n->zone = -1;
    return n;
}

// The bot's node and cached decision, or NULL: not an owned KotH bot, or no fresh step.
static node_t *decision_for(const void *pc, const koth_bot_slot_t **slot) {
    if (!pc || !b.last_tick || mono_ms() - b.last_tick > STALE_MS)
        return NULL;
    for (int32_t i = 0; i < b.nodes; i++)
        if (b.node[i].pc == pc) {
            *slot = koth_bot_team_find(&b.team, b.node[i].id);
            return *slot ? &b.node[i] : NULL;
        }
    return NULL;
}

// The zone the bot should stand in, or -1: normal target selection.
static int zone_of(koth_bot_goal_t goal, int32_t target_id, int32_t team) {
    if (goal == KOTH_BOT_GOAL_CAPTURE || (goal == KOTH_BOT_GOAL_DEFEND && target_id == KOTH_BOT_NO_TARGET))
        return team;
    return goal == KOTH_BOT_GOAL_BLOCK ? 1 - team : -1;
}

static void *clone_of(const node_t *n) {
    void *c = n->clone ? kf_gc_get(n->clone) : NULL;
    return unity_alive(c) ? c : NULL;
}

static void place(void *clone, int zone, koth_point_t p) {
    void *transform = FN(void *, RVA_GET_TRANSFORM, void *, void *)(clone, NULL);
    AT(int32_t, clone, OFF_GST_TEAM) = zone;
    if (unity_alive(transform))
        FN(void, RVA_SET_POSITION, void *, v3_t, void *)(transform, (v3_t){p.x, b.height[zone], p.z}, NULL);
}

// Remembers a zone's goal target; reads its position once, when it first appears.
static void note_goal(int zone, void *goal) {
    if (goal == b.goal[zone])
        return;
    b.goal[zone] = NULL;
    void *transform = unity_alive(goal) ? FN(void *, RVA_GET_TRANSFORM, void *, void *)(goal, NULL) : NULL;
    if (!unity_alive(transform))
        return;
    v3_t pos = FN(v3_t, RVA_GET_POSITION, void *, void *)(transform, NULL);
    b.goal[zone] = goal;
    b.height[zone] = pos.y;
    BDIAG("v=12704 zone=%d goal_cm=%d,%d,%d centre_cm=%d,%d", zone, (int)(pos.x * 100), (int)(pos.y * 100),
          (int)(pos.z * 100), (int)(b.centre[zone].x * 100), (int)(b.centre[zone].z * 100));
}

// ---- weights ----

// Translation row koth.bot.<kickerId>; read once per kicker per battle.
static const koth_bot_config_t *weights(void *pc) {
    void *master = AT(void *, pc, OFF_AI_MASTER);
    if (!master)
        return NULL;  // defaults, retried next step
    int32_t id = AT(int32_t, master, OFF_MASTER_KICKER);
    for (int32_t i = 0; i < b.kickers; i++)
        if (b.kicker[i].id == id)
            return &b.kicker[i].cfg;
    if (b.kickers >= KICKERS)
        return NULL;
    char key[32];
    snprintf(key, sizeof key, "koth.bot.%d", id);
    void *name = kf_il2cpp_str(key);
    void *text = name ? FN(void *, RVA_GETTEXT, void *, void *)(name, NULL) : NULL;
    koth_bot_config_t cfg = text ? koth_bot_config_parse((const uint16_t *)((uint8_t *)text + 0x14), AT(int32_t, text, 0x10))
                                 : koth_bot_config_parse(NULL, 0);
    b.kicker[b.kickers].id = id;
    b.kicker[b.kickers].cfg = cfg;
    BDIAG("v=12706 kicker=%d capture=%d defend=%d block=%d fight=%d interval=%d", id, (int)(cfg.capture * 50.0f),
          (int)(cfg.defend * 50.0f), (int)(cfg.block * 50.0f), (int)(cfg.fight * 50.0f), (int)cfg.decision_interval_ms);
    return &b.kicker[b.kickers++].cfg;
}

// ---- tick ----

#ifdef KF_KOTH_DIAG
static void diag_bot(node_t *n, const koth_bot_slot_t *s, koth_point_t pos, int32_t radius_cm, int32_t dt) {
    float r = (float)radius_cm / 100.0f;
    int in[KOTH_TEAMS], dist[KOTH_TEAMS];
    for (int z = 0; z < KOTH_TEAMS; z++) {
        float dx = pos.x - b.centre[z].x, dz = pos.z - b.centre[z].z, d2 = dx * dx + dz * dz;
        in[z] = d2 <= r * r;
        dist[z] = (int)(__builtin_sqrtf(d2) * 100.0f);
        if (in[z])
            n->in_zone_ms[z] += dt;
    }
    uint64_t t = mono_ms();
    if (t - n->last_line < 1000)
        return;
    n->last_line = t;
    BDIAG("v=12702 id=%d goal=%d target=%d dist_cm=%d,%d in=%d,%d routes=%d dest_cm=%d,%d", n->id, s->goal, s->target_id,
          dist[0], dist[1], in[0], in[1], n->route_count, (int)(s->destination.x * 100), (int)(s->destination.z * 100));
    BDIAG("v=12703 id=%d in_blue_ms=%d in_red_ms=%d", n->id, n->in_zone_ms[0], n->in_zone_ms[1]);
    float gx = s->destination.x - pos.x, gz = s->destination.z - pos.z;
    BDIAG("v=12709 id=%d state=%d rate_milli=%d approach=%d gap_cm=%d", n->id,
          FN(int32_t, RVA_GET_STATE, void *, void *)(n->pc, NULL),
          (int)(FN(float, RVA_GET_SPEED_RATE, void *, void *)(n->pc, NULL) * 1000.0f), n->approaching,
          (int)(__builtin_sqrtf(gx * gx + gz * gz) * 100.0f));
}
#endif

void kf_koth_bots_tick(const koth_view_t *v, int32_t now, int32_t elapsed_ms) {
    if (b.last_tick)
        b.last_tick = mono_ms();
    if (!koth_bot_team_due(&b.team, now))
        return;

    int32_t dt = b.team.stepped ? (int32_t)((uint32_t)now - (uint32_t)b.last_step_ms) : 0;
    if (dt < 0 || dt > 1000)
        dt = 0;
    b.last_step_ms = now;
    if (!b.seed)
        b.seed = (uint32_t)now | 1u;

    koth_bot_actor_t actors[KOTH_BOT_MAX_PLAYERS];
    node_t *nodes[KOTH_BOT_MAX_PLAYERS];
    void *players[KOTH_BOT_MAX_PLAYERS];
    int32_t count = 0, total = kf_koth_player_count();
    for (int32_t i = 0; i < total && count < KOTH_BOT_MAX_PLAYERS; i++) {
        void *p = kf_koth_player_at(i);
        if (!p)
            continue;
        koth_bot_actor_t *a = &actors[count];
        *a = (koth_bot_actor_t){0};
        a->id = AT(int32_t, p, OFF_OBJECT_ID);
        a->team = FN(int32_t, RVA_TEAM_TYPE, void *, void *)(p, NULL);
        a->alive = kf_koth_player_alive(p);
        kf_koth_foot_position(p, &a->pos.x, &a->pos.z);
        a->is_bot = FN(bool, RVA_IS_AI, void *, void *)(p, NULL);
        a->owned = !FN(bool, RVA_IS_SYNCED, void *, void *)(p, NULL);
        nodes[count] = NULL;
        players[count] = p;
        if (a->is_bot && a->owned) {
            nodes[count] = node_by_id(a->id, true);
            if (nodes[count]) {
                nodes[count]->pc = p;
                a->cfg = weights(p);
            }
        }
        count++;
    }

    koth_bot_world_t w = {0};
    w.actors = actors;
    w.count = count;
    for (int z = 0; z < KOTH_TEAMS; z++) {
        b.centre[z] = v->centre[z];
        w.zones[z] = (koth_bot_zone_t){v->centre[z], v->cfg.radius_cm, v->percent[z], v->status[z] == KOTH_CONTESTED};
    }
    w.now_ms = now;
    w.remaining_ms = elapsed_ms < 0 ? -1 : elapsed_ms >= KOTH_NORMAL_MS ? 0 : KOTH_NORMAL_MS - elapsed_ms;
    w.overtime = v->phase == KOTH_PHASE_OVERTIME;
    w.seed = b.seed;
    w.speed_multiplier = (float)v->cfg.speed_permille / 1000.0f;
    koth_bot_team_step(&b.team, &w);
    b.last_tick = mono_ms();

    for (int32_t i = 0; i < count; i++) {
        node_t *n = nodes[i];
        const koth_bot_slot_t *s = n ? koth_bot_team_find(&b.team, n->id) : NULL;
        if (!s)
            continue;
        if (s->adopted)
            BDIAG("v=12705 adopted id=%d team=%d master_switch_or_spawn goal=%d", n->id, actors[i].team, s->goal);
        int zone = zone_of(s->goal, s->target_id, actors[i].team);
        // An engaged enemy far away gives the native selection nothing to pick in KotH (no flags, no crystals), so the
        // bot would stand still. Walk it to the logic's destination until the enemy is close.
        n->approaching = zone < 0 && s->target_id != KOTH_BOT_NO_TARGET && actors[i].team >= 0 &&
                         actors[i].team < KOTH_TEAMS && koth_bot_approach(n->approaching, actors[i].pos, s->destination);
        if (n->approaching)
            zone = actors[i].team;
        n->zone = zone;
        void *clone = zone >= 0 ? clone_of(n) : NULL;
        if (clone && b.goal[zone])
            place(clone, zone, s->destination);
        // Zone mode ignores the self-defence enemy, so only a normal-selection target counts as part of the decision.
        int64_t decision = (int64_t)s->goal * 4294967296LL + (n->approaching ? -4 : zone >= 0 ? -2 - zone : s->target_id);
        if (decision != n->decision) {
            n->decision = decision;
            void *engine = AT(void *, players[i], OFF_AI_ENGINE);
            if (unity_alive(engine) && AT(void *, engine, OFF_ENGINE_SEARCHER) && AT(void *, engine, OFF_ENGINE_PERFORMER) &&
                AT(void *, engine, OFF_ENGINE_TRACER)) {
                // Drops the current target and its 10 s lock; without a target only the lock is left.
                if (AT(void *, engine, OFF_ENGINE_TARGET))
                    FN(void, RVA_CLEAR_TARGET, void *, void *)(engine, NULL);
                else
                    AT(float, engine, OFF_ENGINE_LOCK) = 0.0f;
                BDIAG("v=12707 id=%d goal=%d zone=%d target=%d lock cleared", n->id, s->goal, zone, s->target_id);
            }
        }
#ifdef KF_KOTH_DIAG
        diag_bot(n, s, actors[i].pos, v->cfg.radius_cm, dt);
#endif
    }
#ifndef KF_KOTH_DIAG
    (void)dt;
#endif
}

// ---- hooks ----

KF_ORIG_STUB1(koth_collect, 0xd10283ff)   // sub sp,sp,#0xa0
KF_ORIG_STUB1(koth_evaluate, 0xfc1c0fe8)  // str d8,[sp,#-0x40]!
KF_ORIG_STUB1(koth_deposit, 0xfc1b0fea)   // str d10,[sp,#-0x50]!

#define ARGS i64 a0, i64 a1, i64 a2, i64 a3, i64 a4, i64 a5, i64 a6, i64 a7
#define PASS a0, a1, a2, a3, a4, a5, a6, a7

// Dictionary<TeamType, T>: entries at +0x18 {hash 0, next 4, key 8, value 0x10}, stride 0x18.
static void *team_value(void *dict, int32_t team) {
    void *entries = dict ? AT(void *, dict, 0x18) : NULL;
    if (!entries)
        return NULL;
    uint64_t length = AT(uint64_t, entries, 0x18);
    for (uint64_t i = 0; i < length && i < 16; i++) {
        uint8_t *e = (uint8_t *)entries + 0x20 + i * 0x18;
        if (AT(int32_t, e, 0x8) == team && AT(int32_t, e, 0) == team && AT(void *, e, 0x10))
            return AT(void *, e, 0x10);
    }
    return NULL;
}

// Removes flags in place (defensive: hidden KotH flags should not be candidates). Returns how many were removed.
static int32_t drop_flags(void *list) {
    void *items = AT(void *, list, 0x10);
    int32_t size = AT(int32_t, list, 0x18);
    if (!items || size <= 0 || (uint64_t)size > AT(uint64_t, items, 0x18))
        return 0;
    void **e = (void **)((uint8_t *)items + 0x20);
    int32_t kept = 0;
    for (int32_t i = 0; i < size; i++) {
        const char *name = e[i] ? AT(const char *, AT(void *, e[i], 0), 0x10) : NULL;  // Il2CppClass.name
        const char *ns = name ? AT(const char *, AT(void *, e[i], 0), 0x18) : NULL;    // Il2CppClass.namespaze
        if (name && ns && !strcmp(name, "Flag") && !strcmp(ns, "Colorful"))
            continue;
        e[kept++] = e[i];
    }
    for (int32_t i = kept; i < size; i++)
        e[i] = NULL;
    if (kept != size) {
        AT(int32_t, list, 0x18) = kept;
        AT(int32_t, list, 0x1C) += 1;  // _version
    }
    return size - kept;
}

// This bot's target for `zone`, cloned from that zone's goal on first use.
static void *zone_target(node_t *n, int zone, koth_point_t at) {
    void *clone = clone_of(n);
    if (!b.goal[zone])
        return NULL;
    if (!clone) {
        void *source = b.goal[zone];
        if (!unity_alive(source))
            return NULL;
        clone = FN(void *, RVA_INSTANTIATE, void *, void *)(source, NULL);
        if (!unity_alive(clone) || AT(void *, clone, 0) != AT(void *, source, 0))
            return NULL;
        // Runtime-set fields are not serialized: copy the plain values from the goal.
        memcpy((uint8_t *)clone + OFF_GST_FIRST, (uint8_t *)source + OFF_GST_FIRST, OFF_GST_END - OFF_GST_FIRST);
        AT(uint8_t, clone, OFF_GST_ACTIVE) = 1;
        AT(uint8_t, clone, OFF_GST_HIDDEN) = 0;
        AT(int32_t, clone, OFF_GST_ATTRIBUTE) = ATTR_DEPOSIT_PLACE;
        AT(float, clone, OFF_GST_RADIUS) = ARRIVE_RADIUS;
        if (n->clone)
            kf_gc_free(n->clone);
        n->clone = kf_gc_new(clone);
    }
    place(clone, zone, at);
    return clone;
}

// AIFlagBattleGameHelper.CollectTargets(this, List<ISearchTarget>, Transform center, PlayerCharacter owner)
i64 hook_koth_collect(ARGS) {
    i64 r = koth_collect_orig(PASS);
    const koth_bot_slot_t *s = NULL;
    void *helper = (void *)a0, *list = (void *)a1, *owner = (void *)a3;
    if (!helper || !list || !decision_for(owner, &s) || !kf_koth_active())
        return r;
    node_t *n = node_by_id(s->id, false);
    if (!n)
        return r;
    void *goals = AT(void *, helper, OFF_GOAL_MAP);
    for (int z = 0; z < KOTH_TEAMS; z++)
        note_goal(z, team_value(goals, z));
    int32_t dropped = drop_flags(list);
    int32_t team = FN(int32_t, RVA_TEAM_TYPE, void *, void *)(owner, NULL);
    if (team < 0 || team >= KOTH_TEAMS)
        return r;
    int zone = n->zone;
    void *target = zone >= 0 ? zone_target(n, zone, s->destination) : NULL;
    if (target) {
        void **slot = AT(void **, g_base, RVA_LIST_ADD_MI);
        void *method = slot ? *slot : NULL;
        if (method)
            FN(void, RVA_LIST_ADD, void *, void *, void *)(list, target, method);
    }
#ifdef KF_KOTH_DIAG
    if (mono_ms() - n->last_collect >= 1000) {
        n->last_collect = mono_ms();
        void *items = AT(void *, list, 0x10);
        int32_t size = items ? AT(int32_t, list, 0x18) : 0, players = 0, goals_in = 0, other = 0;
        for (int32_t i = 0; i < size && i < 32; i++) {
            void *o = AT(void *, items, 0x20 + 8 * i);
            if (!o || o == target)
                continue;
            if (AT(void *, o, 0) == AT(void *, owner, 0))
                players++;
            else if (o == b.goal[0] || o == b.goal[1])
                goals_in++;
            else
                other++;
        }
        BDIAG("v=12701 id=%d zone=%d added=%d players=%d goals=%d other=%d flags_dropped=%d", n->id, zone, target != NULL,
              players, goals_in, other, dropped);
    }
#else
    (void)dropped;
#endif
    return r;
}

static void store_score(void *info, int32_t purpose, float value) {
    void *scores = AT(void *, info, OFF_INFO_SCORE);
    if (scores && purpose >= 0 && (uint64_t)purpose < AT(uint64_t, scores, 0x18))
        AT(float, scores, 0x20 + 4 * purpose) = value;
}

// AIEvaluationEngine.Evaluate(this, SearchTargetInfo) -> float in s0
float hook_koth_evaluate(ARGS) {
    float score = ((float (*)(i64, i64, i64, i64, i64, i64, i64, i64))(void *)koth_evaluate_orig)(PASS);
    void *engine = (void *)a0, *info = (void *)a1;
    if (!b.last_tick || !engine || !info)
        return score;
    void *owner = AT(void *, engine, OFF_EVALUATOR);
    const koth_bot_slot_t *s = NULL;
    node_t *n = decision_for(owner, &s);
    if (!n)
        return score;
    void *target = AT(void *, info, OFF_INFO_TARGET);
    if (!target)
        return score;
    int32_t team = FN(int32_t, RVA_TEAM_TYPE, void *, void *)(owner, NULL);
    if (team < 0 || team >= KOTH_TEAMS)
        return score;
    int32_t purpose = FN(int32_t, RVA_GET_PURPOSE, void *, void *)(engine, NULL);
    int zone = n->zone;
    void *clone = clone_of(n);
    bool own = target == clone, goal = target == b.goal[0] || target == b.goal[1];
    bool player = AT(void *, target, 0) == AT(void *, owner, 0);

#ifdef KF_KOTH_DIAG
    if (own) {
        void *routes = AT(void *, info, OFF_INFO_ROUTES);
        n->route_count = routes ? AT(int32_t, routes, 0x18) : -1;
    }
    static uint64_t last[3][4];  // one line per second per purpose and kind
    int kind = own ? 0 : goal ? 1 : player ? 2 : 3;
    if (purpose >= 0 && purpose < 3 && mono_ms() - last[purpose][kind] >= 1000) {
        last[purpose][kind] = mono_ms();
        BDIAG("v=12700 id=%d purpose=%d kind=%d attr=%d score_milli=%d", n->id, purpose, kind,
              own || goal ? AT(int32_t, target, OFF_GST_ATTRIBUTE) : -1, (int)(score * 1000.0f));
    }
#endif

    if (zone >= 0 && (own || goal)) {
        score = own && purpose == PURPOSE_SCORE ? ZONE_SCORE : 0.0f;
        store_score(info, purpose, score);
    } else if (own) {  // a leftover candidate after the goal changed
        score = 0.0f;
        store_score(info, purpose, score);
    } else if (zone < 0 && player && score > 0.0f && s->target_id != KOTH_BOT_NO_TARGET &&
               AT(int32_t, target, OFF_OBJECT_ID) == s->target_id) {
        score *= ENEMY_PREFERENCE;
        store_score(info, purpose, score);
    }
    return score;
}

static int32_t list_count(const void *list) {
    return list ? AT(int32_t, list, 0x18) : 0;
}

// bool PlayerCharacter.PerformDeposit(this, SearchTargetInfo); only caller: PerformGetScore.
i64 hook_koth_deposit(ARGS) {
    void *pc = (void *)a0, *info = (void *)a1;
    const koth_bot_slot_t *s = NULL;
    node_t *n = info ? decision_for(pc, &s) : NULL;
    void *clone = n ? clone_of(n) : NULL;
    if (!clone || AT(void *, info, OFF_INFO_TARGET) != clone || !kf_koth_active())
        return koth_deposit_orig(PASS);

    void *routes = AT(void *, info, OFF_INFO_ROUTES);
    if (list_count(AT(void *, info, OFF_INFO_CONNECTED)) < 2 && list_count(routes) >= 2)
        FN(void, RVA_SET_CONNECTED, void *, void *, void *)(info, routes, NULL);
    bool moved = FN(bool, RVA_PERFORM_MOVE, void *, void *, int32_t, void *)(pc, info, PURPOSE_SCORE, NULL);
#ifdef KF_KOTH_DIAG
    if (mono_ms() - n->last_move >= 1000) {
        n->last_move = mono_ms();
        BDIAG("v=12708 id=%d moved=%d connected=%d routes=%d", n->id, moved,
              list_count(AT(void *, info, OFF_INFO_CONNECTED)), list_count(routes));
    }
#else
    (void)moved;
#endif
    return 0;  // keep the target, as PerformDeposit does after its own PerformMove
}
