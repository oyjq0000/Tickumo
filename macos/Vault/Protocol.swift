import Foundation

// Built into both endpoints. The publisher's certificate fingerprint is
// compiled in, never read from an incoming message, preferences or the environment.
enum VaultEndpoint {
    static let host = "io.github.oyjq0000.Tickumo"
    static let service = host + ".Vault"
    static let file = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Tickumo", isDirectory: true)
        .appendingPathComponent("calendar-links.v1")

    static func requirement(_ identifier: String) -> String {
        "identifier \"\(identifier)\" and certificate leaf = H\"\(vaultSigner)\""
    }
}

// No raw keys, caller-selected accounts or filesystem paths cross this boundary.
@objc(TickumoVaultV1) protocol VaultAPI {
    func open(_ ciphertext: Data, reply: @escaping (Data?, Int32) -> Void)
    func prepareNew(reply: @escaping (Data?, Int32) -> Void)
    func seal(_ plaintext: Data, reply: @escaping (Data?, Int32) -> Void)
}
