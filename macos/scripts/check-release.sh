#!/bin/bash
# Prerequisites only. --notary additionally checks the profile via read-only Apple history.
set -euo pipefail
cd "$(dirname "$0")/.."
[[ $# == 0 || ( $# == 1 && "$1" == --notary ) ]] || { echo "Usage: check-release.sh [--notary]" >&2; exit 64; }
status=0
check() {
    local title="$1"
    shift
    if "$@" >/dev/null 2>&1; then
        echo "PASS — $title"
    else
        echo "BLOCKED — $title"
        status=1
    fi
}
has_identity() {
    security find-identity -v -p codesigning |
        awk -v wanted="${IDENTITY:-}" '/"Developer ID Application:/ {
          name=$0; sub(/^[^"]*"/,"",name); sub(/".*$/,"",name)
          if (!wanted || wanted==name || wanted==$2) matched=1
        } END {exit !matched}'
}
if xcodebuild -version >/dev/null 2>&1; then
    echo "AVAILABLE — Xcode (scheme build is a separate check)"
else
    echo "SKIP — Xcode scheme unavailable. Testing the command-line build path."
fi
check 'Mac SDK' xcrun --sdk macosx --show-sdk-path
check 'Swift compiler' xcrun --sdk macosx swiftc -version
check 'Developer ID Application signing identity' has_identity
check 'Apple notarytool' xcrun -f notarytool
check 'Apple stapler' xcrun -f stapler
check 'Local update signing key matches the pinned public key' xcrun swift scripts/sign-update.swift check
check 'Xcode and CLI source lists match' python3 Tests/check-sources.py
if [[ "${1:-}" == --notary ]]; then
    check 'Notary profile and Apple service access' xcrun notarytool history \
        --keychain-profile "${TICKUMO_NOTARY_PROFILE:-TickumoNotary}" --output-format json
else
    echo "SKIP — notary profile not tested. Use --notary to check it without uploading."
fi
exit "$status"
