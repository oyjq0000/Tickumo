import CryptoKit
import Foundation
import Security

// Shared by the direct build and the isolated service. Keep the v1 account
// derivation, AES-GCM layout and Keychain access policy identical.
enum VaultFailure: Int32, Error {
    case denied = 1, invalid, unavailable, directory
}

protocol VaultSession: AnyObject {
    func open(_ bytes: Data) throws -> Data
    func seal(_ bytes: Data, create: Bool) throws -> Data
    func endSession()
}

final class VaultCipher: VaultSession {
    private let loadKey: (Bool) throws -> SymmetricKey
    private var key: SymmetricKey?

    init(loadKey: @escaping (Bool) throws -> SymmetricKey) {
        self.loadKey = loadKey
    }

    func endSession() { key = nil }

    func open(_ bytes: Data) throws -> Data {
        let cached = key
        key = nil
        guard let box = try? AES.GCM.SealedBox(combined: bytes) else { throw VaultFailure.invalid }
        let candidate = try cached ?? loadKey(false)
        guard let plain = try? AES.GCM.open(box, using: candidate) else { throw VaultFailure.invalid }
        key = candidate
        return plain
    }

    func prepareNew() throws {
        if key == nil { key = try loadKey(true) }
    }

    func seal(_ bytes: Data, create: Bool) throws -> Data {
        if create { try prepareNew() }
        // After service interruption, never silently seal existing data with
        // an unverified replacement key. Reopen the original file first.
        guard let key else { throw VaultFailure.unavailable }
        guard let result = try? AES.GCM.seal(bytes, using: key).combined else { throw VaultFailure.invalid }
        return result
    }
}

#if !TICKUMO_XPC
enum VaultKeychain {
    static let service = "io.github.oyjq0000.Tickumo.calendar.v1"

    static func load(file: URL, create: Bool) throws -> SymmetricKey {
        let account = Data(SHA256.hash(data: Data(file.path.utf8))).base64EncodedString()
        let identity: [String:Any] = [kSecClass as String:kSecClassGenericPassword,
            kSecAttrService as String:service, kSecAttrAccount as String:account]
        var find = identity
        find[kSecReturnData as String] = true
        var object: CFTypeRef?
        let status = SecItemCopyMatching(find as CFDictionary, &object)
        if status == errSecSuccess, let bytes = object as? Data, bytes.count == 32 {
            return SymmetricKey(data: bytes)
        }
        if create && status == errSecItemNotFound {
            let key = SymmetricKey(size: .bits256)
            var add = identity
            add[kSecValueData as String] = key.withUnsafeBytes { Data($0) }
            add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            if SecItemAdd(add as CFDictionary, nil) == errSecSuccess { return key }
        }
        throw VaultFailure.denied
    }
}
#endif
