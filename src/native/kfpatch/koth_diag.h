// KotH measuring aids. Everything here exists only with KF_KOTH_DIAG (scripts/build-kfpatch.sh): the release has none of it.
#pragma once
#if (defined(KF_KOTH_CENTRE) || defined(KF_KOTH_HALO_FORCE)) && !defined(KF_KOTH_DIAG)
#error "KotH test overrides require KF_KOTH_DIAG=1"
#endif
#ifdef KF_KOTH_DIAG
#include "koth_core.h"

// ---- pure (host-tested, koth_diag_parse.c) ----
typedef struct {
    bool has_force, has_permille;
    int32_t centres;  // 0 none, 1 blue zone only, 2 both
    float force[3];   // multipliers of the halo prefab scale
    koth_point_t centre[KOTH_TEAMS];  // metres
    int32_t permille;
} koth_override_t;
// One "key=value" line: force=x,y,z | centre=x,z[,x2,z2] | permille=1..1000. False (nothing changed) if not understood.
bool koth_override_line(koth_override_t *o, const char *line);

// ---- device (hooks_koth_diag.c), Unity main thread ----
// At battle start: reads build-time values, then the override file; moves `zone` if asked. `field_data` = FieldData*.
void kf_kdiag_battle_start(koth_point_t zone[KOTH_TEAMS], const void *field_data);
void kf_kdiag_update(void);  // after the KotH update step: speed samples (100 ms) and circle projection (500 ms)
int32_t kf_kdiag_permille(int32_t permille);
void kf_kdiag_halo_force(float multipliers[3]);
#endif
