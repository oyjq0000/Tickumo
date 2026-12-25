#!/bin/bash
# Exercise a real signed DMG, helper, atomic swap, successful restart and failed boot.
# The test private key, binaries and simulated agenda all stay in the temporary folder.
set -euo pipefail
cd "$(dirname "$0")/.."
work="$(mktemp -d)"
work="$(cd "$work" && pwd -P)"
trap 'rm -rf "$work"' EXIT
export TICKUMO_FIXTURE_DIR="$work" CHINA_CLOCK_DATA_DIR="$work/data"
mkdir -p "$work/data" "$work/image" "$work/live"
printf '2027-01-01|测试日程\n' > "$work/data/agenda.txt"
for arch in arm64 x86_64; do
    xcrun --sdk macosx swiftc -swift-version 5 -target "$arch-apple-macos13.0" \
        Tickumo/Calendar/{Calendar,AlmanacDetails}.swift Tickumo/Agenda/Agenda.swift \
        Tickumo/Updates/{MacRelease,UpdateInstaller,UpdateRestart}.swift \
        Tests/UpdateFixture/main.swift -o "$work/$arch"
done
lipo -create "$work/arm64" "$work/x86_64" -output "$work/fixture"
# Run the same signing tool used by releases, with an isolated key and public pin.
mkdir "$work/scripts"
cp scripts/sign-update.swift "$work/scripts/"
export TICKUMO_RELEASE_KEY_DIR="$work/secrets"
signer="$work/scripts/sign-update.swift"
xcrun swift "$signer" init
xcrun swift "$signer" check
cp "$work/Updates/update-key.pub" "$work/pin"
echo "mismatch" > "$work/Updates/update-key.pub"
if xcrun swift "$signer" check 2>/dev/null; then exit 15; fi
mv "$work/pin" "$work/Updates/update-key.pub"
if xcrun swift "$signer" init 2>/dev/null; then exit 14; fi
test "$(stat -f %Lp "$work/secrets/update-ed25519.key")" = 600
./scripts/resources.sh "$work/resources"
make_bundle() {
    local app="$1/Tickumo.app" major="$2"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    cp Tickumo/Info.plist "$app/Contents/"
    plutil -replace CFBundleShortVersionString -string "$major.0.0" "$app/Contents/Info.plist"
    plutil -replace CFBundleVersion -string "$major" "$app/Contents/Info.plist"
    cp "$work/fixture" "$app/Contents/MacOS/Tickumo"
    cp "$work/resources/"{almanac.json,lunar.csv,terms.csv} "$work/Updates/update-key.pub" "$app/Contents/Resources/"
    codesign -f -s - --timestamp=none "$app"
}
make_image() {
    rm -rf "$work/image/Tickumo.app"
    make_bundle "$work/image" "$1"
    local dmg="tickumo-macos-v$1.0.0.dmg"
    hdiutil create -quiet -ov -volname Fixture -srcfolder "$work/image" -format UDZO "$work/$dmg"
    xcrun swift "$signer" sign "$work/$dmg"
    (cd "$work" && shasum -a 256 -c "$dmg.sha256")
    export FIXTURE_DMG="$dmg"
}
wait_for_job() {
    for ((i=0;i<200;i++)); do
        if [[ -s "$work/$1" ]] && ! compgen -G "$work/live/.tickumo-update-*" >/dev/null; then
            [[ "$(cat "$work/$1")" == "2.0.0" ]]
            return
        fi
        sleep 0.1
    done
    echo "No completion for $1" >&2
    exit 1
}
app="$work/live/Tickumo.app"
run="$app/Contents/MacOS/Tickumo"
make_bundle "$work/live" 1
make_image 2
"$run" reject 4.0.0
"$run" cancel 2.0.0
test "$(plutil -extract CFBundleShortVersionString raw "$app/Contents/Info.plist")" = 1.0.0
"$run" prepare 2.0.0
wait_for_job boot
test "$(plutil -extract CFBundleShortVersionString raw "$app/Contents/Info.plist")" = 2.0.0
"$run" reject 2.0.0
make_image 3
"$run" prepare 3.0.0
wait_for_job restored
test "$(plutil -extract CFBundleShortVersionString raw "$app/Contents/Info.plist")" = 2.0.0
codesign --verify --strict --deep "$app"
test "$(cat "$work/data/agenda.txt")" = '2027-01-01|测试日程'
echo "PASS — signed DMG, mismatched version, cancellation, atomic upgrade, downgrade protection and failed-launch rollback"
