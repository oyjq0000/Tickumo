import Foundation
import CryptoKit

@MainActor
enum VaultProbe {
    static func run(_ command: String) throws {
        let file = VaultEndpoint.file
        guard VaultEndpoint.host.hasPrefix("io.github.oyjq0000.VaultTest"),
              file.path.hasPrefix("/private/tmp/tickumo-vault.") else { exit(70) }
        let vault = CalendarVault(file: file)
        let marker = "fixture-only-secret"
        var sample = CalendarLink(.feishu, name: "示例", endpoint: "fixture")
        sample.secret = marker
        sample.paused = true
        sample.writable = true
        switch command {
        case "empty":
            guard try vault.read().isEmpty else { exit(1) }
        case "create":
            try vault.write([sample])
            guard try Data(contentsOf: file).range(of: Data(marker.utf8)) == nil else { exit(2) }
        case "legacy":
            let key = SymmetricKey(data: Data(repeating: 37, count: 32))
            let sealed = try AES.GCM.seal(JSONEncoder().encode([sample]), using: key)
            try sealed.combined!.write(to: file, options: .atomic)
        case "read", "update", "retry":
            let initial = try Data(contentsOf: file)
            let hub = CalendarHub(vault: vault, http: CalendarHTTP { _ in exit(3) })
            let suite = VaultEndpoint.host + ".TestPreferences"
            guard let defaults = UserDefaults(suiteName: suite), let resources = Bundle.main.resourceURL else { exit(8) }
            defer { defaults.removePersistentDomain(forName: suite) }
            let model = try ClockModel(resources: resources, defaults: defaults,
                                       cache: file.deletingLastPathComponent(), hub: hub)
            func start() {
                hub.start(model)
                let deadline = Date().addingTimeInterval(10)
                while hub.busy && Date() < deadline { RunLoop.main.run(until: Date().addingTimeInterval(0.02)) }
            }
            if command == "retry" {
                var damaged = initial
                damaged[0] ^= 1
                try damaged.write(to: file, options: .atomic)
                start()
                guard hub.locked, !hub.busy, try Data(contentsOf: file) == damaged else { exit(9) }
                try initial.write(to: file, options: .atomic)
            }
            start()
            guard !hub.busy, !hub.locked, var link = hub.links.first, link.secret == marker,
                  link.kind == .feishu, link.paused, link.writable,
                  try Data(contentsOf: file) == initial else {
                print("Unexpected hub state", hub.message)
                exit(4)
            }
            if command == "update" {
                link.color = 3
                hub.configure(link)
                vault.endSession()
                guard !hub.locked, try vault.read().first?.color == 3 else { exit(5) }
            }
        case "unavailable", "invalid", "denied":
            let expected: VaultFailure = command == "invalid" ? .invalid : command == "denied" ? .denied : .unavailable
            let initial = try Data(contentsOf: file)
            do { _ = try vault.read(); exit(6) }
            catch let failure as VaultFailure where failure == expected {}
            guard try Data(contentsOf: file) == initial else { exit(7) }
        case "remove":
            _ = try? VaultClient(file: file).open(Data())
        default: exit(64)
        }
        print("PASS — fixture BUILD_LABEL", command)
    }
}
