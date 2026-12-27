// Parser for the KotH diagnostic override file. Compiled away without KF_KOTH_DIAG.
#include "koth_diag.h"
#ifdef KF_KOTH_DIAG
#include <stdio.h>
#include <string.h>

static bool sane(float v) { return v > -10000.0f && v < 10000.0f; }  // also rejects NaN

bool koth_override_line(koth_override_t *o, const char *line) {
    float v[4];
    int n;
    if (strncmp(line, "force=", 6) == 0) {
        if (sscanf(line + 6, "%f,%f,%f", &v[0], &v[1], &v[2]) != 3) return false;
        for (int i = 0; i < 3; i++)
            if (!(v[i] >= 0.0f && v[i] <= 100.0f)) return false;
        for (int i = 0; i < 3; i++) o->force[i] = v[i];
        o->has_force = true;
        return true;
    }
    if (strncmp(line, "centre=", 7) == 0) {
        n = sscanf(line + 7, "%f,%f,%f,%f", &v[0], &v[1], &v[2], &v[3]);
        if (n != 2 && n != 4) return false;
        for (int i = 0; i < n; i++)
            if (!sane(v[i])) return false;
        o->centres = n / 2;
        for (int z = 0; z < o->centres; z++) o->centre[z] = (koth_point_t){v[2 * z], v[2 * z + 1]};
        return true;
    }
    if (strncmp(line, "permille=", 9) == 0) {
        int p;
        if (sscanf(line + 9, "%d", &p) != 1 || p < 1 || p > 1000) return false;
        o->permille = p;
        o->has_permille = true;
        return true;
    }
    return false;
}
#endif
