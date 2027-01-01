import Foundation

/// Only the listed fields are expanded. Literal text (including Chinese) is never
/// interpreted as a locale-dependent date pattern.
struct MenuFormat: Codable, Equatable {
    var top = "HH:mm {星期}"
    var bottom = "M/d {农历}"

    static let fields = [
        ("时间", "HH:mm"), ("含秒时间", "HH:mm:ss"), ("年月日", "yyyy-MM-dd"),
        ("月日", "M/d"), ("中文日期", "{日期}"), ("星期", "{星期}"), ("城市", "{城市}"),
        ("农历", "{农历}"), ("干支年", "{干支年}"), ("生肖", "{生肖}"),
        ("节日", "{节日}"), ("节气", "{节气}"), ("休班", "{休班}")
    ]
    // Never accepted in editable text. This lets the one-second timer replace
    // only the seconds in a cached title without touching the calendar model.
    static let secondMarker = "\u{1f}"
    private static let tokens = fields.map(\.1).sorted { $0.count > $1.count }
    private static let unsupported = CharacterSet.controlCharacters.union(.newlines)

    var issue: String? {
        if top.trimmingCharacters(in: .whitespaces).isEmpty { return "请填写第一行。" }
        for line in [top, bottom] {
            if line.utf8.count > 192 || line.count > 48 { return "每行最多 48 个字符。" }
            if Self.expand(line, values: [:]) == nil { return "格式不完整，请从「插入」选择字段。时间可用 HH:mm 或 HH:mm:ss。" }
        }
        return nil
    }

    private static func expand(_ line: String, values: [String:String]) -> String? {
        var rest = line[...], output = ""
        while let c = rest.first {
            if let field = tokens.first(where: { rest.hasPrefix($0) }) {
                output += values[field] ?? ""
                rest = rest.dropFirst(field.count)
            } else {
                guard !c.unicodeScalars.contains(where: unsupported.contains),
                      !c.isASCII || (!c.isLetter && !"{}:".contains(c)) else { return nil }
                output.append(c)
                rest = rest.dropFirst()
            }
        }
        return output.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }

    func render(_ city: ClockReading.City, info: DayInfo, badge: String) -> String {
        guard issue == nil else { return city.time }
        let day = city.day
        let lunar = info.lunar.map { $0.monthTitle + $0.dayTitle } ?? ""
        let year = info.lunar.map { String($0.yearTitle.prefix(2)) + "年" } ?? ""
        let animal = info.lunar.map { String($0.yearTitle.dropFirst(2).prefix(1)) } ?? ""
        let values: [String:String] = [
            "HH:mm": city.time, "HH:mm:ss": city.time + ":" + Self.secondMarker,
            "yyyy-MM-dd": day.iso, "M/d": "\(day.month)/\(day.day)",
            "{日期}": "\(day.month)月\(day.day)日", "{星期}": "周" + Day.weekdays[day.weekday],
            "{城市}": city.title, "{农历}": lunar,
            "{干支年}": year,
            "{生肖}": animal,
            "{节日}": info.festivals.joined(separator: " "), "{节气}": info.term ?? "", "{休班}": badge
        ]
        return [top, bottom].compactMap { Self.expand($0, values: values) }
            .filter { !$0.isEmpty }.joined(separator: "\n")
    }
}
