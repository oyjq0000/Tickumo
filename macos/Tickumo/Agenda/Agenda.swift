import Foundation
import CryptoKit

struct AgendaIssue: LocalizedError {
    let message: String
    init(_ message: String) { self.message = message }
    var errorDescription: String? { message }
}

extension Day {
    /// Calendar calculations use civil dates; convert only the final wall time to an instant.
    func instant(_ minutes: Int, in zone: TimeZone, strict: Bool = false) -> Date? {
        guard (0..<1440).contains(minutes) else { return nil }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let parts = DateComponents(year: year, month: month, day: day, hour: minutes / 60, minute: minutes % 60)
        guard let value = calendar.date(from: parts), Day(value, zone: zone) == self else { return nil }
        if Self.minute(value, in: zone) == minutes { return value } // First occurrence on a fall-back day.
        if strict { return nil }
        // During a spring transition the first valid wall minute can be earlier than Foundation's normalization.
        return calendar.date(bySettingHour: minutes / 60, minute: minutes % 60, second: 0, of: value,
                             matchingPolicy: .nextTime, repeatedTimePolicy: .first, direction: .forward)
    }

    static func minute(_ instant: Date, in zone: TimeZone) -> Int {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = zone
        let parts = calendar.dateComponents([.hour,.minute], from: instant)
        return parts.hour! * 60 + parts.minute!
    }

    static func clock(_ minutes: Int) -> String { String(format: "%02d:%02d", minutes / 60, minutes % 60) }
}

enum AgendaRule: String, CaseIterable {
    case once = "不重复", daily = "每天", weekly = "每周", workday = "工作日"
    case solar = "公历每年", lunar = "农历每年", countdown = "倒数日"
    var annual: Bool { self == .solar || self == .lunar }
    var recurring: Bool { annual || self == .daily || self == .weekly || self == .workday }
}

struct AgendaEntry: Equatable, Identifiable {
    var bridgeEligible: Bool { lead == nil && [.once, .countdown, .solar, .lunar].contains(rule) }
    var syncEligible: Bool { bridgeEligible && rule != .lunar }
    var title: String
    var start: Day
    var end: Day?
    var minute: Int?
    var rule = AgendaRule.once
    var annualMonth = 1
    var annualDay = 1
    var lead: Int?       // nil uses the user's default
    var advance = 0     // additional notification, in days

    var annualLabel: String { String(format: "%02d-%02d", annualMonth, annualDay) }
    var dateLabel: String {
        if rule.annual { return rule.rawValue + " " + annualLabel }
        let span = end.map { " 至 " + $0.iso } ?? ""
        return start.iso + span + (rule == .once ? "" : " · " + rule.rawValue)
    }
    var id: String {
        // Distinguish otherwise identical occurrences without placing titles in notification identifiers.
        SHA256.hash(data: Data(line.utf8)).map { String(format: "%02x", $0) }.joined()
    }
    var line: String {
        var date: String
        switch rule {
        case .once: date = start.iso + (end.map { " " + $0.iso } ?? "")
        case .countdown: date = "倒数 " + start.iso
        case .solar: date = "每年 " + annualLabel
        case .lunar: date = "农历 " + annualLabel
        default: date = start.iso
        }
        if advance > 0 { date = "提前 \(advance) " + date }
        if rule.recurring && !rule.annual { date = rule.rawValue + " " + date }
        if let lead { date = "分钟 \(lead) " + date }
        return date + "|" + (minute.map { Day.clock($0) + " " } ?? "") + title
    }

    func occurs(on day: Day, lunar: LunarDay?, working: Bool) -> Bool {
        switch rule {
        case .solar: return day.month == annualMonth && day.day == annualDay
        case .lunar: return lunar?.leap == false && lunar?.month == annualMonth && lunar?.day == annualDay
        case .daily: return day >= start
        case .weekly: return day >= start && day.weekday == start.weekday
        case .workday: return day >= start && working
        case .countdown: return day == start
        case .once: return day >= start && day <= (end ?? start)
        }
    }

    static func parse(_ row: String) -> AgendaEntry? {
        guard let bar = row.firstIndex(of: "|"), !row.contains(where: { $0.isNewline || $0 == "\0" }) else { return nil }
        var left = String(row[..<bar]).trimmingCharacters(in: .whitespaces).lowercased()
        var title = String(row[row.index(after: bar)...]).trimmingCharacters(in: .whitespaces)
        var item = AgendaEntry(title: title, start: Day(2000,1,1))
        func cut(_ prefix: String) -> Bool {
            guard left.hasPrefix(prefix) else { return false }
            left = String(left.dropFirst(prefix.count)).trimmingCharacters(in: .whitespaces)
            return true
        }
        func number() -> Int? {
            let digits = left.prefix { $0.isASCII && $0.isNumber }
            left = String(left.dropFirst(digits.count)).trimmingCharacters(in: .whitespaces)
            return Int(digits)
        }
        if cut("分钟 ") {
            guard let lead = number(), (0...60).contains(lead) else { return nil }
            item.lead = lead
        }
        for rule in [AgendaRule.daily, .weekly, .workday] where cut(rule.rawValue + " ") {
            if item.rule != .once { return nil }
            item.rule = rule
        }
        if cut("提前") || cut("advance") {
            guard let n = number(), (0...99).contains(n) else { return nil }
            item.advance = n
        }
        if cut("倒数") || cut("countdown") {
            guard item.rule == .once else { return nil }
            item.rule = .countdown
        }
        let lunar = cut("农历") || cut("lunar")
        if lunar || cut("每年") || cut("公历") || cut("yearly") || cut("solar") {
            guard item.rule == .once, let m = number(), cut("-"), let d = number(), left.isEmpty,
                  (1...12).contains(m), (1...(lunar ? 30 : Day(2000,m,1).length)).contains(d) else { return nil }
            item.rule = lunar ? .lunar : .solar
            item.annualMonth = m
            item.annualDay = d
        } else {
            let parts = left.split(whereSeparator: \.isWhitespace)
            guard let first = parts.first, let date = Day(iso: String(first)), Day.bounds.contains(date),
                  parts.count <= 2 else { return nil }
            item.start = date
            if parts.count == 2 {
                guard item.rule == .once, let end = Day(iso: String(parts[1])), Day.bounds.contains(end),
                      end >= date else { return nil }
                if end > date { item.end = end }
            }
        }
        if let range = title.range(of: #"^[0-9]{1,2}:[0-9]{2}"#, options: .regularExpression) {
            let clock = title[range].split(separator: ":")
            guard let h = Int(clock[0]), let m = Int(clock[1]), h < 24, m < 60 else { return nil }
            item.minute = h * 60 + m
            title = String(title[range.upperBound...]).trimmingCharacters(in: .whitespaces)
        }
        guard !title.isEmpty, item.lead == nil || item.minute != nil else { return nil }
        item.title = title
        return item
    }
}

/// Keep comments, unrecognized rows and the original spelling of unrelated Windows entries.
/// A reload is required before committing if another program changed the file.
struct AgendaFile {
    static var directory: URL {
        if let path = ProcessInfo.processInfo.environment["CHINA_CLOCK_DATA_DIR"], path.hasPrefix("/") {
            return URL(fileURLWithPath: path, isDirectory: true)
        }
        return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Tickumo", isDirectory: true)
    }

    var fingerprint: String { Data(SHA256.hash(data: snapshot ?? Data())).base64EncodedString() }
    var exists: Bool { snapshot != nil }

    /// An explicit MCP edit can outlive the UI process. Keep only hashes of the last
    /// edit, and use them only when both snapshots still match the cloud baseline.
    private struct EditReceipt: Codable {
        let before, after, oldID, newID: String
    }
    private var receiptURL: URL { url.appendingPathExtension("mcp-edit") }

    func recordBridgeEdit(_ old:AgendaEntry,_ new:AgendaEntry,before:String) {
        guard old.syncEligible, new.syncEligible else { return }
        let receipt = EditReceipt(before:before,after:fingerprint,oldID:old.id,newID:new.id)
        try? JSONEncoder().encode(receipt).write(to:receiptURL,options:.atomic)
    }

    func bridgeEdits(since version:String?,previous:Set<String>) -> [String:String] {
        guard let version, version != fingerprint,
              let data = try? Data(contentsOf:receiptURL), data.count < 1024,
              let receipt = try? JSONDecoder().decode(EditReceipt.self,from:data),
              receipt.before == version, receipt.after == fingerprint,
              let old = previous.first(where:{ AgendaEntry.parse($0)?.id == receipt.oldID }),
              let new = entries.first(where:{ $0.id == receipt.newID }) else { return [:] }
        return [old:new.line]
    }
    func verify() throws {
        guard readError == nil, try read() == snapshot else { throw AgendaIssue("日程文件已变更，请重新同步。") }
    }
    var references: [String:String] {
        Dictionary(uniqueKeysWithValues: zip(entries,indices).map { ($0.line,lines[$1].trimmingCharacters(in:.whitespaces)) })
    }

    let url: URL
    private var snapshot: Data?
    private(set) var entries: [AgendaEntry] = []
    private var indices: [Int] = []
    private var lines: [String] = []
    private(set) var warning: String?
    private(set) var readError: String?

    init(url: URL) {
        self.url = url
        reload()
    }

    private func read() throws -> Data? {
        do { return try Data(contentsOf: url) }
        catch let e as CocoaError where e.code == .fileReadNoSuchFile { return nil }
    }

    @discardableResult
    mutating func reload() -> Bool {
        do {
            let data = try read()
            guard data != snapshot || readError != nil else { return false }
            try load(data)
            return true
        } catch {
            readError = "日程读取失败，已暂停写入。\(error.localizedDescription)"
            return false
        }
    }

    private mutating func load(_ data: Data?) throws {
        guard var text = String(data: data ?? Data(), encoding: .utf8), !text.contains("\0") else {
            throw AgendaIssue("请检查 agenda.txt 的 UTF-8 编码。")
        }
        if text.hasPrefix("\u{feff}") { text.removeFirst() }
        let rows = text.split(omittingEmptySubsequences: false, whereSeparator: \.isNewline).map(String.init)
        snapshot = data
        lines = rows
        if lines.last == "" { lines.removeLast() }
        entries = []
        indices = []
        var seen = Set<String>()
        var skipped = 0
        for (i, raw) in lines.enumerated() {
            let row = raw.trimmingCharacters(in: .whitespaces)
            if row.isEmpty || row.hasPrefix("#") { continue }
            guard let entry = AgendaEntry.parse(row), seen.insert(entry.line).inserted else {
                skipped += 1
                continue
            }
            entries.append(entry)
            indices.append(i)
        }
        warning = skipped == 0 ? nil : "已保留 \(skipped) 行格式异常或重复的内容，请检查 agenda.txt。"
        readError = nil
    }

    mutating func commit(replacing original: AgendaEntry? = nil, with changes: [AgendaEntry]) throws {
        try commit(removing: original.map { [$0.line] } ?? [], adding: changes)
    }

    mutating func commit(removing originals: Set<String>, adding changes: [AgendaEntry], preview: Bool = false) throws {
        guard readError == nil else { throw AgendaIssue(readError!) }
        var rows = lines
        var keys = Set(entries.map(\.line))
        var insertion = rows.count
        if !originals.isEmpty {
            guard originals.isSubset(of: keys) else { throw AgendaIssue("原日程已变动，请重新打开。") }
            let discard = rows.indices.filter { index in
                guard let entry = AgendaEntry.parse(rows[index].trimmingCharacters(in: .whitespaces)) else { return false }
                return originals.contains(entry.line)
            }
            guard discard.count == originals.count else { throw AgendaIssue("文件中有重复记录，请先整理 agenda.txt。") }
            insertion = discard.first ?? rows.count
            for index in discard.reversed() { rows.remove(at: index) }
            keys.subtract(originals)
        }
        for entry in changes {
            guard let parsed = AgendaEntry.parse(entry.line), parsed.line == entry.line,
                  parsed.title == entry.title, parsed.minute == entry.minute else {
                throw AgendaIssue("请检查日期、标题和时间。全天日程标题不能以 HH:mm 开头。")
            }
            guard keys.insert(entry.line).inserted else { throw AgendaIssue("已存在相同的日程，请勿重复添加。") }
        }
        if preview { return }
        rows.insert(contentsOf: changes.map(\.line), at: insertion)
        let next = Data((rows.joined(separator: "\n") + (rows.isEmpty ? "" : "\n")).utf8)
        try withVerifiedLock {
            if let snapshot { try snapshot.write(to:url.appendingPathExtension("bak"), options:.atomic) }
            try next.write(to:url, options:.atomic)
        }
        try load(next)
    }

    var originalData: Data? { snapshot }

    func withVerifiedLock<T>(_ work:() throws -> T) throws -> T {
        guard readError == nil else { throw AgendaIssue("日程读取失败，已暂停写入。") }
        let folder = url.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let lock = open(url.appendingPathExtension("lock").path, O_WRONLY | O_CREAT, 0o600)
        guard lock >= 0 else { throw AgendaIssue("无法锁定日程文件，请检查目录权限。") }
        defer { close(lock) }
        guard flock(lock, LOCK_EX | LOCK_NB) == 0, try read() == snapshot else {
            throw AgendaIssue("文件正在使用或已更改，请重新打开日程。")
        }
        return try work()
    }
}

struct AgendaImport {
    let additions: [AgendaEntry]
    let duplicates: Int
    let invalidLines: [Int]

    init(_ text: String, existing: [AgendaEntry]) {
        var additions = [AgendaEntry]()
        var skipped = 0
        var invalid = [Int]()
        var keys = Set(existing.map(\.line))
        let rows = text.split(omittingEmptySubsequences: false, whereSeparator: \.isNewline)
        for (i, raw) in rows.enumerated() {
            var line = raw.trimmingCharacters(in: .whitespaces)
            if i == 0 && line.first == "\u{feff}" { line.removeFirst() }
            if line.isEmpty || line.hasPrefix("#") { continue }
            guard let entry = AgendaEntry.parse(line) else { invalid.append(i + 1); continue }
            if keys.insert(entry.line).inserted { additions.append(entry) }
            else { skipped += 1 }
        }
        self.additions = additions
        duplicates = skipped
        invalidLines = invalid
    }
}
