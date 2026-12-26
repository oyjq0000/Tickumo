import Foundation

extension ClockModel {
    /// Compare absolute minutes, including on DST transition days. Only today’s
    /// scheduled starts belong in the tooltip. All-day entries carry no minute.
    func nextAgendaHint() -> String? {
        guard options.agendaTip != .off else { return nil }
        let plan = reminderPlan
        let zone = plan.calendar.zone
        let now = Int(floor(instant.timeIntervalSince1970 / 60))
        var best: (start: Int, minute: Int, title: String, count: Int)?
        for row in rows(on: today) {
            guard let minute = row.minute,
                  let time = row.startInstant ?? today.instant(minute, in: zone, strict: true) else { continue }
            let starts = row.local.map { plan.instants($0,day:today,fallback:time) } ?? [time]
            for instant in starts {
                let start = Int(floor(instant.timeIntervalSince1970 / 60))
                guard start >= now else { continue }
                if start == best?.start { best?.count += 1 }
                else if start < (best?.start ?? Int.max) { best = (start,minute,row.title,1) }
            }
        }
        guard let best else { return nil }
        var line = "下一项  " + Day.clock(best.minute)
        if options.agendaTip == .title {
            let title = best.title.split(whereSeparator: \.isWhitespace).joined(separator:" ")
            line += " " + String(title.prefix(18)) + (title.count > 18 ? "…" : "")
        }
        if best.count > 1 { line += "（共 \(best.count) 项）" }
        let diff = best.start - now
        if diff == 0 { return line + " · 现在开始" }
        let parts = [diff >= 60 ? "\(diff / 60) 小时" : nil, diff % 60 > 0 ? "\(diff % 60) 分钟" : nil]
        return line + " · " + parts.compactMap { $0 }.joined(separator:" ") + "后"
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
