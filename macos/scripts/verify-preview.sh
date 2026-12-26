#!/bin/bash
# Verify the contents of the actual disk image. Never run an unverified download.
set -euo pipefail
cd "$(dirname "$0")/.."
out="$PWD/../artifacts/macos"
source_app="${TICKUMO_BUILD_DIR:-$out}/Tickumo.app"
version="$(plutil -extract CFBundleShortVersionString raw Tickumo/Info.plist)"
name="tickumo-macos-v$version-local.dmg"
(cd "$out" && shasum -a 256 -c "$name.sha256")
./scripts/verify-image.sh "$out/$name" "$source_app"
