import Foundation

// NSXPCConnection serializes incoming requests. Each authenticated connection
// owns its own cipher and releases it on invalidation, including host exit.
private final class VaultService: NSObject, VaultAPI {
    private let cipher = VaultCipher { create in
        try VaultKeychain.load(file: VaultEndpoint.file, create: create)
    }

    private func respond(_ reply: (Data?, Int32) -> Void, _ operation: () throws -> Data) {
        do { reply(try operation(), 0) }
        catch {
            cipher.endSession()
            reply(nil, (error as? VaultFailure ?? .unavailable).rawValue)
        }
    }

    func open(_ ciphertext: Data, reply: @escaping (Data?, Int32) -> Void) {
        respond(reply) { try cipher.open(ciphertext) }
    }

    func prepareNew(reply: @escaping (Data?, Int32) -> Void) {
        respond(reply) {
            guard !FileManager.default.fileExists(atPath: VaultEndpoint.file.path) else { throw VaultFailure.invalid }
            try cipher.prepareNew()
            return Data()
        }
    }

    func seal(_ plaintext: Data, reply: @escaping (Data?, Int32) -> Void) {
        respond(reply) { try cipher.seal(plaintext, create: false) }
    }
}

final class VaultListener: NSObject, NSXPCListenerDelegate {
    func listener(_ listener: NSXPCListener, shouldAcceptNewConnection connection: NSXPCConnection) -> Bool {
        connection.setCodeSigningRequirement(VaultEndpoint.requirement(VaultEndpoint.host))
        connection.exportedInterface = NSXPCInterface(with: VaultAPI.self)
        connection.exportedObject = VaultService()
        connection.resume()
        return true
    }
}

let delegate = VaultListener()
let listener = NSXPCListener.service()
listener.delegate = delegate
listener.resume()
