#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
out="$PWD/../artifacts/macos"
mkdir -p "$out"
work="$(mktemp -d "$out/check.XXXXXX")"
trap 'rm -rf "$work"' EXIT
contents="$work/TickumoTests.app/Contents"
mkdir -p "$contents/MacOS"
./scripts/resources.sh "$contents/Resources"
cp Tickumo/Info.plist "$contents/Info.plist"
plutil -replace CFBundleIdentifier -string io.github.oyjq0000.TickumoTests "$contents/Info.plist"
sources=(Tickumo/*/*.swift)
arch="${TICKUMO_TEST_ARCH:-$(uname -m)}"
case "$arch" in arm64|x86_64) ;; *) echo "Unsupported test architecture" >&2; exit 64 ;; esac
xcrun --sdk macosx swiftc -swift-version 5 -target "$arch-apple-macos13.0" \
    -parse-as-library "${sources[@]}" Tests/*.swift -o "$contents/MacOS/Tickumo"
echo "Test executable: $(lipo -archs "$contents/MacOS/Tickumo") on $(uname -m)"
args=("$contents/Resources")
if [[ -z "${LUNAR_REFERENCE:-}" ]] && command -v pwsh >/dev/null; then
    export LUNAR_REFERENCE="$work/reference.txt"
    pwsh -NoProfile -NonInteractive -File Tests/lunar-reference.ps1 -OutputFile "$LUNAR_REFERENCE"
fi
if command -v pwsh >/dev/null; then
    export ALMANAC_REFERENCE="$work/almanac.txt"
    pwsh -NoProfile -NonInteractive -File Tests/almanac-reference.ps1 -OutputFile "$ALMANAC_REFERENCE"
    export WINDOWS_BACKUP_SAMPLE="$work/windows.txt"
    pwsh -NoProfile -NonInteractive -File Tests/windows-backup.ps1 -OutputFile "$WINDOWS_BACKUP_SAMPLE"
    export MAC_AGENDA_SAMPLE="$work/agenda.txt"
else
    unset MAC_AGENDA_SAMPLE WINDOWS_BACKUP_SAMPLE
fi
if [[ "${1:-}" == "--snapshots" ]]; then
    mkdir -p "$out/screenshots"
    args+=("$out/screenshots")
fi
"$contents/MacOS/Tickumo" "${args[@]}"
if [[ -n "${MAC_AGENDA_SAMPLE:-}" ]]; then
    pwsh -NoProfile -NonInteractive -File Tests/agenda-roundtrip.ps1 -InputFile "$MAC_AGENDA_SAMPLE"
fi
