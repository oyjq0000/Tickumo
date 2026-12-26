import Foundation

private final class DavNode {
    let name:String
    var children = [DavNode]()
    var text = ""
    init(_ name:String) { self.name = name }
    var value:String { text.trimmingCharacters(in:.whitespacesAndNewlines) }
    subscript(_ key:String) -> DavNode? { children.first { $0.name == key } }
}

private final class DavXML: NSObject, XMLParserDelegate {
    var stack = [DavNode("root")]
    static let invalid = AgendaIssue("CalDAV 返回的日历清单不完整，已停止同步。")
    func parser(_ parser:XMLParser,didStartElement name:String,namespaceURI:String?,qualifiedName:String?,
                attributes:[String:String]) {
        guard stack.count < 48 else { parser.abortParsing(); return }
        let node = DavNode(name)
        stack.last?.children.append(node)
        stack.append(node)
    }
    func parser(_ parser:XMLParser,didEndElement name:String,namespaceURI:String?,qualifiedName:String?) {
        if stack.count > 1 { stack.removeLast() }
    }
    func parser(_ parser:XMLParser,foundCharacters text:String) { stack.last?.text.append(text) }
    func parser(_ parser:XMLParser,foundCDATA bytes:Data) { stack.last?.text.append(String(decoding:bytes,as:UTF8.self)) }

    func rows(_ reply:CalendarReply) throws -> [(String,DavNode)] {
        let body = try reply.checked().string()
        guard reply.status == 207, !body.contains("<!DOCTYPE"), !body.contains("<!ENTITY"), !body.contains("\0") else { throw Self.invalid }
        let parser = XMLParser(data:reply.bytes)
        parser.shouldProcessNamespaces = true
        parser.shouldResolveExternalEntities = false
        parser.delegate = self
        guard parser.parse(), stack.count == 1, let root = stack[0]["multistatus"], root["error"] == nil else { throw Self.invalid }
        return try root.children.filter { $0.name == "response" }.map { row in
            guard let href = row["href"]?.value, !href.isEmpty, row["error"] == nil else { throw Self.invalid }
            let props = DavNode("prop")
            for stat in row.children where stat.name == "propstat" && stat["status"]?.value.split(separator:" ").dropFirst().first == "200" {
                if let prop = stat["prop"] { props.children += prop.children }
            }
            guard !props.children.isEmpty else { throw Self.invalid }
            return (href,props)
        }
    }
}

struct DavChoice: Identifiable {
    var name:String
    var url:String
    var id:String { url }
    var dedicated:Bool { name == "刻豆" }
}

struct DavCatalog {
    var home:String?
    var choices:[DavChoice]
}

struct DavClient {
    let http:CalendarHTTP
    let link:CalendarLink
    private let ns = #"xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav""#

    private func address(_ path:String,base:URL,inside:Bool = false) throws -> URL {
        let unsafe = AgendaIssue("CalDAV 返回的地址超出授权范围。")
        guard let absolute = URL(string:path,relativeTo:base)?.absoluteURL else { throw unsafe }
        let url = try CalendarHTTP.url(absolute.absoluteString)
        let host = url.host?.lowercased() ?? ""
        let apple = !inside && base.host == "caldav.icloud.com" && host.wholeMatch(of:#/p[0-9]+-caldav\.icloud\.com/#) != nil
        guard (base.host?.lowercased() == host || apple), (base.port ?? 443) == (url.port ?? 443) else { throw unsafe }
        if inside {
            let parent = base.path(percentEncoded:true).trimmingCharacters(in:CharacterSet(charactersIn:"/"))
            let prefix = parent.isEmpty ? "/" : "/\(parent)/"
            let full = url.path(percentEncoded:true)
            let name = String(full.dropFirst(prefix.count)).removingPercentEncoding ?? ""
            guard full.hasPrefix(prefix), !name.isEmpty, name != ".", name != "..",
                  !name.contains("/"), !name.contains("\\"), !name.contains("%") else { throw unsafe }
        }
        return url
    }

    private func request(_ method:String,_ url:URL,body:String? = nil,depth:String? = nil,
                         match:String? = nil,create:Bool = false,redirects:Int = 0) async throws -> (URL,CalendarReply) {
        guard !link.account.isEmpty, !link.account.contains(":"), !link.secret.isEmpty else { throw AgendaIssue("请填写账号和密码。") }
        var req = URLRequest(url:url)
        req.httpMethod = method
        req.setValue("Basic " + Data((link.account+":"+link.secret).utf8).base64EncodedString(),forHTTPHeaderField:"Authorization")
        req.setValue(depth,forHTTPHeaderField:"Depth")
        req.setValue(match,forHTTPHeaderField:"If-Match")
        if create { req.setValue("*",forHTTPHeaderField:"If-None-Match") }
        if let body {
            req.httpBody = Data(body.utf8)
            req.setValue(method == "PUT" ? "text/calendar; charset=utf-8" : "application/xml; charset=utf-8",forHTTPHeaderField:"Content-Type")
        }
        let reply = try await http.send(req)
        if method == "PROPFIND", [301,302,307,308].contains(reply.status), redirects < 3, let next = reply.headers["Location"] {
            return try await request(method,address(next,base:url),body:body,depth:depth,redirects:redirects+1)
        }
        return (url,reply)
    }

    private func lookup(_ url:URL,depth:String = "0") async throws -> (URL,[(String,DavNode)]) {
        let xml = "<d:propfind \(ns)><d:prop><d:displayname/><d:resourcetype/><d:current-user-principal/><c:calendar-home-set/></d:prop></d:propfind>"
        let (base,reply) = try await request("PROPFIND",url,body:xml,depth:depth)
        return (base,try DavXML().rows(reply))
    }

    func discover() async throws -> DavCatalog {
        func choices(_ rows:[(String,DavNode)], _ base:URL) throws -> [DavChoice] {
            try rows.compactMap { href,prop in
                guard prop["resourcetype"]?["calendar"] != nil else { return nil }
                let url = try address(href,base:base)
                return DavChoice(name:prop["displayname"]?.value ?? url.lastPathComponent,url:url.absoluteString)
            }
        }
        var (base,rows) = try await lookup(CalendarHTTP.url(link.endpoint))
        let direct = try choices(rows,base)
        if !direct.isEmpty { return DavCatalog(choices:direct) }
        if rows.first?.1["calendar-home-set"] == nil, let who = rows.first?.1["current-user-principal"]?["href"]?.value {
            (base,rows) = try await lookup(address(who,base:base))
        }
        guard let home = rows.first?.1["calendar-home-set"]?["href"]?.value else {
            throw AgendaIssue("未发现日历目录，请检查服务地址或直接输入日历集合地址。")
        }
        let (url,items) = try await lookup(address(home,base:base),depth:"1")
        return DavCatalog(home:url.absoluteString,choices:try choices(items,url))
    }

    func create(home:String) async throws -> DavChoice {
        let base = try address(home,base:CalendarHTTP.url(link.endpoint))
        let url = base.appendingPathComponent("tickumo-" + UUID().uuidString,isDirectory:true)
        let xml = "<c:mkcalendar \(ns)><d:set><d:prop><d:displayname>刻豆</d:displayname></d:prop></d:set></c:mkcalendar>"
        let (_,reply) = try await request("MKCALENDAR",url,body:xml,create:true)
        _ = try reply.checked()
        return DavChoice(name:"刻豆",url:url.absoluteString)
    }

    func pull(today:Day,zone:TimeZone) async throws -> CalendarPull {
        let base = try CalendarHTTP.url(link.endpoint)
        let range = ICalendar.range(today)
        guard let a = range.lowerBound.instant(0,in:zone),let b = range.upperBound.adding(days:1).instant(0,in:zone) else { throw ICStamp.invalid }
        let span = "start=\"\(CalendarWire.stamp(a))Z\" end=\"\(CalendarWire.stamp(b))Z\""
        let expand = link.writable ? "" : "<c:expand \(span)/>"
        let filter = link.writable ? "" : "<c:time-range \(span)/>"
        let xml = """
        <c:calendar-query \(ns)><d:prop><d:getetag/><c:calendar-data>\(expand)</c:calendar-data></d:prop>
        <c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT">\(filter)</c:comp-filter></c:comp-filter></c:filter></c:calendar-query>
        """
        let (_,reply) = try await request("REPORT",base,body:xml,depth:"1")
        let rows = try DavXML().rows(reply)
        var result = CalendarPull()
        var paths = Set<String>()
        for (href,prop) in rows {
            try Task.checkCancellation()
            let path = try address(href,base:base,inside:true).absoluteString
            guard paths.insert(path).inserted, let body = prop["calendar-data"]?.value else { throw DavXML.invalid }
            let doc = try ICalendar(body)
            guard let uid = doc.events.first?.uid, !uid.isEmpty, doc.events.allSatisfy({ $0.uid == uid }) else { throw DavXML.invalid }
            let rev = prop["getetag"]?.value ?? ""
            let canWrite = rev.wholeMatch(of:#/"[^"\r\n]+"/#) != nil
            let item = link.writable ? CalendarWire.project(doc,today:today,zone:zone) : nil
            if item == nil {
                let parsed = try doc.expand(today:today,zone:zone,allowEmpty:true)
                result.feed += parsed.items
                result.skipped += parsed.skipped
                guard result.feed.count <= 25000 else { throw DavXML.invalid }
            }
            if link.writable {
                var record = LinkRecord(line:item?.line ?? "",revision:rev,path:path)
                if item?.minute != nil { record.startUTC = try doc.events[0].timing(zone:zone).0.instant() }
                try result.append(CloudEvent(id:uid,record:record,canChange:item != nil && canWrite,
                                             canRemove:item != nil && canWrite,body:body))
            }
        }
        for (id,old) in link.records where !old.line.isEmpty && result.remote[id] == nil {
            let (_,response) = try await request("GET",address(old.path,base:base,inside:true))
            guard [404,410].contains(response.status) else { throw DavXML.invalid }
        }
        return result
    }

    func apply(_ op:SyncChange,from pull:CalendarPull,today:Day,zone:TimeZone) async throws {
        let base = try CalendarHTTP.url(link.endpoint)
        switch op {
        case .create(let key,let line,_):
            let body = try CalendarWire(line,today:today,zone:zone).calendar(key:key)
            let url = base.appendingPathComponent(key+".ics")
            let (_,reply) = try await request("PUT",url,body:body,create:true)
            _ = try reply.checked()
        case .update(let id,let line):
            guard let old = pull.remote[id],old.canChange,let prior = AgendaEntry.parse(old.record.line) else { throw DavXML.invalid }
            let doc = try ICalendar(old.body)
            let wire = try CalendarWire(line,today:today,zone:zone,duration:doc.events.first?.timing(zone:zone).1)
            let body = wire.calendar(key:id,previous:doc,keepTimes:CalendarWire.sameTimes(prior,wire.entry))
            guard try CalendarWire.project(ICalendar(body),today:today,zone:zone)?.line == line else { throw ICStamp.invalid }
            let (_,reply) = try await request("PUT",address(old.record.path,base:base,inside:true),body:body,match:old.record.revision)
            _ = try reply.checked()
        case .delete(let id):
            guard let old = pull.remote[id],old.canRemove else { throw DavXML.invalid }
            let (_,reply) = try await request("DELETE",address(old.record.path,base:base,inside:true),match:old.record.revision)
            _ = try reply.checked()
        }
    }
}
