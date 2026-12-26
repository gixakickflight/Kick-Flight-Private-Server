#!/usr/bin/env bash
# Builds libkfpatch.so (arm64-v8a) with the Android NDK clang. Output: .local/artifacts/kfpatch/libkfpatch.so
# NDK: $ANDROID_NDK_ROOT, else the newest ndk/ under the SDK. Install (no sudo):
#   ~/Android/Sdk/cmdline-tools/latest/bin/sdkmanager "ndk;27.2.12479018"
set -Eeuo pipefail
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
sdk="${ANDROID_SDK_ROOT:-${ANDROID_HOME:-$HOME/Android/Sdk}}"
ndk="${ANDROID_NDK_ROOT:-$(ls -d "$sdk"/ndk/*/ 2>/dev/null | sort -V | tail -1)}"
[[ -n "$ndk" && -d "$ndk" ]] || { echo "NDK not found; run: $sdk/cmdline-tools/latest/bin/sdkmanager \"ndk;27.2.12479018\"" >&2; exit 1; }
cc="$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin/aarch64-linux-android26-clang"
out="$repo/.local/artifacts/kfpatch"; mkdir -p "$out"
srcs=("$repo"/src/native/kfpatch/*.c "$repo"/src/native/kfpatch/caves_gen.S "$repo"/src/native/kfpatch/kothhud_bundle.S)
koth_diag=()  # KotH KFDIAG lines (hooks_koth.c); independent of KF_DIAG
[[ "${KF_KOTH_DIAG:-0}" == 1 ]] && koth_diag=(-DKF_KOTH_DIAG=1)
# Halo measurement (needs KF_KOTH_DIAG=1): KF_KOTH_HALO_FORCE=x,y,z multiplies the prefab scale instead of (k,1,k)
[[ "${KF_KOTH_DIAG:-0}" == 1 && -n "${KF_KOTH_HALO_FORCE:-}" ]] && koth_diag+=("-DKF_KOTH_HALO_FORCE=$KF_KOTH_HALO_FORCE")
# Zone centre override for tests (metres, x,z[,x2,z2]); refused without KF_KOTH_DIAG=1
if [[ -n "${KF_KOTH_CENTRE:-}" ]]; then
    [[ "${KF_KOTH_DIAG:-0}" == 1 ]] || { echo "KF_KOTH_CENTRE needs KF_KOTH_DIAG=1" >&2; exit 1; }
    koth_diag+=("-DKF_KOTH_CENTRE=\"$KF_KOTH_CENTRE\"")
fi
# Capture test: the local team's zone moves to the local player after match start; refused without KF_KOTH_DIAG=1
if [[ "${KF_KOTH_CENTRE_ON_ME:-0}" == 1 ]]; then
    [[ "${KF_KOTH_DIAG:-0}" == 1 ]] || { echo "KF_KOTH_CENTRE_ON_ME needs KF_KOTH_DIAG=1" >&2; exit 1; }
    koth_diag+=(-DKF_KOTH_CENTRE_ON_ME=1)
fi
if [[ "${KF_KOTH_DIAG:-0}" != 1 ]]; then  # the measuring aids are not even compiled into a release
    kept=()
    for f in "${srcs[@]}"; do
        case "$f" in */hooks_koth_diag.c | */koth_diag_parse.c) ;; *) kept+=("$f") ;; esac
    done
    srcs=("${kept[@]}")
fi
extra_flags=()
for _flag in KF_KOTHHUD_OFF KF_KOTHHUD_DEMO KF_NATIVE_DIAG KF_PINGHUD_OPTION KF_OPT_DUMP KF_PING_DUMP; do
    [[ "${!_flag:-0}" == 1 ]] && extra_flags+=("-D${_flag}=1")
done
SOURCE_DATE_EPOCH=0 "$cc" -shared -fPIC -O2 -fvisibility=hidden -fasynchronous-unwind-tables -Wall -Wextra \
  -Wl,--build-id=none -Wl,-z,max-page-size=16384 -ffile-prefix-map="$repo"=. \
  ${koth_diag[@]+"${koth_diag[@]}"} -Wa,-I"$repo/content/resources/ui-koth" ${extra_flags[@]+"${extra_flags[@]}"} ${KF_PROOF_RVA:+-DKF_PROOF_RVA=$KF_PROOF_RVA} ${KF_CRI_TEST:+-DKF_CRI_TEST=$KF_CRI_TEST} ${KF_UNITY_TEST:+-DKF_UNITY_TEST=$KF_UNITY_TEST} ${KF_FILL_DELAY_MS:+-DKF_FILL_DELAY_MS=$KF_FILL_DELAY_MS} \
  -o "$out/libkfpatch.so" "${srcs[@]}" -llog -lm -Wl,--no-undefined
sha256sum "$out/libkfpatch.so"
