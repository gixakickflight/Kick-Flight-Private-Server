#!/usr/bin/env bash
# Host tests for the pure C logic of libkfpatch (no Android, no game). Override the compiler with CC.
set -Eeuo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
src="$repo/src/native/kfpatch"

cc="${CC:-}"
if [[ -z "$cc" ]]; then
    for candidate in cc gcc clang; do
        if command -v "$candidate" >/dev/null 2>&1; then
            cc="$candidate"
            break
        fi
    done
fi
if [[ -z "$cc" ]] || ! command -v "$cc" >/dev/null 2>&1; then
    echo "test-kfpatch-core: no host C compiler found (cc/gcc/clang, or set CC)" >&2
    exit 1
fi

out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

flags=(-std=c11 -O1 -g -Wall -Wextra -Werror)
san=(-fsanitize=address,undefined -fno-sanitize-recover=all)
printf 'int main(void) { return 0; }\n' >"$out/probe.c"
if "$cc" "${san[@]}" "$out/probe.c" -o "$out/probe" >/dev/null 2>&1 && "$out/probe" >/dev/null 2>&1; then
    flags+=("${san[@]}")
    echo "test-kfpatch-core: $cc with ASan+UBSan"
else
    echo "test-kfpatch-core: $cc without sanitizers (ASan+UBSan unavailable)"
fi

"$cc" "${flags[@]}" -DKF_KOTH_DIAG=1 "$src/koth_core.c" "$src/koth_diag_parse.c" "$src/tests/test_koth_core.c" -o "$out/test_koth_core"
"$out/test_koth_core"
"$cc" "${flags[@]}" "$src/koth_core.c" "$src/koth_stats.c" "$src/tests/test_koth_stats.c" -o "$out/test_koth_stats" -lm
"$out/test_koth_stats"

"$cc" "${flags[@]}" "$src/koth_bots.c" "$src/koth_bots_team.c" "$src/tests/test_koth_bots.c" -o "$out/test_koth_bots"
"$out/test_koth_bots"
