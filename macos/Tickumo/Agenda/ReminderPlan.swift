import Foundation

struct AgendaCalendar {
    let almanac: Almanac
    let holidays: HolidaySchedule
    let overrides: [String: HolidaySchedule.Kind]
    let zone: TimeZone

    func working(_ day: Day) -> Bool {
        if let mark = holidays.mark(almanac.info(day), override: overrides[day.iso]) {
            return mark.kind == .work
        }
        return !day.weekend
    }

    func occurs(_ item: AgendaEntry, on day: Day) -> Bool {
        item.occurs(on: day, lunar: item.rule == .lunar ? almanac.lunar(day) : nil,
                    working: item.rule == .workday && working(day))
    }

    /// Use the first actual workday both for quick-entry conflict checks and for opening the saved entry.
    func firstDate(_ entry: AgendaEntry, today: Day) -> Day? {
        if entry.rule.annual { return anniversaries(entry, from: today).first }
        guard entry.rule == .workday else { return entry.start }
        var day = entry.start
        while day <= Day.bounds.upperBound {
            if working(day) { return day }
            day = day.adding(days: 1)
        }
        return nil
    }

    func anniversaries(_ item: AgendaEntry, from today: Day) -> [Day] {
        guard today.year <= 2100 else { return [] }
        var dates = [Day]()
        for year in (today.year - 1)...2100 {
            let date: Day
            if item.rule == .solar {
                guard item.annualDay <= Day(year,item.annualMonth,1).length else { continue }
                date = Day(year,item.annualMonth,item.annualDay)
            } else {
                guard let solar = almanac.solarDate(lunarYear: year, month: item.annualMonth, day: item.annualDay)
                    else { continue }
                date = solar
            }
            if date >= today && Day.bounds.contains(date) { dates.append(date) }
            if dates.count == 2 { break }
        }
        return dates
    }
}

struct ReminderOptions: Codable, Equatable {
    var enabled = true
    var lead = 0
    var morning = 540
    var repeatSpans: Bool?
    static let leads = [0, 1, 3, 5, 10, 15, 30, 60]
}

struct PlannedNotice: Equatable {
    static let prefix = "tickumo."
    let key: String
    let day: Day
    let due: Date
    let title: String
    let detail: String
    let advance: Bool
    // Preserve legacy IDs for the normal wall minute, including the first hour of a fold.
    var occurrence: Date?
    var id: String {
        let suffix = occurrence.map { "." + String(Int($0.timeIntervalSince1970)) } ?? ""
        return Self.prefix + key + "." + day.iso + (advance ? ".early" : ".start") + suffix
    }

    func delayed(at now: Date) -> PlannedNotice {
        PlannedNotice(key: key, day: day, due: now.addingTimeInterval(300),
                      title: title, detail: "稍后提醒 · " + day.label, advance: advance, occurrence: occurrence)
    }
}

struct ReminderPlan {
    static let limit = 60
    let calendar: AgendaCalendar
    var options: ReminderOptions
    var starts: [String:Set<Date>] = [:]

    func instants(_ item:AgendaEntry, day:Day, fallback:Date) -> [Date] {
        guard let minute = item.minute, let remote = starts[item.line] else { return [fallback] }
        let zone = calendar.zone
        var result = Set<Date>()
        for stamp in remote {
            let original = Day(stamp,zone:zone)
            guard Day.minute(stamp,in:zone) == minute else { continue }
            if original == day { result.insert(stamp) }
            else if item.rule.annual && original.month == day.month && original.day == day.day {
                result.insert(fallback.addingTimeInterval(stamp.timeIntervalSince1970 - floor(stamp.timeIntervalSince1970 / 60) * 60))
            }
        }
        return result.isEmpty ? [fallback] : result.sorted()
    }

    func valid(_ notice:PlannedNotice, for item:AgendaEntry) -> Bool {
        guard calendar.occurs(item,on:notice.day) else { return false }
        if item.end != nil && notice.day != item.start && (options.repeatSpans != true || notice.advance) { return false }
        if notice.advance { return true }
        guard let fallback = notice.day.instant(item.minute ?? options.morning,in:calendar.zone) else { return false }
        return instants(item,day:notice.day,fallback:fallback).contains(notice.occurrence ?? fallback)
    }

    func notices(_ entries: [AgendaEntry], after now: Date, fresh: Set<String> = [],
                 pending: Set<String> = []) -> [PlannedNotice] {
        guard options.enabled else { return [] }
        let today = Day(now, zone: calendar.zone)
        var result = [PlannedNotice]()
        var workdays = [Day: Bool]()
        var horizon: Day?
        for item in entries {
            // Once the queue is full, later occurrences cannot displace its last alert.
            // Leave room for both advance days and minute leads crossing midnight.
            let lastDay = horizon?.adding(days:max(1,item.advance)) ?? Day.bounds.upperBound
            var dates = [Day]()
            switch item.rule {
            case .solar, .lunar:
                dates = calendar.anniversaries(item, from: today)
            case .once, .countdown:
                if options.repeatSpans == true, let last = item.end {
                    var day = max(today,item.start)
                    while day <= min(last,lastDay) && dates.count <= Self.limit {
                        dates.append(day)
                        day = day.adding(days:1)
                    }
                } else if item.start >= today && item.start <= lastDay { dates = [item.start] }
            case .daily, .weekly, .workday:
                var day = max(item.start, today)
                if item.rule == .weekly { day = day.adding(days: (item.start.weekday - day.weekday + 7) % 7) }
                // Include enough occurrences for both normal and advance reminders.
                while dates.count < Self.limit + 2 + item.advance && day <= lastDay && Day.bounds.contains(day) {
                    if item.rule == .workday && workdays[day] == nil { workdays[day] = calendar.working(day) }
                    if item.rule != .workday || workdays[day] == true { dates.append(day) }
                    day = day.adding(days: item.rule == .weekly ? 7 : 1)
                }
            }
            guard !dates.isEmpty else { continue }
            let key = item.id
            for day in dates where day <= lastDay {
                guard let fallback = day.instant(item.minute ?? options.morning, in:calendar.zone) else { continue }
                for start in instants(item,day:day,fallback:fallback) {
                    let lead = item.minute == nil ? 0 : item.lead ?? options.lead
                    let due = start.addingTimeInterval(-60 * Double(lead))
                    let exact = start == fallback ? nil : start
                    var label = item.minute == nil ? "全天" : Day.clock(Day.minute(start, in: calendar.zone))
                    if let exact {
                        let seconds = CalendarWire.stamp(exact,zone:calendar.zone).suffix(2)
                        if seconds != "00" { label += ":" + seconds }
                    }
                    func notice(_ when: Date, _ minutes: Int) -> PlannedNotice {
                        let detail = day.label + " " + label + (minutes > 0 ? " · 提前 \(minutes) 分钟" : "")
                        return PlannedNotice(key:key, day:day, due:when, title:item.title,
                                             detail:detail, advance:false, occurrence:exact)
                    }
                    let scheduled = notice(due,lead)
                    if due > now { result.append(scheduled) }
                    else if start > now && (fresh.contains(key) || pending.contains(scheduled.id)) {
                        result.append(notice(start,0))
                    }
                }
                if item.advance > 0, item.end == nil || day == item.start,
                   let due = day.adding(days: -item.advance).instant(options.morning, in: calendar.zone), due > now {
                    result.append(PlannedNotice(key: key, day: day, due: due,
                                                title: item.title, detail: "\(item.advance) 天后 · " + day.label, advance: true))
                }
            }
            if result.count > Self.limit * 4 {
                result = earliest(result)
                horizon = result.last.map { Day($0.due,zone:calendar.zone) }
            }
        }
        return earliest(result)
    }

    private func earliest(_ rows: [PlannedNotice]) -> [PlannedNotice] {
        Array(rows.sorted { $0.due == $1.due ? $0.id < $1.id : $0.due < $1.due }.prefix(Self.limit))
    }
}
