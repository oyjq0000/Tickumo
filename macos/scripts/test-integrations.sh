#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
case "${1:-dav}" in
  dav) command -v radicale >/dev/null || { echo "Install Radicale 3 in a temporary venv first." >&2; exit 1; } ;;
  public|accounts) ;;
  *) echo 'Usage: test-integrations.sh [dav|public|accounts]' >&2; exit 64 ;;
esac
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
xcrun --sdk macosx swiftc -swift-version 5 -target "$(uname -m)-apple-macos13.0" \
  -parse-as-library Tickumo/*/*.swift Tests/Integration/Probe.swift -o "$work/probe"
if [[ "${1:-dav}" == dav ]]; then
    python3 Tests/Integration/local-dav.py "$work/probe"
else
    "$work/probe" "$1"
fi
