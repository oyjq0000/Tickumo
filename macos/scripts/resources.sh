#!/bin/bash
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="${1:?target resources directory}"
mkdir -p "$out/holidays"
mkdir -p "$out/Companion"
cp "$root"/common/companion/{*.png,animations.json} "$out/Companion/"
cp "$root/common/quota-plugins/cc-switch/plugin.json" "$out/cc-switch.json"
cp "$root"/common/holidays/{*.json,LICENSE} "$out/holidays/"
cp "$root/macos/Updates/update-key.pub" "$out/"
cp "$root/common/lunar.csv" "$root/LICENSE" "$root/docs/brand/mark.svg" "$out/"
# windows/Calendar/SolarTermDates.cs remains the single source of truth for both apps.
terms="$root/windows/Calendar/SolarTermDates.cs"
sed -nE 's/^[[:space:]]*"([0-9]{48})",.*\/\/ ([0-9]{4}).*/\2,\1/p' "$terms" > "$out/terms.csv"
awk -F, '$1 != 1900+NR || length($2) != 48 {exit 1} END {if(NR != 200) exit 1}' "$out/terms.csv"
sed -nE 's/.*Attribution = "(.*)";/\1/p' "$terms" > "$out/Attribution.txt"
echo 'China holiday data by NateScarlet/holiday-cn (MIT). https://github.com/NateScarlet/holiday-cn' >> "$out/Attribution.txt"
xcrun --sdk macosx swift "$root/macos/scripts/almanac.swift" "$root/windows/Calendar" "$out/almanac.json"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
mkdir "$work/Tickumo.iconset"
xcrun --sdk macosx swift "$root/macos/scripts/icon.swift" "$root/docs/brand" "$work/Tickumo.iconset"
iconutil -c icns "$work/Tickumo.iconset" -o "$out/Tickumo.icns"
