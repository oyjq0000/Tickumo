import Foundation

/// A day on the clock's face. Only the conversion from an instant uses a local zone.
/// Day arithmetic is done in UTC so neither DST nor the Mac's time zone moves a date.
struct Day: Hashable, Comparable, Codable, Sendable {
    let year: Int
    let month: Int
    let day: Int

    private static let gregorian: Calendar = {
        var c = Calendar(identifier: .gregorian)
        c.timeZone = TimeZone(secondsFromGMT: 0)!
        return c
    }()
    static let bounds = Day(1901, 1, 1)...Day(2100, 12, 31)
    static let weekdays = ["日", "一", "二", "三", "四", "五", "六"]

    init(_ year: Int, _ month: Int, _ day: Int) {
        self.year = year
        self.month = month
        self.day = day
    }

    init(_ instant: Date, zone: TimeZone) {
        var calendar = Self.gregorian
        calendar.timeZone = zone
        let c = calendar.dateComponents([.year, .month, .day], from: instant)
        self.init(c.year!, c.month!, c.day!)
    }

    init?(iso: String) {
        let parts = iso.split(separator: "-").compactMap { Int($0) }
        guard parts.count == 3, (1900...2101).contains(parts[0]), (1...12).contains(parts[1]),
              (1...31).contains(parts[2]) else { return nil }
        self.init(parts[0], parts[1], parts[2])
        guard self.iso == iso, day <= first.length else { return nil }
    }

    var iso: String { String(format: "%04d-%02d-%02d", year, month, day) }
    var label: String { "\(month)月\(day)日 周\(Self.weekdays[weekday])" }
    var first: Day { Day(year, month, 1) }
    var weekday: Int { Self.gregorian.component(.weekday, from: date) - 1 }
    var weekend: Bool { weekday == 0 || weekday == 6 }
    var length: Int { Self.gregorian.range(of: .day, in: .month, for: date)!.count }
    private var date: Date {
        Self.gregorian.date(from: DateComponents(year: year, month: month, day: day))!
    }

    static func < (a: Day, b: Day) -> Bool { (a.year, a.month, a.day) < (b.year, b.month, b.day) }
    func days(to next: Day) -> Int { Int(next.date.timeIntervalSince(date) / 86400) }
    func adding(days: Int) -> Day {
        Day(date.addingTimeInterval(Double(days) * 86400), zone: Self.gregorian.timeZone)
    }
    func adding(months: Int) -> Day {
        Day(Self.gregorian.date(byAdding: .month, value: months, to: date)!, zone: Self.gregorian.timeZone)
    }
    func grid(mondayFirst: Bool) -> [Day] {
        let start = first.adding(days: -((first.weekday + (mondayFirst ? 6 : 0)) % 7))
        return (0..<42).map { start.adding(days: $0) }
    }
}

struct LunarDay {
    let year: Int
    let month: Int
    let leap: Bool
    let day: Int
    let lastOfYear: Bool

    static let stems = Array("甲乙丙丁戊己庚辛壬癸")
    static let branches = Array("子丑寅卯辰巳午未申酉戌亥")
    static let animals = Array("鼠牛虎兔龙蛇马羊猴鸡狗猪")
    private static let months = ["正","二","三","四","五","六","七","八","九","十","冬","腊"]
    private static let names = [
        "初一","初二","初三","初四","初五","初六","初七","初八","初九","初十",
        "十一","十二","十三","十四","十五","十六","十七","十八","十九","二十",
        "廿一","廿二","廿三","廿四","廿五","廿六","廿七","廿八","廿九","三十"
    ]
    var yearTitle: String {
        let y = year - 4
        return "\(Self.stems[y % 10])\(Self.branches[y % 12])\(Self.animals[y % 12])年"
    }
    var monthTitle: String { (leap ? "闰" : "") + Self.months[month - 1] + "月" }
    var dayTitle: String { Self.names[day - 1] }
    var shortTitle: String { day == 1 ? monthTitle : dayTitle }
    var title: String { "\(yearTitle) \(monthTitle)\(dayTitle)" }
    var festival: String? {
        if lastOfYear { return "除夕" }
        guard !leap else { return nil }
        return [101:"春节",107:"人日",115:"元宵",202:"龙抬头",303:"上巳",505:"端午",
                707:"七夕",715:"中元",815:"中秋",909:"重阳",1208:"腊八",1223:"小年"][month * 100 + day]
    }
}

struct DayInfo {
    let date: Day
    let lunar: LunarDay?
    let term: String?
    let festivals: [String]
    let statutory: Bool
    var caption: String { festivals.first ?? term ?? lunar?.shortTitle ?? "" }
    var notable: Bool { term != nil || !festivals.isEmpty }
}

struct Almanac {
    private struct Year {
        let start: Day
        let leapAfter: Int
        let lengths: [Int]
    }
    private var years: [Int: Year] = [:]
    let tables: AlmanacTables
    private(set) var termDates: [Int:[Day]] = [:]
    private(set) var terms: [Day: String] = [:]
    static let termNames = [
        "小寒","大寒","立春","雨水","惊蛰","春分","清明","谷雨","立夏","小满","芒种","夏至",
        "小暑","大暑","立秋","处暑","白露","秋分","寒露","霜降","立冬","小雪","大雪","冬至"
    ]
    private static let festivals = [
        101:"元旦",214:"情人节",308:"妇女节",312:"植树节",401:"愚人节",501:"劳动节",
        504:"青年节",601:"儿童节",701:"建党节",801:"建军节",910:"教师节",1001:"国庆节",
        1031:"万圣节",1224:"平安夜",1225:"圣诞节"
    ]

    init(resources: URL) throws {
        let invalid = CocoaError(.fileReadCorruptFile)
        func rows(_ file: String) throws -> [[String]] {
            let text = try String(contentsOf: resources.appendingPathComponent(file), encoding: .utf8)
            return text.split(whereSeparator: \.isNewline).map { $0.components(separatedBy: ",") }
        }
        tables = try AlmanacTables(resources: resources)
        var expected = Day(1901, 2, 19)
        for row in try rows("lunar.csv") {
            guard row.count >= 14, let start = Day(iso: row[0]), start == expected,
                  let leap = Int(row[1]), (0...12).contains(leap) else { throw invalid }
            let lengths = row.dropFirst(2).compactMap { Int($0) }
            guard lengths.count == (leap == 0 ? 12 : 13), lengths.count == row.count - 2,
                  lengths.allSatisfy({ $0 == 29 || $0 == 30 }) else { throw invalid }
            years[start.year] = Year(start: start, leapAfter: leap, lengths: lengths)
            expected = start.adding(days: lengths.reduce(0, +))
        }
        guard years.count == 200, expected == Day(2101, 1, 29) else { throw invalid }
        for row in try rows("terms.csv") {
            guard row.count == 2, let year = Int(row[0]), years[year] != nil,
                  row[1].utf8.count == 48 else { throw invalid }
            let digits = Array(row[1].utf8)
            for (i, name) in Self.termNames.enumerated() {
                guard let day = Int(String(decoding: digits[i*2...i*2+1], as: UTF8.self)),
                      (1...28).contains(day) else { throw invalid }
                let date = Day(year, i / 2 + 1, day)
                termDates[year, default: []].append(date)
                terms[date] = name
            }
        }
        guard terms.count == 4800, termDates.count == 200 else { throw invalid }
    }

    func solarDate(lunarYear: Int, month: Int, day: Int) -> Day? {
        guard let year = years[lunarYear], (1...12).contains(month) else { return nil }
        let index = month - 1 + (year.leapAfter > 0 && year.leapAfter < month ? 1 : 0)
        guard (1...year.lengths[index]).contains(day) else { return nil }
        return year.start.adding(days: year.lengths.prefix(index).reduce(0, +) + day - 1)
    }

    func lunar(_ date: Day) -> LunarDay? {
        guard let current = years[date.year],
              let year = date >= current.start ? current : years[date.year - 1] else { return nil }
        var offset = year.start.days(to: date)
        for (index, length) in year.lengths.enumerated() {
            if offset < length {
                let adjusted = year.leapAfter != 0 && index >= year.leapAfter
                return LunarDay(year: year.start.year, month: adjusted ? index : index + 1,
                                leap: adjusted && index == year.leapAfter, day: offset + 1,
                                lastOfYear: index == year.lengths.count - 1 && offset == length - 1)
            }
            offset -= length
        }
        return nil
    }

    private func solarFestival(_ date: Day) -> String? {
        if let name = Self.festivals[date.month * 100 + date.day] { return name }
        switch (date.month, date.weekday, (date.day - 1) / 7) {
        case (5, 0, 1): return "母亲节"
        case (6, 0, 2): return "父亲节"
        case (11, 4, 3): return "感恩节"
        default: return date.month == 4 && terms[date.adding(days: 1)] == "清明" ? "寒食" : nil
        }
    }

    func info(_ date: Day) -> DayInfo {
        let lunar = lunar(date)
        let holiday = lunar?.festival
        let solar = solarFestival(date)
        let term = terms[date]
        let newYear = holiday == "除夕" || holiday == "春节"
        let names = (newYear ? [holiday, solar] : [solar, holiday]).compactMap { $0 }
        let spring = lunar.map { !$0.leap && $0.month == 1 && $0.day <= 3 } ?? false
        let statutory = date.year >= 2025 && (spring || holiday == "除夕" || holiday == "端午"
            || holiday == "中秋" || term == "清明" || (date.month == 1 && date.day == 1)
            || (date.month == 5 && date.day <= 2) || (date.month == 10 && date.day <= 3))
        return DayInfo(date: date, lunar: lunar, term: term, festivals: names, statutory: statutory)
    }
}
