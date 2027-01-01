import Foundation

struct NextAgenda {
    let row: AgendaRow
    var count: Int
    let minutes: Int

    var compactRemaining: String { remaining(compact: true) }

    func remaining(compact: Bool = false) -> String {
        if minutes == 0 { return "现在开始" }
        let space = compact ? "" : " "
        let hours = minutes / 60, rest = minutes % 60
        if hours == 0 { return "\(rest)\(space)分钟后" }
        let prefix = "\(hours)\(space)小时"
        if rest == 0 { return prefix + "后" }
        return prefix + space + "\(rest)" + (compact ? "分后" : " 分钟后")
    }
}

/// A repeated wall minute can represent two instants but only one editable row.
/// Keep that row until its last occurrence, ordered by the first remaining one.
struct AgendaTimeline {
    let next: NextAgenda?
    let upcoming: [AgendaRow]
    let pastIDs: Set<String>

    init(rows: [AgendaRow], today: Day, instant: Date, plan: ReminderPlan) {
        let zone = plan.calendar.zone
        let now = Int(floor(instant.timeIntervalSince1970 / 60))
        var past = Set<String>()
        var pending = [(row: AgendaRow, minutes: Int)]()
        var closest: NextAgenda?
        for row in rows {
            guard let minute = row.minute,
                  let time = row.startInstant ?? row.day.instant(minute, in: zone, strict: true) else { continue }
            let starts = row.local.map { plan.instants($0, day: row.day, fallback: time) } ?? [time]
            var pendingRow = false
            for start in starts {
                let minutes = Int(floor(start.timeIntervalSince1970 / 60)) - now
                guard minutes >= 0 else { continue }
                // instants() returns sorted dates. Multiple starts in the same minute
                // count separately in the hint but still share one editable row.
                if !pendingRow {
                    pending.append((row, minutes))
                    pendingRow = true
                }
                guard row.day == today else { continue }
                if minutes == closest?.minutes {
                    closest?.count += 1
                } else if minutes < (closest?.minutes ?? Int.max) {
                    closest = NextAgenda(row: row, count: 1, minutes: minutes)
                }
            }
            if !pendingRow { past.insert(row.id) }
        }
        pending.sort { $0.minutes < $1.minutes }
        pastIDs = past
        upcoming = pending.map(\.row)
        next = closest
    }
}

extension ClockModel {
    func agendaTimeline(in rows: [AgendaRow]) -> AgendaTimeline {
        AgendaTimeline(rows: rows, today: today, instant: instant, plan: reminderPlan)
    }

    func nextAgenda(in rows: [AgendaRow]) -> NextAgenda? {
        agendaTimeline(in: rows.filter { $0.day == today }).next
    }

    func nextAgendaHint() -> String? {
        guard options.agendaTip != .off, let next = nextAgenda(in: rows(on: today)),
              let minute = next.row.minute else { return nil }
        var line = "下一项  " + Day.clock(minute)
        if options.agendaTip == .title {
            let title = next.row.title.split(whereSeparator: \.isWhitespace).joined(separator:" ")
            line += " " + String(title.prefix(18)) + (title.count > 18 ? "…" : "")
        }
        if next.count > 1 { line += "（共 \(next.count) 项）" }
        return line + " · " + next.remaining()
    }

    func menuHints() -> [String] {
        var lines = [String]()
        if let next = nextAgendaHint() { lines.append(next) }
        if let a = almanac.details(today) {
            lines.append("\(a.month)月 · \(a.day)日 · " + (a.season ?? "物候 · \(a.hou)"))
        }
        let festival = agendaCalendar.nextFestival(from: today)
        if let festival, festival.day > today {
            lines.append("距\(festival.title)还有 \(today.days(to:festival.day)) 天")
        }
        if let (name,date) = almanac.nextTerm(after: today), name != festival?.title {
            lines.append("距\(name)还有 \(today.days(to:date)) 天")
        }
        return lines
    }

    func holidayHint(_ date: Day) -> String? {
        if overrides[date.iso] == nil, let range = schedule.breakRange(date) {
            let start = range.lowerBound, count = start.days(to:range.upperBound) + 1
            let position = "\(start.days(to:date) + 1)/\(count) 天"
            if let spring = almanac.solarDate(lunarYear:date.year,month:1,day:1), range.contains(spring) {
                let title = "春节假期 " + position
                if spring == date { return title + " · 新春快乐" }
                if spring > date, let animal = almanac.lunar(spring)?.yearTitle.suffix(2) {
                    return title + " · 距\(animal) \(date.days(to:spring)) 天"
                }
                return title
            }
            let reason = schedule.mark(almanac.info(start),override:nil)?.reason ?? "假期"
            return reason + " · " + position
        }
        guard let target = agendaCalendar.nextFestival(from:date) else { return nil }
        if date == target.day { return "今天 " + target.title }
        return "距\(target.title) \(date.days(to:target.day)) 天"
    }
}
