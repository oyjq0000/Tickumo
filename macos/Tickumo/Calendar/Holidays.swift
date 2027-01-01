import Foundation

struct HolidaySchedule {
    struct Record: Decodable, Equatable {
        let name: String
        let date: String
        let isOffDay: Bool
    }
    private struct Feed: Decodable {
        let year: Int
        let days: [Record]
    }
    enum Kind: String, Codable { case rest = "休", work = "班" }

    struct Mark {
        let kind: Kind
        let reason: String
        var period: String?
    }

    private var byYear: [Int: [Day: Record]] = [:]
    var years: [Int] { byYear.keys.sorted() }

    init() {}

    init(resources: URL, cache: URL?) throws {
        let files = FileManager.default
        let folder = resources.appendingPathComponent("holidays")
        for file in try files.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)
            where file.pathExtension == "json" {
            guard let year = Int(file.deletingPathExtension().lastPathComponent) else { continue }
            byYear[year] = try Self.parse(Data(contentsOf: file), year: year)
        }
        if let cache, let files = try? files.contentsOfDirectory(at: cache, includingPropertiesForKeys: nil) {
            for file in files where file.pathExtension == "json" {
                guard let year = Int(file.deletingPathExtension().lastPathComponent),
                      let data = try? Data(contentsOf: file),
                      let valid = try? Self.parse(data, year: year) else { continue }
                byYear[year] = valid
            }
        }
    }

    // Some January schedules also include dates from the previous December.
    static func parse(_ data: Data, year: Int) throws -> [Day: Record] {
        let invalid = CocoaError(.fileReadCorruptFile)
        guard data.count < 128 * 1024 else { throw invalid }
        let feed = try JSONDecoder().decode(Feed.self, from: data)
        guard feed.year == year, feed.days.count <= 366 else { throw invalid }
        // holiday-cn also serves an empty placeholder before a schedule is published.
        guard !feed.days.isEmpty else { throw URLError(.fileDoesNotExist) }
        var result: [Day: Record] = [:]
        for row in feed.days {
            guard let date = Day(iso: row.date), date.year == year || (date.year == year - 1 && date.month == 12),
                  result[date] == nil, (1...40).contains(row.name.count),
                  !row.name.contains(where: { $0.isNewline }) else { throw invalid }
            result[date] = row
        }
        // Reject truncated feeds instead of erasing other holiday periods.
        guard result.keys.contains(where: { $0.month == 10 && $0.year == year }),
              result.keys.contains(where: { $0.month <= 2 }) else { throw invalid }
        return result
    }

    private func record(_ day: Day) -> Record? {
        byYear[day.year + 1]?[day] ?? byYear[day.year]?[day]
    }

    func mark(_ info: DayInfo, override: Kind?, includePeriod: Bool = false) -> Mark? {
        let date = info.date
        if let override { return Mark(kind: override, reason: override == .rest ? "自定义休息" : "自定义上班") }
        if let row = record(date) {
            guard row.isOffDay else { return Mark(kind: .work, reason: row.name + "补班") }
            var result = Mark(kind: .rest, reason: row.name + "假期")
            if includePeriod {
                func sameBreak(_ day: Day) -> Bool {
                    guard let other = record(day) else { return false }
                    return other.isOffDay && other.name == row.name
                }
                var start = date, end = date
                while sameBreak(start.adding(days: -1)) { start = start.adding(days: -1) }
                while sameBreak(end.adding(days: 1)) { end = end.adding(days: 1) }
                if start != end {
                    result.period = "\(start.month)月\(start.day)日 – \(end.month)月\(end.day)日 · 共\(start.days(to: end) + 1)天"
                }
            }
            return result
        }
        return info.statutory ? Mark(kind: .rest, reason: "法定假日") : nil
    }

    func breakRange(_ date: Day) -> ClosedRange<Day>? {
        guard record(date)?.isOffDay == true else { return nil }
        var first = date, last = date
        while record(first.adding(days: -1))?.isOffDay == true { first = first.adding(days: -1) }
        while record(last.adding(days: 1))?.isOffDay == true { last = last.adding(days: 1) }
        return first...last
    }

    typealias Loader = (Int) async throws -> Data

    static func failure(_ error:Error) -> String {
        if let issue = error as? URLError {
            switch issue.code {
            case .fileDoesNotExist: return "数据源暂无记录"
            case .timedOut: return "连接超时"
            case .badServerResponse: return "服务响应异常"
            default: return "网络连接失败"
            }
        }
        if let issue = error as? CocoaError, issue.isFileError && issue.code != .fileReadCorruptFile {
            return "无法保存缓存"
        }
        return "数据校验失败"
    }

    static func download(_ year:Int) async throws -> Data {
        let url = URL(string: "https://raw.githubusercontent.com/NateScarlet/holiday-cn/master/\(year).json")!
        let request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 12)
        let response = try await CalendarHTTP.live(request)
        if response.status == 404 { throw URLError(.fileDoesNotExist) }
        guard response.status == 200 else { throw URLError(.badServerResponse) }
        return response.bytes
    }

    mutating func refresh(year: Int, cache: URL, loader: Loader = Self.download) async throws {
        let data = try await loader(year)
        let valid = try Self.parse(data, year: year)
        try FileManager.default.createDirectory(at: cache, withIntermediateDirectories: true)
        try data.write(to: cache.appendingPathComponent("\(year).json"), options: .atomic)
        byYear[year] = valid
    }
}
