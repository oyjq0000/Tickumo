import SwiftUI

@MainActor
final class CalendarHub: ObservableObject {
    @Published private(set) var links = [CalendarLink]()
    @Published private(set) var reviews = [String:SyncReview]()
    @Published private(set) var messages = [String:String]()
    @Published private(set) var busy = false
    @Published private(set) var locked = false
    @Published var message = ""
    @Published var editing: String?
    @Published var catalog: DavCatalog?
    var feishuAttention: String? {
        guard let link = links.first(where:{ $0.kind == .feishu }) else { return nil }
        if link.missingCalendar == true { return "飞书日历无法访问" }
        if link.needsShare == true { return "飞书日历待修复共享" }
        if reviews[link.id] != nil { return "飞书同步待确认" }
        if !link.paused, let failure = link.failures?.first, failure.date > (link.lastSuccess ?? .distantPast) {
            return "飞书同步失败"
        }
        return nil
    }

    func requiresAction(_ link: CalendarLink) -> Bool {
        if link.missingCalendar == true || link.needsShare == true || link.restored == true || reviews[link.id] != nil {
            return true
        }
        guard !link.paused, let lastFailure = link.failures?.first else { return false }
        return lastFailure.date > (link.lastSuccess ?? .distantPast)
    }

    var needsAttention: Bool { locked || links.contains(where: requiresAction) }

    var displayedLinks: [CalendarLink] {
        // The status item links directly to Feishu issues. Keep the other sources in their saved order.
        let pending = links.filter(requiresAction)
        return pending.filter { $0.kind == .feishu } + pending.filter { $0.kind != .feishu }
            + links.filter { !requiresAction($0) }
    }

    // Closing the form must also invalidate an in-flight discovery response.
    private var discoveryID = UUID()
    private var discovered: CalendarLink?
    private var retry = [String:Date]()
    private var lastZone = ""
    private var starts = [String:Set<Date>]()
    func startsForZone(_ zone:String) -> [String:Set<Date>] {
        zone == lastZone ? starts : Self.reminderStarts(links,zone:zone)
    }
    static func reminderStarts(_ links:[CalendarLink], zone:String) -> [String:Set<Date>] {
        guard let active = links.first(where: { $0.writable && $0.zone == zone && $0.restored != true }) else { return [:] }
        var map = active.recoveryStarts ?? [:]
        for record in active.records.values where !record.line.isEmpty {
            if let date = record.startUTC { map[record.line,default:[]].insert(date) }
        }
        // A title edit pending upload still refers to the same remote instants.
        for (old,new) in active.edits {
            if let dates = map[old], let a = AgendaEntry.parse(old), let b = AgendaEntry.parse(new),
               CalendarWire.sameTimes(a,b) { map[new,default:[]].formUnion(dates) }
        }
        return map
    }
    private var due = Date.distantFuture
    private let vault: CalendarVault
    private let http: CalendarHTTP
    private weak var model: ClockModel?

    init(vault:CalendarVault,http:CalendarHTTP = CalendarHTTP()) {
        self.vault = vault
        self.http = http
    }

    func start(_ model:ClockModel) {
        guard !busy else { return }
        self.model = model
        #if TICKUMO_XPC
        busy = true
        message = ""
        Task { [vault] in
            // The first read may require the user's Keychain decision.
            let result = await Task.detached { try vault.read() }.result
            busy = false
            finishStart(result)
            model.onChange?()
        }
        #else
        finishStart(Result { try vault.read() })
        #endif
    }

    private func finishStart(_ result: Result<[CalendarLink], Error>) {
        do {
            links = try result.get()
            locked = false
            message = ""
            publish()
            tick()
        } catch { locked = true; message = Self.friendly(error) }
    }

    private static func friendly(_ error:Error) -> String {
        if let failure = error as? VaultFailure {
            switch failure {
            case .denied: return "无法访问刻豆的钥匙串项目，请解锁后重试。"
            case .invalid: return "连接文件已变化或无法验证，已保留原文件。请重新读取连接。"
            case .unavailable: return "无法验证或连接刻豆的日历密钥服务，请重试。若多次失败，请重新安装完整的刻豆应用。"
            case .directory: return "此预览版仅支持在默认数据目录使用第三方日历。请移除自定义数据目录设置后重启。"
            }
        }
        if let issue = error as? AgendaIssue { return issue.message }
        if error is FeishuClient.MissingCalendar { return error.localizedDescription }
        if error is URLError { return "无法连接服务，请检查网络和地址。上次缓存仍保留。" }
        return "无法完成操作，请检查日历响应、钥匙串与数据目录。"
    }

    func refreshCachedRows() { if model != nil { publish() } }

    // Persist the pause before replacing agenda.txt. A relaunch must not upload a restored copy.
    func pauseForRestore() throws {
        guard !busy && !locked else { throw AgendaIssue("请等同步结束或解锁连接，再还原备份。") }
        guard var link = links.first(where:\.writable) else { return }
        link.paused = true
        link.restored = true
        link.recoveryStarts = nil
        link.edits = [:]
        link.editVersion = nil
        link.syncedVersion = nil
        try upsert(link)
        reviews[link.id] = nil
        retry[link.id] = nil
        messages[link.id] = nil
        due = .distantFuture
    }

    func undoPause(_ prior:CalendarLink?) throws {
        if let prior { try upsert(prior) }
    }

    private func publish() {
        guard let model else { return }
        lastZone = model.agendaCalendar.zone.identifier
        let mapped = Self.reminderStarts(links,zone:lastZone)
        if mapped != starts {
            starts = mapped
            model.reminders?.refresh()
        }
        model.externalRows = Self.rows(links,today:model.today,zone:lastZone)
    }

    static func rows(_ links:[CalendarLink],today:Day,zone:String) -> [Day:[AgendaRow]] {
        var rows = [Day:[AgendaRow]]()
        let range = ICalendar.range(today)
        var count = 0
        for link in links where link.sourceZone == zone {
            for (index,event) in link.items.enumerated() {
                var date = max(range.lowerBound,event.start)
                while date <= min(range.upperBound,event.end) && count < 50000 {
                    let id = link.id + "-\(index)-" + date.iso
                    let item = AgendaRow(id:id,title:event.title,day:date,minute:date == event.start ? event.minute : nil,
                                         source:link.label,externalColor:link.color,
                                         startInstant:date == event.start ? event.startInstant : nil)
                    rows[date,default:[]].append(item)
                    date = date.adding(days:1)
                    count += 1
                }
            }
        }
        return rows
    }

    private func persist(_ next:[CalendarLink]) throws {
        guard !locked, next.filter(\.writable).count <= 1 else { throw AgendaIssue("同一时间只能启用一个双向日历。") }
        do { try vault.write(next) }
        catch let failure as VaultFailure {
            locked = true
            message = Self.friendly(failure)
            throw failure
        }
        links = next
        publish()
    }

    private func upsert(_ link:CalendarLink) throws {
        var next = links
        guard !links.contains(where:{ $0.id != link.id && $0.kind == link.kind && $0.endpoint == link.endpoint }) else {
            throw AgendaIssue("该日历已连接。")
        }
        if let index = next.firstIndex(where:{ $0.id == link.id }) { next[index] = link }
        else { next.append(link) }
        try persist(next)
    }

    private func perform(recordFor id:String? = nil,_ work:@escaping () async throws -> Void) {
        guard !busy, !locked else { return }
        message = ""
        busy = true
        Task {
            defer { busy = false; model?.onChange?() }
            do { try await work() }
            catch {
                message = Self.friendly(error)
                if let id { recordFailure(error,id:id) }
            }
        }
    }

    func addICS(_ url:String,name:String,color:Int) {
        perform { [self] in
            guard let model else { return }
            let path = try CalendarHTTP.url(url,feed:true)
            let link = CalendarLink(.ics,name:name.trimmingCharacters(in:.whitespacesAndNewlines),endpoint:path.absoluteString,color:color)
            let engine = CalendarSync(http:http,zone:model.agendaCalendar.zone,today:model.today)
            let outcome = try await engine.run(link,file:model.agenda,approval:nil)
            try upsert(outcome.link)
            if model.settingsPage == .ics {
                model.menuBar?.settings.showPreview(link.id)
            }
        }
    }

    private func recordFailure(_ error:Error,id:String) {
        guard !locked else { return }
        let safe = Self.friendly(error)
        messages[id] = safe
        guard var saved = links.first(where:{ $0.id == id }) else { return }
        if error is FeishuClient.MissingCalendar, saved.kind == .feishu {
            saved.missingCalendar = true
            reviews[id] = nil
        }
        let failure = ConnectionFailure(date:Date(),message:safe)
        saved.failures = [failure] + Array((saved.failures ?? []).prefix(4))
        do { try upsert(saved) }
        catch { message = "无法保存错误记录，请检查本机钥匙串。" }
    }

    func clearHistory(_ id:String) {
        guard !busy, var link = links.first(where:{ $0.id == id }) else { return }
        link.failures = nil
        do { try upsert(link) }
        catch { message = Self.friendly(error) }
    }

    /// Test edited credentials before replacing a working configuration. Changing
    /// a DAV collection must never carry its old UID/ETag map to another calendar.
    func edit(_ id:String,name:String,color:Int,endpoint:String,account:String,secret:String,mobile:String? = nil) {
        guard var draft = links.first(where:{ $0.id == id }), let model else { return }
        perform { [self] in
            let zone = model.agendaCalendar.zone
            let today = model.today
            draft.name = String(name.trimmingCharacters(in:.whitespacesAndNewlines).prefix(80))
            draft.color = color
            let oldEndpoint = draft.endpoint, oldAccount = draft.account
            do {
                switch draft.kind {
                case .ics:
                    draft.endpoint = try CalendarHTTP.url(endpoint,feed:true).absoluteString
                    if draft.endpoint != oldEndpoint || draft.name.isEmpty {
                        let engine = CalendarSync(http:http,zone:zone,today:today)
                        draft = try await engine.run(draft,file:model.agenda,approval:nil).link
                    }
                case .dav:
                    let url = try CalendarHTTP.url(endpoint)
                    let changed = url.absoluteString != oldEndpoint || account != oldAccount
                    guard !changed || !secret.isEmpty else {
                        throw AgendaIssue("更换地址或账号时请重新输入密码。")
                    }
                    draft.endpoint = url.absoluteString
                    draft.account = account
                    if !secret.isEmpty { draft.secret = secret }
                    if changed || !secret.isEmpty {
                        let dav = DavClient(http:http,link:draft)
                        let found = try await dav.discover()
                        guard let selected = found.choices.first(where:{ $0.url == draft.endpoint }),
                              !draft.writable || selected.dedicated else {
                            throw AgendaIssue("请输入日历集合的完整地址。双向同步仅允许「刻豆」日历。")
                        }
                        if changed {
                            draft.records = [:]
                            draft.edits = [:]
                            draft.editVersion = nil
                            draft.syncedVersion = nil
                            draft.lastSuccess = nil
                            draft.zone = zone.identifier
                            draft.items = []
                            draft.skipped = 0
                            if draft.name.isEmpty { draft.name = selected.name }
                        }
                        let pull = try await DavClient(http:http,link:draft).pull(today:today,zone:zone)
                        draft.items = pull.feed
                        draft.skipped = pull.skipped
                        draft.sourceZone = zone.identifier
                        if !draft.writable { draft.lastSuccess = Date() }
                    }
                case .feishu:
                    if let mobile, draft.needsShare == true {
                        guard let number = FeishuClient.phone(mobile) else { throw AgendaIssue("请核对飞书手机号。") }
                        draft.mobile = number
                    }
                    if !secret.isEmpty || account != oldAccount {
                        guard !secret.isEmpty,!account.isEmpty else { throw AgendaIssue("请填写完整的飞书应用凭据。") }
                        draft.account = account
                        draft.secret = secret
                        let client = FeishuClient(http:http,link:draft)
                        let token = try await client.token()
                        _ = try await client.pull(token:token,today:today,zone:zone)
                    }
                }
                if draft.endpoint == oldEndpoint, draft.account == oldAccount || draft.kind == .feishu {
                    preserveEdits(&draft)
                }
                try upsert(draft)
                reviews[id] = nil
                retry[id] = nil
                messages[id] = "已保存"
                editing = nil
                if draft.writable && !draft.paused { await refresh(id) }
            } catch {
                recordFailure(error,id:id)
                throw error
            }
        }
    }

    func discover(_ link:CalendarLink) {
        guard !busy, !locked else { return }
        resetDiscovery()
        let request = discoveryID
        perform { [self] in
            let result = try await DavClient(http:http,link:link).discover()
            guard request == discoveryID else { return }
            discovered = link
            catalog = result
        }
    }
    func resetDiscovery() { discoveryID = UUID(); catalog = nil; discovered = nil }

    func createCalendar() {
        guard let link = discovered,let home = catalog?.home else { return }
        perform { [self] in
            let choice = try await DavClient(http:http,link:link).create(home:home)
            catalog?.choices.append(choice)
        }
    }

    func saveDAV(_ choice:DavChoice,writable:Bool,color:Int) {
        guard var link = discovered, let model, catalog?.choices.contains(where:{ $0.url == choice.url }) == true,
              !writable || choice.dedicated else { return }
        link.endpoint = choice.url
        link.name = choice.name
        link.writable = writable
        link.zone = model.agendaCalendar.zone.identifier
        link.color = color
        perform { [self,link] in
            try upsert(link)
            resetDiscovery()
            await refresh(link.id)
        }
    }

    func recreateFeishu(_ id:String, replacing endpoint:String) {
        guard let link = links.first(where: { $0.id == id && $0.kind == .feishu }),
              link.endpoint == endpoint, link.missingCalendar == true, !endpoint.isEmpty else { return }
        connectFeishu(link,replacing:true)
    }

    private func preserveEdits(_ draft:inout CalendarLink) {
        guard let current = links.first(where:{ $0.id == draft.id && $0.endpoint == draft.endpoint }) else { return }
        draft.edits = current.edits
        draft.editVersion = current.editVersion
    }

    func connectFeishu(_ link:CalendarLink) { connectFeishu(link,replacing:false) }

    private func connectFeishu(_ link:CalendarLink,replacing:Bool) {
        guard let model, link.kind == .feishu, !links.contains(where:{ $0.writable && $0.id != link.id }) else {
            message = "已有双向日历，请先断开。"; return
        }
        perform(recordFor:link.id) { [self] in
            var next = link
            let client = FeishuClient(http:http,link:next)
            let token = try await client.token()
            if replacing {
                guard try await client.confirmMissing(token:token) else {
                    next.missingCalendar = nil
                    preserveEdits(&next)
                    try upsert(next)
                    messages[link.id] = "原日历仍可访问，未新建。可重新同步或修复共享。"
                    return
                }
                // A new calendar needs a new baseline. Never interpret its empty listing as
                // deletion of the previous calendar's events, or reuse old write approvals.
                next.recoveryStarts = Self.reminderStarts([next],zone:model.agendaCalendar.zone.identifier)
                next.endpoint = ""
                next.lastSuccess = nil
                next.records = [:]
                next.items = []
                next.skipped = 0
                next.syncedVersion = nil
                next.editVersion = nil
                next.edits = [:]
                next.sourceZone = ""
                next.missingCalendar = nil
            }
            let user = try await client.user(token:token)
            if next.endpoint.isEmpty {
                next.zone = model.agendaCalendar.zone.identifier
                next.writable = true
                next.needsShare = true
                try persist(links)
                next.endpoint = try await client.create(token:token)
                reviews[next.id] = nil
                retry[next.id] = nil
                // Save the calendar ID before sharing so a failed ACL can be retried in place.
                try upsert(next)
            }
            try await client.share(next.endpoint,user:user,token:token)
            preserveEdits(&next)
            next.needsShare = false
            next.missingCalendar = nil
            try upsert(next)
            await refresh(next.id)
        }
    }

    func configure(_ link:CalendarLink) {
        guard !busy else { return }
        do {
            try upsert(link)
            reviews[link.id] = nil
            messages[link.id] = nil
            retry[link.id] = nil
            if !link.paused {
                if link.restored == true { sync(link.id) } else { tick() }
            }
        } catch { message = Self.friendly(error) }
    }

    func disconnect(_ id:String) {
        guard !busy else { return }
        do {
            try persist(links.filter { $0.id != id })
            if links.isEmpty { vault.endSession() }
            messages[id] = nil
            reviews[id] = nil
            retry[id] = nil
            message = "已移除本机连接，双向日程仍保留在本地和云端。"
        } catch { message = Self.friendly(error) }
    }

    func sync(_ id:String,approval:String? = nil) {
        perform { [self] in await refresh(id,approval:approval) }
    }
    var manualTargets: [CalendarLink] {
        links.filter { !$0.paused && $0.needsShare != true && reviews[$0.id] == nil }
    }

    var bulkAction: String? {
        let targets = manualTargets
        guard targets.count > 1 else { return nil }
        return targets.contains(where: \.writable) ? "全部同步" : "全部刷新"
    }

    func syncAll() {
        let targets = manualTargets
        perform { [self] in for target in targets { await refresh(target.id) } }
    }

    private func refresh(_ id:String,approval:String? = nil) async {
        guard !locked, let model, let link = links.first(where:{ $0.id == id }), !link.paused,link.needsShare != true else { return }
        let engine = CalendarSync(http:http,zone:model.agendaCalendar.zone,today:model.today)
        messages[id] = "正在读取…"
        reviews[id] = nil
        model.reloadAgenda()
        var file = model.agenda
        do {
            var outcome = try await engine.run(link,file:file,approval:approval)
            guard engine.zone == model.agendaCalendar.zone else { throw AgendaIssue("时区已变化，请重新同步。") }
            if link.missingCalendar == true {
                outcome.link.missingCalendar = nil
                if outcome.pending != nil { try upsert(outcome.link) }
            }
            reviews[id] = outcome.pending
            if outcome.pending != nil {
                messages[id] = approval == nil ? "等待确认" : "内容有变化，请重新确认"
                return
            }
            if let plan = outcome.plan {
                try plan.apply(to:&file)
                outcome.link.syncedVersion = file.fingerprint
                messages[id] = plan.conflicts > 0 ? "已同步，保留了 \(plan.conflicts) 项冲突，请核对。" : "已同步"
            } else { messages[id] = "已更新" }
            // Install the new UTC mapping before reconciling freshly downloaded agenda rows.
            defer { if outcome.plan != nil { model.reloadAgenda(imported:true) } }
            try upsert(outcome.link)
            retry[id] = nil
        } catch {
            retry[id] = Date().addingTimeInterval(300)
            recordFailure(error,id:id)
        }
    }

    func agendaChanged() {
        guard let link = links.first(where:\.writable) else { return }
        reviews[link.id] = nil
        due = Date().addingTimeInterval(2)
    }

    func recordEdit(_ original:AgendaEntry?,changes:[AgendaEntry],before:String,after:String) {
        guard var link = links.first(where:\.writable) else { return }
        agendaChanged()
        // A pull may be awaiting the network. Its stale file snapshot will be rejected.
        if link.editVersion != before { link.edits = [:] }
        if let original, original.syncEligible, changes.count == 1, let new = changes.first, new.syncEligible {
            let root = link.edits.first { $0.value == original.line }?.key ?? original.line
            link.edits[root] = new.line
        }
        guard !link.edits.isEmpty else { return }
        link.editVersion = after
        do { try upsert(link) } catch { message = Self.friendly(error) }
    }

    func tick() {
        guard let model, !busy, !locked, !links.isEmpty else { return }
        let zone = model.agendaCalendar.zone.identifier
        if zone != lastZone { publish() }
        let now = Date()
        let targets = links.filter { link in
            guard editing != link.id, !link.paused, link.missingCalendar != true, link.needsShare != true, reviews[link.id] == nil else { return false }
            if link.writable && zone != link.zone {
                messages[link.id] = "同步已暂停，请恢复主时区 \(link.zone)。"
                return false
            }
            if let at = retry[link.id] { return at <= now }
            return (link.writable && now >= due) || link.sourceZone != zone ||
                (link.lastSuccess ?? .distantPast).addingTimeInterval(Double(link.interval)*60) <= now
        }
        guard !targets.isEmpty else { return }
        if targets.contains(where:\.writable) { due = .distantFuture }
        perform { [self] in for target in targets { await refresh(target.id) } }
    }
}
