import Foundation
import SQLite3
import CryptoKit

struct QuotaFailure: Error {
    let message: String
    init(_ message: String) { self.message = message }
    static func safe(_ error: Error) -> String {
        (error as? QuotaFailure)?.message ?? "连接失败或请求超时，请稍后重试"
    }
}

typealias QuotaJSON = JSONObject

struct QuotaInfo: Equatable, Identifiable, Sendable {
    let id: String
    let name: String
    let current: Bool
    let order: Int
    let revision: Data
    let reason: String
    var supported: Bool { reason.isEmpty }
}

/// Credentials only live for one read or refresh. Neither this type nor QuotaInfo is persisted.
struct QuotaSource: Sendable {
    enum Plan: String, Sendable {
        case kimi, miniCN, miniGlobal, glmCN, glmGlobal, balance
        var provider: String {
            switch self {
            case .kimi: return "kimi"
            case .miniCN, .miniGlobal: return "minimax"
            case .glmCN, .glmGlobal: return "zhipu"
            case .balance: return ""
            }
        }
    }
    let info: QuotaInfo
    let plan: Plan?
    private let address: URL?
    private let token: String

    static func identity(_ app: String, _ key: String) -> String? {
        let app = app.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !app.isEmpty, app.utf8.allSatisfy({ (97...122).contains($0) || (48...57).contains($0) }),
              !key.isEmpty, key.utf8.count <= 512, !key.utf8.contains(where: { $0 < 32 || $0 == 127 }) else { return nil }
        let unreserved = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~")
        guard let encoded = key.addingPercentEncoding(withAllowedCharacters: unreserved) else { return nil }
        let value = "cc-switch:" + app + ":" + encoded
        return value.count <= 512 ? value : nil
    }

    private static func validated(_ text: String) -> URL? {
        guard !text.contains("\\"), !text.contains(where: \.isWhitespace),
              let c = URLComponents(string: text), let url = c.url, let host = url.host?.lowercased(),
              !host.isEmpty, c.user == nil, c.password == nil, c.query == nil, c.fragment == nil,
              (1...65535).contains(c.port ?? 443),
              c.scheme?.lowercased() == "https" ||
                (c.scheme?.lowercased() == "http" && ["localhost","127.0.0.1","[::1]"].contains(host)) else { return nil }
        return url
    }

    private static func native(_ url: URL) -> Plan? {
        guard url.scheme?.lowercased() == "https", (url.port ?? 443) == 443 else { return nil }
        switch url.host?.lowercased() {
        case "api.kimi.com": return .kimi
        case "api.minimaxi.com", "api.minimax.cn": return .miniCN
        case "api.minimax.io": return .miniGlobal
        case "open.bigmodel.cn", "bigmodel.cn": return .glmCN
        case "api.z.ai": return .glmGlobal
        default: return nil
        }
    }

    static func parse(id: String, app: String, name: String, settings: QuotaJSON, meta: QuotaJSON,
                      current: Bool, order: Int) -> QuotaSource? {
        let usage = meta.object("usage_script")
        guard usage.bool("enabled") == true, let stable = identity(app, id) else { return nil }
        func source(_ reason: String, plan: Plan? = nil, address: URL? = nil, token: String = "") -> Self {
            let material = [plan?.rawValue ?? "", address?.absoluteString ?? "", token].joined(separator: "\0")
            let info = QuotaInfo(id: stable, name: name.isEmpty ? "未命名订阅" : String(name.prefix(96)),
                current: current, order: order, revision: Data(SHA256.hash(data: Data(material.utf8))), reason: reason)
            return Self(info: info, plan: plan, address: address, token: token)
        }
        guard app.lowercased() == "claude" else { return source("暂不支持此应用的凭据格式") }
        let env = settings.object("env")
        let nativePlan = usage.text("templateType") == "token_plan"
        var address = validated(env.text("ANTHROPIC_BASE_URL"))
        var key = env.text("ANTHROPIC_AUTH_TOKEN")
        if key.isEmpty { key = env.text("ANTHROPIC_API_KEY") }
        let mismatch = "请在 CC Switch 中重新确认供应商、地址和凭据"
        if !nativePlan {
            let custom = usage.text("baseUrl"), ownKey = usage.text("apiKey")
            if !custom.isEmpty {
                guard let target = validated(custom) else { return source(mismatch) }
                if !ownKey.isEmpty { key = ownKey }
                else {
                    guard let original = address, original.scheme?.lowercased() == target.scheme?.lowercased(),
                          original.host?.lowercased() == target.host?.lowercased(),
                          original.port ?? (original.scheme == "https" ? 443 : 80) ==
                            target.port ?? (target.scheme == "https" ? 443 : 80) else { return source(mismatch) }
                }
                address = target
            } else if !ownKey.isEmpty { return source(mismatch) }
        }
        guard let address else { return source(mismatch) }
        let provider = usage.text("codingPlanProvider").lowercased()
        var plan = native(address)
        guard provider.isEmpty || provider == plan?.provider else { return source(mismatch) }
        let code = usage.text("code")
        if !nativePlan && !code.isEmpty {
            guard code.contains("/user/balance"), code.contains("response.balance"), code.contains("Bearer {{apiKey}}")
            else { return source("不支持此自定义模板，未执行脚本") }
            plan = .balance
        } else if !nativePlan && plan?.provider == "zhipu" { return source(mismatch) }
        guard let plan else { return source("未识别到支持的套餐") }
        guard !key.isEmpty, key.utf8.allSatisfy({ (33...126).contains($0) }) else { return source("未找到可用的查询凭据") }
        return source("", plan: plan, address: address, token: key)
    }

    func request(fallback: Bool = false) throws -> URLRequest {
        guard let plan, let address, info.supported, !token.isEmpty,
              plan == .balance || Self.native(address) == plan else { throw QuotaFailure("未配置可用的查询方式") }
        let url: URL
        switch plan {
        case .kimi: url = URL(string: "https://api.kimi.com/coding/v1/usages")!
        case .miniCN: url = URL(string: "https://api.minimaxi.com/v1/api/openplatform/coding_plan/remains")!
        case .miniGlobal: url = URL(string: "https://api.minimax.io/v1/api/openplatform/coding_plan/remains")!
        case .glmCN, .glmGlobal:
            let root = plan == .glmCN ? "https://open.bigmodel.cn" : "https://api.z.ai"
            url = URL(string: root + (fallback ? "/api/biz/account/query-customer-account-report" :
                                                    "/api/monitor/usage/quota/limit"))!
        case .balance: url = address.appendingPathComponent("user/balance")
        }
        var request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        let raw = plan == .glmCN || plan == .glmGlobal
        request.setValue(raw ? token : "Bearer " + token, forHTTPHeaderField: "Authorization")
        if raw {
            request.setValue("application/json", forHTTPHeaderField: "Content-Type")
            request.setValue("en-US,en", forHTTPHeaderField: "Accept-Language")
        }
        return request
    }
}

enum CCSwitch {
    static let database = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".cc-switch/cc-switch.db")

    static func read(_ url: URL) throws -> [QuotaSource] {
        var db: OpaquePointer?, statement: OpaquePointer?
        defer { sqlite3_finalize(statement); sqlite3_close_v2(db) }
        guard FileManager.default.fileExists(atPath: url.path) else { throw QuotaFailure("未找到 CC Switch，请先在其中启用额度查询") }
        guard sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK else {
            throw QuotaFailure("无法只读打开 CC Switch 数据库")
        }
        sqlite3_busy_timeout(db, 1000)
        let sql = "SELECT id,app_type,name,settings_config,meta,is_current,sort_index FROM providers"
        let status = sqlite3_prepare_v2(db, sql, -1, &statement, nil)
        if status == SQLITE_BUSY || status == SQLITE_LOCKED { throw QuotaFailure("CC Switch 正忙，请稍后再试") }
        guard status == SQLITE_OK else { throw QuotaFailure("当前 CC Switch 数据库格式暂不支持") }
        func text(_ i: Int32) -> String {
            guard let value = sqlite3_column_text(statement, i) else { return "" }
            let bytes = Int(sqlite3_column_bytes(statement, i))
            guard bytes <= 2 * 1024 * 1024 else { return "" }
            return String(bytes: UnsafeBufferPointer(start: value, count: bytes), encoding: .utf8) ?? ""
        }
        func object(_ i: Int32) -> QuotaJSON {
            (try? JSONSerialization.jsonObject(with: Data(text(i).utf8)) as? QuotaJSON) ?? [:]
        }
        var result = [QuotaSource](), seen = Set<String>()
        while true {
            try Task.checkCancellation()
            let step = sqlite3_step(statement)
            if step == SQLITE_DONE { break }
            guard step == SQLITE_ROW else { throw QuotaFailure("读取 CC Switch 配置失败，请重试") }
            let meta = object(4)
            guard meta.object("usage_script").bool("enabled") == true,
                  let value = QuotaSource.parse(id: text(0), app: text(1), name: text(2), settings: object(3),
                      meta: meta, current: sqlite3_column_int(statement, 5) != 0, order: Int(sqlite3_column_int(statement, 6))),
                  seen.insert(value.info.id).inserted else { continue }
            result.append(value)
        }
        return result.sorted {
            ($0.info.current ? 0 : 1, $0.info.order, $0.info.id) < ($1.info.current ? 0 : 1, $1.info.order, $1.info.id)
        }
    }
}
