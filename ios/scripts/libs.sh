#!/bin/bash
# Builds libs/SnailCodecs.xcframework (KTC and VP9 decoders) for iPhone, iPad and the simulator. Needs Xcode and Rust.
set -euo pipefail
cd "$(dirname "$0")/.."
VPX_TAG=v1.17.0
VPX_COMMIT=6df3ec34557879fff673706f4a1d9fbd0f3a6f0e
MIN=17.0
W="$PWD/build/libs"
rm -rf "$W" libs
mkdir -p "$W" libs

[ -d build/libvpx ] || git clone -q --depth 1 --branch "$VPX_TAG" https://github.com/webmproject/libvpx build/libvpx
[ "$(git -C build/libvpx rev-parse HEAD)" = "$VPX_COMMIT" ] || { echo "libvpx is not $VPX_COMMIT" >&2; exit 1; }
rustup target add aarch64-apple-ios aarch64-apple-ios-sim

one() {  # sdk, rust target, clang target
    local sdk=$1 rust=$2 target=$3 out="$W/$1"
    mkdir -p "$out/vpx" "$out/headers/SnailCodecs"
    cp -R build/libvpx "$out/src"
    sed -i '' "s/IOS_VERSION_MIN=\"[0-9.]*\"/IOS_VERSION_MIN=\"$MIN\"/" "$out/src/build/make/configure.sh"
    if [ "$sdk" = iphonesimulator ]; then
        sed -i '' -e 's/iphoneos/iphonesimulator/g' -e 's/-miphonesimulator-version-min/-mios-simulator-version-min/g' "$out/src/build/make/configure.sh"
    fi
    (cd "$out/vpx" && "$out/src/configure" --target=arm64-darwin-gcc --disable-examples --disable-tools --disable-docs --disable-unit-tests \
        --disable-vp8 --disable-vp9-encoder --enable-vp9-decoder --enable-pic --disable-webm-io --disable-libyuv --disable-debug-libs --disable-install-docs \
        > configure.log 2>&1 || { tail -40 configure.log config.log; exit 1; }
     make -j"$(sysctl -n hw.ncpu)" > make.log 2>&1 || { tail -60 make.log; exit 1; })
    xcrun --sdk "$sdk" clang -target "$target" -O3 -Wall -Werror -I "$out/src" -I "$out/vpx" -I codecs -c codecs/snail_vp9.c -o "$out/snail_vp9.o"
    IPHONEOS_DEPLOYMENT_TARGET=$MIN cargo build --release --manifest-path ktc/Cargo.toml --target "$rust" --target-dir "$W/rust"
    xcrun libtool -static -o "$out/libSnailCodecs.a" "$out/snail_vp9.o" "$out/vpx/libvpx.a" "$W/rust/$rust/release/libsnailktc.a"
    cp codecs/*.h codecs/module.modulemap "$out/headers/SnailCodecs/"
}
one iphoneos aarch64-apple-ios "arm64-apple-ios$MIN"
one iphonesimulator aarch64-apple-ios-sim "arm64-apple-ios$MIN-simulator"
xcodebuild -create-xcframework -library "$W/iphoneos/libSnailCodecs.a" -headers "$W/iphoneos/headers" \
    -library "$W/iphonesimulator/libSnailCodecs.a" -headers "$W/iphonesimulator/headers" -output libs/SnailCodecs.xcframework
