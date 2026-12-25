#!/bin/bash
# Build without a full Xcode installation. Output is local/ad-hoc by default.
set -euo pipefail
cd "$(dirname "$0")/.."
out="${TICKUMO_BUILD_DIR:-$PWD/../artifacts/macos}"
mkdir -p "$out"
out="$(cd "$out" && pwd -P)"
if [[ -x "$out/Tickumo.app/Contents/MacOS/Tickumo" ]] &&
   lsof -t "$out/Tickumo.app/Contents/MacOS/Tickumo" >/dev/null 2>&1; then
    echo 'Tickumo is running here. Set TICKUMO_BUILD_DIR to a separate preview directory.' >&2
    exit 1
fi
work="$(mktemp -d "$out/build.XXXXXX")"
trap 'rm -rf "$work"' EXIT
bundle="$work/Tickumo.app"
mkdir -p "$bundle/Contents/MacOS"
cp Tickumo/Info.plist "$bundle/Contents/"
plutil -lint "$bundle/Contents/Info.plist"
./scripts/resources.sh "$bundle/Contents/Resources"
for arch in arm64 x86_64; do
    xcrun --sdk macosx swiftc -O -j 4 -swift-version 5 -target "$arch-apple-macos13.0" \
        -parse-as-library -module-name Tickumo Tickumo/Tickumo.swift Tickumo/*/*.swift -o "$work/Tickumo-$arch"
done
lipo -create "$work/Tickumo-arm64" "$work/Tickumo-x86_64" -output "$bundle/Contents/MacOS/Tickumo"
codesign --force --sign - --timestamp=none "$bundle"
codesign --verify --strict --verbose "$bundle"
mv -f "$out/Tickumo.app" "$work/previous.app" 2>/dev/null || test ! -e "$out/Tickumo.app"
mv "$bundle" "$out/"
echo "$out/Tickumo.app"
