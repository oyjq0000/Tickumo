import Foundation

struct ClockOptions: Equatable, Codable {
    enum Theme: String, Codable, CaseIterable {
        case system = "跟随系统", light = "浅色", dark = "深色"
    }
    static let beijing = "Asia/Shanghai"
    static let local = "local"
    static let cities = [
        (local, "跟随系统"), (beijing, "北京"), ("Asia/Hong_Kong", "香港"),
        ("Asia/Taipei", "台北"), ("Asia/Tokyo", "东京"), ("Asia/Seoul", "首尔"),
        ("Asia/Singapore", "新加坡"), ("Asia/Bangkok", "曼谷"), ("Asia/Kolkata", "新德里"),
        ("Asia/Dubai", "迪拜"), ("Europe/London", "伦敦"), ("Europe/Paris", "巴黎"),
        ("Europe/Berlin", "柏林"), ("Europe/Moscow", "莫斯科"), ("Europe/Samara", "萨马拉"), ("America/New_York", "纽约"),
        ("America/Toronto", "多伦多"), ("America/Chicago", "芝加哥"), ("America/Denver", "丹佛"),
        ("America/Los_Angeles", "洛杉矶"), ("America/Vancouver", "温哥华"),
        ("America/Sao_Paulo", "圣保罗"), ("Australia/Sydney", "悉尼"),
        ("Pacific/Auckland", "奥克兰"), ("Pacific/Honolulu", "檀香山"), ("UTC", "UTC")
    ]
    var primary = Self.beijing
    var secondary = ""
    var menu = MenuOptions()
    var mondayFirst = true
    var theme = Theme.system
    enum Accent: String, Codable, CaseIterable {
        case violet = "紫藤", blue = "海蓝", green = "松绿", rose = "玫红", amber = "琥珀"
    }
    enum CalendarType: String, Codable, CaseIterable {
        case compact = "小", regular = "标准", large = "大"
    }
    var accent = Accent.violet
    var calendarType = CalendarType.regular
    var weekNumbers = false
    var wheelByMonth = true
    enum AgendaTip: Int, Codable, CaseIterable {
        case off, time, title
        var name: String {
            switch self {
            case .off: return "关闭"
            case .time: return "仅时间"
            case .title: return "时间和标题"
            }
        }
    }
    var agendaTip = AgendaTip.time

    init() {}

    // The first two previews stored date and weekday directly on ClockOptions.
    private enum LegacyKeys: String, CodingKey { case showDate, showWeekday }

    init(from decoder: Decoder) throws {
        let data = try decoder.container(keyedBy: CodingKeys.self)
        primary = try data.decodeIfPresent(String.self, forKey: .primary) ?? Self.beijing
        secondary = try data.decodeIfPresent(String.self, forKey: .secondary) ?? ""
        mondayFirst = try data.decodeIfPresent(Bool.self, forKey: .mondayFirst) ?? true
        weekNumbers = try data.decodeIfPresent(Bool.self, forKey: .weekNumbers) ?? false
        wheelByMonth = try data.decodeIfPresent(Bool.self, forKey: .wheelByMonth) ?? true
        agendaTip = try data.decodeIfPresent(AgendaTip.self, forKey: .agendaTip) ?? .time
        theme = (try? data.decode(Theme.self, forKey: .theme)) ?? .system
        accent = (try? data.decode(Accent.self, forKey: .accent)) ?? .violet
        calendarType = (try? data.decode(CalendarType.self, forKey: .calendarType)) ?? .regular
        if data.contains(.menu) {
            menu = (try? data.decode(MenuOptions.self, forKey: .menu)) ?? MenuOptions()
        } else {
            let old = try decoder.container(keyedBy: LegacyKeys.self)
            let date = try old.decodeIfPresent(Bool.self, forKey: .showDate) ?? true
            let weekday = try old.decodeIfPresent(Bool.self, forKey: .showWeekday) ?? true
            if !date || !weekday || !secondary.isEmpty {
                menu.mode = .custom
                menu.date = date
                menu.weekday = weekday
                menu.city = !secondary.isEmpty
                menu.second = !secondary.isEmpty
            }
        }
    }

    static func zone(_ id: String) -> TimeZone {
        if id == local { return .autoupdatingCurrent }
        return TimeZone(identifier: id) ?? TimeZone(identifier: beijing)!
    }
    static func name(_ id: String) -> String {
        if id == local { return "本地" }
        return cities.first { $0.0 == id }?.1 ?? id
    }
    func reading(at instant: Date, localZone: TimeZone = .autoupdatingCurrent) -> ClockReading {
        ClockReading(instant: instant, options: self, localZone: localZone)
    }
}

struct ClockReading: Equatable {
    struct City: Equatable {
        let day: Day
        let title: String
        let time: String
        let minute: Int

        init(_ id: String, at instant: Date, localZone: TimeZone) {
            let zone = id == ClockOptions.local ? localZone : ClockOptions.zone(id)
            day = Day(instant, zone: zone)
            title = ClockOptions.name(id)
            var c = Calendar(identifier: .gregorian)
            c.timeZone = zone
            let hm = c.dateComponents([.hour, .minute], from: instant)
            minute = hm.hour! * 60 + hm.minute!
            time = String(format: "%02d:%02d", hm.hour!, hm.minute!)
        }
    }

    let main: City
    let second: City?
    let local: City

    init(instant: Date, options: ClockOptions, localZone: TimeZone) {
        main = City(options.primary, at: instant, localZone: localZone)
        second = options.secondary.isEmpty || options.secondary == options.primary
            ? nil : City(options.secondary, at: instant, localZone: localZone)
        local = City(ClockOptions.local, at: instant, localZone: localZone)
    }
}

struct MenuOptions: Codable, Equatable {
    enum Mode: String, CaseIterable, Codable {
        case smart, minimal, dayIcon, date, lunar, time, standard, large, traditional, solarLunar, full, custom, format

        var label: String {
            switch self {
            case .smart: return "智能显示"
            case .minimal: return "仅刻豆图标"
            case .dayIcon: return "动态日期图标"
            case .date: return "中文日期"
            case .lunar: return "农历日期"
            case .time: return "简洁 · 仅时间"
            case .full: return "日期和时间"
            case .standard: return "时间与星期"
            case .large: return "大字时间"
            case .traditional: return "中式农历"
            case .solarLunar: return "公农历双行"
            case .custom: return "自由组合"
            case .format: return "自定义格式"
            }
        }
        var iconOnly: Bool { self == .minimal || self == .dayIcon }
        var canShowSeconds: Bool { [.time, .standard, .large, .full, .custom].contains(self) }
        var supportsSecond: Bool { self == .smart || self == .time || self == .full || self == .custom }
    }

    enum Icon: String, Codable { case bean, calendar, hidden }

    var mode = Mode.smart
    var icon = Icon.bean
    var monochrome = false
    var second = false
    var stacked = false
    var city = true
    var date = true
    var weekday = true
    var lunar = false
    var special = false
    var time = true
    var seconds: Bool?
    var format: MenuFormat?
}

/// The menu always follows the live primary day, even while browsing another month.
struct MenuContent: Equatable {
    private let pattern: String
    let large: Bool
    var showsSeconds: Bool { pattern.contains(MenuFormat.secondMarker) }
    var title: String { title(at: Date()) }

    func title(at date: Date) -> String {
        guard showsSeconds else { return pattern }
        let seconds = Int(floor(date.timeIntervalSince1970))
        return pattern.replacingOccurrences(of: MenuFormat.secondMarker, with: String(format: "%02d", (seconds % 60 + 60) % 60))
    }

    let icon: MenuOptions.Icon
    let day: Int
    let monochrome: Bool
    let details: String

    init(clock: ClockReading, options: ClockOptions, info: DayInfo, mark: HolidaySchedule.Mark?,
         hints: [String] = [], badge: String? = nil) {
        let prefs = options.menu
        let main = clock.main
        let date = main.day
        let local = clock.local
        day = date.day
        monochrome = prefs.monochrome
        let coincides = date == local.day && main.time == local.time
        let other = prefs.mode.supportsSecond && prefs.second ? clock.second : nil
        let lunar = info.lunar.map { $0.monthTitle + $0.dayTitle } ?? ""
        let displayMark = badge ?? mark?.kind.rawValue
        let special = info.festivals + [info.term, displayMark].compactMap { $0 }
        let monthDay = "\(date.month)月\(date.day)日"
        let weekday = "周" + Day.weekdays[date.weekday]

        func compactDate(_ day: Day, relativeTo base: Day) -> String {
            if day == base { return "" }
            return day.first == base.first ? "\(day.day)日" : "\(day.month)月\(day.day)日"
        }
        func joined(_ parts: [String]) -> String { parts.filter { !$0.isEmpty }.joined(separator: " ") }

        let suffix = prefs.mode.canShowSeconds && prefs.seconds == true ? ":" + MenuFormat.secondMarker : ""
        let timeText = main.time + suffix
        large = prefs.mode == .large
        var symbol = prefs.icon
        var leading = ""
        var trailing = ""
        switch prefs.mode {
        case .smart:
            if !coincides || other != nil {
                // When two cities span midnight, name both days even if one matches the Mac.
                let reference = other.map { $0.day != date ? $0.day : local.day } ?? local.day
                let hasDay = symbol == .calendar && date.first == reference.first
                leading = joined([main.title, hasDay ? "" : compactDate(date, relativeTo: reference), main.time])
            }
        case .minimal: symbol = .bean
        case .dayIcon: symbol = .calendar
        case .date: leading = date.label
        case .lunar: leading = lunar
        case .time: leading = joined([other == nil ? "" : main.title, timeText])
        case .standard: leading = joined([timeText, weekday])
        case .large: leading = timeText
        case .traditional: leading = MenuFormat(top: "{干支年} {农历}", bottom: "").render(main, info: info, badge: "")
        case .solarLunar: leading = [date.label, lunar].filter { !$0.isEmpty }.joined(separator: "\n")
        case .format: leading = (prefs.format ?? MenuFormat()).render(main, info: info, badge: displayMark ?? "")
        case .full:
            leading = date.label
            trailing = joined([other == nil ? "" : main.title, timeText])
        case .custom:
            leading = joined([prefs.date ? monthDay : "", prefs.weekday ? weekday : "",
                              prefs.lunar ? lunar : "", prefs.special ? joined(special) : ""])
            trailing = joined([prefs.city || (other != nil && prefs.time) ? main.title : "",
                               prefs.time ? timeText : ""])
        }
        if let other {
            let time = joined([other.title, compactDate(other.day, relativeTo: date), other.time + suffix])
            let first = joined([leading, trailing])
            pattern = first.isEmpty ? time : first + (prefs.stacked ? "\n" : " · ") + time
        } else {
            pattern = prefs.stacked && !leading.isEmpty && !trailing.isEmpty
                ? leading + "\n" + trailing : joined([leading, trailing])
        }
        // Even an empty custom selection must leave a clickable entry.
        icon = pattern.isEmpty && symbol == .hidden ? .bean : symbol

        var cities = [main]
        if let second = clock.second { cities.append(second) }
        if !coincides && !cities.contains(where: { $0.day == local.day && $0.time == local.time }) {
            cities.append(local)
        }
        var lines = cities.map { "\($0.title)  \($0.day.year)年\($0.day.label)  \($0.time)" }
        let almanac = joined([info.lunar?.title ?? "", joined(info.festivals), info.term ?? "", mark?.reason ?? ""])
        if !almanac.isEmpty { lines.append(almanac) }
        lines.append(contentsOf: hints)
        details = lines.joined(separator: "\n")
    }
}
