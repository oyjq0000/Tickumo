#!/bin/bash
# Local builds can opt into a persistent identity in this checkout's Git config.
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
identity=""
if [[ -z "${CI:-}" ]] && git rev-parse --git-dir >/dev/null 2>&1; then
    if identity="$(git config --local --get tickumo.localSigningIdentity)"; then
        if [[ ! "$identity" =~ ^[0-9A-Fa-f]{40}$ ]]; then
            echo 'tickumo.localSigningIdentity must be a full codesign certificate fingerprint.' >&2
            exit 64
        fi
    elif [[ $? != 1 ]]; then
        echo 'Unable to read the local signing configuration.' >&2
        exit 1
    fi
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
if [[ -n "$identity" ]]; then
    # Never silently switch back to ad hoc if the configured signing key is unavailable.
    /usr/bin/codesign --force --sign "$identity" --options runtime --timestamp=none "$bundle"
    requirement="identifier \"io.github.oyjq0000.Tickumo\" and certificate leaf = H\"$identity\""
    /usr/bin/codesign --verify --strict --all-architectures -R "=$requirement" "$bundle"
else
    /usr/bin/codesign --force --sign - --timestamp=none "$bundle"
fi
/usr/bin/codesign --verify --strict --all-architectures --verbose "$bundle"
mv -f "$out/Tickumo.app" "$work/previous.app" 2>/dev/null || test ! -e "$out/Tickumo.app"
mv "$bundle" "$out/"
echo "$out/Tickumo.app"
