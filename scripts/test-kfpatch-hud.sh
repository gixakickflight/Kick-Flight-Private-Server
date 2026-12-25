#!/usr/bin/env bash
# Host tests for the KotH HUD logic: strict warnings, then the same with ASan and UBSan.
# Without the host sanitizer runtimes (libasan, libubsan) the NDK's clang works:
#   CC=<ndk>/toolchains/llvm/prebuilt/linux-x86_64/bin/clang CFLAGS=--target=x86_64-unknown-linux-gnu
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dir="$repo/src/native/kfpatch"
cc="${CC:-cc}"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

for flags in "" "-fsanitize=address,undefined -fno-sanitize-recover=all"; do
    echo "== $cc -std=c11 -Wall -Wextra -Werror $flags"
    # shellcheck disable=SC2086
    "$cc" ${CFLAGS:-} -std=c11 -O1 -g -Wall -Wextra -Werror $flags \
        "$dir/koth_hud_logic.c" "$dir/tests/test_koth_hud_logic.c" -o "$out/test"
    "$out/test"
done
