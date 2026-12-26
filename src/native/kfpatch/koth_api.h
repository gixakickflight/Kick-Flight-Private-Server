// koth_api: what the KotH hooks (hooks_koth.c) offer to later phases (slowdown, halo, end rules, HUD, bots).
// Unity main thread only: no locking. Nothing here needs to be recomputed by the caller.
#pragma once
#include <stdbool.h>

#include "koth_core.h"

// Cheap: true only in a KotH battle (flag rule type 2 with rule id 9 or 10). Any failed check means false.
bool kf_koth_active(void);

// Fills `out` with the current battle: config, zone centres, authoritative and displayed ms, percent, status
// (capturing / contested / complete) per zone, phase, winner, seq. Returns out->valid, which is false (with
// `out` zeroed) outside KotH, before the room holds a complete config, or before this client has progress.
bool kf_koth_view(koth_view_t *out);

// The view as it was when the battle ended (kf_koth_view stops answering then). False while the battle runs.
bool kf_koth_final_view(koth_view_t *out);

// Result screen. False until this client has the final view of the last KotH battle. `team_percent` is the number the
// HUD ended with; a player is identified by the Il2CppString UserId.
bool kf_koth_result_team(int32_t team, int32_t *team_percent);
// Winning team (0/1) by the authoritative result; -1 for a draw or no result.
int kf_koth_result_winner(void);
bool kf_koth_result_player(const void *user_id, int32_t team, int32_t *gained_percent, int32_t *blocked_percent);
// hooks_kothhud.c: the highest percent the HUD showed for `team` in the last battle (0 if it showed none).
int32_t kf_kothhud_percent(int32_t team);
// The local player's team in that battle (0 if the HUD never saw one).
int32_t kf_kothhud_local_team(void);

// hooks_kothhud.c: the battle HUD's bars on the result screen. `percent` by side (0 = left, the local `team`), `winner` the
// winning side or -1 for a draw.
bool kf_kothhud_result(void *parent, void *image_template, void *label_template, int32_t team, const int32_t percent[2],
                       int32_t winner);

// hooks_kothhud.c. reset: destroys and forgets the previous battle's HUD. frame: call every frame of a KotH battle.
// rejoin: the client is back in the room, rewrite the HUD.
void kf_kothhud_reset(void);
void kf_kothhud_frame(void);
void kf_kothhud_rejoin(void);

// Cached zones for per-frame hooks: static reads only (no room access, no managed call). False until this client has the
// centres and the config, and once the phase is Done. The cache survives the battle: also check kf_koth_active().
typedef struct {
    const koth_point_t *centre;  // [KOTH_TEAMS]
    int32_t radius_cm;
    int32_t speed_permille;
    bool from_room;  // the config is the room copy (the same on every client), not a local fallback. The slowdown accepts
                     // the authority's fallback (it is what it publishes); the halo, scaled only once, waits for the copy
} koth_zones_t;
bool kf_koth_zones(koth_zones_t *out);

// hooks_koth_halo.c: forgets the previous battle's halo state. Call at battle creation, before the halos are made.
void kf_koth_halo_reset(void);
// hooks_koth_halo.c: scales halos that were created before the room config arrived. Call after the KotH update step.
void kf_koth_halo_update(void);

// Players. `character` is a CharacterBase*. kf_koth_player_index returns its index in ObjectManager.GetPlayers(), or -1 if
// it is not a player (NPC) or not fully built. The two calls after it are only safe for an index >= 0.
int32_t kf_koth_player_index(void *character);
bool kf_koth_player_alive(void *player);
void kf_koth_foot_position(void *player, float *x, float *z);
// The user-controlled player this client simulates, or NULL. Fully built (the two calls above are safe on it).
void *kf_koth_local_player(void);

int32_t kf_koth_player_count(void);
void *kf_koth_player_at(int32_t index);  // NULL if not fully built

// hooks_koth_bots.c (slots 35-37): forget the previous battle; decide for this client's bots. Call the tick only while
// the battle runs, with a valid view.
void kf_koth_bots_reset(void);
void kf_koth_bots_tick(const koth_view_t *v, int32_t now, int32_t elapsed_ms);

// True while this client is the authority (it publishes the room state).
bool kf_koth_is_authority(void);

// Phase 4: authority only. The new phase/winner is published on the next tick. False if refused.
bool kf_koth_set_phase(koth_phase_t phase, koth_winner_t winner);
