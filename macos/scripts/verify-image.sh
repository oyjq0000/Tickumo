#!/bin/bash
# Only for our own local artifacts. Compare before launching the mounted application copy.
set -euo pipefail
[[ $# == 2 && -f "$1" && -d "$2/Contents" ]] || exit 64
image="$(cd "$(dirname "$1")" && pwd -P)/$(basename "$1")"
source_app="$(cd "$2" && pwd -P)"
cd "$(dirname "$0")/.."
work="$(mktemp -d)"
volume="$work/mounted"
mkdir "$volume"
cleanup() {
    if [[ "$mounted" == yes ]]; then
        hdiutil detach -quiet "$volume" || { echo "Detach manually: $volume" >&2; return 1; }
    fi
    rmdir "$volume" && rm -rf "$work"
}
mounted=no
trap cleanup EXIT
hdiutil verify -quiet "$image"
hdiutil attach -quiet -readonly -nobrowse -noautoopen -mountpoint "$volume" "$image"
mounted=yes
test "$(readlink "$volume/Applications")" = /Applications
test ! -L "$volume/Tickumo.app"
ditto "$volume/Tickumo.app" "$work/Tickumo.app"
app="$work/Tickumo.app/Contents"
diff -qr "$source_app/Contents" "$app"
for key in CFBundleIdentifier CFBundleVersion CFBundleShortVersionString CFBundleExecutable CFBundlePackageType LSMinimumSystemVersion; do
    test "$(plutil -extract "$key" raw Tickumo/Info.plist)" = "$(plutil -extract "$key" raw "$app/Info.plist")"
done
cmp Updates/update-key.pub "$app/Resources/update-key.pub"
test -z "$(find "$app" -name '*.key' -o -name 'calendar-links.v1' -o -name 'agenda.txt')"
codesign --verify --strict --deep --all-architectures "$work/Tickumo.app"
executables=("$app/MacOS/Tickumo")
if [[ -d "$app/XPCServices" ]]; then
    ./scripts/vault.sh verify-app "$work/Tickumo.app"
    executables+=("$app/XPCServices/TickumoVault.xpc/Contents/MacOS/TickumoVault")
fi
minimum="$(plutil -extract LSMinimumSystemVersion raw "$app/Info.plist")"
for executable in "${executables[@]}"; do
  for arch in arm64 x86_64; do
    lipo "$executable" -verify_arch "$arch"
    xcrun vtool -arch "$arch" -show-build "$executable" > "$work/build"
    [[ "$(awk '$1 == "platform" {print $2}' "$work/build")" == MACOS ]]
    [[ "$(awk '$1 == "minos" {print $2}' "$work/build")" == "$minimum" ]]
    xcrun otool -arch "$arch" -L "$executable" > "$work/libraries"
    awk 'NR > 1 && $1 !~ /^\/(System\/Library|usr\/lib)\// {print "Unexpected dependency:",$1; exit 1}' "$work/libraries"
  done
done
echo "PASS — both Mach-O deployment targets match macOS $minimum, only system dependencies"
python3 Tests/mcp-stdio.py "$app/MacOS/Tickumo"
if [[ "$(uname -m)" == arm64 && -f /Library/Apple/usr/libexec/oah/libRosettaRuntime ]]; then
    cat > "$work/run-intel" <<'INTEL'
#!/bin/bash
exec /usr/bin/arch -x86_64 "$(dirname "$0")/Tickumo.app/Contents/MacOS/Tickumo" "$@"
INTEL
    chmod +x "$work/run-intel"
    python3 Tests/mcp-stdio.py "$work/run-intel"
    echo "PASS — packaged Intel MCP under Rosetta"
fi
echo "PASS — DMG copy, source bundle, Applications link, signature, build metadata, update key and both architectures"
