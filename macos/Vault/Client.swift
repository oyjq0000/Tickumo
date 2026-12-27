import Foundation

// Callbacks run on the connection queue. Bound the wait so a stalled or
// missing service cannot block the caller indefinitely.
private final class VaultReply {
    private let condition = NSCondition()
    private var result: Result<Data, VaultFailure>?

    func finish(_ bytes: Data?, _ status: Int32) {
        condition.lock()
        defer { condition.unlock() }
        guard result == nil else { return }
        if status == 0, let bytes { result = .success(bytes) }
        else { result = .failure(VaultFailure(rawValue: status) ?? .unavailable) }
        condition.signal()
    }

    func wait(seconds: TimeInterval) throws -> Data {
        let deadline = Date().addingTimeInterval(seconds)
        condition.lock()
        defer { condition.unlock() }
        while result == nil {
            if !condition.wait(until: deadline) { throw VaultFailure.unavailable }
        }
        return try result!.get()
    }
}

final class VaultClient: VaultSession {
    private let file: URL
    private var connection: NSXPCConnection?

    init(file: URL) { self.file = file }
    deinit { endSession() }

    func endSession() {
        connection?.invalidate()
        connection = nil
    }

    private func request(seconds: TimeInterval, _ send: (VaultAPI, @escaping (Data?, Int32) -> Void) -> Void) throws -> Data {
        guard file.path == VaultEndpoint.file.path else { throw VaultFailure.directory }
        if connection == nil {
            let peer = NSXPCConnection(serviceName: VaultEndpoint.service)
            peer.setCodeSigningRequirement(VaultEndpoint.requirement(VaultEndpoint.service) + " and " + vaultServiceHashes)
            peer.remoteObjectInterface = NSXPCInterface(with: VaultAPI.self)
            peer.resume()
            connection = peer
        }
        let response = VaultReply()
        let proxy = connection?.remoteObjectProxyWithErrorHandler { _ in
            response.finish(nil, VaultFailure.unavailable.rawValue)
        }
        guard let service = proxy as? VaultAPI else { throw VaultFailure.unavailable }
        send(service, response.finish)
        return try response.wait(seconds: seconds)
    }

    func open(_ bytes: Data) throws -> Data {
        try request(seconds: 120) { $0.open(bytes, reply: $1) }
    }

    func seal(_ bytes: Data, create: Bool) throws -> Data {
        // Receive a verified reply before sending plaintext on a fresh connection.
        if create { _ = try request(seconds: 10) { $0.prepareNew(reply: $1) } }
        guard connection != nil else { throw VaultFailure.unavailable }
        return try request(seconds: 5) { $0.seal(bytes, reply: $1) }
    }
}
