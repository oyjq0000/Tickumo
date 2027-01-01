import Foundation
import CryptoKit

private actor TestPeer {
    var dav = [String:String]()
    var feishu = [String:JSONObject]()
    var attendeeList: [JSONObject] = []
    var detailVideo: JSONObject?
    func setAttendees(_ items:[JSONObject]) { attendeeList = items }
    func setDetailVideo(_ video:JSONObject?) { detailVideo = video }
    var writes = 0
    var badList = false
    func breakList() { badList = true }
    func send(_ req:URLRequest) throws -> CalendarReply {
        let url = req.url!, path = url.path, method = req.httpMethod!
        func reply(_ text:String = "",_ status:Int = 200) -> CalendarReply { CalendarReply(status:status,bytes:Data(text.utf8)) }
        func json(_ data:JSONObject) throws -> CalendarReply {
            try CalendarReply(status:200,bytes:JSONSerialization.data(withJSONObject:["code":0,"data":data] as JSONObject))
        }
        func xml(_ content:String) -> CalendarReply {
            reply("<d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">"+content+"</d:multistatus>",207)
        }
        func row(_ href:String,_ content:String) -> String {
            "<d:response><d:href>"+href+"</d:href><d:propstat><d:prop>"+content +
            "</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>"
        }
        if url.host == "cal.test" {
            precondition(req.value(forHTTPHeaderField:"Authorization")?.hasPrefix("Basic ") == true)
            switch method {
            case "PROPFIND":
                if path == "/bad" { return xml(row("/bad","<d:current-user-principal><d:href>https://foreign.test/</d:href></d:current-user-principal>")) }
                if path == "/home" { return xml(row("/home/tick/","<d:displayname>刻豆</d:displayname><d:resourcetype><c:calendar/></d:resourcetype>")) }
                return xml(row("/","<c:calendar-home-set><d:href>/home/</d:href></c:calendar-home-set>"))
            case "REPORT":
                if badList { return xml("") }
                return xml(dav.map { key,value in row(key,"<d:getetag>\"v1\"</d:getetag><c:calendar-data><![CDATA[\(value)]]></c:calendar-data>") }.joined())
            case "GET": return reply(dav[path] ?? "", dav[path] == nil ? 404 : 200)
            case "PUT":
                if dav[path] == nil { precondition(req.value(forHTTPHeaderField:"If-None-Match") == "*") }
                else { precondition(req.value(forHTTPHeaderField:"If-Match") == "\"v1\"") }
                dav[path] = String(decoding:req.httpBody!,as:UTF8.self)
                writes += 1
                return reply("",201)
            case "DELETE":
                precondition(req.value(forHTTPHeaderField:"If-Match") == "\"v1\"")
                dav[path] = nil
                writes += 1
                return reply("",204)
            default: preconditionFailure("unexpected DAV request")
            }
        }
        precondition(url.host == "open.feishu.cn")
        if path.hasSuffix("/internal") { return reply(#"{"code":0,"tenant_access_token":"token"}"#) }
        precondition(req.value(forHTTPHeaderField:"Authorization") == "Bearer token")
        var body = try req.httpBody.map { try JSONSerialization.jsonObject(with:$0) as! JSONObject } ?? [:]
        if path.hasSuffix("/batch_get_id") { return try json(["user_list":[["user_id":"user"]]]) }
        if path.hasSuffix("/calendars") { return try json(["calendar":["calendar_id":"cid"]]) }
        if path.hasSuffix("/acls") { precondition(body.object("scope").text("user_id") == "user"); return try json([:]) }
        if path.hasSuffix("/attendees") { return try json(["items":attendeeList,"has_more":false]) }
        if path.hasSuffix("/events") {
            if method == "POST" {
                precondition(url.query?.contains("idempotency_key=") == true)
                let id = "id\(writes)"
                body["event_id"] = id
                body["description_rich"] = body["description"]
                feishu[id] = body
                writes += 1
                return try json(["event":body])
            }
            precondition(url.query?.contains("anchor_time=1") == true)
            if badList { return try json(["items":[],"has_more":true]) }
            if url.query?.contains("page_token=") != true { return try json(["items":[],"has_more":true,"page_token":"second+page"]) }
            // Live Feishu list responses have an empty URL wrapper absent from GET by ID.
            let listed = feishu.values.map { $0.merging(["vchat":["meeting_url":""]]) { old,_ in old } }
            return try json(["items":listed,"has_more":false])
        }
        let id = url.lastPathComponent
        if method == "DELETE" { feishu[id] = nil; writes += 1; return try json([:]) }
        if method == "PATCH" { feishu[id]?.merge(body) { _,new in new }; writes += 1 }
        guard var event = feishu[id] else { return reply(#"{"code":193001}"#) }
        event["vchat"] = detailVideo
        return try json(["event":event])
    }
}

extension CalendarTests {
    static func connectionTests(temp:URL,resources:URL,almanac:Almanac) throws {
        let root = temp.appendingPathComponent("connections")
        try FileManager.default.createDirectory(at:root,withIntermediateDirectories:true)
        let zone = TimeZone(identifier:"Asia/Shanghai")!,today = Day(2027,2,6)
        let date = today.instant(600,in:zone)!
        let url = root.appendingPathComponent("agenda.txt")
        let bridge = AgendaBridge(url:url,almanac:almanac,readOnly:false)
        let read = AgendaBridge(url:url,almanac:almanac,readOnly:true)
        let binary = "/Applications/我的 日历.app/Contents/MacOS/Tickumo"
        let home = "/Users/Example/工作 日程"
        let queryPrompt = AgendaBridge.setupPrompt(readOnly:true, executable:binary, dataDirectory:nil)!
        let editPrompt = AgendaBridge.setupPrompt(readOnly:false, executable:binary, dataDirectory:home)!
        for prompt in [queryPrompt,editPrompt] {
            check(prompt.hasPrefix("请") && !prompt.contains("mcpServers") && prompt.contains("china-clock") &&
                  prompt.contains("stdio") && prompt.contains("\n" + binary + "\n") && prompt.contains("--mcp") &&
                  prompt.contains("tools/list"), "MCP prompt names the service, executable and connection check")
        }
        check(queryPrompt.contains("--read-only") && !queryPrompt.contains("CHINA_CLOCK_DATA_DIR"), "read-only prompt and standard data location")
        check(!editPrompt.contains("--read-only") && editPrompt.contains("dry_run") && editPrompt.contains("CHINA_CLOCK_DATA_DIR")
              && editPrompt.contains("\n" + home + "\n"), "read-write prompt with explicit data location")
        check(AgendaBridge.setupPrompt(readOnly:true, executable:binary, dataDirectory:"/a\nnext") == nil, "reject multiline path in prompt")
        func call(_ name:String,_ args:JSONObject) throws -> String { try bridge.call("agenda_"+name,args,now:date,zone:zone) }
        let add:JSONObject = ["date":today.iso,"time":"11:00","text":"预约"]
        check(FeishuClient.phone(" +86 138-0000-1234 ") == "+8613800001234" &&
              FeishuClient.phone("+1 (202) 555-0132") == "+12025550132" &&
              FeishuClient.phone("1380000123") == nil && FeishuClient.phone("1380000123x") == nil &&
              FeishuClient.recipient("13800001234") == "手机尾号 1234","validate and mask share recipient")
        let draft = try call("add",add.merging(["dry_run":true]) { _,n in n })
        check(draft.contains("未写入") && !FileManager.default.fileExists(atPath:url.path),"MCP preview")
        let refused = try? read.call("agenda_add",add,now:date,zone:zone)
        check(refused == nil,"read-only MCP disallows writes")
        let list = Data(#"{"id":1,"jsonrpc":"2.0","method":"tools/list"}"#.utf8)
        check(read.handle(list)?.object("result").objects("tools").count == 3 && bridge.handle(list)?.object("result").objects("tools").count == 6,"tools list")
        check(read.handle(Data(#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#.utf8)) == nil,"notification")
        check(bridge.handle(Data(repeating:32,count:AgendaBridge.limit+1))?.object("error").number("code") == -32700,"MCP size")
        _ = try call("add",add)
        for (op,args) in [("next",[:]),("list",[:]),("search",["query":"预约"])] {
            let text = try call(op,args)
            check(text.contains("ref=2027-02-06|11:00 预约"),"MCP \(op)")
        }
        let ref = "2027-02-06|11:00 预约"
        do {
            _ = try call("list",["start":today.iso])
            check(false,"unexpected parameter accepted")
        } catch let error as AgendaIssue {
            check(error.message.contains("from") && error.message.contains("to"),"MCP list suggests correct date parameters")
        }
        let conflict = try call("add",["date":today.iso,"time":"11:00","text":"会面","dry_run":true])
        check(conflict.contains("已有其他本地日程") && !conflict.contains("预约"),"warn without disclosing other event")
        let previewRename = try call("update",["query":"约","text":"新标题","dry_run":true])
        let partialRemoval = try? call("delete",["query":"约"])
        let partialRename = try? call("update",["query":"约","text":"新标题"])
        check(previewRename.contains("原日程 " + ref) && !previewRename.contains("已有其他本地日程") && partialRemoval == nil && partialRename == nil &&
              AgendaFile(url:url).entries.first?.line == ref,"MCP partial match only safe for preview")
        check(AgendaBridge.needsInstallWarning(URL(fileURLWithPath:"/Volumes/Preview/Tickumo.app")) &&
              !AgendaBridge.needsInstallWarning(URL(fileURLWithPath:"/Applications/Tickumo.app")),"MCP path warning")
        let priorVersion = AgendaFile(url:url).fingerprint
        _ = try call("update",["ref":ref,"time":"12:00","advance_days":2])
        let updated = AgendaFile(url:url)
        check(updated.bridgeEdits(since:priorVersion,previous:[ref])[ref] == "提前 2 2027-02-06|12:00 预约","MCP edit linked to previous version")
        check(updated.bridgeEdits(since:"unrelated",previous:[ref]).isEmpty,"MCP hint cannot cross snapshots")
        for (name,args) in [("delete",["ref":ref]),("delete",[:]),("update",["query":"预约","text":"a\nb"]),
                            ("add",["date":"2027-02-29","text":"bad"]),("add",["date":today.iso,"text":"bad","dry_run":"true"])] {
            let result = try? call(name,args)
            check(result == nil,"MCP rejected \(name)")
        }
        _ = try call("delete",["query":"预约"])
        check(AgendaFile(url:url).entries.isEmpty && FileManager.default.fileExists(atPath:url.path+".bak"),"MCP removal and backup")

        let lunar = try call("add",["date":today.iso,"text":"新年","recurrence":"lunar_yearly"])
        check(lunar.contains("农历 01-01|新年"),"MCP converts Gregorian to lunar")
        let leap = try? call("add",["date":"2025-07-25","text":"闰月","recurrence":"lunar_yearly"])
        check(leap == nil,"MCP rejects lunar leap month")
        _ = try call("delete",["query":"新年"])
        let body = """
        BEGIN:VCALENDAR
        X-WR-CALNAME:课表
        BEGIN:VEVENT
        UID:weekly
        DTSTART;TZID=America/Los_Angeles:20270307T090000
        DTEND;TZID=America/Los_Angeles:20270307T100000
        RRULE:FREQ=WEEKLY;COUNT=4;BYDAY=SU
        EXDATE;TZID=America/Los_Angeles:20270321T090000
        SUMMARY:课
         程
        BEGIN:VALARM
        SUMMARY:不要显示
        END:VALARM
        END:VEVENT
        BEGIN:VEVENT
        UID:weekly
        RECURRENCE-ID;TZID=America/Los_Angeles:20270328T090000
        DTSTART;VALUE=DATE:20270330
        DTEND;VALUE=DATE:20270402
        SUMMARY:调课
        END:VEVENT
        BEGIN:VEVENT
        UID:unsupported
        DTSTART:20270206T110000Z
        RRULE:FREQ=HOURLY
        END:VEVENT
        END:VCALENDAR
        """
        let parsed = try ICalendar(body).expand(today:today,zone:zone)
        check(parsed.items.count == 3 && parsed.skipped == 1,"RRULE, EXDATE and rescheduled occurrence")
        check(parsed.items.map(\.minute) == [60,0,nil] && parsed.items[0].title == "课程","DST and nested VALARM")
        check(parsed.items.last?.end == Day(2027,4,1),"exclusive end")
        let unsafe = try? CalendarHTTP.url("http://test.invalid/secret",feed:true)
        check(unsafe == nil,"HTTPS only")
        let key = SymmetricKey(size:.bits256)
        let bulk = CalendarHub(vault: CalendarVault(file: root.appendingPathComponent("multi"), testingKey:key))
        let a = CalendarLink(.ics, name:"课程", endpoint:"https://example.invalid/1")
        var b = CalendarLink(.dav, name:"计划", endpoint:"https://example.invalid/2")
        bulk.configure(a)
        check(bulk.bulkAction == nil, "avoid redundant action for one subscription")
        bulk.configure(b)
        check(bulk.bulkAction == "全部刷新", "all read-only targets")
        b.writable = true
        bulk.configure(b)
        check(bulk.bulkAction == "全部同步", "make write capability visible")
        b.paused = true
        bulk.configure(b)
        check(bulk.manualTargets.map(\.id) == [a.id] && bulk.bulkAction == nil, "skip paused connection")
        var requests = [Bool]()
        let vault = CalendarVault(file:root.appendingPathComponent("links")) { create in
            requests.append(create)
            return key
        }
        let suite = UUID().uuidString, defaults = UserDefaults(suiteName:suite)!
        defer { defaults.removePersistentDomain(forName:suite) }
        let model = try ClockModel(resources:resources,defaults:defaults,cache:root,now:date,agendaURL:url)
        let hub = CalendarHub(vault:vault,http:CalendarHTTP { req in
            precondition(req.url?.scheme == "https")
            return CalendarReply(status:200,bytes:Data(body.utf8))
        })
        hub.start(model)
        check(requests.isEmpty,"no Keychain lookup without a vault")
        hub.addICS("webcal://cal.test/private-link",name:"",color:3)
        until("ICS subscription") { !hub.busy }
        check(hub.links.first?.name == "课表" && hub.links.first?.items == parsed.items,"ICS cache")
        check(model.rows(on:Day(2027,3,31)).first?.externalColor == 3 && model.agenda.entries.isEmpty,"read-only separate rows")
        let raw = try Data(contentsOf:vault.file)
        let restored = try vault.read()
        check(raw.range(of:Data("private-link".utf8)) == nil && restored.first?.items == parsed.items,"encrypted roundtrip")
        check(requests == [true],"new vault reuses the creation key")
        let badVault = CalendarVault(file:vault.file,testingKey:SymmetricKey(size:.bits256))
        let bad = try? badVault.read()
        check(bad == nil,"wrong key rejected")
        var attempts = 0
        let reopened = CalendarVault(file:vault.file) { create in
            check(!create,"existing vault must not create a new key")
            attempts += 1
            if attempts == 1 { throw AgendaIssue("denied") }
            if attempts == 2 { return SymmetricKey(size:.bits256) }
            return key
        }
        for _ in 0..<2 {
            let denied = try? reopened.read()
            let unchanged = try Data(contentsOf:vault.file)
            check(denied == nil && unchanged == raw,"denial and wrong keys leave the vault intact")
        }
        let reopenedLinks = try reopened.read()
        try reopened.write(reopenedLinks)
        let reread = try reopened.read()
        check(attempts == 3 && reread.first?.id == restored.first?.id,"retry caches only a verified key for this session")
        let rewrittenVault = try Data(contentsOf:vault.file)
        hub.disconnect(hub.links[0].id)
        let preserved = try Data(contentsOf:vault.file)
        check(hub.locked && !hub.links.isEmpty && preserved == rewrittenVault,"stale session cannot replace a rewritten vault")
        hub.start(model)
        check(!hub.locked && requests == [true,false],"retry verifies the current vault before further writes")
        hub.disconnect(hub.links[0].id)
        check(model.externalRows.isEmpty,"disconnect clears projected rows")
        let empty = try vault.read()
        check(empty.isEmpty && requests == [true,false,false],"last disconnect releases the session key")
        let untouched = try Data(contentsOf:vault.file)
        let fresh = CalendarVault(file:vault.file,testingKey:key)
        do { try fresh.write(restored); check(false,"unopened vault must not replace an existing file") }
        catch VaultFailure.invalid {}
        let originalBytes = try Data(contentsOf:vault.file)
        check(untouched == originalBytes,"unexpected existing vault preserved")
        let cipher = VaultCipher { _ in key }
        _ = try cipher.open(untouched)
        cipher.endSession()
        let interrupted = try? cipher.seal(Data(),create:false)
        check(interrupted == nil,"interrupted service never seals under a fresh key")

        let peer = TestPeer()
        let discovery = CalendarHub(vault: vault, http: CalendarHTTP { try await peer.send($0) })
        let settings = try ClockModel(resources: resources, defaults: defaults, cache: root, now: date, agendaURL: url, hub: discovery)
        var sample = CalendarLink(.dav, name: "", endpoint: "https://cal.test/")
        sample.account = "test"
        sample.secret = "test"
        settings.showSettings(.dav)
        discovery.discover(sample)
        settings.backFromSettings()
        until("cancelled calendar lookup") { !discovery.busy }
        check(discovery.catalog == nil && settings.settingsPage == .agenda, "late discovery cannot reopen a discarded form")
        settings.showSettings(.dav)
        discovery.discover(sample)
        until("new calendar lookup") { !discovery.busy }
        check(discovery.catalog?.choices.first?.dedicated == true, "new CalDAV form accepts its own result")
        settings.showToday()
        check(discovery.catalog != nil, "calendar does not clear lookup in independent settings")
        settings.endSettings()
        check(discovery.catalog == nil, "closing settings clears discovered calendars")

        let alarm = """
        BEGIN:VCALENDAR
        BEGIN:VEVENT
        UID:one
        DTSTART:20270206T020000Z
        DTEND:20270206T024500Z
        SUMMARY:甲
        LOCATION:展厅
        DESCRIPTION:保留信息
        BEGIN:VALARM
        SUMMARY:闹钟
        TRIGGER:-PT10M
        END:VALARM
        END:VEVENT
        END:VCALENDAR
        """
        let edited = try CalendarWire("2027-02-06|10:00 乙",today:today,zone:zone)
            .calendar(key:"ignored",previous:ICalendar(alarm),keepTimes:true)
        for field in ["UID:one","SUMMARY:乙","LOCATION:展厅","DESCRIPTION:保留信息","SUMMARY:闹钟","DTEND:20270206T024500Z"] {
            check(edited.contains(field),"preserve DAV \(field)")
        }
        let meeting = try ICalendar(alarm.replacingOccurrences(of:"LOCATION",with:"ATTENDEE"))
        check(CalendarWire.project(meeting,today:today,zone:zone) == nil,"meeting cannot be written")
        let cases = ["2027-02-07 2027-02-09|假期","提前 3 倒数 2027-02-08|23:45 回家",
                     "每年 02-29|09:00 纪念日","2027-02-06|"+String(repeating:"中文,;\\",count:12)]
        for line in cases {
            let wire = try CalendarWire(line,today:today,zone:zone)
            let text = wire.calendar(key:"one")
            let doc = try ICalendar(text)
            check(CalendarWire.project(doc,today:today,zone:zone)?.line == line,"DAV roundtrip \(line)")
            check(text.components(separatedBy:"\r\n").allSatisfy { $0.utf8.count <= 75 },"UTF8 folding")
            var event = try FeishuClient.body(wire)
            event["event_id"] = "id"
            var pull = CalendarPull()
            try FeishuClient.project(event,today:today,zone:zone,into:&pull)
            check(pull.remote["id"]?.record.line == line,"Feishu roundtrip \(line)")
        }

        var tagged = try FeishuClient.body(CalendarWire("2027-02-06|09:00 测试",today:today,zone:zone))
        tagged["event_id"] = "tagged"
        tagged["description_rich"] = tagged["description"]
        func projected(_ extra:JSONObject) throws -> CloudEvent {
            var pull = CalendarPull()
            try FeishuClient.project(tagged.merging(extra) { _,new in new },today:today,zone:zone,into:&pull)
            return pull.remote["tagged"]!
        }
        let plain = try projected([:])
        let listed = try projected(["vchat":["meeting_url":""]])
        check(plain.canRemove && listed.canRemove && plain.record == listed.record,"Feishu plain tag echo and empty video placeholder")
        let protected:[JSONObject] = [
            ["description_rich":"[刻豆]同步\n备注"], ["description_rich":"<b>[刻豆]同步</b>"],
            ["description_rich":["text":"备注"]], ["vchat":["meeting_url":"https://example.org/meeting"]],
            ["vchat":["meeting_url":"","vc_type":"vc"]], ["vchat":["meeting_url":"","other":true]],
            ["vchat":["meeting_url":false]], ["vchat":"unexpected"], ["attendees":[["is_organizer":false]]]
        ]
        for extra in protected {
            let changed = try projected(extra)
            check(!changed.canRemove && changed.record.revision != plain.record.revision,"Feishu preserves enriched events and revision evidence")
        }

        var finished = false
        Task {
            defer { finished = true }
            do {
                for kind in [LinkKind.dav,.feishu] { try await provider(kind,root:root,today:today,zone:zone) }
            } catch { fatalError("sync test: \(error)") }
        }
        until("sync tests",timeout:12) { finished }
    }

    private static func provider(_ kind:LinkKind,root:URL,today:Day,zone:TimeZone) async throws {
        let peer = TestPeer(),http = CalendarHTTP { try await peer.send($0) }
        var link = CalendarLink(kind,name:"刻豆",endpoint:"https://cal.test/")
        link.writable = true
        link.zone = zone.identifier
        link.account = "test"; link.secret = "test"
        if kind == .dav {
            var escaped = link
            escaped.endpoint += "bad"
            let bad = try? await DavClient(http:http,link:escaped).discover()
            check(bad == nil,"DAV prevents credential forwarding")
            let catalog = try await DavClient(http:http,link:link).discover()
            check(catalog.choices.first?.dedicated == true,"DAV discovery")
            link.endpoint = catalog.choices[0].url
        } else {
            link.mobile = "13800000000"
            let client = FeishuClient(http:http,link:link)
            let token = try await client.token(), user = try await client.user(token:token)
            link.endpoint = try await client.create(token:token)
            try await client.share(link.endpoint,user:user,token:token)
            check(link.endpoint == "cid","Feishu connect")
        }
        var file = AgendaFile(url:root.appendingPathComponent(kind.rawValue+".txt"))
        let old = AgendaEntry.parse("2027-02-06|09:00 测试")!,new = AgendaEntry.parse("2027-02-07|10:00 变更")!
        try file.commit(with:[old,AgendaEntry.parse("农历 01-01|本机")!,AgendaEntry.parse("每周 2027-02-06|周会")!])
        let sync = CalendarSync(http:http,zone:zone,today:today)
        let review = try await sync.run(link,file:file,approval:nil)
        let count = await peer.writes
        check(review.pending?.upload == 1 && count == 0,"first preview \(kind)")
        let wrong = try await sync.run(link,file:file,approval:"stale")
        check(wrong.pending != nil,"stale approval")
        var out = try await sync.run(link,file:file,approval:review.pending?.proof)
        try out.plan!.apply(to:&file)
        link = out.link
        check(link.records.count == 1 && link.records.values.first?.line == old.line,"uploaded \(kind)")
        let id = link.records.keys.first!
        if kind == .feishu {
            let client = FeishuClient(http:http,link:link)
            let pull = try await client.pull(token:"token",today:today,zone:zone)
            await peer.setDetailVideo(["meeting_url":"https://example.org/meeting"])
            for op in [SyncChange.update(id,new.line),.delete(id)] {
                do {
                    try await client.apply(op,from:pull,token:"token",today:today,zone:zone)
                    check(false,"Feishu blocks a video link added after listing")
                } catch let error as AgendaIssue { check(error.message.contains("版本已变化"),"Feishu reports revision drift") }
            }
            await peer.setDetailVideo(nil)
            await peer.setAttendees([["is_organizer":false]])
            do {
                try await client.apply(.delete(id),from:pull,token:"token",today:today,zone:zone)
                check(false,"Feishu blocks a new attendee")
            } catch let error as AgendaIssue { check(error.message.contains("参与者"),"Feishu reports attendee protection") }
            await peer.setAttendees([])
            let attempts = await peer.writes
            check(attempts == 1,"Feishu guarded operations never write")
        }
        var safety = CalendarPull()
        let otherLine = "2027-02-10|远端版本"
        let conflict = LinkRecord(line:otherLine,revision:"v2",path:"test")
        try safety.append(CloudEvent(id:id,record:conflict,canChange:true,canRemove:true))
        var localEdit = AgendaFile(url:root.appendingPathComponent(kind.rawValue+"-conflict.txt"))
        try localEdit.commit(with:[new])
        let both = try SyncPlan(link,file:localEdit,pull:safety)
        check(both.conflicts == 1 && both.insert == [otherLine] && both.remove.isEmpty && both.actions.count == 1,"preserve competing edits")
        try both.apply(to:&localEdit)
        check(Set(localEdit.entries.map(\.line)) == [new.line,otherLine],"both retained")
        var originalCloud = CalendarPull()
        try originalCloud.append(CloudEvent(id:id,record:link.records[id]!,canChange:true,canRemove:true))
        let lost = AgendaFile(url:root.appendingPathComponent("absent"))
        let restore = try SyncPlan(link,file:lost,pull:originalCloud)
        check(restore.actions.isEmpty && restore.review?.download == 1,"missing local file never signals delete")
        let otherZone = CalendarSync(http:http,zone:ICStamp.utc,today:today)
        let blocked = try? await otherZone.run(link,file:file,approval:nil)
        check(blocked == nil,"timezone changes suspend writes")
        let second = AgendaFile(url:root.appendingPathComponent(kind.rawValue+"-other.txt"))
        var other = link
        other.records = [:]; other.lastSuccess = nil
        let download = try await sync.run(other,file:second,approval:nil)
        check(download.pending?.download == 1,"download preview")
        var copy = second
        let apply = try await sync.run(other,file:second,approval:download.pending?.proof)
        try apply.plan!.apply(to:&copy)
        check(copy.entries.first?.line == old.line,"remote download")
        try file.commit(replacing:old,with:[new])
        link.editVersion = file.fingerprint
        link.edits = [old.line:new.line]
        out = try await sync.run(link,file:file,approval:nil)
        check(out.plan?.actions.count == 1 && out.link.records.keys.first == link.records.keys.first,"update in place")
        link = out.link
        try file.commit(replacing:new,with:[])
        out = try await sync.run(link,file:file,approval:nil)
        check(out.pending?.remoteDeletes == 1 && out.pending?.removals.first?.contains("变更") == true,"delete preview")
        let pending = out.pending!
        out = try await sync.run(link,file:file,approval:pending.proof)
        check(out.link.records.isEmpty && file.entries.count == 2,"confirmed deletion preserves local rules")
        let removed = try await sync.run(apply.link,file:copy,approval:nil)
        check(removed.pending?.localDeletes == 1,"remote disappearance reviewed")
        let total = await peer.writes
        check(total == 3,"one write per operation")
        try file.commit(with:[old])
        let refreshed = try await sync.run(out.link,file:file,approval:nil)
        await peer.breakList()
        let failed = try? await sync.run(refreshed.link,file:file,approval:nil)
        check(failed == nil,"partial list cannot erase entries")
    }
}
