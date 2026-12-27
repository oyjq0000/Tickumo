// Prepended to the fixture service only. The temp copy has a random service
// name and account, no UI, and no production vault paths.
import CryptoKit
import Foundation
import Security

func setupFixture() throws {
    let file = VaultEndpoint.file
    guard VaultEndpoint.host.hasPrefix("io.github.oyjq0000.VaultTest"),
          VaultKeychain.service == VaultEndpoint.host + ".calendar.v1",
          file.path.hasPrefix("/private/tmp/tickumo-vault."),
          SecKeychainSetUserInteractionAllowed(false) == errSecSuccess else { exit(71) }
    let item: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: VaultKeychain.service,
        kSecAttrAccount as String: Data(SHA256.hash(data: Data(file.path.utf8))).base64EncodedString()
    ]
    let action = file.appendingPathExtension("action")
    guard let mode = try? String(contentsOf: action, encoding: .utf8) else { return }
    if mode == "remove" {
        let result = SecItemDelete(item as CFDictionary)
        guard result == errSecSuccess || result == errSecItemNotFound,
              SecItemCopyMatching(item as CFDictionary, nil) == errSecItemNotFound else { exit(72) }
    } else if mode == "seed" {
        var add = item
        add[kSecValueData as String] = Data(repeating: 37, count: 32)
        add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
        guard SecItemAdd(add as CFDictionary, nil) == errSecSuccess else { exit(73) }
    } else { exit(74) }
    try FileManager.default.removeItem(at: action)
}

try setupFixture()
