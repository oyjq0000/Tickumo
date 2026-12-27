#!/bin/bash
# Build explicitly once. App builds only consume an already pinned, signed service.
set -euo pipefail
fail() { echo "$*" >&2; exit 1; }
cd "$(dirname "$0")/.."
sources=(Tickumo/Connections/VaultCipher.swift Vault/Protocol.swift Vault/main.swift)
if [[ $# == 1 && "$1" == typecheck ]]; then
    # CI needs no signing authority. No executable is emitted with these placeholders.
    work="$(mktemp -d)"
    trap 'rm -rf "$work"' EXIT
    printf 'let vaultSigner = ""\nlet vaultServiceHashes = ""\n' > "$work/Signer.swift"
    check=(xcrun --sdk macosx swiftc -swift-version 5 -target "$(uname -m)-apple-macos13.0" -typecheck)
    "${check[@]}" "${sources[@]}" "$work/Signer.swift"
    "${check[@]}" -parse-as-library -D TICKUMO_XPC Tickumo/Tickumo.swift Tickumo/*/*.swift \
        Vault/Protocol.swift Vault/Client.swift "$work/Signer.swift"
    exit 0
fi
[[ $# -ge 2 ]] || fail "Usage: vault.sh typecheck | build|verify /absolute/path/TickumoVault.xpc"
mode="$1"
target="$2"
[[ "$target" == /* ]] || fail "Supply an absolute path."
pin="${TICKUMO_PREVIEW_IDENTITY:-}"
[[ "$pin" =~ ^[A-Fa-f0-9]{40}$ ]] || fail "Set TICKUMO_PREVIEW_IDENTITY to a dedicated preview signing fingerprint."
host="$(plutil -extract CFBundleIdentifier raw Tickumo/Info.plist)"
service="$host.Vault"
digest="$(shasum -a 256 "${sources[@]}" Vault/Info.plist | shasum -a 256 | awk '{print $1}')"
verify_signed() {
    local bundle="$1" id="$2" binary="$3" arch info
    codesign --verify --strict --deep --all-architectures -R "=identifier \"$id\" and certificate leaf = H\"$pin\"" "$bundle"
    for arch in arm64 x86_64; do
        lipo "$bundle/Contents/MacOS/$binary" -verify_arch "$arch"
        info="$(codesign -dvvv --arch "$arch" "$bundle" 2>&1)"
        grep -q '^TeamIdentifier=not set$' <<< "$info" || fail "Use a dedicated self-signed preview identity."
        grep -q 'flags=.*runtime' <<< "$info" || fail "Missing hardened runtime."
    done
}
verify_service() {
    local bundle="$1" plist="$1/Contents/Info.plist"
    verify_signed "$bundle" "$service" TickumoVault
    [[ "$(plutil -extract TickumoVaultSources raw "$plist")" == "$digest" ]] ||
        fail "Vault source mismatch. Review changes and explicitly build a new service version."
    [[ "$(plutil -extract CFBundleIdentifier raw "$plist")" == "$service" ]] || fail "Invalid service ID."
    sha="$(shasum -a 256 "$bundle/Contents/MacOS/TickumoVault" | awk '{print $1}')"
    if [[ "$mode" != build ]]; then
        [[ -n "$sha" && "$sha" == "${TICKUMO_VAULT_SHA256:-}" ]] || fail "Incorrect or missing TICKUMO_VAULT_SHA256."
    fi
}
write_pin() { printf 'let vaultSigner = "%s"\n' "$pin" > "$1"; }
case "$mode" in
    build)
        [[ "$target" == */TickumoVault.xpc && ! -e "$target" && ! -L "$target" ]] ||
            fail "Choose an unused path ending in /TickumoVault.xpc. Reuse the original for routine updates."
        mkdir -p "$(dirname "$target")"
        work="$(mktemp -d "$(dirname "$target")/vault.XXXXXXXX")"
        trap 'rm -rf "$work"' EXIT
        bundle="$work/TickumoVault.xpc"
        mkdir -p "$bundle/Contents/MacOS"
        cp Vault/Info.plist "$bundle/Contents/"
        plutil -insert TickumoVaultSources -string "$digest" "$bundle/Contents/Info.plist"
        write_pin "$work/Signer.swift"
        for arch in arm64 x86_64; do
            xcrun --sdk macosx swiftc -O -swift-version 5 -target "$arch-apple-macos13.0" \
                -module-name TickumoVault "${sources[@]}" "$work/Signer.swift" -o "$work/$arch"
        done
        lipo -create "$work/arm64" "$work/x86_64" -output "$bundle/Contents/MacOS/TickumoVault"
        codesign --force --options runtime --timestamp=none --sign "$pin" "$bundle"
        verify_service "$bundle"
        mv "$bundle" "$target"
        echo "TICKUMO_VAULT_SHA256=$sha"
        ;;
    verify) verify_service "$target" ;;
    client)
        verify_service "$target"
        write_pin "$3"
        arm="$(codesign -dvvv --arch arm64 "$target" 2>&1 | sed -n 's/^CDHash=//p')"
        intel="$(codesign -dvvv --arch x86_64 "$target" 2>&1 | sed -n 's/^CDHash=//p')"
        [[ "$arm" =~ ^[a-f0-9]{40}$ && "$intel" =~ ^[a-f0-9]{40}$ ]] || fail "Invalid service code hashes."
        printf 'let vaultServiceHashes = #"(cdhash H"%s" or cdhash H"%s")"#\n' "$arm" "$intel" >> "$3"
        ;;
    verify-app)
        verify_signed "$target" "$host" Tickumo
        verify_service "$target/Contents/XPCServices/TickumoVault.xpc"
        [[ "$(plutil -extract TickumoVaultSHA256 raw "$target/Contents/Info.plist")" == "$sha" ]] ||
            fail "App and service do not match."
        ;;
    *) fail "Unknown vault operation." ;;
esac
