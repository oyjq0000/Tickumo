import Foundation
import CryptoKit
import UserNotifications

private final class CalendarFixture {
    var beforeReply:(@MainActor () throws -> Void)?
    var status = 200
    var createCount = 0
    var shareFails = false
    var replacements = [JSONObject]()
    var includeFirst = true

    func send(_ request:URLRequest) throws -> CalendarReply {
        let path = request.url!.path
        func json(_ data:JSONObject) throws -> CalendarReply {
            try CalendarReply(status:200,bytes:JSONSerialization.data(withJSONObject:["code":0,"data":data] as JSONObject))
        }
        if path.hasSuffix("/internal") {
            return CalendarReply(status:200,bytes:Data(#"{"code":0,"tenant_access_token":"test"}"#.utf8))
        }
        if path.hasSuffix("/batch_get_id") { return try json(["user_list":[["user_id":"test-user"]]]) }
        if path.hasSuffix("/calendars") {
            createCount += 1
            return try json(["calendar":["calendar_id":"replacement"]])
        }
        if path.hasSuffix("/acls") {
            return shareFails ? CalendarReply(status:403,bytes:Data()) : try json([:])
        }
        if path.contains("/replacement/") {
            if request.httpMethod == "POST" {
                var event = try JSONSerialization.jsonObject(with:request.httpBody!) as! JSONObject
                event["event_id"] = "new-\(replacements.count)"
                replacements.append(event)
                return try json(["event":event])
            }
            return try json(["items":replacements,"has_more":false])
        }
        if status != 200 { return CalendarReply(status:status,bytes:Data()) }
        let dates = ["2027-11-07T08:30:00Z","2027-11-07T09:30:00Z","2027-11-09T09:31:20Z"]
        var rows = "", events = [JSONObject]()
        for (index,s) in dates.enumerated() where index != 0 || includeFirst {
            let start = ISO8601DateFormatter().date(from:s)!
            let end = start.addingTimeInterval(120)
            let title = index < 2 ? "回拨" : "含秒"
            let id = "id\(index)"
            let doc = "BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:\(id)\nSUMMARY:\(title)\nDTSTART:\(CalendarWire.stamp(start))Z\nDTEND:\(CalendarWire.stamp(end))Z\nEND:VEVENT\nEND:VCALENDAR"
            rows += "<d:response><d:href>/cal/\(id).ics</d:href><d:propstat><d:prop><d:getetag>\"v1\"</d:getetag><c:calendar-data><![CDATA[\(doc)]]></c:calendar-data></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>"
            events.append(["event_id":id,"summary":title,
                           "start_time":["timestamp":String(Int(start.timeIntervalSince1970))],
                           "end_time":["timestamp":String(Int(end.timeIntervalSince1970))]])
        }
        if request.httpMethod == "REPORT" {
            return CalendarReply(status:207,bytes:Data("<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">\(rows)</d:multistatus>".utf8))
        }
        if path.hasSuffix("/events"), request.httpMethod == "GET" { return try json(["items":events,"has_more":false]) }
        if path.hasSuffix("/id0") { return CalendarReply(status:200,bytes:Data(#"{"code":193001}"#.utf8)) }
        if path.hasSuffix("/id0.ics") { return CalendarReply(status:404,bytes:Data()) }
        fatalError("Unapproved write or unknown request \(path)")
    }
}

extension CalendarTests {
    static func phaseNineTests(_ root:URL,_ resources:URL,_ almanac:Almanac) throws {
        let la = TimeZone(identifier:"America/Los_Angeles")!
        let before = ISO8601DateFormatter().date(from:"2027-11-07T07:00:00Z")!
        for kind in [LinkKind.dav,.feishu] {
            let folder = root.appendingPathComponent(UUID().uuidString)
            let file = folder.appendingPathComponent("links")
            let key = SymmetricKey(size:.bits256)
            var lookups = [Bool]()
            let vault = CalendarVault(file:file) { create in
                lookups.append(create)
                return key
            }
            let mock = CalendarFixture()
            let http = CalendarHTTP { request in
                if let action = mock.beforeReply {
                    mock.beforeReply = nil
                    try await MainActor.run { try action() }
                }
                return try mock.send(request)
            }
            var link = CalendarLink(kind,name:"例子",endpoint:kind == .dav ? "https://test.invalid/cal/" : "old")
            link.writable = true
            link.zone = la.identifier
            link.account = "test"
            link.secret = "test"
            if kind == .feishu { link.mobile = "13800000000" }
            try CalendarVault(file:file,testingKey:key).write([link])
            let suite = UUID().uuidString, prefs = UserDefaults(suiteName:suite)!
            defer { prefs.removePersistentDomain(forName:suite) }
            var clock = ClockOptions()
            clock.primary = la.identifier
            prefs.set(try JSONEncoder().encode(clock),forKey:"clock")
            let hub = CalendarHub(vault:vault,http:http)
            let model = try ClockModel(resources:resources,defaults:prefs,cache:folder,now:before,
                                       agendaURL:folder.appendingPathComponent("agenda.txt"),hub:hub)
            hub.start(model)
            until("preview \(kind)") { !hub.busy }
            guard let preview = hub.reviews[link.id] else { fatalError("\(hub.messages)") }
            check(hub.manualTargets.isEmpty, "manual batch must not clear pending sync approval")
            check(preview.download == 2 && model.agenda.entries.isEmpty,"two local rows for three remote starts, no early commit")
            hub.sync(link.id,approval:preview.proof)
            until("import \(kind)") { !hub.busy }
            let entries = model.agenda.entries
            check(entries.count == 2,"merge text only \(kind)")
            let plan = model.reminderPlan
            let notices = plan.notices(entries,after:before)
            check(notices.map { CalendarWire.stamp($0.due) } == ["20271107T083000","20271107T093000","20271109T093120"],"fold and seconds \(kind)")
            check(Set(notices.map(\.id)).count == 3 && notices[0].key == notices[1].key,"distinct notification IDs")
            model.tick(before.addingTimeInterval(105 * 60))
            let fold = model.desktopTimeline
            check(fold.next?.compactRemaining == "45分钟后" && fold.upcoming.map(\.title) == ["回拨"] &&
                  fold.pastIDs.isEmpty, "second 01:30 on desktop at the first 01:45")
            let firstHour = AgendaRow(id: "first", title: "第一轮", day: model.today, minute: 110,
                                      source: "测试", startInstant: before.addingTimeInterval(110 * 60))
            let mixed = model.agendaTimeline(in: model.rows(on: model.today) + [firstHour])
            check(mixed.upcoming.map(\.title) == ["第一轮", "回拨"] && mixed.next?.minutes == 5,
                  "01:50 precedes the second 01:30 by instant")
            model.tick(before.addingTimeInterval(2 * 3600))
            check(model.nextAgendaHint()?.contains("01:30 · 30 分钟后") == true,"second 01:30 still visible in tooltip")
            check(model.agendaTimeline(in: [firstHour]).pastIDs == ["first"],
                  "01:50 in the first hour is past at 01:00 in the second")
            model.tick(before.addingTimeInterval(151 * 60))
            check(model.coming.isEmpty && model.desktopTimeline.pastIDs.count == 1,
                  "row is past only after both occurrences")
            model.tick(before)
            let delayed = notices[1].delayed(at:before)
            check(PlannedNotice.read(delayed.request(delayed:true)) == delayed,"snooze carries exact occurrence")
            let diff = NoticeChanges(plan:plan,entries:entries,pending:[],delivered:[notices[0].request()],now:before)
            check(diff.add.map(\.id) == Array(notices.dropFirst()).map(\.id),"delivered fold will not mask other occurrence")
            let saved = try vault.read()
            let cached = CalendarHub.reminderStarts(saved,zone:la.identifier)
            check(cached == plan.starts && cached.count == 2,"vault preserves starts")
            check(CalendarHub.reminderStarts(saved,zone:"Asia/Shanghai").isEmpty,"scope by zone")
            var restored = saved[0]
            restored.restored = true
            check(CalendarHub.reminderStarts([restored],zone:la.identifier).isEmpty,"restore ignores stale mapping")
            var lead = plan
            lead.options.lead = 3
            check(lead.notices(entries,after:before).map(\.due) == notices.map { $0.due.addingTimeInterval(-180) },"subtract actual seconds")
            mock.includeFirst = false
            hub.sync(link.id)
            until("removed first fold") { !hub.busy }
            check(model.reminderPlan.notices(entries,after:before) == Array(notices.dropFirst()),"one remaining ID, text unchanged")
            let prune = NoticeChanges(plan:model.reminderPlan,entries:entries,
                pending:[notices[0].request(),notices[1].request()],delivered:[],now:before)
            check(prune.removePending == [notices[0].id],"remove stale request only")
            if kind == .feishu {
                mock.includeFirst = true
                hub.sync(link.id)
                until("both fold events restored") { !hub.busy }
                mock.status = 403
                hub.sync(link.id)
                until("denied") { !hub.busy }
                check(hub.links[0].missingCalendar != true && mock.createCount == 0,"permission failure never triggers replacement")
                mock.status = 404
                hub.sync(link.id)
                until("missing") { !hub.busy }
                check(hub.links[0].missingCalendar == true && hub.feishuAttention != nil && mock.createCount == 0,"prompt before replacement")
                mock.status = 200
                hub.recreateFeishu(link.id,replacing:"old")
                until("retry healthy") { !hub.busy }
                check(mock.createCount == 0 && hub.links[0].missingCalendar == nil,"recheck avoids duplicate")
                mock.status = 404
                hub.sync(link.id)
                until("missing again") { !hub.busy }
                mock.shareFails = true
                hub.recreateFeishu(link.id,replacing:"old")
                until("failed sharing") { !hub.busy }
                let newLink = try vault.read()[0]
                check(newLink.endpoint == "replacement" && newLink.needsShare == true && newLink.records.isEmpty,"save new ID before sharing")
                hub.edit(link.id,name:link.name,color:0,endpoint:"",account:link.account,secret:"",mobile:"138 0000 1234")
                until("correct pending recipient") { !hub.busy }
                let corrected = try vault.read()[0]
                check(corrected.mobile == "13800001234" && corrected.needsShare == true && mock.createCount == 1,"edit recipient without sharing")
                mock.shareFails = false
                hub.connectFeishu(corrected)
                until("repair") { !hub.busy }
                check(mock.createCount == 1 && hub.reviews[link.id]?.upload == 3 && mock.replacements.isEmpty &&
                    model.agenda.entries == entries,"manual reapproval after repair")
                check(model.reminderPlan.notices(entries,after:before) == notices,"exact starts survive pending reconnect")
                hub.sync(link.id,approval:hub.reviews[link.id]?.proof)
                until("rebuild and verify") { !hub.busy }
                check(mock.replacements.count == 3 && hub.feishuAttention == nil && hub.links[0].recoveryStarts == nil &&
                    model.reminderPlan.notices(entries,after:before) == notices,"preserve actual starts on replacement calendar")
            }
            let original = model.agenda.fingerprint
            var changed = entries[0]
            changed.title = "同步中改名"
            mock.beforeReply = {
                check(hub.busy,"edit while awaiting server")
                try model.save([changed],replacing:entries[0])
            }
            hub.sync(link.id)
            until("finish concurrent sync") { !hub.busy }
            let pending = try vault.read()[0]
            check(original != model.agenda.fingerprint && pending.editVersion == model.agenda.fingerprint &&
                  pending.edits[entries[0].line] == changed.line && hub.reviews[link.id] == nil,
                  "retain edit after rejecting a stale pull")
            check(lookups == [false],"one Keychain read across startup, sync and retry for \(kind)")
        }
        try readOnlyFoldTests(la)
        try zoneTests()
        try migrationAndBridge(root,almanac)
    }
}

extension CalendarTests {
    private static func readOnlyFoldTests(_ zone: TimeZone) throws {
        let today = Day(2027, 11, 7)
        let second = ISO8601DateFormatter().date(from: "2027-11-07T09:30:00Z")!
        let calendar = try ICalendar("""
        BEGIN:VCALENDAR
        BEGIN:VEVENT
        UID:fold
        SUMMARY:只读
        DTSTART:20271107T093000Z
        DTEND:20271108T123000Z
        END:VEVENT
        END:VCALENDAR
        """)
        var link = CalendarLink(.ics, name: "示例", endpoint: "https://test.invalid/ics")
        link.sourceZone = zone.identifier
        link.items = try calendar.expand(today: today, zone: zone).items
        let cached = try JSONDecoder().decode(CalendarLink.self, from: JSONEncoder().encode(link))
        let rows = CalendarHub.rows([cached], today: today, zone: zone.identifier)
        check(rows[today]?.first?.startInstant == second && rows[today]?.first?.minute == 90,
              "read-only ICS retains the second 01:30 through cache and projection")
        let continuation = rows[today.adding(days: 1)]?.first
        check(continuation != nil && continuation?.startInstant == nil && continuation?.minute == nil,
              "continuation must not repeat original start")
        let legacy = Data(#"{"title":"旧缓存","start":{"year":2027,"month":11,"day":7},"end":{"year":2027,"month":11,"day":7},"minute":90}"#.utf8)
        let old = try JSONDecoder().decode(FeedEvent.self, from: legacy)
        check(old.startInstant == nil && old.minute == 90, "previous read-only cache remains decodable")
        var pull = CalendarPull()
        let event: JSONObject = ["event_id":"meeting", "summary":"例会", "has_more_attendee":true,
            "start_time":["timestamp":String(Int(second.timeIntervalSince1970))],
            "end_time":["timestamp":String(Int(second.timeIntervalSince1970) + 600)]]
        try FeishuClient.project(event, today: today, zone: zone, into: &pull)
        check(pull.feed.first?.startInstant == second, "read-only Feishu exception keeps its precise start")
    }

    private static func zoneTests() throws {
        let zone = TimeZone(identifier:"Asia/Shanghai")!
        let date = Day(2027,3,14)
        let rules = """
        BEGIN:VTIMEZONE
        TZID:Six/Nine
        BEGIN:DAYLIGHT
        DTSTART:20200308T020000
        TZOFFSETFROM:-0800
        TZOFFSETTO:-0700
        RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU
        END:DAYLIGHT
        BEGIN:STANDARD
        DTSTART:20201101T020000
        TZOFFSETFROM:-0700
        TZOFFSETTO:-0800
        RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU
        END:STANDARD
        END:VTIMEZONE
        """
        func doc(_ name:String,_ stamp:String,_ extra:String = "",_ definition:String = "") throws -> ICalendar {
            try ICalendar("BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:case\nSUMMARY:测试\nDTSTART;TZID=\(name):\(stamp)\n\(extra)\nEND:VEVENT\n\(definition)\nEND:VCALENDAR")
        }
        let recurrence = try doc("Six/Nine","20270313T100000",
            "RRULE:FREQ=DAILY;COUNT=3\nEXDATE;TZID=Six/Nine:20270315T100000\nRDATE;TZID=Six/Nine:20270316T100000",rules)
        let items = try recurrence.expand(today:date,zone:ICStamp.utc).items
        check(items.map(\.minute) == [1080,1020,1020] && items.last?.start == Day(2027,3,16),"custom DST recurrence with exclusions")
        for (wall,utc) in [("20271107T013000","20271107T083000"),("20271107T023000","20271107T103000"),
                           ("20270314T023000","20270314T103000")] {
            let val = try doc("Six/Nine",wall,"",rules).events[0].timing(zone:zone).0.instant()
            check(CalendarWire.stamp(val) == utc,"custom fold and gap \(wall)")
        }
        let fixed = "BEGIN:VTIMEZONE\nTZID:Asia/Shanghai\nBEGIN:STANDARD\nDTSTART:19700101T000000\nTZOFFSETFROM:+0900\nTZOFFSETTO:+0900\nEND:STANDARD\nEND:VTIMEZONE"
        let override = try doc("Asia/Shanghai","20270314T100000","DTEND;TZID=Asia/Shanghai:20270314T103000",fixed)
        let projection = CalendarWire.project(override,today:date,zone:zone)
        let feed = try override.expand(today:date,zone:zone)
        check(projection?.minute == 540 && feed.items.first?.minute == 540,"file definition wins over IANA")
        let berlin = try doc("W. Europe Standard Time","20270314T100000")
        check(CalendarWire.project(berlin,today:date,zone:zone)?.minute == 1020,"Windows TZID")
        let ambiguous = try doc("Asia/Shanghai","20270314T100000","",fixed+"\n"+fixed)
        let unusable = try? ambiguous.expand(today:date,zone:zone)
        check(unusable == nil && CalendarWire.project(ambiguous,today:date,zone:zone) == nil,"duplicate definition leaves previous cache")
        let unknown = try doc("Unknown/Zone","20270314T100000")
        check((try? unknown.expand(today:date,zone:zone)) == nil,"no guessed time zone")
        let la = TimeZone(identifier:"America/Los_Angeles")!
        let gap = try doc("Pacific Standard Time","20270314T023000").events[0].timing(zone:zone).0.instant()
        check(CalendarWire.stamp(gap) == "20270314T103000","system TZID uses pre-gap offset for missing source hour")
        let wire = try CalendarWire("每年 07-15|09:00 年度",today:date,zone:la)
        let exported = try ICalendar(wire.calendar(key:"annual"))
        check(CalendarWire.project(exported,today:date,zone:la)?.line == wire.entry.line,"own VTIMEZONE including RDATE")
    }

    private static func migrationAndBridge(_ root:URL,_ almanac:Almanac) throws {
        let target = AgendaEntry.parse("倒数 2027-01-01|元旦")!
        let hash = BackupArchive.digest(Data("20270101|元旦".utf8)).uppercased()
        func migrate(_ values:String) throws -> BackupArchive {
            let settings = "WidgetTarget=\(hash)\nWidgetToday=True\nWidgetTodayStyle=True,True,False,True,90,130,110,24\nWidgetMonthDimensions=352,320\nWidgetColumn=201\nQuotaNormalColor=#123456\nQuotaWarningColor=#abcdef\nMainTzId=W. Europe Standard Time\n"+values
            let text = "# ChinaClock 配置备份 v1\n[settings]\n"+settings+"\n[agenda]\n"+target.line+"\n"
            var base = PortablePreferences()
            base.alerts.lead = 10
            return try BackupArchive(Data(text.utf8),base:base)
        }
        for n in [1,3] {
            let copy = try migrate("RemindAdvanceMinutes=\(n)\nWidgetQuickKey=Q\nWidgetPeekKey=P")
            let p = copy.content.preferences
            check(p.alerts.lead == n && p.widgets.target == target.id && p.clock.primary == "Europe/Berlin","Windows lead and hashed target")
            check(p.widgets.column == [.month,.today,.countdown] && p.widgets.today.independent &&
                p.widgets.today.size == 130 && p.widgets.today.typeSize == 110 && p.widgets.today.radius == 24 &&
                p.widgets.today.interaction.passThrough && p.widgets.today.interaction.opacity == 0.9 &&
                p.widgets.month.manual == CGSize(width:352,height:320),"single card preferences")
            check(p.quota.normal == 0x123456 && p.quota.low == 0xabcdef && p.widgets.quickKey == "Q" &&
                p.widgets.peekKey == "P" && copy.retained.isEmpty,"keys and quota colors")
        }
        let conflicts = try migrate("WidgetPeekKey=C\nHotkeyEnabled=True\nWidgetTarget=invalid")
        check(conflicts.retained.count == 2 && conflicts.content.preferences.widgets.peekKey == "K","conflicts keep Mac preferences")
        let old = try JSONDecoder().decode(ReminderOptions.self,from:Data(#"{"enabled":true,"lead":0,"morning":540}"#.utf8))
        let today = Day(2026,12,25), zone = TimeZone(identifier:"Asia/Shanghai")!
        let cal = AgendaCalendar(almanac:almanac,holidays:try HolidaySchedule(resources:Bundle.main.resourceURL!,cache:nil),overrides:[:],zone:zone)
        let now = today.instant(0,in:zone)!
        var plan = ReminderPlan(calendar:cal,options:old)
        let span = AgendaEntry.parse("2026-12-26 2026-12-28|09:30 展会")!
        check(plan.notices([span],after:now).count == 1,"existing installations only notify on first day")
        plan.options.repeatSpans = true
        check(plan.notices([span],after:now).map(\.day.day) == [26,27,28],"daily span option")
        let url = root.appendingPathComponent("phase9-mcp.txt")
        let raw = "每年 01-15|家人生日\n农历 01-01|拜年\n2026-12-26|09:30 例会\n2026-12-27|09:30 例会\n\(span.line)\n"
        try raw.write(to:url,atomically:true,encoding:.utf8)
        let bridge = AgendaBridge(url:url,almanac:almanac,readOnly:false)
        func call(_ name:String,_ args:JSONObject) throws -> String {
            try bridge.call("agenda_"+name,args,now:now,zone:zone)
        }
        let solar = try call("search",["query":"生日"])
        let lunar = try call("search",["query":"拜年"])
        check(solar.contains("2027-01-15") && lunar.contains("2027-02-06"),"next anniversary in calendar dates")
        let test = try call("add",["date":"2026-12-28","time":"9:30","text":"面谈","dry_run":true])
        check(test.contains("09:30 面谈"),"accept unpadded hour")
        for (op,args) in [("delete",["query":"例会"]),("add",["date":"2026-12-26","time":"9:30","text":"例会"])] {
            do { _ = try call(op,args); fatalError("must not write") }
            catch let err as AgendaIssue {
                check(err.message.contains("ref=2026-12-26|09:30 例会") &&
                    (op == "add" || err.message.contains("ref=2026-12-27|09:30 例会")),"actionable ref on \(op)")
            }
        }
        let after = try String(contentsOf:url,encoding:.utf8)
        check(after == raw,"MCP candidates leave file alone")
    }
}
