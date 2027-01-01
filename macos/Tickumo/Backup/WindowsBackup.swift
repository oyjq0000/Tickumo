import Foundation

/// Import only shared preferences. Windows secrets, opaque identifiers, paths and
/// platform-specific settings never become part of the Mac preferences or archive.
struct WindowsBackup {
    let content: BackupContent
    let legacy: Bool
    private(set) var retained = [String]()
    private static let sections = ["settings","holidays","agenda"]
    private static let invalid = BackupArchive.corrupt

    init(_ bytes:Data,base:PortablePreferences) throws {
        guard var text = String(data:bytes,encoding:.utf8),!text.contains("\0") else { throw Self.invalid }
        if text.first == "\u{feff}" { text.removeFirst() }
        legacy = text.trimmingCharacters(in:.whitespacesAndNewlines).hasPrefix("# ChinaClock 配置备份 v1")
        let parts = try legacy ? Self.unframed(text) : Self.framed(text)
        guard let settings = parts["settings"] else { throw Self.invalid }
        var prefs = base
        try Self.mapSettings(settings,agenda:parts["agenda"],into:&prefs,retained:&retained)
        content = try BackupContent(preferences:prefs,overrides:parts["holidays"].map(Self.holidays),
                                    agenda:parts["agenda"].map { Data($0.utf8) })
    }

    // .NET string lengths count UTF-16 code units. Hash the untouched UTF-8
    // contents, including CRLF and any literal section markers in the agenda.
    private static func framed(_ text:String) throws -> [String:String] {
        let raw = text as NSString
        var offset = 0
        func line() throws -> String {
            let end = raw.range(of:"\n",options:.literal,range:NSRange(location:offset,length:raw.length-offset))
            guard end.location != NSNotFound else { throw invalid }
            var result = raw.substring(with:NSRange(location:offset,length:end.location-offset))
            offset = end.location+1
            if result.last == "\r" { result.removeLast() }
            return result
        }
        guard try line() == "# ChinaClock 配置备份 v2" else { throw invalid }
        var parts = [String:String]()
        for name in sections {
            let header = try line().split(separator:" ",omittingEmptySubsequences:false)
            guard header.count == 3,header[0] == "[\(name)]",let count = Int(header[1]),
                  count >= 0,count <= raw.length-offset else { throw invalid }
            let body = raw.substring(with:NSRange(location:offset,length:count))
            offset += count
            guard try line().isEmpty, BackupArchive.digest(Data(body.utf8)) == header[2].lowercased() else { throw invalid }
            parts[name] = body
        }
        guard try line() == "[end]",offset == raw.length else { throw invalid }
        return parts
    }

    private static func unframed(_ text:String) throws -> [String:String] {
        var rows = text.split(omittingEmptySubsequences:false,whereSeparator:\.isNewline).drop(while:{ $0.trimmingCharacters(in:.whitespaces).isEmpty })
        guard rows.popFirst()?.trimmingCharacters(in:.whitespaces) == "# ChinaClock 配置备份 v1" else { throw invalid }
        var result = [String:[String]](), current:String?
        for row in rows {
            let value = row.trimmingCharacters(in:.whitespaces)
            if let name = sections.first(where:{ value == "[\($0)]" }) {
                guard result[name] == nil else { throw invalid }
                current = name
                result[name] = []
            } else if let current { result[current]?.append(String(row)) }
            else if !value.isEmpty && !value.hasPrefix("#") { throw invalid }
        }
        return result.mapValues { $0.joined(separator:"\n").trimmingCharacters(in:.newlines) }
    }

    private static func holidays(_ text:String) throws -> [String:HolidaySchedule.Kind] {
        var result = [String:HolidaySchedule.Kind]()
        for row in text.split(whereSeparator:\.isNewline) {
            let fields = row.split(whereSeparator:\.isWhitespace)
            guard let name = fields.first,!name.hasPrefix("#") else { continue }
            guard fields.count >= 2,let kind = HolidaySchedule.Kind(rawValue:String(name)),
                  let start = Day(iso:String(fields[1])),Day.bounds.contains(start) else { throw invalid }
            let end = fields.count > 2 ? (Day(iso:String(fields[2])) ?? start) : start
            let duration = start.days(to:end)
            guard Day.bounds.contains(end),(0...60).contains(duration) else { throw invalid }
            for n in 0...duration { result[start.adding(days:n).iso] = kind }
        }
        return result
    }

    private static func mapSettings(_ text:String,agenda:String?,into p:inout PortablePreferences,retained:inout [String]) throws {
        var fields = [String:String]()
        var inOldError = false
        for row in text.split(whereSeparator:\.isNewline) {
            let value = row.trimmingCharacters(in:.whitespaces)
            if value.isEmpty || value.hasPrefix("#") || value.hasPrefix(";") { continue }
            if value.hasPrefix("FeishuLastError=") { inOldError = true; continue }
            if inOldError {
                if value.hasPrefix("FeishuLastErrorAt=") { inOldError = false }
                continue
            }
            guard let index = value.firstIndex(of:"="),index != value.startIndex else { throw invalid }
            fields[value[..<index].trimmingCharacters(in:.whitespaces)] =
                value[value.index(after:index)...].trimmingCharacters(in:.whitespaces)
        }
        func flag(_ key:String) -> Bool? {
            switch fields[key]?.lowercased() {
            case "true","1": return true
            case "false","0": return false
            default: return nil
            }
        }
        func zone(_ id:String) -> String? {
            if id == "Local" { return ClockOptions.local }
            return ICZone.windows[id] ?? TimeZone(identifier:id)?.identifier
        }
        if flag("MainTzFollowSystem") == true { p.clock.primary = ClockOptions.local }
        else if let id = fields["MainTzId"] {
            if let mapped = zone(id) { p.clock.primary = mapped } else { retained.append("主时区") }
        }
        if let show = flag("ShowSecondClock") {
            if !show { p.clock.secondary = ""; p.clock.menu.second = false }
            else if let mapped = zone(fields["SecondTzId"] ?? "UTC") {
                p.clock.secondary = mapped
                p.clock.menu.second = true
            } else { retained.append("第二时区") }
        }
        if let theme = fields["ThemeMode"] { p.clock.theme = theme == "1" ? .light : theme == "2" ? .dark : .system }
        if let lead = Int(fields["RemindAdvanceMinutes"] ?? ""),ReminderOptions.leads.contains(lead) { p.alerts.lead = lead }
        if let show = flag("ShowWeekNumbers") { p.clock.weekNumbers = show }
        if let byMonth = flag("CalendarWheelByMonth") { p.clock.wheelByMonth = byMonth }
        if let mode = Int(fields["NextAgendaTip"] ?? ""), let tip = ClockOptions.AgendaTip(rawValue:mode) {
            p.clock.agendaTip = tip
        }
        let calendarKey = flag("HotkeyEnabled").map { $0 ? "C" : "" } ?? p.widgets.calendarKey
        let peek = fields["WidgetPeekKey"] ?? p.widgets.peekKey
        let quick = fields["WidgetQuickKey"] ?? p.widgets.quickKey
        let keys = [calendarKey,peek,quick].filter { !$0.isEmpty }
        if Set(keys).count == keys.count && keys.allSatisfy({ $0.utf8.count == 1 && ("A"..."Z").contains($0) }) {
            p.widgets.peekKey = peek
            p.widgets.quickKey = quick
            p.widgets.calendarKey = calendarKey
        } else { retained.append("冲突或无效的快捷键组合") }
        if let column = fields["WidgetColumn"] {
            let kinds = column.compactMap { ["0":CardKind.today,"1":.countdown,"2":.month][String($0)] }
            if kinds.count == column.count && Set(kinds).count == kinds.count { p.widgets.column = kinds }
            else { retained.append("卡片排列") }
        }
        // Windows uses yyyyMMdd|title for countdowns and agenda|line for other targets.
        // Only transfer opaque identifiers when we can resolve them against the archive.
        func target(_ key:String, original:String) -> String {
            guard let value = fields[key]?.lowercased() else { return original }
            if value == "festival" || value == "next" || (key == "WidgetPrevious" && value.isEmpty) { return value }
            if value.count == 64, let agenda {
                var ids = Set<String>()
                for raw in agenda.split(whereSeparator:\.isNewline) {
                    guard let item = AgendaEntry.parse(String(raw)) else { continue }
                    let candidates = item.rule == .countdown
                        ? [item.start.iso.replacingOccurrences(of:"-",with:"")+"|"+item.title]
                        : ["agenda|"+item.line, "agenda|"+String(raw)]
                    if candidates.contains(where:{ BackupArchive.digest(Data($0.utf8)) == value }) { ids.insert(item.id) }
                }
                if ids.count == 1, let resolved = ids.first { return resolved }
            }
            retained.append(key == "WidgetTarget" ? "倒数目标" : "上一个倒数目标")
            return original
        }
        p.widgets.target = target("WidgetTarget",original:p.widgets.target)
        p.widgets.previous = target("WidgetPrevious",original:p.widgets.previous)
        for (key,path) in [("QuotaNormalColor",\QuotaOptions.normal),("QuotaWarningColor",\.low),("QuotaDepletedColor",\.empty)] {
            guard let raw = fields[key] else { continue }
            if raw.isEmpty { p.quota[keyPath:path] = nil }
            else if raw.count == 7 && raw.first == "#" && raw.dropFirst().allSatisfy(\.isHexDigit),
                    let rgb = Int(raw.dropFirst(),radix:16) { p.quota[keyPath:path] = rgb }
            else if !retained.contains("无效的额度颜色") { retained.append("无效的额度颜色") }
        }
        if let enabled = flag("AutoFetchHolidays") { p.automaticHolidays = enabled }
        if let enabled = flag("CompanionEnabled") { p.pet.enabled = enabled }
        if let activity = fields["CompanionActivity"] { p.pet.activity = activity == "0" ? .quiet : activity == "2" ? .lively : .normal }
        if let threshold = Int(fields["QuotaWarningPercent"] ?? "") { p.quota.threshold = threshold }
        if let interval = Int(fields["QuotaRefreshMinutes"] ?? "") { p.quota.minutes = interval }
        for (name,kind) in [("Today",CardKind.today),("Countdown",.countdown),("Month",.month)] {
            let prefix = "Widget"+name
            if let enabled = flag(prefix) { p.widgets[kind].enabled = enabled }
            if let raw = fields[prefix+"Style"] {
                let parts = raw.components(separatedBy:",")
                if parts.count == 8, let custom = Bool(parts[0].lowercased()), let pin = Bool(parts[1].lowercased()),
                   let hide = Bool(parts[2].lowercased()), let pass = Bool(parts[3].lowercased()),
                   let opacity = Int(parts[4]), (30...100).contains(opacity),
                   let size = Int(parts[5]), (80...200).contains(size),
                   let font = Int(parts[6]), (80...150).contains(font),
                   let radius = Int(parts[7]), (0...32).contains(radius) {
                    p.widgets[kind].independent = custom
                    p.widgets[kind].interaction = CardInteraction(onTop:pin,passThrough:pass,autoHide:hide,opacity:Double(opacity)/100)
                    p.widgets[kind].size = size
                    p.widgets[kind].typeSize = font
                    p.widgets[kind].radius = Double(radius)
                } else { retained.append(kind.title+"样式") }
            }
            if let raw = fields[prefix+"Dimensions"] {
                let parts = raw.components(separatedBy:",")
                if raw.isEmpty || raw == "0,0" { p.widgets[kind].manual = nil }
                else if parts.count == 2, let w = Int(parts[0]), let h = Int(parts[1]),
                        (1...32768).contains(w), (1...32768).contains(h) {
                    p.widgets[kind].manual = CGSize(width:w,height:h)
                } else { retained.append(kind.title+"尺寸") }
            }
        }
        if let view = Int(fields["WidgetView"] ?? ""),let period = CardPeriod(rawValue:view) { p.widgets.period = period }
        let sharedTitles = flag("WidgetTitles")
        if let show = flag("WidgetTodayTitles") ?? sharedTitles { p.widgets.todayTitles = show }
        if let show = flag("WidgetMonthTitles") ?? sharedTitles { p.widgets.monthTitles = show }
        if let pinned = flag("WidgetPinned") { p.widgets.common.onTop = pinned }
        if let important = flag("WidgetImportantList") { p.widgets.important = important }
        if let hide = flag("WidgetAutoHide") { p.widgets.common.autoHide = hide }
        if let pass = flag("WidgetClickThrough") { p.widgets.common.passThrough = pass }
        if let value = Int(fields["WidgetOpacity"] ?? "") { p.widgets.common.opacity = min(1,max(0.3,Double(value)/100)) }
    }
}
