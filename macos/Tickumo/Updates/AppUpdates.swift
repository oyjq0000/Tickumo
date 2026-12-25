import AppKit
import Combine

struct UpdatePreferences: Codable, Equatable {
    var automatic = true
    var checkedAt: Date?
    var known: String?
    var skipped: String?
    var later: String?
    var remindAt: Date?

    func due(_ now: Date) -> Bool {
        guard automatic else { return false }
        guard let checkedAt else { return true }
        return now < checkedAt || now.timeIntervalSince(checkedAt) >= 86400
    }

    func shouldNotify(current: MacVersion, now: Date) -> Bool {
        guard let known, let version = MacVersion(known), version > current, skipped != known else { return false }
        return later != known || (remindAt ?? .distantPast) <= now
    }

    mutating func remind(_ version: String, skip: Bool, now: Date) {
        skipped = skip ? version : nil
        later = skip ? nil : version
        remindAt = skip ? nil : now.addingTimeInterval(86400)
    }
}

@MainActor
final class AppUpdates: ObservableObject {
    enum Phase: String {
        case idle = ""
        case checking = "正在检查 Mac 版本…"
        case downloading = "正在下载并核对签名…"
        case preparing = "正在验证应用与系统兼容性…"
        case restarting = "正在重新启动刻豆…"
    }
    static let key = "macUpdates.v1"
    let current: MacVersion
    private let defaults: UserDefaults
    private let source: UpdateSource
    private var task: Task<Void,Never>?
    private var background = false
    @Published private(set) var prefs: UpdatePreferences {
        didSet { defaults.set(try? JSONEncoder().encode(prefs),forKey:Self.key) }
    }
    @Published private(set) var release: MacRelease?
    @Published private(set) var phase = Phase.idle
    @Published private(set) var message = ""
    @Published private(set) var checked = false
    @Published private(set) var badge = false
    var busy: Bool { phase != .idle }
    var newer: MacRelease? { release.flatMap { $0.version > current ? $0 : nil } }

    init(defaults: UserDefaults, current: String = MacRelease.current, source: UpdateSource = UpdateSource()) {
        self.defaults = defaults
        self.current = MacVersion(current) ?? MacVersion("0.0.0")!
        self.source = source
        if let data = defaults.data(forKey:Self.key) {
            prefs = (try? JSONDecoder().decode(UpdatePreferences.self,from:data)) ?? UpdatePreferences(automatic:false)
        } else { prefs = UpdatePreferences() }
        refreshBadge()
    }

    var lastCheck: String {
        prefs.checkedAt?.formatted(date:.abbreviated,time:.shortened) ?? "尚未检查"
    }

    var diagnostics: String {
        #if arch(arm64)
        let cpu = "arm64"
        #else
        let cpu = "x86_64"
        #endif
        return ["Tickumo macOS \(current) · \(cpu)",ProcessInfo.processInfo.operatingSystemVersionString,
                "自动检查 " + (prefs.automatic ? "开启" : "关闭"), "上次检查 " + lastCheck,
                "最近发现的版本 " + (prefs.known ?? "无")].joined(separator:"\n")
    }

    private func refreshBadge(_ now: Date = Date()) {
        let newValue = prefs.shouldNotify(current:current,now:now)
        if badge != newValue { badge = newValue }
    }

    func automatic(_ enabled: Bool) {
        prefs.automatic = enabled
        if !enabled && background && phase == .checking { task?.cancel() }
        if enabled { tick() }
    }

    func tick(now: Date = Date()) {
        refreshBadge(now)
        if prefs.due(now) { check(manual:false,now:now) }
    }

    func check(manual: Bool = true, now: Date = Date()) {
        guard !busy, manual || prefs.due(now) else { return }
        background = !manual
        checked = false
        release = nil
        message = ""
        phase = .checking
        // Record the attempt before networking so wake, activation and restart coalesce.
        prefs.checkedAt = now
        task = Task {
            defer { phase = .idle; task = nil }
            do {
                let item = try await source.latest()
                try Task.checkCancellation()
                guard manual || prefs.automatic else { return }
                release = item
                prefs.known = item?.version.description
                checked = true
                refreshBadge(now)
            } catch {
                if !Task.isCancelled { message = Self.describe(error) }
            }
        }
    }

    func deferVersion(skip: Bool, now: Date = Date()) {
        guard let newer, !busy else { return }
        prefs.remind(newer.version.description,skip:skip,now:now)
        refreshBadge(now)
    }

    func cancelInstall() {
        if phase == .downloading || phase == .preparing { task?.cancel() }
    }

    static func describe(_ error: Error) -> String {
        if let issue = error as? AgendaIssue { return issue.message }
        if error is URLError { return "连接失败，请检查网络或稍后再试。" }
        return "无法完成更新，请检查可用空间和应用目录权限，或在发布页手动下载。"
    }

    func install(blocked: @escaping @MainActor () -> Bool) {
        guard let newer, newer.digest != nil, !busy else { return }
        let wait = "请先保存草稿、关闭备份或引导窗口，并等待日历同步完成。"
        guard !blocked() else { message = wait; return }
        phase = .downloading
        message = ""
        task = Task {
            var staged: StagedApplication?
            var control: FileHandle?
            defer {
                try? control?.close()
                staged?.discard()
                if phase != .restarting { phase = .idle }
                task = nil
            }
            do {
                let target = Bundle.main.bundleURL.standardizedFileURL
                try StagedApplication.preflight(target)
                let key = try StagedApplication.publicKey(target)
                let image = try await source.package(for:newer,publicKey:key)
                try Task.checkCancellation()
                phase = .preparing
                let work = Task.detached(priority:.userInitiated) {
                    try StagedApplication.prepare(image:image,version:newer.version,target:target)
                }
                let job = try await withTaskCancellationHandler(operation:{ try await work.value },onCancel:{ work.cancel() })
                staged = job
                try Task.checkCancellation()
                guard !blocked() else { throw AgendaIssue(wait) }
                let handle = try await Task.detached(priority:.userInitiated) { try UpdateRestart.arm(job) }.value
                control = handle
                try Task.checkCancellation()
                guard !blocked() else { throw AgendaIssue(wait) }
                try handle.write(contentsOf:UpdateRestart.ack)
                staged = nil // From this point the watcher owns the staging directory.
                phase = .restarting
                NSApp.terminate(nil)
            } catch {
                message = Task.isCancelled ? "已取消本次更新。" : Self.describe(error)
            }
        }
    }
}

@MainActor
enum WelcomePolicy {
    static let seenKey = "welcome.seen"
    static func begin(defaults: UserDefaults, directory: URL, login: Bool, afterUpdate: Bool) -> Bool {
        guard !defaults.bool(forKey:seenKey) else { return false }
        // An existing installation predating the welcome window should stay quiet.
        let existing = ["clock","desktop","reminders","overrides","autoHolidays","holidayAttempt",AppUpdates.key]
            .contains { defaults.object(forKey:$0) != nil }
        defaults.set(true,forKey:seenKey)
        return !login && !afterUpdate && !existing && !FileManager.default.fileExists(atPath:directory.path)
    }
}
