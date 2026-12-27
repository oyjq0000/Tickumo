#!/bin/bash
# Manual, isolated end-to-end check. Use a disposable/local self-signed test
# identity, NEVER the publisher's signing identity. No credentials or network.
set -euo pipefail
cd "$(dirname "$0")/.."
base="$PWD"
export TICKUMO_PREVIEW_IDENTITY="${1:-}"
[[ "$TICKUMO_PREVIEW_IDENTITY" =~ ^[0-9a-fA-F]{40}$ ]] || {
    echo "Usage: test-vault.sh '<self-signed test certificate fingerprint>'" >&2; exit 64; }
work="$(mktemp -d /private/tmp/tickumo-vault.XXXXXXXX)"
id="io.github.oyjq0000.VaultTest$(uuidgen | tr -d -)"
file="$work/Tickumo/calendar-links.v1"
service="$work/TickumoVault.xpc"
app="$work/live/Tickumo.app"
exe="Contents/MacOS/Tickumo"
nested="Contents/XPCServices/TickumoVault.xpc"
volume="$work/mount"
mounted=no
absent() {
    if security find-generic-password -s "$id.calendar.v1" >/dev/null 2>&1; then return 1; else [[ $? == 44 ]]; fi
}
remove_item() {
    printf remove > "$file.action"
    "$work/A/Tickumo.app/$exe" --probe remove
    test ! -e "$file.action"
    absent
}
cleanup() {
    if [[ "$mounted" == yes ]]; then hdiutil detach -quiet "$volume"; fi
    if ! absent; then remove_item; fi
    rm -rf "$work"
}
trap cleanup EXIT
absent
mkdir -p "$work"/{macos/Tests,Tickumo,live,mount}
cp -R Tickumo Vault Updates scripts "$work/macos/"
cp Tests/mcp-stdio.py "$work/macos/Tests/"
for dir in common docs windows LICENSE; do ln -s "$base/../$dir" "$work/$dir"; done
cd "$work/macos"
# Change only the disposable source copy. No test entry point or service
# management command is compiled into a normal application or service.
sed -i '' "s/io\.github\.oyjq0000\.Tickumo/$id/g" Tickumo/Info.plist Vault/Info.plist \
    Vault/Protocol.swift Tickumo/Connections/VaultCipher.swift scripts/build.sh
sed -i '' "s|static let file = FileManager.default.urls.*|static let file = URL(fileURLWithPath: \"$work\", isDirectory: true)|" Vault/Protocol.swift
cat "$base/Tests/VaultFixture/Setup.swift" Vault/main.swift > "$work/main.swift"
mv "$work/main.swift" Vault/
sed -i '' '/static func main() {/a\
        if CommandLine.arguments.count == 3, CommandLine.arguments[1] == "--probe" {\
            do { try VaultProbe.run(CommandLine.arguments[2]); exit(0) } catch { print(error); exit(1) }\
        }
' Tickumo/Tickumo.swift
./scripts/vault.sh build "$service" > "$work/sha"
TICKUMO_VAULT_SHA256="$(cut -d= -f2 "$work/sha")"
export TICKUMO_VAULT_SHA256
build_image() {
    local label="$1" version="$2"
    sed "s/BUILD_LABEL/$label/" "$base/Tests/VaultFixture/Probe.swift" > Tickumo/Connections/VaultProbe.swift
    plutil -replace CFBundleShortVersionString -string "$version.0.0" Tickumo/Info.plist
    plutil -replace CFBundleVersion -string "$version" Tickumo/Info.plist
    TICKUMO_BUILD_DIR="$work/build" ./scripts/build.sh --xpc-preview "$service"
    ./scripts/prepare-release.sh --xpc-preview "$work/build/Tickumo.app"
    local image="$work/artifacts/macos/prerelease/macos-v$version.0.0-preview/tickumo-macos-v$version.0.0-preview.dmg"
    hdiutil attach -readonly -quiet -nobrowse -noautoopen -mountpoint "$volume" "$image"
    mounted=yes
    ditto "$volume/Tickumo.app" "$work/$label/Tickumo.app"
    hdiutil detach -quiet "$volume"
    mounted=no
    ./scripts/vault.sh verify-app "$work/$label/Tickumo.app"
}
install_copy() {
    if [[ -d "$app" ]]; then mv "$app" "$(mktemp -d "$work/prev.XXXXXXXX")/Tickumo.app"; fi
    ditto "$work/$1/Tickumo.app" "$app"
}
run_probe() { "$app/$exe" --probe "$1"; }
build_image A 1
build_image B 2
diff -qr "$work/A/Tickumo.app/$nested" "$work/B/Tickumo.app/$nested"
for arch in arm64 x86_64; do
    hash() { codesign -dvvv --arch "$arch" "$work/$1/Tickumo.app" 2>&1 | sed -n 's/^CDHash=//p'; }
    [[ -n "$(hash A)" && "$(hash A)" != "$(hash B)" ]]
done
echo "PASS — changed hosts, identical signed universal service"
install_copy A
run_probe empty
absent
run_probe create
run_probe read
install_copy B
run_probe read
run_probe retry
run_probe update
"$work/B/Tickumo.app/$exe" --probe read
if [[ "$(uname -m)" == arm64 && -f /Library/Apple/usr/libexec/oah/libRosettaRuntime ]]; then
    /usr/bin/arch -x86_64 "$app/$exe" --probe read
    echo "PASS — Intel client under Rosetta"
fi
for control in signer identifier service replaced missing; do
    install_copy B
    sign="$TICKUMO_PREVIEW_IDENTITY"
    case "$control" in
        signer) sign=- ;;
        identifier) plutil -replace CFBundleIdentifier -string "$id.Sibling" "$app/Contents/Info.plist" ;;
        service) codesign --force --options runtime --timestamp=none --sign - "$app/$nested" ;;
        replaced)
            plutil -replace CFBundleVersion -string 99 "$app/$nested/Contents/Info.plist"
            codesign --force --options runtime --timestamp=none --sign "$sign" "$app/$nested" ;;
        missing) mv "$app/$nested" "$work/removed.xpc" ;;
    esac
    codesign --force --options runtime --timestamp=none --sign "$sign" "$app"
    codesign --verify --deep --strict "$app"
    if ./scripts/vault.sh verify-app "$app" >/dev/null 2>&1; then exit 8; fi
    echo "Rejecting $control"
    run_probe unavailable
done
install_copy B
run_probe read
cp "$file" "$work/intact"
printf damaged > "$file"
run_probe invalid
mv "$work/intact" "$file"
run_probe read
remove_item
run_probe denied
absent
run_probe legacy
printf seed > "$file.action"
run_probe read
test ! -e "$file.action"
install_copy A
run_probe update
install_copy B
run_probe read
remove_item
echo "PASS — v1 compatibility, retries, signed DMG replacement, negative controls, test Keychain item removed"
