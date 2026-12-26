import Foundation

enum QuickEntry {
    private static let relative = try! NSRegularExpression(pattern: #"^(?:([0-9]+|[零〇一二两三四五六七八九十]{1,3})\s*(分钟|小时)|半小时)后"#)
    private static let date = try! NSRegularExpression(pattern: #"^(今天|明天|后天|下(?:周|星期)([一二三四五六日天]))"#)
    private static let clock = try! NSRegularExpression(pattern: #"^(凌晨|早上|上午|中午|下午|晚上)?\s*(?:([0-9]{1,2}):([0-9]{2})(?![0-9:])|([0-9零〇一二两三四五六七八九十]{1,3})点(?!心|点)(?:钟|(半)|([0-9零〇一二两三四五六七八九十]{1,3})分|([0-9]{2})(?![0-9号楼人月日年组次张]))?)"#)
    private static func match(_ regex: NSRegularExpression, _ input: String) -> [String]? {
        let text = input as NSString
        guard let result = regex.firstMatch(in: input, range: NSRange(location: 0, length: text.length)) else { return nil }
        return (0..<result.numberOfRanges).map {
            let range = result.range(at: $0)
            return range.location == NSNotFound ? "" : text.substring(with: range)
        }
    }

    private static func number(_ input: String) -> Int? {
        if let v = Int(input) { return v }
        let digits = Array("零一二三四五六七八九")
        let value = input.replacingOccurrences(of: "两", with: "二").replacingOccurrences(of: "〇", with: "零")
        if value.count == 1 && value != "十" { return digits.firstIndex(of: value.first!) }
        let p = value.components(separatedBy: "十")
        guard p.count == 2, p.allSatisfy({ $0.count <= 1 }),
              let tens = p[0].isEmpty ? 1 : digits.firstIndex(of: p[0].first!),
              let ones = p[1].isEmpty ? 0 : digits.firstIndex(of: p[1].first!) else { return nil }
        return tens * 10 + ones
    }

    static func parse(_ raw: String, selected: Day, at now: Date, zone: TimeZone) throws -> AgendaEntry {
        let invalid = AgendaIssue("时间无效，请使用 09:30 或下午三点。")
        let row = raw.trimmingCharacters(in: .whitespaces)
        var rest = row
        for (a,b) in zip("０１２３４５６７８９：","0123456789:") {
            rest = rest.replacingOccurrences(of: String(a), with: String(b))
        }
        let today = Day(now, zone: zone)
        var day = selected
        var minute: Int?
        if let m = match(relative, rest) {
            guard let n = m[1].isEmpty ? 30 : number(m[1]), (1...99999).contains(n) else { throw invalid }
            let target = now.addingTimeInterval(Double(n) * (m[2] == "小时" ? 3600 : 60))
            day = Day(target, zone: zone)
            let time = Day.minute(target, in: zone)
            guard let recovered = day.instant(time, in: zone), abs(recovered.timeIntervalSince(target)) < 60 else {
                throw AgendaIssue("目标时间在夏令时回拨后重复出现，请选择其他时间。")
            }
            minute = time
            rest.removeFirst(m[0].count)
        } else {
            let prefix = match(date, rest)
            let after = rest.dropFirst(prefix?[0].count ?? 0)
            let text = String(after).trimmingCharacters(in: .whitespaces)
            let time = match(clock, text)
            if time == nil, text.range(of: #"^(凌晨|早上|上午|中午|下午|晚上)?\s*[0-9]{1,3}\s*:"#,
                                        options: .regularExpression) != nil { throw invalid }
            if let prefix, time != nil || after.isEmpty || after.first?.isWhitespace == true {
                if let weekday = Array("一二三四五六日").firstIndex(of: prefix[2] == "天" ? "日" : prefix[2].first ?? " ") {
                    day = today.adding(days: 7 - (today.weekday + 6) % 7 + weekday)
                } else {
                    day = today.adding(days: prefix[1] == "明天" ? 1 : prefix[1] == "后天" ? 2 : 0)
                }
                rest = text
            }
            if let time {
                let period = time[1]
                guard var h = number(time[2].isEmpty ? time[4] : time[2]),
                      let m = number([time[3], time[5].isEmpty ? "" : "30", time[6], time[7]]
                        .first(where: { !$0.isEmpty }) ?? "0"),
                      h <= 23, m < 60, period.isEmpty || (h <= 12 && (h > 0 || period == "凌晨")) else { throw invalid }
                if period == "晚上" && h == 12 { h = 0; day = day.adding(days: 1) }
                else if period == "凌晨" && h == 12 { h = 0 }
                else if h < 12 && (period == "下午" || period == "晚上" || (period == "中午" && h < 11)) { h += 12 }
                minute = h * 60 + m
                rest = String(text.dropFirst(time[0].count))
            }
        }
        let title = String(row.suffix(rest.count)).trimmingCharacters(in: .whitespaces)
        guard !title.isEmpty else { throw AgendaIssue("请在时间后填写日程内容。") }
        guard Day.bounds.contains(day) else { throw AgendaIssue("日期超出日历范围。") }
        if let minute, day.instant(minute, in: zone, strict: true) == nil { throw invalid }
        return AgendaEntry(title: title, start: day, minute: minute)
    }
}

/// Holds the parsed reference time so a relative preview cannot drift before Save.
struct AgendaDraft {
    let original: AgendaEntry?
    var text: String
    var base: Day
    var end: Day
    var multiple: Bool
    var rule: AgendaRule
    var timed: Bool
    var minute: Int
    var lead: Int
    var advance: Int
    var month: Int
    var day: Int
    var recognize: Bool
    var reference: Date

    init(day: Day, editing: AgendaEntry? = nil, now: Date = Date()) {
        original = editing
        text = editing?.title ?? ""
        base = editing?.start ?? day
        end = editing?.end ?? base
        multiple = editing?.end != nil
        rule = editing?.rule ?? .once
        minute = editing?.minute ?? 540
        timed = editing?.minute != nil
        lead = editing?.lead ?? -1
        advance = editing?.advance ?? 0
        month = editing?.annualMonth ?? day.month
        self.day = editing?.annualDay ?? day.day
        recognize = editing == nil
        reference = now
    }

    func entries(zone: TimeZone) throws -> [AgendaEntry] {
        let rows = text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        guard !rows.isEmpty else { throw AgendaIssue("请填写日程标题。") }
        if (original != nil || rule.annual) && rows.count > 1 { throw AgendaIssue("此处只能编辑一项日程。") }
        if multiple && rule == .once && end < base { throw AgendaIssue("结束日期早于开始日期。") }
        if rule.annual && day > (rule == .lunar ? 30 : Day(2000,month,1).length) { throw AgendaIssue("所选月份没有这一天。") }
        return try rows.enumerated().map { index, row in
            do {
                var result = try recognize && !rule.annual
                    ? QuickEntry.parse(row, selected: base, at: reference, zone: zone)
                    : AgendaEntry(title: row, start: base)
                result.rule = rule
                if rule.annual {
                    result.annualMonth = month
                    result.annualDay = day
                    result.start = Day(2000,1,1)
                } else if rule == .once && multiple {
                    guard end >= result.start else { throw AgendaIssue("结束日期早于识别出的开始日期。") }
                    if end > result.start { result.end = end }
                }
                if result.minute == nil && timed { result.minute = minute }
                if let time = result.minute {
                    if !rule.annual && result.start.instant(time, in: zone, strict: true) == nil {
                        throw AgendaIssue("主时区在这一天跳过了该时刻，请重新选择。")
                    }
                    if lead >= 0 { result.lead = lead }
                }
                result.advance = advance
                guard !result.title.contains("\0"), AgendaEntry.parse(result.line)?.title == result.title else {
                    throw AgendaIssue("全天日程不能以时间开头，请开启识别或指定时间。")
                }
                return result
            } catch {
                throw AgendaIssue((rows.count > 1 ? "第 \(index+1) 行" : "") + error.localizedDescription)
            }
        }
    }
}
