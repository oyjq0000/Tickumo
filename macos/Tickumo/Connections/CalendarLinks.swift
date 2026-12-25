import Foundation
import CryptoKit
import Security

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

/// One Keychain key protects the URLs, credentials, cached occurrences and correspondence table.
/// With no connections there is no Keychain access, including when launching in MCP mode.
@MainActor
final class CalendarVault {
    let file: URL
    private let loadKey: (Bool) throws -> SymmetricKey
    // One vault belongs to one CalendarHub. The Keychain remains the only
    // persistent key store, including when macOS grants access just once.
    private var sessionKey: SymmetricKey?

    init(file:URL, loadKey:@escaping (Bool) throws -> SymmetricKey) {
        self.file = file
        self.loadKey = loadKey
    }

    convenience init(file:URL, testingKey:SymmetricKey? = nil) {
        self.init(file:file) { create in
            if let testingKey { return testingKey }
            return try Self.keychainKey(file:file,create:create)
        }
    }

    func endSession() { sessionKey = nil }

    private static func keychainKey(file:URL,create:Bool) throws -> SymmetricKey {
        let account = Data(SHA256.hash(data:Data(file.path.utf8))).base64EncodedString()
        let identity: [String:Any] = [kSecClass as String:kSecClassGenericPassword,
            kSecAttrService as String:"io.github.oyjq0000.Tickumo.calendar.v1", kSecAttrAccount as String:account]
        var find = identity
        find[kSecReturnData as String] = true
        var object: CFTypeRef?
        let status = SecItemCopyMatching(find as CFDictionary,&object)
        if status == errSecSuccess, let bytes = object as? Data, bytes.count == 32 { return SymmetricKey(data:bytes) }
        if create && status == errSecItemNotFound {
            let key = SymmetricKey(size:.bits256)
            var add = identity
            add[kSecValueData as String] = key.withUnsafeBytes { Data($0) }
            add[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
            if SecItemAdd(add as CFDictionary,nil) == errSecSuccess { return key }
        }
        throw AgendaIssue("无法访问刻豆的钥匙串项目，请解锁后重试。")
    }

    func read() throws -> [CalendarLink] {
        // A missing or invalid vault must never leave a stale key for a retry.
        let cached = sessionKey
        sessionKey = nil
        guard FileManager.default.fileExists(atPath:file.path) else { return [] }
        let box = try AES.GCM.SealedBox(combined:Data(contentsOf:file))
        let key = try cached ?? loadKey(false)
        let data = try AES.GCM.open(box,using:key)
        let links = try JSONDecoder().decode([CalendarLink].self,from:data)
        guard links.filter(\.writable).count <= 1, Set(links.map(\.id)).count == links.count else {
            throw AgendaIssue("连接配置异常，已暂停同步。")
        }
        sessionKey = key
        return links
    }

    func write(_ links: [CalendarLink]) throws {
        try FileManager.default.createDirectory(at:file.deletingLastPathComponent(),withIntermediateDirectories:true)
        let bytes = try JSONEncoder().encode(links)
        let key = try sessionKey ?? loadKey(!FileManager.default.fileExists(atPath:file.path))
        let box = try AES.GCM.seal(bytes,using:key)
        guard let data = box.combined else { throw AgendaIssue("日历缓存加密失败") }
        try data.write(to:file,options:.atomic)
        sessionKey = key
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
