import Foundation
import Security

// Use a fresh account in a test-only service. No user data or UI is needed.
let args = CommandLine.arguments
guard args.count == 3, let account = UUID(uuidString: args[2]) else { exit(64) }
guard SecKeychainSetUserInteractionAllowed(false) == errSecSuccess else { exit(1) }

#if SECOND_BUILD
let build = "B"
#else
let build = "A"
#endif
let item: [String: Any] = [
    kSecClass as String: kSecClassGenericPassword,
    kSecAttrService as String: "io.github.oyjq0000.Tickumo.SigningFixture",
    kSecAttrAccount as String: account.uuidString
]
let marker = Data(("Tickumo signing test " + account.uuidString).utf8)

func check(_ status: OSStatus, expected: OSStatus = errSecSuccess) {
    if status != expected {
        print("Build \(build) \(args[1]) failed with OSStatus \(status), expected \(expected)")
        exit(1)
    }
}
switch args[1] {
case "create":
    var add = item
    add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
    add[kSecValueData as String] = marker
    check(SecItemAdd(add as CFDictionary, nil))
case "read", "probe", "denied":
    var query = item
    query[kSecReturnData as String] = true
    var result: CFTypeRef?
    let status = SecItemCopyMatching(query as CFDictionary, &result)
    if status == errSecInteractionNotAllowed || status == errSecAuthFailed {
        if args[1] == "probe" {
            print("Changed code needs Keychain authorization (OSStatus \(status))")
            exit(77)
        }
        if args[1] == "denied" {
            print("PASS — ad hoc control denied (OSStatus \(status))")
            exit(0)
        }
    }
    check(status)
    guard args[1] != "denied", result as? Data == marker else { exit(1) }
case "remove":
    check(SecItemDelete(item as CFDictionary))
    check(SecItemCopyMatching(item as CFDictionary, nil), expected: errSecItemNotFound)
default:
    exit(64)
}
print("PASS — \(build) \(args[1]) without Keychain interaction")
