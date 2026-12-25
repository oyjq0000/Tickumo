import AppKit
import UserNotifications

extension PlannedNotice {
    func request(delayed: Bool = false) -> UNNotificationRequest {
        let content = UNMutableNotificationContent()
        content.title = String(title.prefix(180))
        content.body = detail
        content.categoryIdentifier = "TICKUMO_AGENDA"
        content.userInfo = ["event": key, "date": day.iso, "early": advance, "due": due.timeIntervalSince1970]
        if let occurrence { content.userInfo["startUTC"] = occurrence.timeIntervalSince1970 }
        var utc = Calendar(identifier: .gregorian)
        utc.timeZone = TimeZone(secondsFromGMT: 0)!
        var components = utc.dateComponents([.year,.month,.day,.hour,.minute,.second], from: due)
        components.timeZone = utc.timeZone
        let trigger = UNCalendarNotificationTrigger(dateMatching: components, repeats: false)
        return UNNotificationRequest(identifier: id + (delayed ? ".later" : ""), content: content, trigger: trigger)
    }

    static func read(_ request: UNNotificationRequest) -> PlannedNotice? {
        let fields = request.content.userInfo
        guard let key = fields["event"] as? String, let iso = fields["date"] as? String,
              let day = Day(iso: iso), let early = fields["early"] as? Bool,
              let due = fields["due"] as? Double else { return nil }
        return PlannedNotice(key: key, day: day, due: Date(timeIntervalSince1970: due),
                             title: request.content.title, detail: request.content.body, advance: early,
                             occurrence: (fields["startUTC"] as? Double).map(Date.init(timeIntervalSince1970:)))
    }
}

struct NoticeChanges {
    let removeDelivered: [String]
    let removePending: [String]
    let add: [PlannedNotice]
    let count: Int
    let next: Date?

    init(plan: ReminderPlan, entries: [AgendaEntry], pending: [UNNotificationRequest],
         delivered: [UNNotificationRequest], now: Date, fresh: Set<String> = []) {
        // The permission test has no agenda row and must survive a concurrent refresh.
        let pending = pending.filter { $0.identifier.hasPrefix(PlannedNotice.prefix) }
        let delivered = delivered.filter { $0.identifier.hasPrefix(PlannedNotice.prefix) }
        let keyMap = Dictionary(uniqueKeysWithValues: entries.map { ($0.id, $0) })
        func valid(_ request: UNNotificationRequest) -> Bool {
            guard let old = PlannedNotice.read(request), let item = keyMap[old.key] else { return false }
            return plan.valid(old,for:item)
        }
        let later = pending.filter {
            $0.identifier.hasSuffix(".later") && valid($0) && (PlannedNotice.read($0)?.due ?? .distantPast) > now
        }
        let existing = Dictionary(uniqueKeysWithValues: pending.map { ($0.identifier, $0) })
        let future = Set(pending.compactMap { request -> String? in
            guard let old = PlannedNotice.read(request), old.due > now else { return nil }
            return request.identifier
        })
        let fired = Set(delivered.map(\.identifier))
        let wanted = plan.notices(entries, after: now, fresh: fresh, pending: future)
            .filter { !fired.contains($0.id) }.prefix(max(0, ReminderPlan.limit - later.count))
        let keys = Set(wanted.map(\.id) + later.map(\.identifier))
        removeDelivered = delivered.filter { !valid($0) }.map(\.identifier)
        removePending = pending.map(\.identifier).filter { !keys.contains($0) }
        add = wanted.filter { notice in
            guard let request = existing[notice.id] else { return true }
            return PlannedNotice.read(request)?.due != notice.due
        }
        count = keys.count
        let delayed = later.compactMap { PlannedNotice.read($0)?.due }.filter { $0 > now }.min()
        next = [wanted.first?.due, delayed].compactMap { $0 }.min()
    }
}

/// Keep the system's pending requests across launches. Only reconcile requests owned by Tickumo.
/// Notification actions may launch a new process, so their validity is checked against the file.
@MainActor
final class ReminderService: NSObject, UNUserNotificationCenterDelegate {
    private let center = UNUserNotificationCenter.current()
    private weak var model: ClockModel?
    var open: ((Day) -> Void)?
    private var updating = false
    private var queued = false
    private var nextCheck = Date.distantFuture
    private var fresh = Set<String>()
    private var cueTimer: Timer?
    private var lastCue = Date.distantPast

    init(_ model: ClockModel) {
        self.model = model
        super.init()
        center.delegate = self
        let later = UNNotificationAction(identifier: "LATER", title: "推迟 5 分钟", options: [])
        let category = UNNotificationCategory(identifier: "TICKUMO_AGENDA", actions: [later],
                                               intentIdentifiers: [], options: [])
        center.setNotificationCategories([category])
        refresh()
    }

    func requestPermission() {
        guard let model, model.alerts.enabled else { return }
        Task {
            do {
                _ = try await center.requestAuthorization(options: [.alert])
                refresh()
            } catch { model.noticeStatus = "通知授权失败，\(error.localizedDescription)" }
        }
    }

    static func testRequest() -> UNNotificationRequest {
        let content = UNMutableNotificationContent()
        content.title = "刻豆 · 测试通知"
        content.body = "日程提醒可以送达通知中心。"
        return UNNotificationRequest(identifier:"tickumo-test",content:content,
            trigger:UNTimeIntervalNotificationTrigger(timeInterval:3,repeats:false))
    }

    func testDelivery() {
        guard let model, model.alerts.enabled, model.notificationsAllowed, !model.testingNotice else { return }
        model.testingNotice = true
        model.testNoticeStatus = "将在 3 秒后发送测试通知…"
        Task {
            defer { model.testingNotice = false }
            let request = Self.testRequest()
            center.removeDeliveredNotifications(withIdentifiers:[request.identifier])
            do {
                try await center.add(request)
                try await Task.sleep(nanoseconds:5_000_000_000)
                let arrived = await center.deliveredNotifications().contains { $0.request.identifier == request.identifier }
                guard model.alerts.enabled else { return }
                model.testNoticeStatus = arrived ? "通知中心已收到测试通知。" :
                    "未在通知中心找到测试通知。若未看到横幅，请检查专注模式和通知设置。"
            } catch {
                if model.alerts.enabled { model.testNoticeStatus = "测试通知发送失败，请检查系统通知设置。" }
            }
            refresh()
        }
    }

    func tick(_ now: Date) {
        if now >= nextCheck { refresh() }
    }

    func refresh(added: [AgendaEntry] = []) {
        fresh.formUnion(added.map(\.id))
        queued = true
        guard !updating else { return }
        updating = true
        Task {
            while queued {
                queued = false
                await reconcile()
            }
            updating = false
        }
    }

    // A menu-bar app is often in the background, where willPresent isn't called.
    // Mirror the scheduled instant in-process without posting a second notification.
    private func cue(_ due: Date) {
        guard let model, model.alerts.enabled, model.notificationsAllowed,
              abs(due.timeIntervalSinceNow) < 15, abs(due.timeIntervalSince(lastCue)) > 1 else { return }
        lastCue = due
        model.companion.cue(.reminder)
    }

    private func arm(_ due: Date?) {
        cueTimer?.invalidate()
        cueTimer = nil
        guard let due else { return }
        let timer = Timer(fire: due, interval: 0, repeats: false) { [weak self] _ in
            MainActor.assumeIsolated {
                self?.cue(due)
                // Let the notification center finish delivery before pruning pending requests.
                DispatchQueue.main.asyncAfter(deadline: .now() + 2) { [weak self] in self?.refresh() }
            }
        }
        RunLoop.main.add(timer, forMode: .common)
        cueTimer = timer
    }

    private func reconcile() async {
        guard let model else { return }
        let auth = await center.notificationSettings().authorizationStatus
        model.permissionDenied = auth == .denied
        let allowed = auth == .authorized || auth == .provisional
        model.notificationsAllowed = allowed
        if !model.alerts.enabled || !allowed {
            arm(nil)
            model.testNoticeStatus = ""
            if !model.alerts.enabled {
                fresh.removeAll()
                center.removeAllPendingNotificationRequests()
                center.removeAllDeliveredNotifications()
            }
            model.noticeStatus = !model.alerts.enabled ? "已关闭日程通知" :
                auth == .denied ? "系统通知已关闭，日程暂时无法提醒。" : "尚未允许系统通知，日程暂时无法提醒。"
            if auth == .denied { fresh.removeAll() }
            nextCheck = model.alerts.enabled ? Date().addingTimeInterval(300) : .distantFuture
            return
        }
        guard model.agenda.readError == nil else {
            nextCheck = Date().addingTimeInterval(60)
            model.noticeStatus = "日程读取失败，已保留原有提醒。"
            return
        }
        let pending = await center.pendingNotificationRequests()
        let delivered = await center.deliveredNotifications()
        let now = Date()
        let entries = model.agenda.entries
        let plan = model.reminderPlan
        guard !queued else { return }
        let deliveredRequests = delivered.map(\.request)
        let changes = await Task.detached(priority:.utility) { [fresh] in
            NoticeChanges(plan:plan,entries:entries,pending:pending,delivered:deliveredRequests,now:now,fresh:fresh)
        }.value
        guard !queued else { return }
        if !changes.removeDelivered.isEmpty { center.removeDeliveredNotifications(withIdentifiers: changes.removeDelivered) }
        if !changes.removePending.isEmpty { center.removePendingNotificationRequests(withIdentifiers: changes.removePending) }
        nextCheck = now.addingTimeInterval(3600)
        var failed = 0
        var next = changes.next
        for notice in changes.add {
            if queued { return }
            do { try await center.add(notice.request()) }
            catch {
                failed += 1
                if notice.due == next { next = nil }
            }
        }
        if !queued { arm(next) }
        if failed > 0 {
            nextCheck = now.addingTimeInterval(60)
            model.noticeStatus = "\(failed) 项提醒未排入系统，稍后自动重试。"
        } else {
            if !queued { fresh.removeAll() }
            model.noticeStatus = "已允许通知 · 已安排 \(changes.count) 项提醒"
        }
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter,
        willPresent notification: UNNotification, withCompletionHandler completion: @escaping (UNNotificationPresentationOptions) -> Void) {
        if let due = PlannedNotice.read(notification.request)?.due {
            Task { @MainActor in self.cue(due) }
        }
        completion([.banner, .list])
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse,
                                             withCompletionHandler completion: @escaping () -> Void) {
        Task { @MainActor in
            defer { completion() }
            guard let model, let old = PlannedNotice.read(response.notification.request) else { return }
            model.reloadAgenda()
            if response.actionIdentifier == UNNotificationDefaultActionIdentifier {
                open?(old.day)
            } else if response.actionIdentifier == "LATER", model.alerts.enabled,
                      let item = model.agenda.entries.first(where: { $0.id == old.key }),
                      model.reminderPlan.valid(old,for:item) {
                do {
                    try await center.add(old.delayed(at: Date()).request(delayed: true))
                    refresh()
                }
                catch { model.noticeStatus = "推迟提醒失败，\(error.localizedDescription)" }
            }
        }
    }
}
