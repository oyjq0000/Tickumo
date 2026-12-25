import Foundation

/// A definition is local to one VCALENDAR. Invalid declarations must not silently fall
/// through to a different system zone with the same name.
struct ICZone {
    static let windows = [
        "China Standard Time":"Asia/Shanghai", "Tokyo Standard Time":"Asia/Tokyo",
        "Singapore Standard Time":"Asia/Singapore", "AUS Eastern Standard Time":"Australia/Sydney",
        "SE Asia Standard Time":"Asia/Bangkok", "Arabian Standard Time":"Asia/Dubai",
        "Russian Standard Time":"Europe/Moscow", "Russia Time Zone 3":"Europe/Samara",
        "India Standard Time":"Asia/Kolkata", "Korea Standard Time":"Asia/Seoul",
        "GMT Standard Time":"Europe/London", "W. Europe Standard Time":"Europe/Berlin",
        "Romance Standard Time":"Europe/Paris", "Central Europe Standard Time":"Europe/Budapest",
        "Central European Standard Time":"Europe/Warsaw", "FLE Standard Time":"Europe/Kyiv",
        "Eastern Standard Time":"America/New_York", "Pacific Standard Time":"America/Los_Angeles",
        "Central Standard Time":"America/Chicago", "Mountain Standard Time":"America/Denver",
        "US Mountain Standard Time":"America/Phoenix", "Alaskan Standard Time":"America/Anchorage",
        "Hawaiian Standard Time":"Pacific/Honolulu", "New Zealand Standard Time":"Pacific/Auckland",
        "UTC":"UTC"
    ]

    static func system(_ raw:String) -> TimeZone? {
        let name = (raw.components(separatedBy:"/Tzfile/").last ?? raw).trimmingCharacters(in:CharacterSet(charactersIn:"/"))
        return TimeZone(identifier:windows[name] ?? name)
    }

    private struct Transition {
        let wall: Date
        let from, to: Int
        // Use the pre-transition offset for both a gap and the first occurrence of a fold.
        var boundary: Date { wall.addingTimeInterval(Double(max(0,to-from))) }
    }
    private var changes = [Transition]()

    func instant(_ wall:Date) throws -> Date {
        guard let first = changes.first else { throw ICStamp.invalid }
        var lo = 0, hi = changes.count
        while lo < hi {
            let i = (lo + hi) / 2
            if changes[i].boundary <= wall { lo = i + 1 } else { hi = i }
        }
        let offset = lo == 0 ? first.from : changes[lo-1].to
        return wall.addingTimeInterval(-Double(offset))
    }

    private static func offset(_ value:String) throws -> Int {
        let digits = value.dropFirst()
        guard value.first == "+" || value.first == "-", [4,6].contains(digits.count),
              digits.allSatisfy(\.isNumber), let hours = Int(digits.prefix(2)),
              let minutes = Int(digits.dropFirst(2).prefix(2)),
              let seconds = Int(digits.count == 6 ? String(digits.suffix(2)) : "0"),
              hours <= 18, minutes < 60, seconds < 60 else { throw ICStamp.invalid }
        return (hours*3600 + minutes*60 + seconds) * (value.first == "-" ? -1 : 1)
    }

    init() {}
    init(_ components:[[ICField]], budget:inout Int) throws {
        var table = [Date:Transition]()
        for fields in components {
            let part = ICEvent(fields:fields)
            guard !part.has("EXDATE","EXRULE"), fields.filter({$0.key == "RRULE"}).count <= 1,
                  ["DTSTART","TZOFFSETFROM","TZOFFSETTO"].allSatisfy({ key in fields.filter { $0.key == key }.count == 1 })
            else { throw ICStamp.invalid }
            let from = try Self.offset(part.value("TZOFFSETFROM"))
            let to = try Self.offset(part.value("TZOFFSETTO"))
            guard let fixed = TimeZone(secondsFromGMT:from) else { throw ICStamp.invalid }
            func local(_ value:String) throws -> ICStamp {
                guard !value.uppercased().hasSuffix("Z") else { throw ICStamp.invalid }
                let stamp = try ICStamp(value,tz:nil,zone:fixed)
                guard stamp.minute != nil else { throw ICStamp.invalid }
                return stamp
            }
            let start = try local(part.value("DTSTART"))
            var instants: Set<Date> = [try start.instant()]
            for f in fields where f.key == "RDATE" {
                for text in f.value.split(separator:",") {
                    guard instants.count < 4096 else { throw ICStamp.invalid }
                    instants.insert(try local(String(text)).instant())
                }
            }
            if let raw = part.field("RRULE") {
                guard raw.value.uppercased().split(separator:";").contains("FREQ=YEARLY") else { throw ICStamp.invalid }
                let rule = try ICRepeat(raw.value,start:start)
                try rule.expand(start:start,through:Day(2101,12,31),budget:&budget) { instants.insert($0) }
            }
            for date in instants {
                let wall = date.addingTimeInterval(Double(from))
                guard table.count < 4096, table[wall] == nil || (table[wall]?.to == to && table[wall]?.from == from)
                else { throw ICStamp.invalid }
                table[wall] = Transition(wall:wall,from:from,to:to)
            }
        }
        changes = table.values.sorted { $0.boundary < $1.boundary }
    }
}
