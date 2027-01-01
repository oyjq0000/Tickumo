import Foundation
import CryptoKit

extension CalendarTests {
    static func phaseSixTests(_ resources:URL,_ temp:URL,_ almanac:Almanac) throws {
        let folder = temp.appendingPathComponent("phase6")
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true)
        let day = Day(2026,12,25), zone = TimeZone(identifier:"Asia/Shanghai")!
        let now = day.instant(600,in:zone)!
        let file = folder.appendingPathComponent("next.txt")
        let reader = AgendaBridge(url:file,almanac:almanac,readOnly:true)
        func next(_ rows:[String],_ expected:String) throws {
            try rows.joined(separator:"\n").write(to:file,atomically:true,encoding:.utf8)
            let reply = try reader.call("agenda_next",[:],now:now,zone:zone)
            check(reply.contains(expected),"next expected \(expected) got \(reply)")
        }
        try next(["倒数 2027-01-15|倒数目标","2027-01-16|09:00 客户会议"],"客户会议")
        try next(["2027-01-15|09:00 客户会议","2027-01-15|全天记录"],"客户会议")
        try next(["2027-01-15|09:00 B","2027-01-15|09:00 A"],"09:00 B")
        try next(["2026-12-20 2026-12-29|跨天展览","2027-01-15|09:00 客户会议"],"2026-12-25 全天 跨天展览")
        try next(["2026-12-25|10:00 刚开始","2026-12-25|10:01 即将开始"],"即将开始")
        try next(["2026-12-20 2026-12-29|09:00 连续培训"],"2026-12-26 09:00")
        try next([day.adding(days:371).iso+"|太远"],"没有日程")
        try next([day.adding(days:370).iso+"|刚好"],"刚好")
        try next(["每年 02-29|闰年生日","农历 01-01|春节"],"2027-02-06")
        try next(["每年 02-29|闰年生日"],"没有日程")

        for rule in ["FREQ=YEARLY;BYMONTH=1;BYMONTHDAY=15","BYMONTHDAY=15;INTERVAL=1;FREQ=YEARLY",
                     "FREQ=YEARLY;BYMONTHDAY=14","FREQ=YEARLY;COUNT=5","FREQ=YEARLY;BYMONTH=1;BYMONTH=1"] {
            let doc = try ICalendar(["BEGIN:VCALENDAR","BEGIN:VEVENT","UID:ann","SUMMARY:纪念日",
                "DTSTART;VALUE=DATE:20250115","RRULE:"+rule,"END:VEVENT","END:VCALENDAR"].joined(separator:"\r\n"))
            let projection = CalendarWire.project(doc,today:day,zone:zone)
            let simple = !rule.contains("=14") && !rule.contains("COUNT") && !rule.hasSuffix("=1;BYMONTH=1")
            check((projection?.line == "每年 01-15|纪念日") == simple,"CalDAV annual \(rule)")
        }
        for rule in ["RRULE:FREQ=YEARLY","rrule:interval=1;freq=yearly","RRULE:FREQ=YEARLY;COUNT=2","RRULE:"] {
            let event:JSONObject = ["event_id":"ann","summary":"纪念日","start_time":["date":"2025-01-15"],
                                    "end_time":["date":"2025-01-15"],"recurrence":rule]
            var pull = CalendarPull()
            try FeishuClient.project(event,today:day,zone:zone,into:&pull)
            check((pull.remote["ann"]?.record.line == "每年 01-15|纪念日") == rule.uppercased().hasSuffix("YEARLY"),"Feishu annual \(rule)")
        }

        try maintenanceTests(resources,folder,now)
        try backupTests(resources,folder,now)
    }

    private static func maintenanceTests(_ resources:URL,_ folder:URL,_ now:Date) throws {
        let suite = UUID().uuidString, defaults = UserDefaults(suiteName:suite)!
        defer { defaults.removePersistentDomain(forName:suite) }
        let cache = folder.appendingPathComponent("holidays")
        var years = [Int]()
        let loader:HolidaySchedule.Loader = { year in
            years.append(year)
            if year == 2028 { return Data(#"{"year":2028,"papers":[],"days":[]}"#.utf8) }
            guard year == 2026 else { return Data("{}".utf8) }
            return try Data(contentsOf:resources.appendingPathComponent("holidays/2026.json"))
        }
        let model = try ClockModel(resources:resources,defaults:defaults,cache:cache,now:now,holidayLoader:loader)
        model.checkHolidayUpdates()
        model.checkHolidayUpdates()
        until("automatic holidays finished") { !model.refreshing }
        check(years == [2026,2027] && model.holidaySuccess != nil,"daily public requests coalesced")
        check(model.schedule.years.contains(2027) && model.updateNote.contains("保留原数据"),"invalid year leaves old schedule")
        let reopened = try ClockModel(resources:resources,defaults:defaults,cache:cache,now:now,holidayLoader:loader)
        reopened.checkHolidayUpdates()
        check(!reopened.refreshing && reopened.holidaySuccess != nil,"daily marker survives restart")
        reopened.automaticHolidays = false
        reopened.tick(now.addingTimeInterval(86400))
        reopened.checkHolidayUpdates()
        check(!reopened.refreshing && years.count == 2,"disabled daily holiday requests")
        reopened.refreshHolidays()
        until("manual holiday refresh independent") { !reopened.refreshing }
        reopened.tick(now.addingTimeInterval(172800))
        reopened.automaticHolidays = true
        reopened.checkHolidayUpdates()
        until("new day scheduled") { !reopened.refreshing }
        check(years.count == 6,"each new day can update")
        check(reopened.holidayFailures[2027] == "数据校验失败","failed update explains validation error")
        let attempt = defaults.string(forKey:"holidayAttempt")
        reopened.automaticHolidays = false
        reopened.tick(now.addingTimeInterval(259200))
        reopened.refreshHolidays(year:2028)
        until("manual single-year update") { !reopened.refreshing }
        check(years.count == 7 && years.last == 2028 && defaults.string(forKey:"holidayAttempt") == attempt &&
              reopened.updateNote.contains("2028") && !reopened.automaticHolidays,"single-year update leaves daily policy intact")
        check(reopened.holidayFailures[2028] == "数据源暂无记录" && !reopened.schedule.years.contains(2028)
              && !FileManager.default.fileExists(atPath: cache.appendingPathComponent("2028.json").path),
              "unpublished holiday placeholders are reported without writing an empty schedule")
        check(HolidaySchedule.failure(URLError(.fileDoesNotExist)) != HolidaySchedule.failure(URLError(.timedOut)),
              "missing data is distinguished from an outage")

        let vault = CalendarVault(file:folder.appendingPathComponent("editor-links"),testingKey:SymmetricKey(size:.bits256))
        var calendar = CalendarLink(.ics,name:"原名称",endpoint:"https://feed.test/a")
        calendar.paused = true
        var dav = CalendarLink(.dav,name:"刻豆",endpoint:"https://dav.test/calendar/")
        dav.account = "demo"; dav.secret = "old"; dav.paused = true
        try vault.write([calendar,dav])
        let hub = CalendarHub(vault:vault,http:CalendarHTTP { req in
            let url = req.url!
            precondition(url.host == "feed.test" || url.host == "dav.test")
            if url.host == "dav.test" {
                precondition(req.value(forHTTPHeaderField:"Authorization") == "Basic "+Data("demo:new".utf8).base64EncodedString())
                let row = req.httpMethod == "REPORT" ? "" :
                "<d:response><d:href>/calendar/</d:href><d:propstat><d:prop><d:displayname>刻豆</d:displayname><d:resourcetype><c:calendar/></d:resourcetype></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>"
                let xml = "<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">\(row)</d:multistatus>"
                return CalendarReply(status:207,bytes:Data(xml.utf8))
            }
            if url.path == "/bad" { throw URLError(.notConnectedToInternet) }
            return CalendarReply(status:200,bytes:Data("BEGIN:VCALENDAR\nX-WR-CALNAME:新闻\nEND:VCALENDAR".utf8))
        })
        hub.start(model)
        hub.edit(calendar.id,name:"",color:3,endpoint:"https://feed.test/b",account:"",secret:"")
        until("ICS edit") { !hub.busy }
        check(hub.links[0].name == "新闻" && hub.links[0].color == 3 && hub.links[0].paused,"updated in place without resuming")
        hub.edit(calendar.id,name:"错误",color:1,endpoint:"https://feed.test/bad",account:"",secret:"")
        until("ICS failed edit") { !hub.busy }
        let reload = try vault.read()
        check(reload[0].name == "新闻" && reload[0].endpoint == "https://feed.test/b","failed edit retains URL")
        check(reload[0].failures?.count == 1 && reload[0].failures?.first?.message.contains("feed.test") == false,"persist safe error")
        hub.clearHistory(calendar.id)
        let cleared = try vault.read()
        check(cleared[0].failures == nil,"clear per-link history")
        hub.edit(dav.id,name:"刻豆",color:2,endpoint:"https://other.test/calendar/",account:"demo",secret:"")
        until("DAV refuses old credentials at new address") { !hub.busy }
        check(hub.links[1].endpoint == dav.endpoint && hub.links[1].secret == "old","no credential forwarding")
        hub.edit(dav.id,name:"刻豆",color:2,endpoint:dav.endpoint,account:"demo",secret:"new")
        until("DAV validates new password") { !hub.busy }
        check(hub.links[1].secret == "new" && hub.links[1].id == dav.id,"DAV credential rotation")
    }

    private static func backupTests(_ resources:URL,_ folder:URL,_ now:Date) throws {
        let suite = UUID().uuidString, defaults = UserDefaults(suiteName:suite)!
        defer { defaults.removePersistentDomain(forName:suite) }
        let target = folder.appendingPathComponent("agenda.txt")
        let backup = folder.appendingPathComponent("sample.tickumo")
        let vault = CalendarVault(file:folder.appendingPathComponent("links"),testingKey:SymmetricKey(size:.bits256))
        var writer = CalendarLink(.dav,name:"刻豆",endpoint:"https://dav.test/calendar/")
        writer.account = "test"; writer.secret = "sensitive"; writer.writable = true
        writer.lastSuccess = Date(); writer.zone = "Asia/Shanghai"; writer.sourceZone = writer.zone
        writer.syncedVersion = "previous"
        try vault.write([writer])
        let hub = CalendarHub(vault:vault,http:CalendarHTTP { req in
            precondition(req.httpMethod == "REPORT")
            return CalendarReply(status:207,bytes:Data("<d:multistatus xmlns:d=\"DAV:\"/>".utf8))
        })
        let initial = "# 注释\r\n2027-01-01|08:00 出发 🍊\r\n农历 02-02|龙抬头\r\n异常行\r\n"
        try Data(initial.utf8).write(to:target)
        let model = try ClockModel(resources:resources,defaults:defaults,cache:folder,now:now,agendaURL:target,hub:hub)
        hub.start(model)
        model.options.menu.mode = .dayIcon
        model.options.theme = .dark
        model.widgets.today.size = 115
        model.companion.options.scale = 120
        model.companion.quota.options.selection = ["private-provider"]
        model.automaticHolidays = false
        model.setOverride(.work,for:Day(2027,1,1))
        try model.exportBackup(to:backup)
        let archiveData = try Data(contentsOf:backup)
        let source = try JSONSerialization.jsonObject(with:archiveData) as! JSONObject
        let payload = Data(base64Encoded:source.text("payload"))!
        check(!String(decoding:payload,as:UTF8.self).contains("private-provider") && payload.range(of:Data("sensitive".utf8)) == nil,"no credentials or quota IDs")
        var damaged = source
        damaged["sha256"] = String(repeating:"0",count:64)
        let broken = try? BackupArchive(JSONSerialization.data(withJSONObject:damaged),base:PortablePreferences())
        check(broken == nil,"failed digest")
        let prior = "2027-09-01|原数据\n"
        try Data(prior.utf8).write(to:target)
        model.options.theme = .light
        model.automaticHolidays = true
        model.widgets.today.size = 100
        model.setOverride(nil,for:Day(2027,1,1))
        let preview = try RestorePreview(backup,model:model)
        check(preview.count == 2 && preview.unrecognized == 1,"preview counts")
        model.alerts.lead = 10
        let stale: Void? = try? model.restoreBackup(preview)
        check(stale == nil && !hub.links[0].paused,"reject stale preferences")
        let preview2 = try RestorePreview(backup,model:model)
        try Data((prior+"#changed").utf8).write(to:target)
        let raced: Void? = try? model.restoreBackup(preview2)
        check(raced == nil && !hub.links[0].paused,"reject new external file edit")
        try Data(prior.utf8).write(to:target)
        let live = try RestorePreview(backup,model:model)
        try Data("damaged".utf8).write(to:backup)
        let replaced: Void? = try? model.restoreBackup(live)
        check(replaced == nil && !hub.links[0].paused,"changed backup fails closed")
        try archiveData.write(to:backup)
        let lockResult = try model.agenda.withVerifiedLock { (try? model.restoreBackup(live)) != nil }
        check(!lockResult && !hub.links[0].paused,"respect MCP lock")
        let rollback: Void? = try? model.restoreBackup(live,readBack:{ _ in throw CocoaError(.fileReadUnknown) })
        let stillOld = try Data(contentsOf:target)
        let oldState = try vault.read()
        check(rollback == nil && stillOld == Data(prior.utf8) && model.options.theme == .light &&
              !oldState[0].paused && oldState[0].syncedVersion == "previous","restore failure rolls back file and sync metadata")
        try model.restoreBackup(live)
        let after = try Data(contentsOf:target)
        let saved = try vault.read()
        check(after == Data(initial.utf8) && model.agenda.entries.count == 2,"exact CRLF and malformed rows retained")
        check(saved[0].paused && saved[0].restored == true && saved[0].syncedVersion == nil,"durable pause and clear stale edits")
        check(model.options.theme == .dark && model.widgets.today.size == 115 && model.companion.options.scale == 120 &&
              model.overrides["2027-01-01"] == .work && !model.automaticHolidays,"portable settings recovered")
        let recovery = try RestorePreview(model.recoveryFile,model:model)
        check(recovery.archive.content.agenda == Data(prior.utf8) && recovery.archive.content.preferences.clock.theme == .light,"pre-restore snapshot")
        var resume = saved[0]; resume.paused = false
        hub.configure(resume)
        until("resume after restore") { !hub.busy }
        check(hub.reviews[writer.id]?.upload == 1,"explicit review before uploading restored data")

        if let path = ProcessInfo.processInfo.environment["WINDOWS_BACKUP_SAMPLE"] {
            let windows = try RestorePreview(URL(fileURLWithPath:path),model:model)
            let copy = windows.archive.content
            check(windows.count == 2 && copy.preferences.clock.primary == "Asia/Tokyo" &&
                  copy.preferences.clock.theme == .dark && !copy.preferences.automaticHolidays,"actual Windows settings and agenda")
            check(copy.preferences.alerts.lead == 3 && copy.preferences.widgets.target == "next" &&
                  copy.preferences.widgets.quickKey == "Q" && copy.preferences.widgets.peekKey == "P" &&
                  copy.preferences.widgets.today.size == 130 && copy.preferences.quota.normal == 0x123456,
                  "actual Windows v2 desktop and reminder preferences")
            check(copy.overrides?.count == 4 && copy.overrides?["2027-01-16"] == .work,"actual Windows overrides")
            check(copy.agenda?.range(of:Data("出发 🍊\r\n# [agenda]".utf8)) != nil,"actual Windows embedded tags")
            print("Windows ConfigBundle v2 import passed")
        }
        let win = folder.appendingPathComponent("windows.txt")
        let settings = "ThemeMode=1\r\nMainTzId=Pacific Standard Time\r\nWidgetToday=True\r\nFeishuSecretEnc=discarded"
        let holidays = "休 2027-02-03 2027-02-05\r\n班 2027-02-04"
        let agenda = "2027-02-06|春节 🎊\r\n# [end]"
        var text = "\u{feff}# ChinaClock 配置备份 v2\r\n"
        for (section,value) in [("settings",settings),("holidays",holidays),("agenda",agenda)] {
            text += "[\(section)] \(value.utf16.count) \(BackupArchive.digest(Data(value.utf8)).uppercased())\r\n\(value)\r\n"
        }
        text += "[end]\r\n"
        try Data(text.utf8).write(to:win)
        let parsed = try RestorePreview(win,model:model)
        let pref = parsed.archive.content.preferences
        check(pref.clock.primary == "America/Los_Angeles" && pref.widgets.today.enabled && pref.clock.theme == .light,"Windows shared preferences")
        check(parsed.archive.content.overrides?.count == 3 && parsed.archive.content.overrides?["2027-02-04"] == .work,"Windows ranges")
        check(parsed.archive.content.agenda == Data(agenda.utf8),"Windows UTF16 frame")
        try Data(text.replacingOccurrences(of:"春节",with:"元旦").utf8).write(to:win)
        let changed = try? RestorePreview(win,model:model)
        check(changed == nil,"Windows digest mismatch")
        try Data("# ChinaClock 配置备份 v1\n[settings]\nThemeMode=1\n".utf8).write(to:win)
        let partial = try RestorePreview(win,model:model)
        check(partial.archive.content.agenda == nil && partial.archive.content.overrides == nil,"absent v1 sections unchanged")
        try Data("# ChinaClock 配置备份 v1\n[settings]\nThemeMode=1\n[agenda]\n".utf8).write(to:win)
        let clear = try RestorePreview(win,model:model)
        let refused: Void? = try? model.restoreBackup(clear)
        check(clear.clearsAgenda && refused == nil && !model.agenda.entries.isEmpty,"separate clearing confirmation")
        try model.restoreBackup(clear,allowClear:true)
        check(model.agenda.entries.isEmpty && model.overrides["2027-01-01"] == .work,"confirmed clearing and preserved overrides")
        let undo = try RestorePreview(model.recoveryFile,model:model)
        let sourceCopy = try Data(contentsOf:undo.sourceURL)
        try model.restoreBackup(undo)
        let intact = try Data(contentsOf:undo.sourceURL)
        check(intact == sourceCopy && model.recoveryFile != undo.sourceURL &&
              !model.agenda.entries.isEmpty,"undo retains source and rotates pre-restore copy")
        model.install(PortablePreferences(),overrides:nil)
        check(!model.automaticHolidays,"reset does not enable holiday requests")
        check(model.options == ClockOptions() && model.overrides["2027-01-01"] == .work && hub.links[0].paused,"reset preserves data and connections")
    }
}
