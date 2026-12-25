import Foundation
import UserNotifications

extension CalendarTests {
    static func agendaTests(model: ClockModel, folder: URL, now: Date) throws {
        let today = Day(2027,2,6)
        let zone = ClockOptions.zone(ClockOptions.beijing)
        let la = ClockOptions.zone("America/Los_Angeles")
        let calendar = model.agendaCalendar
        func entry(_ line: String) -> AgendaEntry { AgendaEntry.parse(line)! }
        let examples = ["2026-12-18|15:00 产品评审", "2026-12-21 2026-12-23|出差",
                        "每年 05-12|生日", "农历 08-15|中秋团聚", "提前 3 倒数 2027-01-01|新年",
                        "分钟 15 工作日 2027-01-04|09:30 站会", "每周 2027-01-04|15:00 复盘",
                        "分钟 0 每天 2027-02-05|10:00 确认 | 报告", "提前 2 农历 01-01|春节"]
        for line in examples { check(AgendaEntry.parse(line)?.line == line, "Windows round trip " + line) }
        let transfer = AgendaImport("\u{feff}# Windows\r\n" + examples.joined(separator: "\r\n")
            + "\r\nlunar 8-15|中秋团聚\r\ninvalid", existing: [entry(examples[1])])
        check(transfer.additions.count == examples.count - 1 && transfer.duplicates == 2, "import skips duplicates")
        check(transfer.invalidLines == [examples.count + 3], "import reports exact bad row")
        for line in ["每年 02-31|生日","2027-02-29|无效","2027-01-01|24:20 过期","每周 倒数 2027-01-01|无效",
                     "分钟 61 2027-01-01|12:00 无效","分钟 10 2027-02-06|全天","2027-01-02 2027-01-01|倒置",
                     "2027-02-06|空字符\0","2027-02-06|12:00","每周 2027-01-01 2027-01-02|跨天"] {
            check(AgendaEntry.parse(line) == nil, "reject invalid " + line)
        }
        check(entry("advance 2 YEARLY 2-29|9:00 生日").line == "提前 2 每年 02-29|09:00 生日", "alias")
        check(entry("lunar 1-1|春节").line == "农历 01-01|春节", "lunar alias")
        let work = entry(examples[5])
        check(!calendar.occurs(work, on: today) && calendar.occurs(work, on: Day(2027,2,14)), "Chinese workdays")
        model.setOverride(.work, for: today)
        check(model.agendaCalendar.occurs(work, on: today), "workday override")
        model.setOverride(nil, for: today)
        let lunar = entry("农历 06-01|生日")
        check(calendar.occurs(lunar, on: Day(2025,6,25)) && !calendar.occurs(lunar, on: Day(2025,7,25)), "skip leap")
        check(calendar.anniversaries(lunar, from: Day(2025,6,1)).first == Day(2025,6,25), "next lunar")
        check(calendar.anniversaries(entry("每年 02-29|生日"), from: today).first == Day(2028,2,29), "next leap year")
        check(calendar.occurs(entry(examples[1]), on: Day(2026,12,23)), "inclusive last day")
        check(!calendar.occurs(entry(examples[6]), on: Day(2026,12,28)), "no recurrence before start")
        let selected = Day(2027,3,1)
        for (raw, expected) in [
            ("明天下午3点开会", "2027-02-07|15:00 开会"),
            ("下周一九点半交报告", "2027-02-08|09:30 交报告"), ("下星期天晚上八点见", "2027-02-14|20:00 见"),
            ("半小时后取快递", "2027-02-06|00:30 取快递"), ("两小时后开会", "2027-02-06|02:00 开会"),
            ("３０分钟后取２件", "2027-02-06|00:30 取２件"), ("９：３０ 早会","2027-03-01|09:30 早会"),
            ("晚上12点签收","2027-03-02|00:00 签收"), ("明天会更好","2027-03-01|明天会更好"),
            ("明天 出发","2027-02-07|出发"), ("下午三点十五分会面","2027-03-01|15:15 会面")
        ] {
            let actual = try QuickEntry.parse(raw, selected: selected, at: now, zone: zone)
            check(actual.line == expected, "quick input " + raw + " got " + actual.line)
        }
        for raw in ["明天25:00开会","14:75 开会","9:0 开会","0分钟后开会","明天","下午3点"] {
            check((try? QuickEntry.parse(raw, selected: selected, at: now, zone: zone)) == nil, "invalid quick " + raw)
        }
        let gap = Day(2026,3,8)
        check(gap.instant(150, in: la, strict: true) == nil, "skip missing user time")
        check(gap.instant(150, in: la) == ISO8601DateFormatter().date(from: "2026-03-08T10:00:00Z"), "advance to DST boundary")
        check(Day(2026,11,1).instant(90, in: la) == ISO8601DateFormatter().date(from: "2026-11-01T08:30:00Z"), "fall first")
        let folded = ISO8601DateFormatter().date(from: "2026-11-01T08:50:00Z")!
        check((try? QuickEntry.parse("30分钟后出发", selected: today, at: folded, zone: la)) == nil, "folded relative")
        var draft = AgendaDraft(day: selected, now: now)
        draft.text = "明天下午三点取件\n半小时后开会\n准备资料"
        draft.lead = 10
        let batch = try draft.entries(zone: zone)
        if let output = ProcessInfo.processInfo.environment["MAC_AGENDA_SAMPLE"] {
            var sample = AgendaFile(url: URL(fileURLWithPath: output))
            try sample.commit(with: examples.map(entry) + batch)
        }
        check(batch.count == 3 && batch[0].lead == 10 && batch[2].lead == nil, "multiline")
        draft.text += "\n25:30 时间错误"
        check((try? draft.entries(zone: zone)) == nil, "reject partial batch")

        let url = folder.appendingPathComponent("windows.txt")
        let old = Data(("\u{feff}# Windows\r\nbad line\r\n" + examples.joined(separator: "\r\n") + "\r\n").utf8)
        try old.write(to: url)
        var file = AgendaFile(url: url)
        check(file.warning != nil && file.entries.count == examples.count, "BOM and malformed lines")
        try file.commit(with: batch)
        let backup = try Data(contentsOf: url.appendingPathExtension("bak"))
        check(backup == old && file.entries.count == examples.count + batch.count, "atomic backup")
        let after = try String(contentsOf: url, encoding: .utf8)
        check(after.hasPrefix("# Windows\nbad line\n"), "preserve unrelated text")
        check((try? file.commit(with: batch)) == nil, "duplicate batch rejected")
        let beforeEdit = batch[1]
        var updated = beforeEdit
        updated.title = "开会改期"
        try file.commit(replacing: beforeEdit, with: [updated])
        check(AgendaFile(url: url).entries.contains(updated), "edit persists")
        try file.commit(replacing: updated, with: [])
        check(!AgendaFile(url: url).entries.contains(updated), "delete persists")
        try old.write(to: url, options: .atomic)
        check((try? file.commit(with: [beforeEdit])) == nil, "external writer protected")
        check(file.reload(), "refresh external edits")
        try Data([0xff,0xff,0x00]).write(to: url)
        check(!file.reload() && file.readError != nil, "unreadable file protected")
        check((try? file.commit(with: batch)) == nil, "refuse corrupt file overwrite")

        let plan = ReminderPlan(calendar: calendar, options: ReminderOptions(lead: 10))
        let timed = entry("2027-02-06|00:30 开会")
        let reminder = plan.notices([timed], after: now)[0]
        check(reminder.due == now.addingTimeInterval(1200), "default lead")
        let early = entry("分钟 15 2027-02-07|00:05 抢票")
        check(plan.notices([early], after: now).first?.due == today.instant(1430, in: zone), "cross-midnight lead")
        let notices = plan.notices([entry(examples.last!)], after: now.addingTimeInterval(-3*86400))
        check(notices[0].advance && notices[0].due == Day(2027,2,4).instant(540, in: zone), "advance lunar date")
        check(notices[1].due == today.instant(540, in: zone), "all-day time")
        let repeated = plan.notices([work], after: now)
        check(repeated.count == ReminderPlan.limit && repeated[0].day == Day(2027,2,14), "rolling workday queue")
        check(plan.notices([timed], after: now.addingTimeInterval(1500)).isEmpty, "no duplicate after delivery")
        check(plan.notices([timed], after: now.addingTimeInterval(1500), fresh: [timed.id]).first?.due ==
              now.addingTimeInterval(1800), "late creation")
        check(PlannedNotice.read(reminder.request()) == reminder, "notice metadata")
        let trigger = reminder.request().trigger as? UNCalendarNotificationTrigger
        check(trigger?.dateComponents.timeZone?.secondsFromGMT() == 0, "UTC trigger")
        let later = reminder.delayed(at: now)
        check(later.due == now.addingTimeInterval(300), "snooze")
        let pending = [reminder.request(), later.request(delayed: true)]
        let preserved = NoticeChanges(plan: plan, entries: [timed], pending: pending, delivered: [], now: now)
        check(preserved.removePending.isEmpty && preserved.add.isEmpty, "restart preserves pending and snoozed")
        check(preserved.next == later.due, "companion reacts to the snoozed reminder first")
        let probe = ReminderService.testRequest()
        let cleanup = NoticeChanges(plan:plan,entries:[timed],pending:pending + [probe],delivered:[probe],
                                    now:now.addingTimeInterval(301))
        check(cleanup.removePending == [later.request(delayed:true).identifier] && cleanup.removeDelivered.isEmpty &&
              cleanup.count == 1 && cleanup.next == reminder.due,"expired snooze frees a slot without touching test notice")
        check((probe.trigger as? UNTimeIntervalNotificationTrigger)?.timeInterval == 3 && probe.content.userInfo.isEmpty,
              "test notice uses no personal information")
        let dense = (0..<90).map { AgendaEntry(title:"事项\($0)",start:today,minute:1400 + $0 % 30,rule:.daily) }
        let edge = [AgendaEntry(title:"跨日",start:today.adding(days:1),minute:5,lead:60),
                    AgendaEntry(title:"提前",start:today.adding(days:99),advance:99)]
        var all = [PlannedNotice]()
        for row in dense + edge { all += plan.notices([row],after:now) }
        all.sort { a,b in a.due == b.due ? a.id < b.id : a.due < b.due }
        let expected = all.prefix(ReminderPlan.limit)
        let compact = plan.notices(dense + edge,after:now)
        check(compact == Array(expected) && compact.contains { $0.title == "提前" } &&
              compact.contains { $0.title == "跨日" },"shortened recurrence window preserves early alerts and tie order")
        let removed = NoticeChanges(plan: plan, entries: [], pending: pending, delivered: [reminder.request()], now: now)
        check(removed.removePending.count == 2 && removed.removeDelivered.count == 1, "delete revokes notices")
        let edited = NoticeChanges(plan: plan, entries: [early], pending: pending, delivered: [], now: now)
        check(edited.removePending.count == 2 && edited.add.count == 1, "rescheduling")
        model.setOverride(.rest, for: Day(2027,2,14))
        let holidayPlan = ReminderPlan(calendar: model.agendaCalendar, options: ReminderOptions())
        let holidayChange = NoticeChanges(plan: holidayPlan, entries: [work], pending: [repeated[0].request()],
                                          delivered: [], now: now)
        check(holidayChange.removePending == [repeated[0].id], "workday override cancels")
        model.setOverride(nil, for: Day(2027,2,14))
        let event = SystemEvent(id: "abc", title: "外部事件", calendar: "演示", start: now,
                                end: now.addingTimeInterval(86400), allDay: false, home: zone)
        check(event.rows(in: today...today.adding(days: 1), zone: zone).count == 1, "midnight exclusive end")
        check(event.rows(in: today.adding(days: -1)...today, zone: la).count == 2, "time zone projection")
        let holiday = SystemEvent(id: "holiday", title: "假日", calendar: "演示", start: now,
                                  end: now.addingTimeInterval(86400), allDay: true, home: zone)
        let rows = holiday.rows(in: today.adding(days: -1)...today, zone: la)
        check(rows.count == 1 && rows[0].local == nil && rows[0].day == today, "floating all-day read only")
    }
}
