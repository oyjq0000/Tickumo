import Foundation

extension CalendarTests {
    /// Drive the same minute updates without advancing the computer's clock or firing real notifications.
    static func soak(resources:URL,temp:URL) throws {
        let suite = "TickumoSoak." + UUID().uuidString
        let prefs = UserDefaults(suiteName:suite)!
        defer { prefs.removePersistentDomain(forName:suite) }
        var clock = ClockOptions()
        clock.primary = "America/Los_Angeles"
        clock.secondary = "Asia/Shanghai"
        clock.menu.mode = .dayIcon
        prefs.set(try JSONEncoder().encode(clock),forKey:"clock")
        let zone = ClockOptions.zone(clock.primary)
        let begin = Day(2027,1,1).instant(0,in:zone)!
        let cache = temp.appendingPathComponent("soak")
        let model = try ClockModel(resources:resources,defaults:prefs,cache:cache,now:begin)
        let entries = (0..<100).map { index in
            AgendaEntry(title:"测试\(index)",start:model.today,minute:(index * 31) % 1440,
                        rule:index % 2 == 0 ? .daily : .workday)
        }
        try model.save(entries,replacing:nil)
        model.showToday()
        var previous = model.today
        var days = 0
        let minutes = 366 * 1440
        for hour in 0..<(minutes/60) {
            autoreleasepool {
                for minute in 0..<60 {
                    let time = begin.addingTimeInterval(Double(hour * 60 + minute) * 60)
                    model.tick(time)
                    if model.today != previous {
                        previous = model.today
                        days += 1
                        check(model.selected == previous && model.menuContent.day == previous.day &&
                              model.grid.contains { $0.date == previous },"day rollover updates month, selection and icon")
                        let queue = model.reminderPlan.notices(entries,after:time)
                        check(queue.count == ReminderPlan.limit && Set(queue.map(\.id)).count == queue.count &&
                              queue.allSatisfy { $0.due > time },"bounded and unique reminder queue")
                    }
                }
                if hour % 24 == 0 {
                    model.refreshSources()
                    check(model.agenda.entries.count == entries.count,"wake preserves entries")
                }
            }
        }
        check(days == 365 && model.today == Day(2028,1,1),"one year including both DST changes")
        model.edit()
        model.draft.text = "保留这条草稿"
        let selected = model.selected
        model.tick(begin.addingTimeInterval(Double(minutes+1440) * 60))
        model.refreshSources()
        check(model.composing && model.selected == selected && model.draft.text == "保留这条草稿","draft survives overnight")
        print("PASS — simulated \(minutes) minute ticks, \(days) date changes, DST, 100 repeating items, wake refresh and draft")
    }
}
