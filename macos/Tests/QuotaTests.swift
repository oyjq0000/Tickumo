import Foundation
import SQLite3

enum SampleQuota {
    static func source(_ name: String, _ url: String = "https://api.kimi.com/anthropic",
                       key: String = "fixture-key", usage: QuotaJSON = [:], app: String = "claude") -> QuotaSource {
        let options = (["enabled": true, "templateType": "token_plan"] as QuotaJSON).merging(usage) { _, v in v }
        return QuotaSource.parse(id: name, app: app, name: name,
            settings: ["env": ["ANTHROPIC_BASE_URL": url, "ANTHROPIC_AUTH_TOKEN": key]],
            meta: ["usage_script": options], current: name == "Kimi Coding", order: 0)!
    }
    static let samples = [source("Kimi Coding"), source("MiniMax", "https://api.minimaxi.com"),
                          source("智谱 GLM", "https://open.bigmodel.cn"), source("备用订阅")]
    static let client = QuotaClient(read: { samples }, fetch: { source in
        let time = Date().addingTimeInterval(6500)
        switch source.plan {
        case .kimi: return [QuotaWindow(label: "5 小时", value: 72, reset: time),
                            QuotaWindow(label: "每周", value: 51, reset: time.addingTimeInterval(234000))]
        case .miniCN: return [QuotaWindow(label: "5 小时", value: 16, reset: time)]
        default: return [QuotaWindow(label: "余额", value: 28.60, currency: "CNY")]
        }
    })
}

@MainActor
private final class QuotaFixture {
    var entries = SampleQuota.samples
    var calls = 0
    var reads = 0
    var fail = false
    var rotate = false
    var slow = false
    var client: QuotaClient {
        QuotaClient(read: { await self.scan() }, fetch: { try await self.get($0) })
    }
    func scan() -> [QuotaSource] { reads += 1; return entries }
    func get(_ source: QuotaSource) async throws -> [QuotaWindow] {
        calls += 1
        if slow { try await Task.sleep(nanoseconds: 150_000_000) }
        if rotate { entries[0] = SampleQuota.source("Kimi Coding", key: "replacement") }
        if fail { throw NSError(domain: "sensitive server content", code: 123) }
        return [QuotaWindow(label: "每周", value: 3), QuotaWindow(label: "5 小时", value: 80)]
    }
}

extension CalendarTests {
    static func until(_ label: String, timeout: Double = 4, _ ready: () -> Bool) {
        let end = Date().addingTimeInterval(timeout)
        while !ready() && Date() < end { RunLoop.main.run(until: Date().addingTimeInterval(0.015)) }
        check(ready(), label)
    }

    static func quotaTests(temp: URL, now: Date) throws {
        check(QuotaSource.identity("Claude","A:B/甲") == "cc-switch:claude:A%3AB%2F%E7%94%B2", "CC Switch instance ID")
        check(QuotaSource.identity("bad:type","A") == nil && QuotaSource.identity("claude","") == nil, "reject invalid IDs")
        let k = SampleQuota.source("K")
        let req = try k.request()
        check(req.url?.absoluteString == "https://api.kimi.com/coding/v1/usages" && req.httpMethod == "GET", "Kimi read endpoint")
        check(req.value(forHTTPHeaderField: "Authorization") == "Bearer fixture-key", "Kimi authentication")
        check(!SampleQuota.source("X", app: "codex").info.supported, "unsupported credential layout")
        check(!SampleQuota.source("X", key: "").info.supported, "missing key")
        check(!SampleQuota.source("X", usage: ["codingPlanProvider":"zhipu"]).info.supported, "provider binding")
        for url in ["http://api.kimi.com", "https://api.kimi.com:444", "https://api.kimi.com.other.invalid",
                    "https://user@api.kimi.com","https://api.kimi.com?q=1","https://api.kimi.com/#abc"] {
            check(!SampleQuota.source("K", url).info.supported, "reject invalid origin")
        }
        var custom: QuotaJSON = ["templateType": "custom", "code": "arbitrary()"]
        check(!SampleQuota.source("K", usage: custom).info.supported, "no JavaScript")
        custom["code"] = "/user/balance response.balance Bearer {{apiKey}}"
        custom["baseUrl"] = "https://balance.invalid/v1"
        check(!SampleQuota.source("K", usage: custom).info.supported, "no cross-origin key reuse")
        custom["apiKey"] = "separate"
        let balance = try SampleQuota.source("K", usage: custom).request()
        check(balance.url?.absoluteString == "https://balance.invalid/v1/user/balance" &&
              balance.value(forHTTPHeaderField: "Authorization") == "Bearer separate", "paired balance credentials")
        for (host, expected) in [("api.minimax.cn","api.minimaxi.com"),("api.minimax.io","api.minimax.io"),
                                ("bigmodel.cn","open.bigmodel.cn"),("api.z.ai","api.z.ai")] {
            let source = SampleQuota.source("P","https://" + host)
            let request = try source.request()
            check(request.url?.host == expected, "official endpoint " + host)
        }
        let fixture = temp.appendingPathComponent("cc-switch.db")
        var db: OpaquePointer?
        check(sqlite3_open(fixture.path, &db) == SQLITE_OK, "open fixture")
        let sql = """
        CREATE TABLE providers(id,app_type,name,settings_config,meta,is_current,sort_index);
        INSERT INTO providers VALUES('a','claude','A','{}','bad json',0,4);
        INSERT INTO providers VALUES('b','claude','B','{}','{"usage_script":{"enabled":1}}',0,3);
        INSERT INTO providers VALUES('c','claude','C','{}','{"usage_script":{"enabled":false}}',0,2);
        INSERT INTO providers VALUES('d','codex','D','{}','{"usage_script":{"enabled":true}}',0,0);
        INSERT INTO providers VALUES('e','claude','E','{"env":{"ANTHROPIC_AUTH_TOKEN":"fixture","ANTHROPIC_BASE_URL":"https://api.kimi.com"}}','{"usage_script":{"enabled":true,"templateType":"token_plan"}}',1,1);
        """
        check(sqlite3_exec(db,sql,nil,nil,nil) == SQLITE_OK, "seed fixture")
        sqlite3_close(db)
        let before = try Data(contentsOf: fixture)
        let scan = try CCSwitch.read(fixture)
        let after = try Data(contentsOf: fixture)
        check(scan.map(\.info.name) == ["E","D"] && scan[0].info.supported && !scan[1].info.supported && before == after, "readonly discovery")
        let kimi = try QuotaAPI.parse(["limits":[["detail":["limit":200,"remaining":"50","resetTime":"2027-02-06T00:00:00Z"]]],
            "usage":["limit":100,"remaining":10,"resetTime":1801872000000]], plan:.kimi)
        check(kimi.count == 2 && kimi[0].percent == 25 && kimi[0].reset != nil && kimi[1].reset != nil, "Kimi dual window")
        let mini = try QuotaAPI.parse(["model_remains":[["model_name":"general","current_interval_remaining_percent":"19",
            "current_weekly_status":1,"current_weekly_remaining_percent":81]]], plan:.miniCN)
        check(mini.map(\.text) == ["19%","81%"], "MiniMax dual window")
        let glm = try QuotaAPI.parse(["success":true, "data":["limits":[
            ["type":"CREDIT_LIMIT","unit":6,"percentage":90],["type":"TOKENS_LIMIT","unit":3,"percentage":25]]]], plan:.glmCN)
        check(glm.map(\.text) == ["75%","10%"], "GLM used to remaining")
        let fallback = try QuotaAPI.parse(["data":["limits":[["type":"TOKENS_LIMIT","percentage":44]]]], plan:.glmGlobal)
        check(fallback.first?.label == "5 小时", "unknown GLM unit")
        let bad: QuotaJSON = ["data":["limits":[["type":"TOKENS_LIMIT","percentage":false]]]]
        check((try? QuotaAPI.parse(bad, plan:.glmCN)) == nil, "no made-up quota")
        let wallet = try QuotaAPI.parse(["balance":"28.6"], plan:.balance)
        check(wallet.first?.text == "28.60 USD" && wallet.first?.percent == nil, "wallet has no percentage")
        let suite = "QuotaTests." + UUID().uuidString
        let prefs = UserDefaults(suiteName: suite)!
        defer { prefs.removePersistentDomain(forName: suite) }
        let fake = QuotaFixture()
        let q = QuotaStore(defaults: prefs, client: fake.client)
        q.start(afterGreeting: false)
        check(fake.reads == 0 && !q.options.enabled, "disabled by default")
        q.scan()
        until("offline scan") { !q.scanning }
        check(fake.calls == 0 && q.selected.count == 3 && q.rows.isEmpty, "scan never requests data")
        q.select(SampleQuota.samples[3].info.id, enabled: true)
        check(q.selected.count == 3, "three source limit")
        q.options.enabled = true
        q.refresh()
        until("fetch merged") { !q.refreshing }
        check(q.rows.count == 3 && q.allLow && q.rows.first?.summary?.percent == 80 && fake.calls == 3, "all windows evaluated")
        q.options.threshold = 3
        check(!q.allLow && fake.calls == 3, "threshold boundary is strict, no requery")
        q.options.threshold = 0
        var example = QuotaRow(source:k.info, items:[QuotaWindow(label:"每周",value:0)], updated: now)
        check(example.depleted(q.options, at: now), "0% only when depleted")
        example.items = wallet
        check(!example.depleted(q.options, at: now), "wallet not low")
        q.options.threshold = 20
        fake.fail = true
        q.refresh()
        until("network failure") { !q.refreshing }
        check(!q.allLow && q.rows[0].items.count == 2 && !q.rows[0].error.contains("sensitive"), "stale and sanitized")
        fake.fail = false
        fake.rotate = true
        q.refresh()
        until("rotation") { !q.refreshing }
        check(q.rows[0].items.isEmpty && !q.allLow, "old config discarded")
        fake.slow = true
        q.refresh()
        until("in-flight") { fake.calls > 9 }
        q.options.enabled = false
        RunLoop.main.run(until: Date().addingTimeInterval(0.18))
        check(!q.refreshing && q.rows.isEmpty, "disable cancels work")
        for id in q.selected { q.select(id, enabled: false) }
        let restored = QuotaStore(defaults: prefs, client: fake.client)
        restored.scan()
        until("refresh selection") { !restored.scanning }
        check(restored.options.selection == [], "explicit empty selection persisted")
        let encoded = String(decoding: prefs.data(forKey:"quota")!, as: UTF8.self)
        check(!encoded.contains("fixture-key") && !encoded.contains("https://"), "no credentials or URL in preferences")
        let glmSource = SampleQuota.source("GLM","https://open.bigmodel.cn/api/anthropic")
        let fallbackClient = QuotaClient(read: { [glmSource] }, fetch: { source in
            try await QuotaAPI.fetch(source) { request in
                guard request.value(forHTTPHeaderField: "Authorization") == "fixture-key" else { throw QuotaAPI.invalid }
                switch request.url?.path {
                case "/api/monitor/usage/quota/limit": return Data(#"{"success":false,"msg":"没有 Coding Plan"}"#.utf8)
                case "/api/biz/account/query-customer-account-report": return Data(#"{"data":{"availableBalance":"6.50"}}"#.utf8)
                default: throw QuotaAPI.invalid
                }
            }
        })
        let fallbackStore = QuotaStore(defaults: prefs, client: fallbackClient)
        fallbackStore.options.selection = nil
        fallbackStore.options.enabled = true
        fallbackStore.start(afterGreeting: true)
        check(!fallbackStore.refreshing, "wait for greeting")
        fallbackStore.greeted()
        until("plan fallback") { !fallbackStore.refreshing }
        check(fallbackStore.rows.first?.summary?.text == "6.50 CNY", "GLM explicit no-plan switches to wallet")
        fallbackStore.options.enabled = false
    }
}
