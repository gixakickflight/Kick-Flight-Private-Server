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

// True while this client is the authority (it publishes the room state).
bool kf_koth_is_authority(void);

// Phase 4: authority only. The new phase/winner is published on the next tick. False if refused.
bool kf_koth_set_phase(koth_phase_t phase, koth_winner_t winner);
