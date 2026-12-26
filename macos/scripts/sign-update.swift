// Usage from the repository root: swift macos/scripts/sign-update.swift init
// or swift macos/scripts/sign-update.swift sign /path/to/tickumo-macos-vX.Y.Z.dmg
import Foundation
import CryptoKit
import Darwin

let manager = FileManager.default
let base = ProcessInfo.processInfo.environment["TICKUMO_RELEASE_KEY_DIR"].map { URL(fileURLWithPath:$0,isDirectory:true) }
    ?? manager.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/Tickumo Release")
let key = base.appendingPathComponent("update-ed25519.key")
let pin = URL(fileURLWithPath:#filePath).deletingLastPathComponent().deletingLastPathComponent()
    .appendingPathComponent("Updates/update-key.pub")
let args = CommandLine.arguments
func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message+"\n").utf8))
    exit(1)
}
func readSigningKey() throws -> Curve25519.Signing.PrivateKey {
    let attributes = try manager.attributesOfItem(atPath:key.path)
    guard attributes[.type] as? FileAttributeType == .typeRegular,
          let mode = attributes[.posixPermissions] as? Int, mode & 0o077 == 0 else {
        fail("Use a private, regular key file with mode 0600.")
    }
    return try Curve25519.Signing.PrivateKey(rawRepresentation:Data(contentsOf:key))
}
func publish(_ publicKey: Curve25519.Signing.PublicKey) throws {
    try manager.createDirectory(at:pin.deletingLastPathComponent(),withIntermediateDirectories:true)
    let text = publicKey.rawRepresentation.base64EncodedString() + "\n"
    try Data(text.utf8).write(to:pin,options:.withoutOverwriting)
}
func matchingKey() throws -> Curve25519.Signing.PrivateKey {
    let secret = try readSigningKey()
    let expected = try String(contentsOf:pin,encoding:.utf8).trimmingCharacters(in:.whitespacesAndNewlines)
    guard expected == secret.publicKey.rawRepresentation.base64EncodedString() else { fail("Signing key mismatch") }
    return secret
}

do {
    if args.count == 2 && args[1] == "init" {
        guard !manager.fileExists(atPath:pin.path) else { fail("Public key exists. No key was changed.") }
        let mask = umask(0o077)
        try manager.createDirectory(at:base,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
        guard (try base.resourceValues(forKeys:[.isSymbolicLinkKey])).isSymbolicLink == false else { fail("Unsafe key directory") }
        if !manager.fileExists(atPath:key.path) {
            let secret = Curve25519.Signing.PrivateKey()
            try secret.rawRepresentation.write(to:key,options:.withoutOverwriting)
        }
        let secret = try readSigningKey()
        umask(mask)
        try publish(secret.publicKey)
        print("Update verification key ready. Back up the private key separately. Never commit it.")
    } else if args.count == 2 && args[1] == "check" {
        _ = try matchingKey()
        print("PASS — local update signing key matches the pinned public key")
    } else if args.count == 3 && args[1] == "sign" {
        let url = URL(fileURLWithPath:args[2])
        guard url.lastPathComponent.range(of:#"^tickumo-macos-v[0-9]+\.[0-9]+\.[0-9]+\.dmg$"#,
                                          options:.regularExpression) != nil else { fail("Expected a versioned Mac release DMG.") }
        let secret = try matchingKey()
        let bytes = try Data(contentsOf:url)
        guard !bytes.isEmpty,bytes.count <= 96*1024*1024 else { fail("Invalid DMG size") }
        let signature = try secret.signature(for:bytes)
        guard secret.publicKey.isValidSignature(signature,for:bytes) else { fail("Signature self-check failed") }
        try Data((signature.base64EncodedString()+"\n").utf8).write(to:url.appendingPathExtension("sig"),options:.atomic)
        let digest = SHA256.hash(data:bytes).map { String(format:"%02x",$0) }.joined()
        try Data((digest+"  "+url.lastPathComponent+"\n").utf8).write(to:url.appendingPathExtension("sha256"),options:.atomic)
        print("Verified signature and SHA-256 for \(url.lastPathComponent)")
    } else { fail("Use init, check or sign <release.dmg>.") }
} catch { fail("Unable to read or write release files. Verify file permissions and the local key.") }
