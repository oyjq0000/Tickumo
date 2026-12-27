#!/bin/bash
# Only --submit contacts Apple. No mode publishes to GitHub or changes the input app.
set -euo pipefail
if [[ $# != 2 || ( "$1" != --submit && "$1" != --rehearse && "$1" != --preview && "$1" != --xpc-preview ) || ! -d "$2/Contents" ]]; then
    echo 'Usage: prepare-release.sh --rehearse|--preview|--xpc-preview|--submit /path/to/Tickumo.app' >&2
    exit 64
fi
mode="$1"
app="$(cd "$2" && pwd -P)"
cd "$(dirname "$0")/.."
out="$PWD/../artifacts/macos/release"
plist="$app/Contents/Info.plist"
codesign --verify --strict --deep --all-architectures "$app"
for arch in arm64 x86_64; do lipo "$app/Contents/MacOS/Tickumo" -verify_arch "$arch"; done
xpc=no
if [[ -d "$app/Contents/XPCServices" ]] || plutil -extract TickumoVaultSHA256 raw "$plist" >/dev/null 2>&1; then
    [[ "$mode" == --xpc-preview || "$mode" == --rehearse ]] || {
        echo "Do not re-sign an XPC preview. Use --xpc-preview, or rebuild without XPC." >&2; exit 1; }
    ./scripts/vault.sh verify-app "$app"
    xpc=yes
elif [[ "$mode" == --xpc-preview ]]; then
    echo "Expected a signed XPC preview." >&2; exit 1
fi
cmp "$app/Contents/Resources/update-key.pub" Updates/update-key.pub
for field in CFBundleShortVersionString CFBundleVersion CFBundleIdentifier CFBundleExecutable CFBundlePackageType LSMinimumSystemVersion; do
    test "$(plutil -extract "$field" raw "$plist")" = "$(plutil -extract "$field" raw Tickumo/Info.plist)"
done
version="$(plutil -extract CFBundleShortVersionString raw "$plist")"
part='(0|[1-9][0-9]{0,3})'
[[ "$version" =~ ^$part[.]$part[.]$part$ && "$(plutil -extract CFBundleVersion raw "$plist")" =~ ^[1-9][0-9]*$ ]]
tag="macos-v$version"
if [[ "$mode" == --preview || "$mode" == --xpc-preview ]]; then
    # Deliberately outside both the stable tag grammar and sign-update.swift's allowlist.
    tag="$tag-preview"
    out="$PWD/../artifacts/macos/prerelease"
    [[ ! -e "$out/$tag" ]] || { echo "Preview already exists: $tag" >&2; exit 1; }
fi
name="tickumo-$tag.dmg"
profile="${TICKUMO_NOTARY_PROFILE:-TickumoNotary}"
if [[ "$mode" == --submit ]]; then
    : "${IDENTITY:?Set IDENTITY to a Developer ID Application identity}"
    [[ ! -e "$out/$tag" ]] || { echo "Release already exists: $tag" >&2; exit 1; }
    ./scripts/check-release.sh --notary
fi
if [[ "$mode" != --rehearse ]]; then
    mkdir -p "$out"
    work="$(mktemp -d "$out/prepare.XXXXXXXX")"
else
    work="$(mktemp -d)"
fi
trap 'rm -rf "$work"' EXIT
mkdir "$work/image" "$work/assets"
copy="$work/image/Tickumo.app"
dmg="$work/assets/$name"
ditto "$app" "$copy"
ln -s /Applications "$work/image/Applications"
if [[ "$mode" == --submit ]]; then
    codesign --force --options runtime --timestamp --sign "$IDENTITY" "$copy"
    codesign -dv --verbose=4 "$copy" 2>"$work/identity"
    grep -q '^Authority=Developer ID Application:' "$work/identity"
    grep -q '^Timestamp=' "$work/identity"
    grep -q 'flags=.*runtime' "$work/identity"
    team="$(sed -n 's/^TeamIdentifier=//p' "$work/identity")"
    [[ "$team" =~ ^[A-Z0-9]{10}$ ]]
elif [[ "$xpc" == yes ]]; then
    # Preserve both signatures, including the original service bytes.
    ./scripts/vault.sh verify-app "$copy"
else
    codesign --force --options runtime --timestamp=none --sign - "$copy"
fi
codesign --verify --deep --strict --all-architectures "$copy"
hdiutil create -quiet -volname "Tickumo $version" -srcfolder "$work/image" -format UDZO "$dmg"
if [[ "$mode" == --submit ]]; then
    codesign --timestamp --sign "$IDENTITY" --identifier "io.github.oyjq0000.Tickumo.dmg" "$dmg"
    codesign --verify --strict "$dmg"
    codesign -dv --verbose=4 "$dmg" 2>"$work/disk-identity"
    grep -qx "TeamIdentifier=$team" "$work/disk-identity"
fi
# Inspect contents and execute both MCP suites before any submission.
./scripts/verify-image.sh "$dmg" "$copy"
if [[ "$mode" == --rehearse ]]; then
    echo "PASS — local hardened-runtime rehearsal. No upload, release credentials or production artifacts."
    exit 0
fi
if [[ "$mode" == --preview || "$mode" == --xpc-preview ]]; then
    (cd "$work/assets" && shasum -a 256 "$name" > "$name.sha256" && shasum -a 256 -c "$name.sha256")
    [[ ! -e "$out/$tag" ]] || { echo "Preview already exists: $tag" >&2; exit 1; }
    mv "$work/assets" "$out/$tag"
    echo "Unnotarized preview ($mode) at $out/$tag. No update signature or upload."
    exit 0
fi
xcrun notarytool submit "$dmg" --keychain-profile "$profile" --wait --output-format json >"$work/submission.json" || {
    echo "Apple submission failed. No update was signed." >&2
    plutil -extract id raw "$work/submission.json" 2>/dev/null || true
    exit 1
}
request="$(plutil -extract id raw "$work/submission.json")"
echo "Apple submission ID: $request"
if [[ "$(plutil -extract status raw "$work/submission.json")" != Accepted ]]; then
    echo "Not accepted. Inspect this submission with notarytool log. No update was signed." >&2
    exit 1
fi
xcrun stapler staple "$dmg"
xcrun stapler validate "$dmg"
codesign --verify --strict "$dmg"
spctl --assess --type open --context context:primary-signature "$dmg"
spctl --assess --type execute "$copy"
./scripts/verify-image.sh "$dmg" "$copy"
# Ticket stapling changes the bytes. Only the final immutable image can receive a sidecar.
xcrun swift scripts/sign-update.swift sign "$dmg"
(cd "$work/assets" && shasum -a 256 -c "$name.sha256")
# The destination must still be free if another operator has finished in the meantime.
if [[ -e "$out/$tag" ]]; then echo "Release already exists: $tag" >&2; exit 1; fi
mv "$work/assets" "$out/$tag"
echo "Local assets ready at $out/$tag. Nothing was published to GitHub."
