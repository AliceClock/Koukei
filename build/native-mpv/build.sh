#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
work="${KOUKEI_NATIVE_WORK:-$root/.benchmark/native-build}"
mkdir -p "$work"
recipe_sha="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["recipe"])' "$root/build/native-mpv/sources.lock.json")"
git clone --filter=blob:none --no-checkout https://github.com/shinchiro/mpv-winbuild-cmake.git "$work/recipe"
git -C "$work/recipe" checkout --detach "$recipe_sha"
python3 "$root/build/native-mpv/prepare.py" "$work/recipe" "$work/build"
export GIT_AUTHOR_EMAIL=native-build@koukei.invalid GIT_COMMITTER_EMAIL=native-build@koukei.invalid
export GIT_AUTHOR_NAME=KoukeiNativeBuild GIT_COMMITTER_NAME=KoukeiNativeBuild
cmake -S "$work/recipe" -B "$work/build" -G Ninja \
 -DTARGET_ARCH=x86_64-w64-mingw32 -DGCC_ARCH=x86-64 -DCOMPILER_TOOLCHAIN=clang \
 -DCMAKE_INSTALL_PREFIX="$work/clang_root" -DMINGW_INSTALL_PREFIX="$work/sysroot" \
 -DSINGLE_SOURCE_LOCATION="$work/sources" -DRUSTUP_LOCATION="$work/rust" \
 -DCLANG_PACKAGES_LTO=ON -DENABLE_CCACHE=OFF -DMAKEJOBS=4
cmake --build "$work/build" --target llvm rustup -j 4
cmake --build "$work/build" --target llvm-clang -j 4
cmake --build "$work/build" --target subrandr-download -j 4
python3 "$root/build/native-mpv/vendor.py" "$work"
cmake --build "$work/build" --target koukei-libmpv-package -j 4
python3 "$root/build/native-mpv/package.py" "$work" "$root/artifacts/native-mpv"
