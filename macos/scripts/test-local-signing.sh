#!/bin/bash
# Manual diagnostic. Only touches a unique dummy account in a test-only service.
set -euo pipefail
cd "$(dirname "$0")/.."
identity="$(git config --local --get tickumo.localSigningIdentity || true)"
if [[ ! "$identity" =~ ^[0-9A-Fa-f]{40}$ ]]; then
    echo 'Configure tickumo.localSigningIdentity in this checkout first.' >&2
    exit 64
fi
work="$(mktemp -d)"
account="$(uuidgen)"
created=no
install_copy() {
    cp "$work/$1" "$work/next"
    mv -f "$work/next" "$work/live"
}
cleanup() {
    if [[ "$created" == yes ]]; then
        install_copy a
        "$work/live" remove "$account" || { echo "SigningFixture cleanup failed for $account" >&2; exit 1; }
    fi
    rm -rf "$work"
}
trap cleanup EXIT

fixture=Tests/SigningFixture/main.swift
id=io.github.oyjq0000.Tickumo.SigningFixture
requirement="identifier \"$id\" and certificate leaf = H\"$identity\""
for binary in a rebuilt b; do
    flags=(-module-name SigningFixture)
    if [[ "$binary" == b ]]; then flags+=(-D SECOND_BUILD); fi
    # Linker output name affects the Mach-O UUID.
    xcrun swiftc "${flags[@]}" "$fixture" -o "$work/fixture"
    mv "$work/fixture" "$work/$binary"
    /usr/bin/codesign --force --options runtime --timestamp=none --identifier "$id" --sign "$identity" "$work/$binary"
    /usr/bin/codesign --verify --strict -R "=$requirement" "$work/$binary"
done
cp "$work/b" "$work/control"
/usr/bin/codesign --force --timestamp=none --identifier "$id" --sign - "$work/control"
if /usr/bin/codesign --verify --strict -R "=$requirement" "$work/control" 2>/dev/null; then
    echo 'Unexpected identity match for the ad hoc control' >&2
    exit 1
fi
code_hash() {
    /usr/bin/codesign -dvvv "$work/$1" 2>&1 | sed -n 's/^CDHash=//p'
}
first="$(code_hash a)"
[[ -n "$first" && "$first" == "$(code_hash rebuilt)" && "$first" != "$(code_hash b)" ]] || {
    echo 'Unexpected code hashes. Check compiler reproducibility.' >&2
    exit 1
}
# Match an app update: new inode, same installation path.
install_copy a
"$work/live" create "$account"
created=yes
"$work/live" read "$account"
install_copy rebuilt
"$work/live" read "$account"
install_copy control
"$work/live" denied "$account"
install_copy b
"$work/live" probe "$account"
