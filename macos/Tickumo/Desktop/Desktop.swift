import Foundation

enum CardKind: String, Codable, CaseIterable, Identifiable {
    case today, countdown, month
    var id: String { rawValue }
    var title: String {
        switch self {
        case .today: return "今日小卡"
        case .countdown: return "倒数日"
        case .month: return "常驻月历"
        }
    }
    var symbol: String {
        switch self {
        case .today: return "sun.max.fill"
        case .countdown: return "hourglass"
        case .month: return "calendar"
        }
    }
}

enum CardPeriod: Int, Codable, CaseIterable {
    case month = 0, three = 3, week = 7

    var title: String {
        switch self {
        case .month: return "月"
        case .three: return "三日"
        case .week: return "周"
        }
    }

    func days(from anchor: Day, mondayFirst: Bool) -> [Day] {
        if self == .month {
            let grid = anchor.grid(mondayFirst: mondayFirst)
            let start = grid[0].days(to: anchor.first)
            return Array(grid.prefix(((start + anchor.length + 6) / 7) * 7))
        }
        return (0..<rawValue).map { anchor.adding(days: $0) }
    }

    func initial(_ day: Day, mondayFirst: Bool) -> Day {
        switch self {
        case .month: return day.first
        case .three: return day
        case .week: return day.adding(days: -((day.weekday + (mondayFirst ? 6 : 0)) % 7))
        }
    }

    func advance(_ start: Day, by direction: Int, singleDay: Bool) -> Day? {
        let next = self == .month ? start.adding(months: direction)
            : start.adding(days: direction * (singleDay ? 1 : rawValue))
        let end = next.adding(days: max(0, rawValue - 1))
        return end < Day.bounds.lowerBound || next > Day.bounds.upperBound ? nil : next
    }
}

struct CardInteraction: Codable, Equatable {
    var onTop = false
    var passThrough = false
    var autoHide = false
    var opacity = 1.0
}

struct CardStyle: Codable, Equatable {
    var enabled = false
    var size = 100
    var typeSize = 100
    var radius = 18.0
    var independent = false
    var interaction = CardInteraction()
    var manual: CGSize?
}

struct DesktopOptions: Codable, Equatable {
    var today = CardStyle()
    var countdown = CardStyle()
    var month = CardStyle()
    var common = CardInteraction()
    var expanded = false
    var important = false
    // Keep the legacy shared value conservative if a backup is opened by an older build.
    private var titles = false
    private var savedTodayTitles: Bool?
    private var savedMonthTitles: Bool?
    var todayTitles: Bool {
        get { savedTodayTitles ?? titles }
        set { setTitles(today: newValue, month: monthTitles) }
    }
    var monthTitles: Bool {
        get { savedMonthTitles ?? titles }
        set { setTitles(today: todayTitles, month: newValue) }
    }

    private mutating func setTitles(today: Bool, month: Bool) {
        titles = today && month
        savedTodayTitles = today == titles ? nil : today
        savedMonthTitles = month == titles ? nil : month
    }
    var period = CardPeriod.month
    var target = "festival"
    var previous = ""
    var peekKey = "K"
    var quickKey = ""
    // An upgraded profile may already use C for quick entry or a desktop preview.
    private var savedCalendarKey: String?
    var calendarKey: String {
        get { savedCalendarKey ?? ([peekKey,quickKey].contains("C") ? "" : "C") }
        set { savedCalendarKey = newValue }
    }
    var column = CardKind.allCases

    subscript(kind: CardKind) -> CardStyle {
        get {
            switch kind {
            case .today: return today
            case .countdown: return countdown
            case .month: return month
            }
        }
        set {
            switch kind {
            case .today: today = newValue
            case .countdown: countdown = newValue
            case .month: month = newValue
            }
        }
    }

    var enabled: [CardKind] { CardKind.allCases.filter { self[$0].enabled } }

    func interaction(_ kind: CardKind) -> CardInteraction {
        self[kind].independent ? self[kind].interaction : common
    }

    func minimum(_ kind: CardKind) -> CGSize {
        let height: CGFloat
        switch kind {
        case .today: height = expanded ? 212 : 161
        case .countdown: height = important ? 184 : 128
        case .month: height = period == .week ? 320 : period == .three ? 255 : 275
        }
        let factor = max(1, CGFloat(self[kind].typeSize) / 100)
        return CGSize(width: ceil((kind == .month ? 302 : 272) * factor), height: ceil(height * factor))
    }

    func size(_ kind: CardKind) -> CGSize {
        let minSize = minimum(kind)
        let style = self[kind]
        let scale = CGFloat(style.size) / 100
        let height: CGFloat
        switch kind {
        case .today: height = expanded ? 225 : 168
        case .countdown: height = important ? 194 : 140
        case .month: height = period == .week ? 366 : period == .three ? 288 : 342
        }
        let proposed = style.manual ?? CGSize(width: 348 * scale, height: height * scale)
        return CGSize(width: max(minSize.width, round(proposed.width)),
                      height: max(minSize.height, round(proposed.height)))
    }

    mutating func choose(_ id: String) {
        if id != target { previous = target; target = id }
        important = false
        countdown.enabled = true
    }

    mutating func followEdit(_ old: AgendaEntry, changes: [AgendaEntry]) {
        let replacement = changes.count == 1 ? changes[0].id : nil
        if previous == old.id { previous = replacement ?? "" }
        if target == old.id {
            target = replacement ?? (previous.isEmpty ? "festival" : previous)
            if replacement == nil { previous = "" }
        }
    }
}

struct CountdownTarget: Equatable, Identifiable {
    let id: String
    let title: String
    let day: Day

    func distance(from today: Day) -> String {
        let delta = today.days(to: day)
        if delta == 0 { return "就在今天" }
        return delta > 0 ? "还有 \(delta) 天" : "已过 \(-delta) 天"
    }
}

extension AgendaCalendar {
    func nextFestival(from today: Day) -> CountdownTarget? {
        // Same set as CalendarData.NextFestival on Windows, in the primary civil calendar.
        for offset in 0...125 {
            let day = today.adding(days: offset)
            guard Day.bounds.contains(day) else { break }
            let info = almanac.info(day)
            let names = info.festivals + [info.term].compactMap { $0 }
            if let name = names.first(where: { ["元旦","春节","元宵","清明","劳动节","端午","中秋","重阳","国庆节"].contains($0) }) {
                let suffix = name == "春节" ? info.lunar.map { " · " + String($0.yearTitle.suffix(2)) } ?? "" : ""
                return CountdownTarget(id: "festival", title: name + suffix, day: day)
            }
        }
        return nil
    }

    func target(for entry: AgendaEntry, from today: Day) -> CountdownTarget? {
        let day: Day
        switch entry.rule {
        case .solar, .lunar:
            guard let next = anniversaries(entry, from: today).first else { return nil }
            day = next
        case .once, .countdown: day = entry.start
        case .daily, .weekly, .workday:
            var next = max(today, entry.start)
            while next <= Day.bounds.upperBound && !occurs(entry, on: next) { next = next.adding(days: 1) }
            guard Day.bounds.contains(next) else { return nil }
            day = next
        }
        return CountdownTarget(id: entry.id, title: entry.title, day: day)
    }

    func resolve(_ id: String, entries: [AgendaEntry], today: Day) -> CountdownTarget? {
        if id == "festival" { return nextFestival(from: today) }
        let entry = id == "next"
            ? entries.filter { $0.rule == .countdown && $0.start >= today }.min { $0.start < $1.start }
            : entries.first { $0.id == id }
        return entry.flatMap { target(for: $0, from: today) }
    }

    func important(_ pinned: CountdownTarget?, entries: [AgendaEntry], today: Day) -> [CountdownTarget] {
        var rows = entries.filter { $0.rule == .countdown || $0.rule.annual }
            .compactMap { target(for: $0, from: today) }.filter { $0.day >= today }
        var ids = Set(rows.map(\.id))
        if let pinned, pinned.day >= today && ids.insert(pinned.id).inserted { rows.append(pinned) }
        return Array(rows.sorted { ($0.day, $0.title) < ($1.day, $1.title) }.prefix(3))
    }
}

extension ClockModel {
    var desktopStart: Day {
        desktopAnchor ?? widgets.period.initial(today, mondayFirst: options.mondayFirst)
    }
    var desktopDays: [Day] { widgets.period.days(from: desktopStart, mondayFirst: options.mondayFirst) }

    func turnDesktop(_ direction: Int, singleDay: Bool = false) {
        guard let next = widgets.period.advance(desktopStart, by: direction, singleDay: singleDay) else { return }
        desktopAnchor = next == widgets.period.initial(today, mondayFirst: options.mondayFirst) ? nil : next
    }

    var desktopMilestone: CountdownTarget? {
        let calendar = agendaCalendar
        if widgets.countdown.enabled && widgets.target == "festival" {
            for offset in 0...18 {
                let day = today.adding(days: offset)
                if let term = calendar.almanac.terms[day] {
                    return CountdownTarget(id: "term", title: term, day: day)
                }
            }
        }
        return calendar.nextFestival(from: today)
    }

    var desktopCountdown: CountdownTarget? {
        agendaCalendar.resolve(widgets.target, entries: agenda.entries, today: today)
    }
    func toggleCountdown(_ entry: AgendaEntry) {
        var prefs = widgets
        if prefs.target == entry.id {
            prefs.choose(prefs.previous.isEmpty ? "festival" : prefs.previous)
        } else {
            prefs.choose(entry.id)
        }
        widgets = prefs
    }

    var desktopTimeline: AgendaTimeline {
        let tomorrow = rows(on: today.adding(days: 1)).filter {
            guard let minute = $0.minute else { return false }
            return widgets.expanded || minute < 720
        }
        return agendaTimeline(in: rows(on: today) + tomorrow)
    }

    var coming: [AgendaRow] { desktopTimeline.upcoming }

    func desktopLabel(_ item: AgendaRow, on card: CardKind) -> String {
        let reveal = card == .today ? widgets.todayTitles : widgets.monthTitles
        return reveal ? item.title : (item.minute == nil ? "全天安排" : "定时日程")
    }

    func desktopPreview(_ date: Day, items: [AgendaRow]? = nil) -> String {
        let labels = (items ?? rows(on: date)).prefix(3).map { row in
            (row.minute.map(Day.clock) ?? "全天") + (widgets.monthTitles ? "  " + row.title : "")
        }
        return ([date.label] + labels).joined(separator: "\n")
    }
}

/// Remember the distance from the visible screen's upper left, not global screen coordinates.
struct CardPlacement: Codable, Equatable {
    let screen: String
    let offset: CGPoint

    init(frame: CGRect, screen: String, area: CGRect) {
        self.screen = screen
        offset = CGPoint(x: frame.minX - area.minX, y: area.maxY - frame.maxY)
    }

    func rect(size: CGSize, in area: CGRect) -> CGRect {
        Self.fit(CGRect(x: area.minX + offset.x, y: area.maxY - offset.y - size.height,
                        width: size.width, height: size.height), in: area)
    }

    static func fit(_ frame: CGRect, in area: CGRect) -> CGRect {
        let w = min(frame.width, area.width), h = min(frame.height, area.height)
        let x = max(area.minX, min(frame.minX, area.maxX - w))
        let y = max(area.minY, min(frame.minY, area.maxY - h))
        return CGRect(x: x, y: y, width: w, height: h)
    }
}

enum CardAction {
    case agenda(Day, String?)
    case create(Day)
    case settings
}
