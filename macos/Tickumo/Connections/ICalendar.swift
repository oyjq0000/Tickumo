import Foundation

/// A projected occurrence is kept outside agenda.txt, including read-only exceptions to writable calendars.
struct FeedEvent: Codable, Equatable, Sendable {
    let title: String
    let start: Day
    let end: Day
    let minute: Int?
    // Older caches only have wall time. New timed occurrences distinguish both hours of a DST fold.
    var startInstant: Date?

    func entry(annual: Bool, countdown: Bool, advance: Int) -> AgendaEntry? {
        guard !title.isEmpty, !title.contains(where: { $0.isNewline || $0 == "\0" }),
              Day.bounds.contains(start), Day.bounds.contains(end), end >= start,
              (!annual && !countdown || start == end), !(annual && countdown), (0...99).contains(advance) else { return nil }
        let value = AgendaEntry(title:title, start:start, end:start == end ? nil : end, minute:minute,
            rule:annual ? .solar : countdown ? .countdown : .once, annualMonth:start.month, annualDay:start.day, advance:advance)
        guard let projected = AgendaEntry.parse(value.line), projected.title == title, projected.minute == minute else { return nil }
        return projected
    }
}

struct ICField {
    let key: String
    let value: String
    var attributes = [String:String]()
    init?(_ line: String) {
        guard let colon = line.firstIndex(of:":") else { return nil }
        let fields = line[..<colon].split(separator:";")
        guard let first = fields.first else { return nil }
        key = first.uppercased()
        value = String(line[line.index(after:colon)...])
        for field in fields.dropFirst() {
            let parts = field.split(separator:"=",maxSplits:1)
            if parts.count == 2 { attributes[parts[0].uppercased()] = String(parts[1]).trimmingCharacters(in:CharacterSet(charactersIn:"\"")) }
        }
    }
}

struct ICStamp {
    let day: Day
    let minute: Int?
    let seconds: Int
    let zone: TimeZone
    var definition: ICZone?
    static let invalid = AgendaIssue("日历日期或时区无法识别")
    static let utc = TimeZone(secondsFromGMT:0)!
    init(_ text: String, tz: String?, zone fallback: TimeZone, zones:[String:ICZone] = [:], inherited:ICZone? = nil) throws {
        let raw = text.uppercased()
        let chars = Array(raw.hasSuffix("Z") ? raw.dropLast() : raw[...])
        guard [8,13,15].contains(chars.count),
              let date = Day(iso:String(chars[0..<4]) + "-" + String(chars[4..<6]) + "-" + String(chars[6..<8])) else { throw Self.invalid }
        day = date
        if chars.count == 8 {
            minute = nil; seconds = 0; zone = Self.utc
            return
        }
        guard chars[8] == "T", let h = Int(String(chars[9...10])), let m = Int(String(chars[11...12])),
              let s = Int(chars.count == 15 ? String(chars[13...14]) : "0"),
              (0...23).contains(h), (0...59).contains(m), (0...59).contains(s) else { throw Self.invalid }
        minute = h*60 + m
        seconds = s
        if raw.hasSuffix("Z") { zone = Self.utc }
        else if let tz {
            definition = zones[tz]
            let known = ICZone.system(tz)
            guard known != nil || definition != nil else { throw Self.invalid }
            zone = known ?? Self.utc
        } else {
            zone = fallback
            definition = inherited
        }
    }
    init(_ field: ICField, zone:TimeZone, zones:[String:ICZone] = [:], inherited:ICZone? = nil) throws {
        try self.init(field.value,tz:field.attributes["TZID"],zone:zone,zones:zones,inherited:inherited)
    }
    func instant(on date:Day? = nil) throws -> Date {
        if let definition {
            guard let wall = (date ?? day).instant(minute ?? 0,in:Self.utc) else { throw Self.invalid }
            return try definition.instant(wall.addingTimeInterval(Double(seconds)))
        }
        let civil = date ?? day
        if let value = civil.instant(minute ?? 0,in:zone,strict:true) {
            return value.addingTimeInterval(Double(seconds))
        }
        // A nonexistent source clock time uses the offset before the gap, unlike
        // a local reminder that is intentionally moved to the next valid minute.
        guard let wall = civil.instant(minute ?? 0,in:Self.utc) else { throw Self.invalid }
        let prior = zone.secondsFromGMT(for:wall.addingTimeInterval(-36*3600))
        return wall.addingTimeInterval(Double(seconds-prior))
    }
}

struct ICEvent {
    let fields: [ICField]
    var zones = [String:ICZone]()
    func field(_ name:String) -> ICField? { fields.first { $0.key == name } }
    func value(_ name:String) -> String { field(name)?.value ?? "" }
    func has(_ names:String...) -> Bool { fields.contains { names.contains($0.key) } }
    var cancelled: Bool { value("STATUS").uppercased() == "CANCELLED" }
    var uid: String { value("UID") }

    func timing(zone:TimeZone) throws -> (ICStamp,TimeInterval) {
        guard let raw = field("DTSTART") else { throw ICStamp.invalid }
        let stamp = try ICStamp(raw,zone:zone,zones:zones)
        let duration: TimeInterval
        if let end = field("DTEND") {
            let last = try ICStamp(end,zone:stamp.zone,zones:zones,inherited:stamp.definition)
            guard (last.minute == nil) == (stamp.minute == nil) else { throw ICStamp.invalid }
            duration = try last.instant().timeIntervalSince(stamp.instant())
        } else if let raw = field("DURATION")?.value {
            guard let match = raw.wholeMatch(of: #/P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?/#) else { throw ICStamp.invalid }
            func n(_ text: Substring?) -> Double { Double(text ?? "0") ?? .infinity }
            duration = n(match.1)*604800 + n(match.2)*86400 + n(match.3)*3600 + n(match.4)*60 + n(match.5)
        } else { duration = stamp.minute == nil ? 86400 : 0 }
        guard duration >= 0 && duration < 200*366*86400 else { throw ICStamp.invalid }
        return (stamp,duration)
    }

    func occurrence(_ start: Date, duration:TimeInterval, allDay: Bool, zone:TimeZone, fallback:String = "") -> FeedEvent {
        let tz = allDay ? ICStamp.utc : zone
        let title = ICalendar.unescape(field("SUMMARY")?.value ?? fallback).trimmingCharacters(in:.whitespacesAndNewlines)
        return FeedEvent(title:title, start:Day(start,zone:tz), end:Day(start.addingTimeInterval(max(0,duration-1)),zone:tz),
                         minute:allDay ? nil : Day.minute(start,in:tz), startInstant:allDay ? nil : start)
    }
}

struct ICalendar {
    var name = ""
    var method = false
    var events = [ICEvent]()
    let lines: [String]
    static let malformed = AgendaIssue("未取得完整的 iCalendar 日历，请检查订阅地址或服务器响应")
    init(_ body: String) throws {
        let plain = body.replacingOccurrences(of:"\r\n",with:"\n").replacingOccurrences(of:"\r",with:"\n")
            .replacingOccurrences(of:"\n ",with:"").replacingOccurrences(of:"\n\t",with:"")
            .trimmingCharacters(in:CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn:"\u{feff}")))
        lines = plain.split(separator:"\n").map(String.init)
        guard lines.first?.uppercased() == "BEGIN:VCALENDAR", lines.last?.uppercased() == "END:VCALENDAR",
              !body.contains("\0"), lines.count < 300000 else { throw Self.malformed }
        var stack = [String](), fields = [ICField]()
        var components = [[ICField]](), zones = [String:ICZone]()
        var zoneID = "", budget = 1_500_000
        for line in lines {
            guard let f = ICField(line) else { throw Self.malformed }
            if f.key == "BEGIN" {
                guard stack.count < 20 else { throw Self.malformed }
                stack.append(f.value.uppercased())
                switch stack.last {
                case "VEVENT": fields = []
                case "VTIMEZONE": components = []; zoneID = ""
                case "STANDARD","DAYLIGHT":
                    guard stack.dropLast().last == "VTIMEZONE" else { throw Self.malformed }
                    components.append([])
                default: break
                }
            } else if f.key == "END" {
                guard stack.popLast() == f.value.uppercased() else { throw Self.malformed }
                if f.value.uppercased() == "VEVENT" { events.append(ICEvent(fields:fields)) }
                if f.value.uppercased() == "VTIMEZONE" && !zoneID.isEmpty {
                    if zones[zoneID] != nil { zones[zoneID] = ICZone() }
                    else { zones[zoneID] = (try? ICZone(components,budget:&budget)) ?? ICZone() }
                }
            } else if stack.last == "VTIMEZONE" && f.key == "TZID" { zoneID = Self.unescape(f.value) }
            else if stack.last == "STANDARD" || stack.last == "DAYLIGHT" {
                guard !components.isEmpty else { throw Self.malformed }
                components[components.count-1].append(f)
            } else if stack.last == "VEVENT" { fields.append(f) }
            else if stack.count == 1 {
                if f.key == "X-WR-CALNAME" { name = Self.unescape(f.value) }
                if f.key == "METHOD" { method = true }
            }
        }
        guard stack.isEmpty else { throw Self.malformed }
        for i in events.indices { events[i].zones = zones }
    }

    static func unescape(_ value:String) -> String {
        var result = "", escaped = false
        for c in value {
            if escaped { result.append(c == "n" || c == "N" ? "\n" : c); escaped = false }
            else if c == "\\" { escaped = true }
            else { result.append(c) }
        }
        return result
    }

    static func range(_ today:Day) -> ClosedRange<Day> { today.adding(days:-62)...today.adding(days:366) }

    func expand(today:Day, zone:TimeZone, allowEmpty:Bool = false) throws -> (items:[FeedEvent],skipped:Int) {
        let range = Self.range(today)
        var items = [FeedEvent](), skipped = 0, budget = 600_000
        let groups = Dictionary(grouping:events.enumerated(), by:{ $0.element.uid.isEmpty ? "missing:\($0.offset)" : $0.element.uid })
        for group in groups.values {
            try Task.checkCancellation()
            guard budget > 0, items.count <= 25000 else { throw AgendaIssue("订阅内容过多，已停止展开") }
            let mark = items.count
            do {
                let master = group.map(\.element).filter { !$0.has("RECURRENCE-ID") }
                    .max { (Int($0.value("SEQUENCE")) ?? 0) < (Int($1.value("SEQUENCE")) ?? 0) }
                if master?.cancelled == true { continue }
                var exceptions = [Date:ICEvent]()
                for (_,e) in group {
                    guard let key = e.field("RECURRENCE-ID") else { continue }
                    guard key.attributes["RANGE"] == nil else { throw Self.malformed }
                    exceptions[try ICStamp(key,zone:zone,zones:e.zones).instant()] = e
                }
                for event in exceptions.values where !event.cancelled {
                    let (stamp,duration) = try event.timing(zone:zone)
                    let row = try event.occurrence(stamp.instant(), duration:duration, allDay:stamp.minute == nil,
                                                  zone:zone, fallback:master?.value("SUMMARY") ?? "")
                    if row.start <= range.upperBound && row.end >= range.lowerBound { items.append(row) }
                }
                guard let event = master else { continue }
                guard !event.has("EXRULE"), event.fields.filter({ $0.key == "RRULE" }).count <= 1 else { throw Self.malformed }
                let (start,duration) = try event.timing(zone:zone)
                var dates: Set<Date> = [try start.instant()], omit = Set(exceptions.keys)
                for field in event.fields where ["EXDATE","RDATE"].contains(field.key) {
                    for text in field.value.split(separator:",") {
                        let stamp = try ICStamp(String(text), tz:field.attributes["TZID"],zone:start.zone,zones:event.zones,inherited:start.definition)
                        if field.key == "RDATE" { dates.insert(try stamp.instant()) } else { omit.insert(try stamp.instant()) }
                    }
                }
                if let raw = event.field("RRULE") {
                    let rule = try ICRepeat(raw.value,start:start)
                    try rule.expand(start:start, through:range.upperBound.adding(days:2), budget:&budget) { dates.insert($0) }
                }
                for instant in dates.subtracting(omit) {
                    let row = event.occurrence(instant,duration:duration,allDay:start.minute == nil,zone:zone)
                    if row.start <= range.upperBound && row.end >= range.lowerBound { items.append(row) }
                }
            } catch {
                items.removeSubrange(mark...)
                skipped += 1
            }
        }
        guard budget > 0, items.count <= 25000, allowEmpty || !items.isEmpty || skipped == 0 else {
            throw AgendaIssue("重复规则、时区或日程数量超出支持范围，保留上次缓存")
        }
        return (items.sorted { ($0.start,$0.minute ?? -1,$0.title) < ($1.start,$1.minute ?? -1,$1.title) },skipped)
    }
}
