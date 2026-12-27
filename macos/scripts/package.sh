#!/bin/bash
# Package a local preview. No upload, signing identity, or developer account required.
set -euo pipefail
cd "$(dirname "$0")/.."
out="$PWD/../artifacts/macos"
app="${TICKUMO_BUILD_DIR:-$out}/Tickumo.app"
mkdir -p "$out"
codesign --verify --deep --strict --all-architectures "$app"
for arch in arm64 x86_64; do lipo "$app/Contents/MacOS/Tickumo" -verify_arch "$arch"; done
if [[ -d "$app/Contents/XPCServices" ]]; then ./scripts/vault.sh verify-app "$app"; fi
version="$(plutil -extract CFBundleShortVersionString raw "$app/Contents/Info.plist")"
name="tickumo-macos-v$version-local"
work="$(mktemp -d "$out/package.XXXXXX")"
trap 'rm -rf "$work"' EXIT
mkdir "$work/image"
ditto "$app" "$work/image/Tickumo.app"
ln -s /Applications "$work/image/Applications"
hdiutil create -quiet -volname "Tickumo $version" -srcfolder "$work/image" -format UDZO "$work/$name.dmg"
hdiutil verify -quiet "$work/$name.dmg"
mv -f "$work/$name.dmg" "$out/"
cd "$out"
shasum -a 256 "$name.dmg" > "$name.dmg.sha256"
shasum -a 256 -c "$name.dmg.sha256"
