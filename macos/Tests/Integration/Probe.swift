import Foundation
import Security

// The per-run loopback certificate never enters system trust or the shipped binary.
private final class LoopbackTLS: NSObject, URLSessionTaskDelegate {
    let certificate:SecCertificate
    init(_ path:String) throws {
        let data = try Data(contentsOf:URL(fileURLWithPath:path))
        guard let cert = SecCertificateCreateWithData(nil,data as CFData) else { throw URLError(.badURL) }
        certificate = cert
    }
    func urlSession(_ session:URLSession, didReceive challenge:URLAuthenticationChallenge,
        completionHandler:@escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        let space = challenge.protectionSpace
        guard space.host == "127.0.0.1", space.authenticationMethod == NSURLAuthenticationMethodServerTrust,
              let trust = space.serverTrust,
              SecTrustSetAnchorCertificates(trust,[certificate] as CFArray) == errSecSuccess,
              SecTrustSetAnchorCertificatesOnly(trust,true) == errSecSuccess,
              SecTrustEvaluateWithError(trust,nil) else {
            completionHandler(.cancelAuthenticationChallenge,nil)
            return
        }
        completionHandler(.useCredential,URLCredential(trust:trust))
    }
    func urlSession(_ session:URLSession,task:URLSessionTask,willPerformHTTPRedirection response:HTTPURLResponse,
                    newRequest request:URLRequest,completionHandler:@escaping (URLRequest?)->Void) {
        completionHandler(nil)
    }
}

/// Only the temporary loopback account can be written. No shared defaults, login or agenda.
@main struct IntegrationProbe {
    static let zone = TimeZone(identifier:"Asia/Shanghai")!
    static var today:Day { Day(Date(),zone:zone) }

    static func require(_ condition:Bool, _ label:String) throws {
        if !condition { throw AgendaIssue(label) }
    }

    static func main() async {
        do {
            let args = CommandLine.arguments
            let temp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
            try FileManager.default.createDirectory(at:temp,withIntermediateDirectories:true)
            defer { try? FileManager.default.removeItem(at:temp) }
            switch args[1] {
            case "dav": try await dav(temp,port:args[2])
            case "public": try await publicFeeds()
            case "accounts": try await accounts()
            default: exit(64)
            }
        } catch {
            // Avoid NSError URL/userInfo, which can include personal subscription tokens.
            print("FAIL —", (error as? AgendaIssue)?.message ?? "integration error \((error as NSError).code)")
            exit(1)
        }
    }

    static func dav(_ temp:URL,port:String) async throws {
        guard let number = UInt16(port), let password = ProcessInfo.processInfo.environment["TICKUMO_TEMP_DAV"],
              !password.isEmpty else { throw AgendaIssue("Use local-dav.py") }
        let tls = try ProcessInfo.processInfo.environment["TICKUMO_TEMP_CERT"].map(LoopbackTLS.init)
        let config = URLSessionConfiguration.ephemeral
        config.urlCredentialStorage = nil
        config.httpCookieStorage = nil
        let session = URLSession(configuration:config,delegate:tls,delegateQueue:nil)
        defer { session.invalidateAndCancel() }
        let http = CalendarHTTP { request in
            // Redirect only this test's requests. Production HTTPS and redirect checks stay active.
            guard let url = request.url, url.host == "127.0.0.1", url.port == Int(number), url.scheme == "https",
                  var parts = URLComponents(url:url,resolvingAgainstBaseURL:false) else { throw URLError(.badURL) }
            if tls != nil {
                let (data,response) = try await session.data(for:request)
                guard let result = response as? HTTPURLResponse else { throw URLError(.badServerResponse) }
                return CalendarReply(status:result.statusCode,bytes:data)
            }
            parts.scheme = "http"
            var local = request
            local.url = parts.url
            return try await CalendarHTTP.live(local)
        }
        var link = CalendarLink(.dav,name:"Test",endpoint:"https://127.0.0.1:\(number)/")
        link.account = "tickumo"
        link.secret = password
        let client = DavClient(http:http,link:link)
        guard let home = try await client.discover().home else { throw AgendaIssue("missing DAV home") }
        let collection = try await client.create(home:home)
        let choices = try await client.discover().choices
        try require(choices.contains { $0.dedicated && $0.url == collection.url },"collection discovery")
        link.endpoint = collection.url
        link.zone = zone.identifier
        link.writable = true
        let engine = CalendarSync(http:http,zone:zone,today:today)
        var file = AgendaFile(url:temp.appendingPathComponent("agenda.txt"))
        let original = AgendaEntry(title:"测试，下午茶",start:today.adding(days:1),minute:930)
        try file.commit(with:[original])
        func sync() async throws -> SyncOutcome { try await engine.run(link,file:file,approval:nil) }
        let preview = try await sync()
        try require(preview.pending?.upload == 1,"preview")
        let first = try await engine.run(link,file:file,approval:preview.pending?.proof)
        link = first.link
        guard link.records.count == 1, let id = link.records.keys.first,
              link.records[id]?.line == original.line else { throw AgendaIssue("create") }
        var readOnly = link
        readOnly.writable = false
        readOnly.records = [:]
        let items = try await DavClient(http:http,link:readOnly).pull(today:today,zone:zone).feed
        try require(items.count == 1 && items[0].title == original.title,"read-only REPORT")
        let writer = DavClient(http:http,link:link)
        let before = try await writer.pull(today:today,zone:zone)
        var edited = original
        edited.title = "修改，确认"
        try file.commit(replacing:original,with:[edited])
        link.edits = [original.line:edited.line]
        link.editVersion = file.fingerprint
        link = try await sync().link
        try require(link.records.count == 1 && link.records[id]?.line == edited.line,"conditional edit")
        var rejected = false
        do { try await writer.apply(.delete(id),from:before,today:today,zone:zone) }
        catch let issue as AgendaIssue { rejected = issue.message.contains("版本已变化") }
        try require(rejected,"stale ETag should fail")
        try file.commit(replacing:edited,with:[])
        let removal = try await sync()
        try require(removal.pending?.remoteDeletes == 1,"delete needs confirmation")
        try require(try await writer.pull(today:today,zone:zone).remote.count == 1,"preview mutated server")
        let result = try await engine.run(link,file:file,approval:removal.pending?.proof)
        try require(result.link.records.isEmpty && result.pending == nil,"confirmed delete")
        link = result.link
        // A second client adds an event, edits it, then removes it.
        try await writer.apply(.create("second",original.line),from:CalendarPull(),today:today,zone:zone)
        let download = try await sync()
        guard let importPlan = download.plan else { throw AgendaIssue("remote import") }
        try importPlan.apply(to:&file)
        link = download.link
        try require(file.entries.map(\.line) == [original.line],"download server addition")
        let remote = try await writer.pull(today:today,zone:zone)
        guard let key = remote.remote.keys.first else { throw AgendaIssue("remote ID") }
        try await writer.apply(.update(key,edited.line),from:remote,today:today,zone:zone)
        let update = try await sync()
        guard let patch = update.plan else { throw AgendaIssue("remote change") }
        try patch.apply(to:&file)
        link = update.link
        try require(file.entries.map(\.line) == [edited.line],"download server edit")
        let final = try await writer.pull(today:today,zone:zone)
        try await writer.apply(.delete(key),from:final,today:today,zone:zone)
        let review = try await sync()
        try require(review.pending?.localDeletes == 1 && file.entries.count == 1,"external deletion held for approval")
        let accepted = try await engine.run(link,file:file,approval:review.pending?.proof)
        try accepted.plan?.apply(to:&file)
        try require(file.entries.isEmpty && accepted.link.records.isEmpty,"confirmed local deletion")
        print("PASS — Radicale",tls == nil ? "HTTP" : "HTTPS","discovery, two-way create/edit/delete, stale ETag, deletion review")
    }

    static func publicFeeds() async throws {
        var failures = 0
        func report(_ name:String, _ work:() async throws -> String?) async {
            do {
                if let result = try await work() { print("PASS —",name,result) }
                else { print("SKIP —",name,"next year's schedule is still an empty placeholder") }
            }
            catch { failures += 1; print("FAIL —",name,error.localizedDescription) }
        }
        await report("GitHub releases") {
            let reply = try await CalendarHTTP.live(URLRequest(url:MacRelease.feed))
            _ = try MacRelease.latest(reply.checked().bytes)
            return "HTTP \(reply.status)"
        }
        let currentYear = today.year
        for year in currentYear...currentYear+1 {
            await report("holiday-cn \(year)") {
                let data = try await HolidaySchedule.download(year)
                // A successful fetch can return an unpublished next year.
                // Keep HTTP errors, invalid feeds and a missing current year fatal.
                do { return "\(try HolidaySchedule.parse(data,year:year).count) dates" }
                catch let error as URLError where year > currentYear && error.code == .fileDoesNotExist {
                    return nil
                }
            }
        }
        await report("Google public ICS") {
            let link = CalendarLink(.ics,name:"Public",endpoint:"https://calendar.google.com/calendar/ical/en.usa%23holiday%40group.v.calendar.google.com/public/basic.ics")
            let items = try await CalendarHTTP().feed(link,today:today,zone:zone).feed
            try require(!items.isEmpty,"empty ICS")
            return "\(items.count) rows"
        }
        try require(failures == 0,"\(failures) public feeds")
    }

    static func accounts() async throws {
        guard let file = ProcessInfo.processInfo.environment["TICKUMO_TEST_ACCOUNTS"] else {
            throw AgendaIssue("Missing TICKUMO_TEST_ACCOUNTS")
        }
        struct Account: Decodable { let service, endpoint, account, secret:String }
        let cases = try JSONDecoder().decode([Account].self,from:Data(contentsOf:URL(fileURLWithPath:file)))
        try require(!cases.isEmpty,"No test accounts")
        for test in cases {
            guard let kind = LinkKind(rawValue:test.service), kind != .ics else { throw AgendaIssue("Unknown test service") }
            var link = CalendarLink(kind,name:"Test",endpoint:test.endpoint)
            link.account = test.account
            link.secret = test.secret
            if kind == .dav {
                _ = try await DavClient(http:CalendarHTTP(),link:link).pull(today:today,zone:zone)
            } else {
                let client = FeishuClient(http:CalendarHTTP(),link:link)
                _ = try await client.pull(token:client.token(),today:today,zone:zone)
            }
            print("PASS —",kind.rawValue,"read only")
        }
    }
}
