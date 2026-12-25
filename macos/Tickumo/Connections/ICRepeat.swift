import Foundation

/// Expand complete periods in DTSTART's wall clock before applying exclusions and projecting to the app zone.
struct ICRepeat {
    private let frequency: String
    private let interval: Int
    private let count: Int
    private let until: Date?
    private let weekStart: Int
    private let months, monthDays, positions: [Int]
    private var days = [(Int,Int)]()
    private static let weekdays = ["SU","MO","TU","WE","TH","FR","SA"]
    private static let invalid = AgendaIssue("不支持的重复规则")

    init(_ rule:String, start:ICStamp) throws {
        var parts = [String:String]()
        for field in rule.uppercased().split(separator:";") {
            let kv = field.split(separator:"=")
            guard kv.count == 2, parts.updateValue(String(kv[1]),forKey:String(kv[0])) == nil else { throw Self.invalid }
        }
        func numbers(_ key:String, _ min:Int, _ max:Int) throws -> [Int] {
            guard let raw = parts.removeValue(forKey:key) else { return [] }
            let tokens = raw.split(separator:",")
            guard tokens.count <= max*2 else { throw Self.invalid }
            return try tokens.map { token in
                guard let n = Int(token), n != 0, (min...max).contains(n) else { throw Self.invalid }
                return n
            }
        }
        frequency = parts.removeValue(forKey:"FREQ") ?? ""
        guard ["DAILY","WEEKLY","MONTHLY","YEARLY"].contains(frequency),
              let times = Int(parts.removeValue(forKey:"COUNT") ?? "2147483647"), times > 0,
              let step = Int(parts.removeValue(forKey:"INTERVAL") ?? "1"), (1...1000000).contains(step),
              let wk = Self.weekdays.firstIndex(of:parts.removeValue(forKey:"WKST") ?? "MO") else { throw Self.invalid }
        count = times
        interval = step
        weekStart = wk
        if let raw = parts.removeValue(forKey:"UNTIL") {
            let last = try ICStamp(raw,tz:nil,zone:start.zone,inherited:start.definition)
            until = try last.instant().addingTimeInterval(last.minute == nil ? 86399 : 0)
        } else { until = nil }
        months = try numbers("BYMONTH",1,12)
        monthDays = try numbers("BYMONTHDAY",-31,31)
        positions = try numbers("BYSETPOS",-366,366)
        if let raw = parts.removeValue(forKey:"BYDAY") {
            for token in raw.split(separator:",") {
                guard days.count < 64, let day = Self.weekdays.firstIndex(of:String(token.suffix(2))),
                      let n = Int(token.count == 2 ? "0" : String(token.dropLast(2))), (-53...53).contains(n),
                      token.count == 2 || (n != 0 && ["MONTHLY","YEARLY"].contains(frequency)) else { throw Self.invalid }
                days.append((day,n))
            }
        }
        guard parts.isEmpty && !(frequency == "WEEKLY" && !monthDays.isEmpty) else { throw Self.invalid }
    }

    private func matches(_ date:Day, _ anchor:Day) -> Bool {
        if !months.isEmpty && !months.contains(date.month) { return false }
        if frequency == "YEARLY" && months.isEmpty && days.isEmpty && monthDays.isEmpty && date.month != anchor.month { return false }
        if !monthDays.isEmpty && !monthDays.contains(date.day) && !monthDays.contains(date.day - date.length - 1) { return false }
        if days.isEmpty {
            if frequency == "WEEKLY" { return date.weekday == anchor.weekday }
            return frequency == "DAILY" || !monthDays.isEmpty || date.day == anchor.day
        }
        let year = frequency == "YEARLY" && months.isEmpty
        let index = year ? Day(date.year,1,1).days(to:date)+1 : date.day
        let length = year ? Day(date.year,1,1).days(to:Day(date.year+1,1,1)) : date.length
        return days.contains { weekday,n in
            weekday == date.weekday && (n == 0 || n == (index - 1)/7 + 1 || n == -1 - (length-index)/7)
        }
    }

    func expand(start:ICStamp, through end:Day, budget:inout Int, emit:(Date) -> Void) throws {
        var period = start.day
        switch frequency {
        case "WEEKLY": period = period.adding(days: -((period.weekday + 7 - weekStart) % 7))
        case "MONTHLY": period = period.first
        case "YEARLY": period = Day(period.year,1,1)
        default: break
        }
        var produced = 0
        while period <= end {
            try Task.checkCancellation()
            let n: Int
            switch frequency {
            case "WEEKLY": n = 7
            case "MONTHLY": n = period.length
            case "YEARLY": n = period.days(to:Day(period.year+1,1,1))
            default: n = 1
            }
            budget -= n
            guard budget > 0 else { throw Self.invalid }
            var matches = [Day]()
            if frequency == "YEARLY", months.count == 1, let month = months.first {
                let first = Day(period.year,month,1)
                for d in 1...first.length {
                    let day = Day(period.year,month,d)
                    if self.matches(day,start.day) { matches.append(day) }
                }
            } else {
                for i in 0..<n {
                    let day = period.adding(days:i)
                    if self.matches(day,start.day) { matches.append(day) }
                }
            }
            for (i,day) in matches.enumerated() where day >= start.day && day <= end {
                guard positions.isEmpty || positions.contains(i+1) || positions.contains(i-matches.count) else { continue }
                let stamp = try start.instant(on:day)
                if let until, stamp > until { return }
                emit(stamp)
                produced += 1
                if produced >= count { return }
            }
            if frequency == "MONTHLY" || frequency == "YEARLY" {
                let step = interval * (frequency == "YEARLY" ? 12 : 1)
                guard step <= (end.year - period.year)*12 + end.month - period.month else { break }
                period = period.adding(months:step)
            } else {
                guard n*interval <= period.days(to:end) else { break }
                period = period.adding(days:n*interval)
            }
        }
    }
}
