import Foundation

/// Encode a civil date only at the boundary of the provider. iCalendar uses exclusive ends.
struct CalendarWire {
    let entry: AgendaEntry
    let day: Day
    let last: Day
    let start: Date?
    let end: Date?
    let zone: TimeZone

    init(_ line:String, today:Day, zone:TimeZone, duration:TimeInterval? = nil, exact:Date? = nil) throws {
        guard let item = AgendaEntry.parse(line), item.syncEligible else { throw ICStamp.invalid }
        entry = item
        self.zone = zone
        if item.rule == .solar {
            guard let date = (today.year...max(2100,today.year)).lazy.map({ Day($0,item.annualMonth,item.annualDay) })
                .first(where: { $0 >= today && $0.day <= $0.first.length }) else { throw ICStamp.invalid }
            day = date
        } else { day = item.start }
        last = item.end ?? day
        if let minute = item.minute {
            guard let first = exact ?? day.instant(minute,in:zone,strict:true),
                  Day(first,zone:zone) == day, Day.minute(first,in:zone) == minute,
                  let boundary = last.adding(days:1).instant(0,in:zone) else { throw ICStamp.invalid }
            let candidate = first.addingTimeInterval(duration ?? 3600)
            start = first
            end = Day(candidate.addingTimeInterval(-1),zone:zone) == last && candidate > first ? candidate :
                (day == last ? min(boundary,first.addingTimeInterval(3600)) : boundary)
        } else { start = nil; end = nil }
    }

    static func stamp(_ date:Date,zone:TimeZone = ICStamp.utc) -> String {
        var cal = Calendar(identifier:.gregorian)
        cal.timeZone = zone
        let c = cal.dateComponents([.year,.month,.day,.hour,.minute,.second],from:date)
        return String(format:"%04d%02d%02dT%02d%02d%02d",c.year!,c.month!,c.day!,c.hour!,c.minute!,c.second!)
    }

    /// Only accept redundant month/day constraints when they exactly match DTSTART.
    static func simpleAnnual(_ rule:String,anchor:Day? = nil) -> Bool {
        var keys = Set<String>()
        for part in rule.uppercased().split(separator:";",omittingEmptySubsequences:false) {
            let pair = part.split(separator:"=",omittingEmptySubsequences:false)
            guard pair.count == 2,keys.insert(String(pair[0])).inserted else { return false }
            switch pair[0] {
            case "FREQ": guard pair[1] == "YEARLY" else { return false }
            case "INTERVAL": guard pair[1] == "1" else { return false }
            case "BYMONTH": guard let anchor, Int(pair[1]) == anchor.month else { return false }
            case "BYMONTHDAY": guard let anchor, Int(pair[1]) == anchor.day else { return false }
            default: return false
            }
        }
        return keys.contains("FREQ")
    }

    static func project(_ doc:ICalendar,today:Day,zone:TimeZone) -> AgendaEntry? {
        guard doc.events.count == 1, let event = doc.events.first, !doc.method, !event.cancelled,
              !event.has("ATTENDEE","ORGANIZER","EXRULE","EXDATE","RDATE","RECURRENCE-ID"),
              !(event.has("DURATION") && event.has("DTEND")),
              ["SUMMARY","DTSTART","DTEND","DURATION","UID","RRULE"].allSatisfy({ name in
                  event.fields.filter { $0.key == name }.count <= 1
              }), let (stamp,length) = try? event.timing(zone:zone),
              let date = try? stamp.instant() else { return nil }
        let row = event.occurrence(date,duration:length,allDay:stamp.minute == nil,zone:zone)
        let annual = event.has("RRULE")
        if annual {
            guard simpleAnnual(event.value("RRULE"),anchor:stamp.day),
                  stamp.minute == nil || (stamp.zone == zone && row.start == stamp.day && row.minute == stamp.minute),
                  row.start <= today || event.value("X-TICKUMO-AGENDA") == "1" else { return nil }
        }
        return row.entry(annual:annual,countdown:event.value("X-TICKUMO-COUNTDOWN") == "1",
                         advance:Int(event.value("X-TICKUMO-ADVANCE-DAYS")) ?? 0)
    }

    // VTIMEZONE gives clients without an IANA database the same wall time across DST.
    private func zoneDefinition() -> [String] {
        func offset(_ seconds:Int) -> String {
            String(format:"%@%02d%02d",seconds < 0 ? "-" : "+",abs(seconds)/3600,abs(seconds)/60%60)
        }
        var result = ["BEGIN:VTIMEZONE","TZID:"+zone.identifier]
        var cursor = Day(day.year-1,1,1).instant(0,in:ICStamp.utc)!
        let limit = Day(2101,1,1).instant(0,in:ICStamp.utc)!
        var rules = [String:[String]]()
        let initial = offset(zone.secondsFromGMT(for:cursor))
        let first = zone.isDaylightSavingTime(for:cursor) ? "DAYLIGHT" : "STANDARD"
        result += ["BEGIN:"+first,"DTSTART:"+Self.stamp(cursor,zone:zone),
                   "TZOFFSETFROM:"+initial,"TZOFFSETTO:"+initial,"END:"+first]
        while let transition = zone.nextDaylightSavingTimeTransition(after:cursor),
              transition > cursor,transition < limit {
            let before = zone.secondsFromGMT(for:transition.addingTimeInterval(-1))
            let after = zone.secondsFromGMT(for:transition)
            let kind = zone.isDaylightSavingTime(for:transition) ? "DAYLIGHT" : "STANDARD"
            rules[kind+" "+offset(before)+" "+offset(after),default:[]].append(
                Self.stamp(transition.addingTimeInterval(Double(before))))
            cursor = transition.addingTimeInterval(1)
        }
        for key in rules.keys.sorted() {
            let k = key.components(separatedBy:" ")
            let stamps = rules[key]!
            result += ["BEGIN:"+k[0],"DTSTART:"+stamps[0],"TZOFFSETFROM:"+k[1],"TZOFFSETTO:"+k[2]]
            if stamps.count > 1 { result.append("RDATE:"+stamps.dropFirst().joined(separator:",")) }
            result.append("END:"+k[0])
        }
        return result + ["END:VTIMEZONE"]
    }

    func calendar(key:String, previous:ICalendar? = nil, keepTimes:Bool = false) -> String {
        let title = entry.title.replacingOccurrences(of:"\\",with:"\\\\")
            .replacingOccurrences(of:";",with:"\\;").replacingOccurrences(of:",",with:"\\,")
        var fields = ["DTSTAMP:\(Self.stamp(Date()))Z","SUMMARY:"+title,"X-TICKUMO-AGENDA:1"]
        if entry.rule == .countdown { fields.append("X-TICKUMO-COUNTDOWN:1") }
        if entry.advance > 0 { fields.append("X-TICKUMO-ADVANCE-DAYS:\(entry.advance)") }
        var replace: Set<String> = ["DTSTAMP","LAST-MODIFIED","SUMMARY","X-TICKUMO-AGENDA",
                                     "X-TICKUMO-ADVANCE-DAYS","X-TICKUMO-COUNTDOWN","X-TICKUMO-HOUR-WIDTH"]
        if !keepTimes {
            replace.formUnion(["DTSTART","DTEND","DURATION","RRULE"])
            if let start, let end {
                if entry.rule == .solar {
                    fields += ["DTSTART;TZID=\(zone.identifier):\(Self.stamp(start,zone:zone))",
                               "DTEND:\(Self.stamp(end))Z"]
                } else { fields += ["DTSTART:\(Self.stamp(start))Z","DTEND:\(Self.stamp(end))Z"] }
            } else {
                fields += ["DTSTART;VALUE=DATE:"+day.iso.replacingOccurrences(of:"-",with:""),
                           "DTEND;VALUE=DATE:"+last.adding(days:1).iso.replacingOccurrences(of:"-",with:"")]
            }
            if entry.rule == .solar { fields.append("RRULE:FREQ=YEARLY") }
        }
        var output = [String]()
        if let previous {
            var inside = false, depth = 0
            for line in previous.lines {
                let field = ICField(line)
                if line.uppercased() == "BEGIN:VEVENT" { inside = true; output.append(line); output += fields; continue }
                if line.uppercased() == "END:VEVENT" { inside = false }
                if inside {
                    if field?.key == "BEGIN" { depth += 1 }
                    if depth == 0 && replace.contains(field?.key ?? "") { continue }
                    if field?.key == "END" { depth -= 1 }
                }
                output.append(line)
            }
        } else {
            output = ["BEGIN:VCALENDAR","VERSION:2.0","PRODID:-//Tickumo//macOS//ZH","BEGIN:VEVENT",
                      "UID:\(key)@tickumo"] + fields + ["END:VEVENT","END:VCALENDAR"]
        }
        if !keepTimes && entry.rule == .solar && start != nil &&
            !output.contains("TZID:"+zone.identifier), let index = output.firstIndex(where:{ $0.uppercased() == "BEGIN:VEVENT" }) {
            output.insert(contentsOf:zoneDefinition(),at:index)
        }
        return output.map { line in
            var folded = "", size = 0
            for scalar in line.unicodeScalars {
                if size + scalar.utf8.count > 75 { folded += "\r\n "; size = 1 }
                folded.unicodeScalars.append(scalar)
                size += scalar.utf8.count
            }
            return folded
        }.joined(separator:"\r\n") + "\r\n"
    }

    static func sameTimes(_ a: AgendaEntry, _ b: AgendaEntry) -> Bool {
        a.start == b.start && a.end == b.end && a.minute == b.minute && a.rule.annual == b.rule.annual &&
            (!a.rule.annual || a.annualLabel == b.annualLabel)
    }
}
