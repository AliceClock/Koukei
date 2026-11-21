#!/usr/bin/env bash
# Run inside the container digest recorded in sources.lock.json.
# Extract the source package into an empty Linux volume before running this.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
python3 "$root/koukei-build/rebuild_source.py" "$root"
work="${KOUKEI_SNAPSHOT_BUILD:-$root/rebuild}"
mkdir -p "$work"
cmake -S "$root/recipe" -B "$work/build" -G Ninja \
 -DTARGET_ARCH=x86_64-w64-mingw32 -DGCC_ARCH=x86-64 -DCOMPILER_TOOLCHAIN=clang \
 -DCMAKE_INSTALL_PREFIX="$work/clang_root" -DMINGW_INSTALL_PREFIX="$work/sysroot" \
 -DSINGLE_SOURCE_LOCATION="$root/sources" -DRUSTUP_LOCATION="$work/rust" \
 -DCLANG_PACKAGES_LTO=ON -DENABLE_CCACHE=OFF -DMAKEJOBS=4
cmake --build "$work/build" --target llvm rustup -j 4
cmake --build "$work/build" --target llvm-clang -j 4
# Vendor config is relative and included; no registry download or cargo vendor.
cmake --build "$work/build" --target koukei-libmpv-package -j 4
printf 'Rebuilt DLL: %s\n' "$work/build/koukei-runtime/libmpv-2.dll"
