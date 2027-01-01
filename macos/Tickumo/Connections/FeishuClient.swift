import Foundation

struct FeishuClient {
    struct MissingCalendar: LocalizedError {
        var errorDescription:String? { "找不到原飞书日历。请核对应用和访问权限，确认日历已删除后再重建。" }
    }
    let http:CalendarHTTP
    let link:CalendarLink
    private let root = "https://open.feishu.cn/open-apis/"
    private let calendars = "calendar/v4/calendars"
    static let incomplete = AgendaIssue("飞书返回的信息不完整，已停止同步。")
    private static let marker = #/^\[刻豆\](倒数)?(?:提前([1-9][0-9]?))?(每年)?(?:时宽1)?(?:同步)?$/#
    private func component(_ text:String) throws -> String {
        guard !text.isEmpty, text != ".", text != "..", let part = text.addingPercentEncoding(withAllowedCharacters:
            .alphanumerics.union(CharacterSet(charactersIn:"-._~"))) else { throw Self.incomplete }
        return part
    }
    private func call(_ path:String,_ token:String = "",method:String = "GET",body:JSONObject? = nil,
                      allowGone:Bool = false) async throws -> JSONObject {
        guard let url = URL(string:root+path) else { throw Self.incomplete }
        var request = URLRequest(url:url)
        request.httpMethod = method
        request.setValue("application/json; charset=utf-8",forHTTPHeaderField:"Content-Type")
        if !token.isEmpty { request.setValue("Bearer "+token,forHTTPHeaderField:"Authorization") }
        if let body { request.httpBody = try JSONSerialization.data(withJSONObject:body) }
        let response = try await http.send(request)
        let result = (try? JSONSerialization.jsonObject(with:response.bytes)) as? JSONObject
        let code = result?.number("code")
        if allowGone && (code == 193001 || code == 193003) { return [:] }
        // An individual event disappearing is not evidence that its calendar disappeared.
        let collectionRequest = path.contains("/events?") && method == "GET" || path.contains("/acls?")
        if code == 190007 { throw AgendaIssue("请在飞书开放平台添加机器人能力，发布应用后重试。") }
        if response.status == 401 || response.status == 403 {
            throw AgendaIssue("飞书授权失败，请检查应用凭据、日历权限及可用范围，再重试。")
        }
        if collectionRequest && (response.status == 404 || response.status == 410 ||
            (response.status < 500 && (code == 191000 || code == 191001 || code == 191003))) {
            throw MissingCalendar()
        }
        _ = try response.checked()
        guard let result, let code else { throw Self.incomplete }
        if path.contains("/acls?") && ["already exists","already exist","已存在","重复"].contains(where:result.text("msg").lowercased().contains) {
            return [:]
        }
        if code != 0 && token.isEmpty {
            throw AgendaIssue("飞书鉴权失败，请在「编辑」中更新 App ID 和 App Secret。")
        }
        guard code == 0 else {
            throw AgendaIssue("飞书请求失败（\(String(format:"%.0f",code))），请检查应用凭据、机器人及日历权限。")
        }
        if allowGone && result.object("data").object("event").isEmpty { throw Self.incomplete }
        return token.isEmpty ? result : result.object("data")
    }

    func token() async throws -> String {
        let obj = try await call("auth/v3/tenant_access_token/internal",method:"POST",
                                 body:["app_id":link.account,"app_secret":link.secret])
        guard !obj.text("tenant_access_token").isEmpty else { throw Self.incomplete }
        return obj.text("tenant_access_token")
    }
    static func phone(_ input:String) -> String? {
        let compact = input.trimmingCharacters(in:.whitespacesAndNewlines).filter { !" -()".contains($0) }
        let digits = compact.hasPrefix("+") ? compact.dropFirst() : compact[...]
        guard digits.allSatisfy({ $0.isASCII && $0.isNumber }) else { return nil }
        if compact.hasPrefix("+") && !compact.hasPrefix("+86") {
            return (7...15).contains(digits.count) && digits.first != "0" ? compact : nil
        }
        let local = compact.hasPrefix("+86") ? digits.dropFirst(2) : digits
        guard local.count == 11, local.first == "1" else { return nil }
        return compact
    }

    static func recipient(_ input:String) -> String {
        guard let value = phone(input) else { return "未核实的手机号" }
        return "手机尾号 " + value.suffix(4)
    }

    func user(token:String) async throws -> String {
        guard let number = Self.phone(link.mobile) else { throw AgendaIssue("请核对飞书手机号，国际号码请加国家代码。") }
        let result = try await call("contact/v3/users/batch_get_id?user_id_type=open_id",token,method:"POST",body:["mobiles":[number]])
        let users = result.objects("user_list")
        guard users.count == 1, let id = users.first?.text("user_id"), !id.isEmpty else {
            throw AgendaIssue("飞书未能确定唯一用户，请核对手机号和通讯录权限。")
        }
        return id
    }
    func create(token:String) async throws -> String {
        let result = try await call(calendars,token,method:"POST",body:["summary":"刻豆 · 日程","permissions":"private"])
        let id = result.object("calendar").text("calendar_id")
        let value = id.isEmpty ? result.text("calendar_id") : id
        guard !value.isEmpty else { throw Self.incomplete }
        return value
    }
    func share(_ calendar:String,user:String,token:String) async throws {
        _ = try await call(calendars+"/"+component(calendar)+"/acls?user_id_type=open_id",token,method:"POST",
                          body:["role":"writer","scope":["type":"user","user_id":user]])
    }
    private func collection() throws -> String { try calendars+"/"+component(link.endpoint)+"/events" }
    private func resource(_ id:String) throws -> String { try collection()+"/"+component(id) }
    private func event(_ id:String,token:String) async throws -> JSONObject? {
        let result = try await call(resource(id),token,allowGone:true)
        if result.isEmpty { return nil }
        let found = result.object("event")
        guard found.text("event_id") == id else { throw Self.incomplete }
        return found.text("status") == "cancelled" ? nil : found
    }

    // The list endpoint can insert {"meeting_url":""} where the detail endpoint
    // omits vchat. A URL, a type or any extra field is still revision evidence.
    private static func emptyVideoPlaceholder(_ value:Any?) -> Bool {
        guard let video = value as? JSONObject else { return false }
        return video.count == 1 && (video["meeting_url"] as? String) == ""
    }

    private static func noMeeting(_ value:Any?) -> Bool {
        if value == nil || value is NSNull { return true }
        guard let video = value as? JSONObject else { return false }
        return video.allSatisfy { field in
            switch field.key {
            case "vc_type": return ["","no_meeting"].contains(field.value as? String ?? "?")
            case "icon_type": return ["","default"].contains(field.value as? String ?? "?")
            case "meeting_url": return (field.value as? String) == ""
            default: return false
            }
        }
    }

    static func revision(_ event:JSONObject) throws -> String {
        var stable = event
        stable.removeValue(forKey:"app_link")
        if emptyVideoPlaceholder(stable["vchat"]) { stable.removeValue(forKey:"vchat") }
        let data = try JSONSerialization.data(withJSONObject:stable,options:.sortedKeys)
        return SyncPlan.digest([String(decoding:data,as:UTF8.self)])
    }

    private static func duration(_ event:JSONObject) -> TimeInterval? {
        guard let a = event.object("start_time").number("timestamp"),let b = event.object("end_time").number("timestamp") else { return nil }
        return b-a
    }
    static func body(_ wire:CalendarWire,old:JSONObject? = nil,prior:AgendaEntry? = nil) throws -> JSONObject {
        let item = wire.entry
        var fields:JSONObject = ["summary":item.title,"need_notification":false]
        var lines = (old?.text("description") ?? "").components(separatedBy:.newlines).filter {
            !$0.isEmpty && $0.wholeMatch(of:marker) == nil
        }
        var tag = "[刻豆]"
        if item.rule == .countdown { tag += "倒数" }
        if item.advance > 0 { tag += "提前\(item.advance)" }
        if item.rule.annual { tag += "每年" }
        lines.append(tag+"同步")
        if prior == nil || prior?.advance != item.advance || prior?.rule != item.rule {
            fields["description"] = lines.joined(separator:"\n")
        }
        if let prior {
            if CalendarWire.sameTimes(prior,item) { return fields }
            if prior.rule.annual { throw AgendaIssue("飞书年度系列请在飞书端改期。") }
        }
        if item.rule.annual { fields["recurrence"] = "FREQ=YEARLY" }
        if let start = wire.start,let end = wire.end {
            fields["start_time"] = ["timestamp":String(Int(start.timeIntervalSince1970)),"timezone":wire.zone.identifier]
            fields["end_time"] = ["timestamp":String(Int(end.timeIntervalSince1970)),"timezone":wire.zone.identifier]
        } else {
            fields["start_time"] = ["date":wire.day.iso]
            fields["end_time"] = ["date":wire.last.iso]
        }
        return fields
    }

    static func project(_ event:JSONObject,today:Day,zone:TimeZone,into result:inout CalendarPull) throws {
        let id = event.text("event_id")
        let title = event.text("summary")
        let a = event.object("start_time"), b = event.object("end_time")
        guard !id.isEmpty, !title.isEmpty else { throw Self.incomplete }
        let row:FeedEvent
        if let day = Day(iso:a.text("date")),let end = Day(iso:b.text("date")),day <= end {
            row = FeedEvent(title:title,start:day,end:end,minute:nil)
        } else {
            guard let start = a.number("timestamp"),let end = b.number("timestamp"),start <= end,
                  start >= -2208988800, end < 4160000000 else { throw Self.incomplete }
            let instant = Date(timeIntervalSince1970:start)
            row = FeedEvent(title:title,start:Day(instant,zone:zone),end:Day(Date(timeIntervalSince1970:max(start,end-1)),zone:zone),
                            minute:Day.minute(instant,in:zone), startInstant:instant)
        }
        let description = event.text("description")
        let mark = description.components(separatedBy:.newlines).compactMap { $0.wholeMatch(of:marker) }.first
        let raw = event.text("recurrence").uppercased()
        let recurrence = raw.hasPrefix("RRULE:") ? String(raw.dropFirst(6)) : raw
        let annual = !raw.isEmpty
        let meeting = event.bool("has_more_attendee") == true || event.objects("attendees").contains { $0.bool("is_organizer") != true }
        let representable = !meeting && event.bool("is_exception") != true && event.text("recurring_event_id").isEmpty &&
            (!annual || (CalendarWire.simpleAnnual(recurrence) &&
            (row.minute == nil || a.text("timezone") == zone.identifier) && (mark?.3 != nil || row.start <= today)))
        let entry = representable ? row.entry(annual:annual,countdown:mark?.1 != nil,
            advance:Int(mark?.2 ?? "0") ?? 0) : nil
        if entry == nil {
            let range = ICalendar.range(today)
            if row.end >= range.lowerBound && row.start <= range.upperBound { result.feed.append(row) }
            if annual { result.skipped += 1 }
        }
        var record = try LinkRecord(line:entry?.line ?? "",revision:revision(event),path:id)
        if entry?.minute != nil, let stamp = a.number("timestamp") {
            record.startUTC = Date(timeIntervalSince1970:stamp.rounded(.down))
        }
        let ordinary = ["","confirmed"].contains(event.text("status")) &&
            ["","default"].contains(event.text("visibility")) &&
            ["","busy"].contains(event.text("free_busy_status")) &&
            ["","none"].contains(event.text("attendee_ability")) &&
            [0,-1].contains(event.number("color") ?? 0)
        // Feishu can echo our plain synchronization tag into description_rich.
        // Rich content that is not an exact echo must still prevent deletion.
        let plainTag = description.wholeMatch(of:marker) != nil
        let rich = event["description_rich"]
        let tagOnly = rich == nil || rich is NSNull || (rich as? String) == "" ||
            (plainTag && (rich as? String) == description)
        let simple = ordinary && (description.isEmpty || plainTag) && tagOnly && noMeeting(event["vchat"]) &&
            ["location","reminders","attachments","event_check_in","schemas"].allSatisfy { key in
                event[key] == nil || event[key] is NSNull || (event[key] as? String) == "" ||
                (event[key] as? [Any])?.isEmpty == true || (event[key] as? JSONObject)?.isEmpty == true
            }
        try result.append(CloudEvent(id:id,record:record,canChange:entry != nil,canRemove:entry != nil && !annual && simple))
    }

    func confirmMissing(token:String) async throws -> Bool {
        do {
            let data = try await call(collection()+"?page_size=500&anchor_time=1",token)
            guard data["items"] is [JSONObject], data.bool("has_more") != nil else { throw Self.incomplete }
            return false
        } catch is MissingCalendar { return true }
    }

    func pull(token:String,today:Day,zone:TimeZone) async throws -> CalendarPull {
        var result = CalendarPull(), page = ""
        var seen = Set<String>(), ids = Set<String>()
        repeat {
            guard seen.insert(page).inserted,seen.count <= 100 else { throw Self.incomplete }
            var path = try collection()+"?page_size=500&anchor_time=1"
            if !page.isEmpty { path += try "&page_token="+component(page) }
            let data = try await call(path,token)
            guard let items = data["items"] as? [JSONObject], let more = data.bool("has_more") else { throw Self.incomplete }
            for event in items {
                let id = event.text("event_id")
                guard !id.isEmpty,ids.insert(id).inserted else { throw Self.incomplete }
                if event.text("status") != "cancelled" { try Self.project(event,today:today,zone:zone,into:&result) }
            }
            page = more ? data.text("page_token") : ""
            if more && page.isEmpty { throw Self.incomplete }
        } while !page.isEmpty
        for (id,old) in link.records where !old.line.isEmpty && result.remote[id] == nil {
            if let found = try await event(id,token:token) { try Self.project(found,today:today,zone:zone,into:&result) }
        }
        return result
    }

    func apply(_ op:SyncChange,from pull:CalendarPull,token:String,today:Day,zone:TimeZone) async throws {
        switch op {
        case .create(let key,let line,let exact):
            let wire = try CalendarWire(line,today:today,zone:zone,exact:exact)
            let data = try await call(collection()+"?idempotency_key="+key,token,method:"POST",body:Self.body(wire))
            guard !data.object("event").text("event_id").isEmpty else { throw Self.incomplete }
        case .update(let id,_),.delete(let id):
            let path = try resource(id)
            let list = try await call(path+"/attendees?page_size=10",token)
            guard list.bool("has_more") == false, let people = list["items"] as? [JSONObject],people.count <= 1,
                  people.allSatisfy({ $0.bool("is_organizer") == true }) else {
                throw AgendaIssue("飞书日程有其他参与者或参与人信息不完整，本轮未覆盖该事件。")
            }
            guard let prior = pull.remote[id], let live = try await event(id,token:token),
                  try Self.revision(live) == prior.record.revision else {
                throw AgendaIssue("飞书日程已移除或版本已变化，请重新同步。")
            }
            if case .update(_,let line) = op {
                guard prior.canChange, let original = AgendaEntry.parse(prior.record.line) else { throw Self.incomplete }
                let wire = try CalendarWire(line,today:today,zone:zone,duration:Self.duration(live))
                _ = try await call(path,token,method:"PATCH",body:Self.body(wire,old:live,prior:original))
            } else {
                guard prior.canRemove else { throw Self.incomplete }
                _ = try await call(path,token,method:"DELETE")
            }
        }
    }
}
