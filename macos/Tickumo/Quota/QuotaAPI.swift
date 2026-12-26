import Foundation

struct QuotaWindow: Equatable, Sendable {
    let label: String
    let value: Double
    var currency: String? = nil
    var reset: Date? = nil
    var percent: Double? { currency == nil ? min(100, max(0, value)) : nil }
    var text: String {
        if let currency { return String(format: "%.2f", value) + " " + currency }
        let p = percent ?? 0
        return p > 0 && p < 1 ? "<1%" : String(format: "%.0f%%", p)
    }
}

private final class QuotaRedirects: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

enum QuotaAPI {
    static let maxBytes = 2 * 1024 * 1024
    static let invalid = QuotaFailure("接口未返回可展示的额度")
    static func get(_ request: URLRequest) async throws -> Data {
        try Task.checkCancellation()
        let config = URLSessionConfiguration.ephemeral
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil
        config.urlCache = nil
        config.timeoutIntervalForResource = 20
        let session = URLSession(configuration: config, delegate: QuotaRedirects(), delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        let (bytes, response) = try await session.bytes(for: request)
        guard let http = response as? HTTPURLResponse else { throw invalid }
        let status = http.statusCode
        guard (200...299).contains(status) else {
            throw QuotaFailure([401,403].contains(status) ? "认证失败，请检查 CC Switch" : "请求失败（HTTP \(status)）")
        }
        let large = QuotaFailure("响应超过 2 MiB")
        guard response.expectedContentLength <= maxBytes else { throw large }
        var data = Data()
        for try await byte in bytes {
            if data.count >= maxBytes { throw large }
            if data.count % 4096 == 0 { try Task.checkCancellation() }
            data.append(byte)
        }
        return data
    }

    static func fetch(_ source: QuotaSource, using get: (URLRequest) async throws -> Data) async throws -> [QuotaWindow] {
        guard let plan = source.plan else { throw QuotaFailure(source.info.reason) }
        func body(_ data: Data) throws -> QuotaJSON {
            guard data.count <= maxBytes, String(data: data, encoding: .utf8) != nil,
                  let obj = try? JSONSerialization.jsonObject(with: data) as? QuotaJSON else { throw invalid }
            return obj
        }
        try Task.checkCancellation()
        let response = try body(await get(source.request()))
        if (plan == .glmCN || plan == .glmGlobal) && noPlan(response) {
            try Task.checkCancellation()
            let wallet = try body(await get(source.request(fallback: true)))
            return [try balance(wallet, currency: plan == .glmCN ? "CNY" : "USD")]
        }
        return try parse(response, plan: plan)
    }

    static func resetTime(_ row: QuotaJSON, _ key: String) -> Date? {
        if let stamp = row.number(key) {
            guard stamp > 0, stamp < 253402300800000 else { return nil }
            return Date(timeIntervalSince1970: stamp >= 1e12 ? stamp / 1000 : stamp)
        }
        let text = row.text(key)
        guard !text.isEmpty else { return nil }
        let f = ISO8601DateFormatter()
        if let date = f.date(from: text) { return date }
        f.formatOptions.insert(.withFractionalSeconds)
        return f.date(from: text)
    }

    private static func noPlan(_ body: QuotaJSON) -> Bool {
        guard body.bool("success") == false else { return false }
        let message = body.text("msg").lowercased()
        let compact = message.filter { !$0.isWhitespace && $0 != "-" && $0 != "_" }
        return compact.contains("codingplan") && ["不存在","没有","未开通","not exist","not found",
            "not have","doesn't have","no coding plan","not subscribed"].contains(where: message.contains)
    }

    private static func balance(_ body: QuotaJSON, currency: String) throws -> QuotaWindow {
        guard body.bool("success") != false else { throw invalid }
        let data = body["data"] as? QuotaJSON ?? body
        guard let balance = data.number("availableBalance") ?? data.number("balance"), balance >= 0 else { throw invalid }
        return QuotaWindow(label: "余额", value: balance, currency: currency)
    }

    static func parse(_ body: QuotaJSON, plan: QuotaSource.Plan) throws -> [QuotaWindow] {
        var items = [QuotaWindow]()
        switch plan {
        case .kimi:
            func add(_ detail: QuotaJSON, _ label: String) {
                guard let total = detail.number("limit"), total > 0,
                      let remaining = detail.number("remaining") else { return }
                items.append(QuotaWindow(label: label, value: remaining / total * 100,
                                         reset: resetTime(detail, "resetTime")))
            }
            for row in body.objects("limits") { add(row.object("detail"), "5 小时") }
            add(body.object("usage"), "每周")
        case .miniCN, .miniGlobal:
            guard (body.object("base_resp").number("status_code") ?? 0) == 0,
                  let row = body.objects("model_remains").first(where: { $0.text("model_name") == "general" }) else {
                throw QuotaFailure("未取得通用编程套餐额度")
            }
            if let value = row.number("current_interval_remaining_percent") {
                items.append(QuotaWindow(label: "5 小时", value: value, reset: resetTime(row, "end_time")))
            }
            if row.number("current_weekly_status") == 1, let value = row.number("current_weekly_remaining_percent") {
                items.append(QuotaWindow(label: "每周", value: value, reset: resetTime(row, "weekly_end_time")))
            }
        case .glmCN, .glmGlobal:
            guard body.bool("success") != false else { throw QuotaFailure("套餐接口返回错误") }
            var slots = [Int: QuotaJSON](), extra = [QuotaJSON]()
            for row in body.object("data").objects("limits") {
                guard ["TOKENS_LIMIT","CREDIT_LIMIT"].contains(row.text("type").uppercased()) else { continue }
                let unit = row.number("unit")
                if unit == 3 && slots[3] == nil { slots[3] = row }
                else if unit == 6 && slots[6] == nil { slots[6] = row }
                else { extra.append(row) }
            }
            extra.sort { (resetTime($0,"nextResetTime") ?? .distantPast) < (resetTime($1,"nextResetTime") ?? .distantPast) }
            for i in [3,6] {
                if slots[i] == nil && !extra.isEmpty { slots[i] = extra.removeFirst() }
                guard let row = slots[i], let used = row.number("percentage") else { continue }
                items.append(QuotaWindow(label: i == 3 ? "5 小时" : "每周", value: 100 - used,
                                         reset: resetTime(row, "nextResetTime")))
            }
        case .balance: items = [try balance(body, currency: "USD")]
        }
        guard !items.isEmpty else { throw invalid }
        return items
    }
}
