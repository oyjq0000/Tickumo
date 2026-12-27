import Foundation
import CryptoKit

enum LinkKind: String, Codable {
    case ics = "ICS", dav = "CalDAV", feishu = "飞书"
}

struct ConnectionFailure: Codable,Equatable {
    let date:Date
    let message:String
}

struct CalendarLink: Codable, Identifiable {
    let id: String
    let kind: LinkKind
    var name: String
    var color: Int
    var endpoint: String
    var account = ""
    var secret = ""
    var mobile = ""
    var writable = false
    var zone = ""
    var interval = 30
    var paused = false
    var needsShare: Bool?
    var missingCalendar: Bool?
    // Until a replacement is verified, preserve starts without reusing any former event IDs.
    var recoveryStarts: [String:Set<Date>]?
    var restored: Bool?
    var failures: [ConnectionFailure]?
    var lastSuccess: Date?
    var items: [FeedEvent] = []
    var skipped = 0
    var records = [String:LinkRecord]()
    var edits = [String:String]()
    var editVersion: String?
    var syncedVersion: String?
    var sourceZone = ""
    var label: String { name.isEmpty ? kind.rawValue : name }

    init(_ kind: LinkKind, name:String, endpoint:String, color:Int = 0) {
        self.id = UUID().uuidString
        self.kind = kind
        self.name = name
        self.endpoint = endpoint
        self.color = color
        interval = kind == .ics ? 30 : kind == .dav ? 5 : 10
    }
}

struct LinkRecord: Codable, Equatable {
    let line: String
    let revision: String
    let path: String
    // Stored in the existing encrypted vault. Older baselines only carry the wall minute.
    var startUTC: Date?
}

struct CloudEvent {
    let id: String
    let record: LinkRecord
    var canChange: Bool
    var canRemove: Bool
    var body = ""
}

struct CalendarPull {
    var remote = [String:CloudEvent]()
    var feed = [FeedEvent]()
    var skipped = 0
    var title = ""
    mutating func append(_ event:CloudEvent) throws {
        guard !event.id.isEmpty, remote.updateValue(event, forKey:event.id) == nil else {
            throw AgendaIssue("远端日历有空白或重复标识，已暂停本轮同步。")
        }
    }
}

/// The hub serializes all access. In XPC previews startup reads run off the
/// main thread, with editing, restore and sync suspended until completion.
final class CalendarVault {
    let file: URL
    private let session: VaultSession
    private var fingerprint: SHA256.Digest?
    private var unlocked = false

    init(file: URL, session: VaultSession) {
        self.file = file
        self.session = session
    }

    #if TICKUMO_XPC
    convenience init(file: URL) {
        self.init(file: file, session: VaultClient(file: file))
    }
    #else
    convenience init(file: URL, loadKey: @escaping (Bool) throws -> SymmetricKey) {
        self.init(file: file, session: VaultCipher(loadKey: loadKey))
    }

    convenience init(file: URL, testingKey: SymmetricKey? = nil) {
        self.init(file: file) { create in
            if let testingKey { return testingKey }
            return try VaultKeychain.load(file: file, create: create)
        }
    }
    #endif

    func endSession() {
        unlocked = false
        session.endSession()
    }

    private func contents() throws -> Data? {
        do { return try Data(contentsOf: file) }
        catch CocoaError.fileReadNoSuchFile { return nil }
    }

    func read() throws -> [CalendarLink] {
        do {
            guard let bytes = try contents() else {
                endSession()
                fingerprint = nil
                return []
            }
            let data = try session.open(bytes)
            guard let links = try? JSONDecoder().decode([CalendarLink].self, from: data),
                  links.filter(\.writable).count <= 1, Set(links.map(\.id)).count == links.count else {
                throw VaultFailure.invalid
            }
            fingerprint = SHA256.hash(data: bytes)
            unlocked = true
            return links
        } catch {
            endSession()
            throw error
        }
    }

    func write(_ links: [CalendarLink]) throws {
        do {
            // After disconnect, unlock only the exact file we last verified.
            // Never adopt an unexpected file and overwrite it with stale rows.
            if !unlocked {
                let existing = try contents()
                guard existing.map({ SHA256.hash(data: $0) }) == fingerprint else { throw VaultFailure.invalid }
                if let existing { _ = try session.open(existing) }
            }
            let bytes = try JSONEncoder().encode(links)
            try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            let sealed = try session.seal(bytes, create: fingerprint == nil)
            guard try contents().map({ SHA256.hash(data: $0) }) == fingerprint else { throw VaultFailure.invalid }
            try sealed.write(to: file, options: .atomic)
            fingerprint = SHA256.hash(data: sealed)
            unlocked = true
        } catch {
            endSession()
            throw error
        }
    }
}

private final class CalendarRedirect: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

struct CalendarReply {
    let status: Int
    let bytes: Data
    var headers: [String:String] = [:]
    func checked(_ accept:[Int] = []) throws -> Self {
        if accept.contains(status) || (200...299).contains(status) { return self }
        if status == 401 || status == 403 { throw AgendaIssue("日历认证失败或权限不足，请核对账号和授权。") }
        if status == 412 || status == 409 { throw AgendaIssue("远端版本已变化，请重新读取后再同步。") }
        throw AgendaIssue("日历服务请求失败（HTTP \(status)）")
    }
    func string() throws -> String {
        guard let value = String(data:bytes,encoding:.utf8) else { throw AgendaIssue("日历内容需要 UTF-8 编码") }
        return value
    }
}

struct CalendarHTTP {
    static let maxBytes = 8*1024*1024
    var send: (URLRequest) async throws -> CalendarReply = live

    static func url(_ text:String, feed:Bool = false) throws -> URL {
        var parts = URLComponents(string:text.trimmingCharacters(in:.whitespacesAndNewlines))
        if feed && parts?.scheme?.lowercased() == "webcal" { parts?.scheme = "https" }
        guard let c = parts, c.scheme?.lowercased() == "https", let host = c.host, !host.isEmpty,
              c.user == nil, c.password == nil, c.fragment == nil, (feed || c.query == nil),
              !text.contains("\\"), let address = c.url else {
            throw AgendaIssue(feed ? "请填写 HTTPS 或 webcal 订阅链接。" : "请填写不含账号和查询参数的 HTTPS 地址。")
        }
        return address
    }

    static func live(_ request:URLRequest) async throws -> CalendarReply {
        try Task.checkCancellation()
        let config = URLSessionConfiguration.ephemeral
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil
        config.urlCache = nil
        config.timeoutIntervalForRequest = 20
        config.timeoutIntervalForResource = 60
        let session = URLSession(configuration:config,delegate:CalendarRedirect(),delegateQueue:nil)
        defer { session.invalidateAndCancel() }
        let (stream,response) = try await session.bytes(for:request)
        guard let http = response as? HTTPURLResponse else { throw AgendaIssue("未收到有效的日历响应") }
        let tooLarge = AgendaIssue("响应超过 8 MiB，保留已有日程。")
        guard response.expectedContentLength <= maxBytes else { throw tooLarge }
        var data = Data()
        for try await byte in stream {
            guard data.count < maxBytes else { throw tooLarge }
            if data.count % 8192 == 0 { try Task.checkCancellation() }
            data.append(byte)
        }
        var headers = [String:String]()
        for name in ["Location","ETag"] { headers[name] = http.value(forHTTPHeaderField:name) }
        return CalendarReply(status:http.statusCode,bytes:data,headers:headers)
    }

    func feed(_ link:CalendarLink,today:Day,zone:TimeZone) async throws -> CalendarPull {
        var url = try Self.url(link.endpoint,feed:true)
        for _ in 0..<4 {
            let response = try await send(URLRequest(url:url))
            if [301,302,303,307,308].contains(response.status), let location = response.headers["Location"],
               let next = URL(string:location,relativeTo:url)?.absoluteURL,
               next.host?.lowercased() == url.host?.lowercased(), (next.port ?? 443) == (url.port ?? 443) {
                url = try Self.url(next.absoluteString,feed:true)
                continue
            }
            let doc = try ICalendar(response.checked().string())
            let parsed = try doc.expand(today:today,zone:zone)
            return CalendarPull(feed:parsed.items, skipped:parsed.skipped, title:String(doc.name.prefix(80)))
        }
        throw AgendaIssue("订阅地址重定向次数过多")
    }
}
