import Foundation
import Combine

struct QuotaOptions: Codable, Equatable {
    var enabled = false
    var selection: [String]?   // nil picks defaults once. [] explicitly selects nothing.
    var minutes = 1
    var threshold = 20
    var normal: Int?
    var low: Int?
    var empty: Int?
}

struct QuotaRow: Identifiable, Equatable, Sendable {
    var source: QuotaInfo
    var items: [QuotaWindow] = []
    var updated: Date?
    var error = ""
    var id: String { source.id }
    var summaryIndex: Int? {
        items.firstIndex { $0.label == "5 小时" } ?? items.firstIndex { $0.label == "每周" } ?? items.indices.first
    }
    var summary: QuotaWindow? { summaryIndex.map { items[$0] } }
    var minimum: Double? { items.compactMap(\.percent).min() }
    func stale(_ options: QuotaOptions, at now: Date) -> Bool {
        guard error.isEmpty, let updated else { return true }
        return now.timeIntervalSince(updated) > Double(options.minutes) * 60 + 60 ||
            items.contains { ($0.reset ?? .distantFuture) <= now }
    }
    func depleted(_ options: QuotaOptions, at now: Date) -> Bool {
        guard !stale(options, at: now), let min = minimum else { return false }
        return min <= 0 || min < Double(options.threshold)
    }
}

struct QuotaClient: Sendable {
    var read: @Sendable () async throws -> [QuotaSource]
    var fetch: @Sendable (QuotaSource) async throws -> [QuotaWindow]

    static func local(_ resources: URL) -> Self {
        Self(read: {
            let file = resources.appendingPathComponent("cc-switch.json")
            guard let manifest = try? JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? QuotaJSON,
                  manifest.number("protocolVersion") == 1, manifest.text("id") == "cc-switch",
                  manifest.text("adapter") == "cc-switch", manifest.text("execution") == "builtin",
                  manifest.text("providerKind") == "cc-switch" else { throw QuotaFailure("内置额度来源清单不可用") }
            return try CCSwitch.read(CCSwitch.database)
        }, fetch: { try await QuotaAPI.fetch($0, using: QuotaAPI.get) })
    }
}

@MainActor
final class QuotaStore: ObservableObject {
    private let defaults: UserDefaults
    private let client: QuotaClient
    private var job: Task<Void, Never>?
    private var timer: Task<Void, Never>?
    private var version = 0
    private var started = false
    private var hold = false
    private var applyingDefaults = false
    var changed: (() -> Void)?
    var completed: ((Bool) -> Void)?
    @Published private(set) var sources = [QuotaInfo]()
    @Published private(set) var hasScanned = false
    @Published private(set) var rows = [QuotaRow]()
    @Published private(set) var note = "可先扫描本机配置，扫描不会发出网络请求。"
    @Published private(set) var scanning = false
    @Published private(set) var refreshing = false
    @Published var options: QuotaOptions {
        didSet {
            guard options != oldValue else { return }
            defaults.set(try? JSONEncoder().encode(options), forKey: "quota")
            guard started && !applyingDefaults else { return }
            if oldValue.enabled != options.enabled || oldValue.selection != options.selection {
                stop()
                rows = projected(sources)
                if options.enabled {
                    if !hold { refresh() }
                } else { note = "已关闭自动查询" }
            } else if options.minutes != oldValue.minutes { schedule() }
            changed?()
        }
    }

    init(defaults: UserDefaults, client: QuotaClient) {
        self.defaults = defaults
        self.client = client
        options = defaults.data(forKey: "quota").flatMap { try? JSONDecoder().decode(QuotaOptions.self, from: $0) }
            ?? QuotaOptions()
    }

    var selected: [String] { options.selection ?? [] }
    var allLow: Bool {
        let now = Date()
        return !rows.isEmpty && rows.count == selected.count && rows.allSatisfy { $0.depleted(options, at: now) }
    }

    func start(afterGreeting: Bool) {
        guard !started else { return }
        started = true
        hold = afterGreeting
        if options.enabled && !hold { refresh() }
    }

    func greeted() {
        guard hold else { return }
        hold = false
        if options.enabled && !refreshing { refresh() }
    }

    func waitForGreeting() {
        if !options.enabled { hold = true }
    }

    func select(_ id: String, enabled: Bool) {
        var next = selected.filter { $0 != id }
        if enabled {
            guard next.count < 3, sources.contains(where: { $0.id == id && $0.supported }) else { return }
            next.append(id)
        }
        options.selection = next
    }

    private func projected(_ sources: [QuotaInfo]) -> [QuotaRow] {
        guard options.enabled else { return [] }
        return selected.prefix(3).compactMap { id in
            guard let source = sources.first(where: { $0.id == id }) else { return nil }
            var row = rows.first { $0.id == id && $0.source.revision == source.revision } ?? QuotaRow(source: source)
            row.source = source
            if !source.supported { row.error = source.reason }
            return row
        }
    }

    private func stop() {
        version += 1
        job?.cancel()
        job = nil
        timer?.cancel()
        timer = nil
        scanning = false
        refreshing = false
    }

    private func schedule() {
        timer?.cancel()
        guard options.enabled, !hold, started else { return }
        let delay = UInt64(max(1, min(options.minutes, 1440))) * 60_000_000_000
        timer = Task { [weak self] in
            do { try await Task.sleep(nanoseconds: delay) } catch { return }
            self?.refresh()
        }
    }

    func scan() { begin(network: false) }
    func refresh() {
        guard options.enabled, !refreshing else { return }
        begin(network: true)
    }

    private func begin(network: Bool) {
        stop()
        let revision = version
        scanning = !network
        refreshing = network
        note = network ? "正在更新额度…" : "正在扫描本机 CC Switch…"
        changed?()
        job = Task { [weak self] in
            guard let self else { return }
            await self.load(network: network, version: revision)
        }
    }

    private func load(network: Bool, version request: Int) async {
        var queried = false
        do {
            let available = try await client.read()
            guard request == version else { return }
            sources = available.map(\.info)
            hasScanned = true
            let defaults = Array(sources.filter(\.supported).prefix(3).map(\.id))
            if options.selection == nil && !defaults.isEmpty {
                // Initial selection belongs to this request. Do not start another network job.
                applyingDefaults = true
                options.selection = defaults
                applyingDefaults = false
            }
            rows = projected(sources)
            changed?()
            let chosen = available.filter { item in rows.contains { $0.id == item.info.id && item.info.supported } }
            if network && !chosen.isEmpty {
                queried = true
                let fetch = client.fetch
                let previous = rows
                let answers = await withTaskGroup(of: QuotaRow.self) { group in
                    for source in chosen {
                        group.addTask {
                            do {
                                try Task.checkCancellation()
                                let items = try await fetch(source)
                                guard !items.isEmpty else { throw QuotaAPI.invalid }
                                return QuotaRow(source: source.info, items: items, updated: Date())
                            } catch {
                                var row = previous.first { $0.id == source.info.id } ?? QuotaRow(source: source.info)
                                row.error = QuotaFailure.safe(error)
                                return row
                            }
                        }
                    }
                    var results = [QuotaRow]()
                    for await row in group { results.append(row) }
                    return results
                }
                guard request == version else { return }
                // Re-read after I/O. A new key or address under the same account must never inherit old data.
                let verified = try await client.read().map(\.info)
                guard request == version else { return }
                sources = verified
                rows = projected(sources).map { current in
                    var row = current
                    if let answer = answers.first(where: { $0.id == row.id && $0.source.revision == row.source.revision }) {
                        row = answer
                        row.source = current.source
                    } else if row.source.supported { row.error = "配置已变更，请重新刷新" }
                    return row
                }
                note = rows.isEmpty ? "来源已变化，请重新选择" :
                    rows.contains(where: { !$0.error.isEmpty }) ? "部分来源未更新，点开能量条查看" : "已刷新 \(rows.count) 个订阅"
            } else {
                note = sources.isEmpty ? "请先在 CC Switch 中启用额度查询" :
                    !network ? "找到 \(sources.count) 个来源，仅扫描了本机配置" : "请在设置中选择可用订阅"
            }
        } catch {
            guard request == version else { return }
            note = QuotaFailure.safe(error)
            rows = rows.map { var copy = $0; copy.error = note; return copy }
        }
        guard request == version else { return }
        scanning = false
        refreshing = false
        job = nil
        changed?()
        if queried { completed?(!rows.isEmpty && rows.allSatisfy { $0.error.isEmpty }) }
        schedule()
    }
}
