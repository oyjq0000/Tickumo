import EventKit

struct AgendaRow: Identifiable {
    let id: String
    let title: String
    let day: Day
    let minute: Int?
    let note: String
    private(set) var externalColor: Int?
    let local: AgendaEntry?
    private(set) var startInstant: Date?

    init(_ entry: AgendaEntry, on day: Day, zone: TimeZone? = nil) {
        local = entry
        id = day.iso + "|" + entry.line
        title = entry.title
        self.day = day
        let continuation = entry.end != nil && day > entry.start
        // Project occurrences just like ReminderPlan. Keep the original wall time
        // on the editable entry, and reuse the resolved start for countdowns.
        var projected = continuation ? nil : entry.minute
        if let scheduled = projected, let zone {
            if let start = day.instant(scheduled, in: zone, strict: true) {
                startInstant = start
            } else if let adjusted = day.instant(scheduled, in: zone) {
                startInstant = adjusted
                projected = Day.minute(adjusted, in: zone)
            }
        }
        minute = projected
        note = continuation ? "跨天 · 续" : entry.end != nil ? "至 " + entry.end!.iso :
            entry.rule == .once ? "" : entry.rule.rawValue
    }

    init(id: String, title: String, day: Day, minute: Int?, source: String, externalColor: Int? = nil, startInstant: Date? = nil) {
        self.id = id
        self.title = title
        self.day = day
        self.minute = minute
        self.externalColor = externalColor
        self.startInstant = startInstant
        note = (externalColor == nil ? " " : "只读 · ") + source
        local = nil
    }
}

struct SystemEvent {
    let id: String
    let title: String
    let calendar: String
    let start: Date
    let end: Date
    let allDay: Bool
    let home: TimeZone

    func rows(in range: ClosedRange<Day>, zone: TimeZone) -> [AgendaRow] {
        let displayZone = allDay ? home : zone
        let first = Day(start, zone: displayZone)
        // EventKit uses an exclusive end, including all-day events that finish at midnight.
        let last = Day(max(start, end.addingTimeInterval(-0.001)), zone: displayZone)
        var date = max(first, range.lowerBound)
        var rows = [AgendaRow]()
        while date <= min(last, range.upperBound) {
            let time = allDay || date > first ? nil : Day.minute(start, in: zone)
            rows.append(AgendaRow(id: id + date.iso, title: title, day: date, minute: time, source: calendar, startInstant: time == nil ? nil : start))
            date = date.adding(days: 1)
        }
        return rows
    }
}

/// EventKit objects stay on this actor. Only display rows are returned to the main actor.
actor SystemCalendar {
    private lazy var store = EKEventStore()

    static var authorized: Bool {
        let state = EKEventStore.authorizationStatus(for: .event)
        if #available(macOS 14, *) { return state == .fullAccess }
        return state == .authorized
    }

    func request() async throws -> Bool {
        if #available(macOS 14, *) { return try await store.requestFullAccessToEvents() }
        return try await store.requestAccess(to: .event)
    }

    func read(ranges: [ClosedRange<Day>], zone: TimeZone) -> [Day: [AgendaRow]] {
        guard Self.authorized else { return [:] }
        var known = Set<String>()
        var days = [Day: [AgendaRow]]()
        for range in ranges {
            guard !Task.isCancelled,
                  let from = range.lowerBound.adding(days: -2).instant(0, in: zone),
                  let to = range.upperBound.adding(days: 3).instant(0, in: zone) else { continue }
            let predicate = store.predicateForEvents(withStart: from, end: to, calendars: nil)
            for event in store.events(matching: predicate) where event.status != .canceled {
                guard let start = event.startDate, let end = event.endDate else { continue }
                let eventID = event.eventIdentifier ?? event.calendarItemIdentifier
                let projected = SystemEvent(id: "apple.\(eventID).\(start.timeIntervalSince1970).",
                    title: event.title ?? "未命名事件", calendar: event.calendar.title,
                    start: start, end: end, allDay: event.isAllDay, home: event.timeZone ?? .current)
                for row in projected.rows(in: range, zone: zone) where known.insert(row.id).inserted {
                    days[row.day, default: []].append(row)
                }
            }
        }
        return days
    }
}
