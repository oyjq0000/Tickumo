import SwiftUI

struct AgendaList: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    private var query: String { model.agendaQuery }
    private var searchScope: String {
        switch model.scope {
        case .day: return "当日"
        case .upcoming: return "未来 14 天"
        case .all: return "全部本地"
        }
    }

    var body: some View {
        VStack(spacing: 12) {
            HStack {
                Button { model.screen = .calendar } label: {
                    Label("月历", systemImage: "chevron.left")
                }.quietButton()
                Spacer()
                Text("日程").font(.system(size: 16, weight: .semibold))
                Spacer()
                Button { model.edit() } label: { Label("新建", systemImage: "plus") }
                    .keyboardShortcut("n").buttonStyle(PrimaryActionStyle(palette:palette)).buttonFocus(radius: 16)
            }
            Picker("查看范围", selection: $model.scope) {
                ForEach(ClockModel.Scope.allCases, id: \.self) { scope in
                    Text(scope.rawValue).tag(scope)
                }
            }.labelsHidden().pickerStyle(.segmented)
            HStack {
                Image(systemName: "magnifyingglass").foregroundStyle(palette.subtle)
                TextField("搜索\(searchScope)日程标题", text: $model.agendaQuery).textFieldStyle(.plain)
                if !query.isEmpty {
                    Button { model.agendaQuery = "" } label: { Image(systemName: "xmark.circle.fill") }
                        .quietButton().accessibilityLabel("清除搜索")
                }
            }.padding(9).background(palette.ink.opacity(0.055), in: RoundedRectangle(cornerRadius: 9))
            if let issue = model.agenda.readError ?? model.agenda.warning {
                Text(issue).font(.caption).foregroundStyle(palette.orange)
            }
            if model.scope == .day {
                HStack {
                    shift(-1)
                    Spacer()
                    Text(String(model.selected.year) + "年" + model.selected.label).font(.headline)
                    Spacer()
                    shift(1)
                }
            }
            ScrollViewReader { proxy in
                ScrollView {
                    if model.scope == .all {
                        let matches = model.agenda.entries.filter { matchesTitle($0.title) }
                        if matches.isEmpty { empty }
                        ForEach(matches) { entry in
                            row(AgendaRow(entry, on: entry.start), managing: true)
                        }
                    } else {
                        let dates = model.scope == .day ? [model.selected] : (0..<14).map { model.today.adding(days: $0) }
                        let groups = dates.map { date in
                            (date, model.rows(on: date).filter { matchesTitle($0.title) })
                        }.filter { !$0.1.isEmpty }
                        if groups.isEmpty { empty }
                        ForEach(groups, id: \.0) { date, items in
                            if model.scope == .upcoming {
                                Button {
                                    model.select(date)
                                    model.scope = .day
                                } label: {
                                    HStack {
                                        Text((date == model.today ? "今天 · " : "") + date.label)
                                        Image(systemName: "chevron.right").font(.caption)
                                        Spacer()
                                    }.font(.system(size: 12, weight: .semibold))
                                        .foregroundStyle(palette.violet).padding(.vertical, 6)
                                }.quietButton()
                            }
                            let timeline = date == model.today ? model.agendaTimeline(in: items) : nil
                            ForEach(items) { item in row(item, managing: false, timeline: timeline) }
                        }
                    }
                }
                .id(model.scope.rawValue + model.selected.iso)
                .onAppear {
                    if let focus = model.agendaFocus {
                        DispatchQueue.main.async { proxy.scrollTo(focus, anchor: .center) }
                    }
                }
                .onChange(of: model.agendaFocus) { focus in
                    if let focus { proxy.scrollTo(focus, anchor: .center) }
                }
            }
            Divider()
            Button {
                model.menuBar?.openSettings(.agenda)
            } label: {
                HStack {
                    Image(systemName: model.notificationsAllowed && model.alerts.enabled ? "bell" : "bell.slash")
                    Text(model.noticeStatus.isEmpty ? "提醒设置" : model.noticeStatus).lineLimit(2)
                    Spacer()
                    Image(systemName: "chevron.right")
                }.font(.caption).foregroundStyle(palette.subtle).contentShape(Rectangle())
            }.quietButton()
        }
        .padding(18).frame(width: Panel.width, height: Panel.height)
    }

    private func shift(_ days: Int) -> some View {
        let day = model.selected.adding(days: days)
        return Button { model.select(day) } label: { Image(systemName: days < 0 ? "chevron.left" : "chevron.right") }
            .disabled(!Day.bounds.contains(day))
    }

    private func matchesTitle(_ text: String) -> Bool {
        query.isEmpty || text.localizedCaseInsensitiveContains(query)
    }

    private var empty: some View {
        VStack(spacing: 12) {
            Image(systemName: "calendar.badge.plus").font(.system(size: 31)).foregroundStyle(palette.violet)
            Text(query.isEmpty ? "暂无日程" : "没有匹配的日程").font(.headline)
            if query.isEmpty {
                Button("添加日程") { model.edit() }
            } else if model.scope != .all {
                Button("搜索全部本地日程") { model.scope = .all }.buttonStyle(.link)
            }
        }.padding(.top, 80).frame(maxWidth: .infinity)
    }

    private func row(_ item: AgendaRow, managing: Bool, timeline: AgendaTimeline? = nil) -> some View {
        let past = timeline?.pastIDs.contains(item.id) == true
        let next = timeline?.next.flatMap { $0.row.id == item.id ? $0 : nil }
        let note = label(item, managing: managing)
        let content = HStack(alignment: .center, spacing: 10) {
            Text(item.minute.map(Day.clock) ?? "全天")
                .font(.system(size: 13, weight: .medium, design: .rounded)).monospacedDigit()
                .foregroundStyle(item.local == nil ? palette.source(item.externalColor ?? 0) : palette.violet)
                .frame(width: 43, alignment: .leading)
            VStack(alignment: .leading, spacing: 4) {
                Text(item.title).font(.system(size: 14, weight: .medium)).lineLimit(3).fixedSize(horizontal: false, vertical: true)
                if !note.isEmpty { Text(note).font(.caption).foregroundStyle(palette.subtle) }
            }
            Spacer(minLength: 0)
            if let next {
                Text(next.compactRemaining)
                    .font(.system(size: 11, weight: .semibold)).monospacedDigit()
                    .foregroundStyle(palette.violet).fixedSize()
                    .accessibilityLabel("下一项，" + next.remaining())
            }
            if let local = item.local, model.widgets.target == local.id {
                Image(systemName: "pin.fill").foregroundStyle(palette.orange).help("已固定到倒数日")
            }
            Image(systemName: item.local == nil ? "lock" : "pencil")
                .font(.system(size: 12)).foregroundStyle(palette.subtle)
        }
            .padding(12).frame(maxWidth: .infinity, alignment: .leading)
            .background(next == nil ? palette.wash : palette.violet.opacity(palette.dark ? 0.23 : 0.13),
                        in: RoundedRectangle(cornerRadius: 11))
            .opacity(past ? 0.60 : 1)
            .contentShape(Rectangle())
        return Group {
            if let entry = item.local {
                Button {
                    if !managing { model.select(item.day) }
                    model.edit(entry)
                } label: { content }
                    .quietButton()
                    .contextMenu {
                        Button(model.widgets.target == entry.id ? "取消桌面倒数" : "在桌面倒数") {
                            model.toggleCountdown(entry)
                        }
                    }
            } else {
                content.accessibilityElement(children: .combine).accessibilityHint("外部日历，只读")
            }
        }
            .overlay {
                if model.agendaFocus == item.id {
                    RoundedRectangle(cornerRadius: 11).stroke(palette.orange, lineWidth: 1.5)
                }
            }
            .help(item.local == nil ? "外部日历，只读" : "点按编辑，右键固定到桌面倒数")
            .id(item.id)
    }

    private func label(_ item: AgendaRow, managing: Bool) -> String {
        guard let local = item.local else { return item.note }
        let base = managing ? local.dateLabel : item.note
        if local.rule == .countdown {
            let delta = model.today.days(to: local.start)
            return base + " · " + (delta == 0 ? "今天" : delta > 0 ? "还剩 \(delta) 天" : "已过 \(-delta) 天")
        }
        if managing && local.rule.annual,
           let next = model.agendaCalendar.anniversaries(local, from: model.today).first {
            return base + " · 下次 " + next.iso
        }
        return base
    }
}

struct AgendaEditor: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    @State private var error = ""
    @State private var confirmDelete = false
    @FocusState private var editing: Bool

    private var draft: AgendaDraft { model.draft }
    private var zone: TimeZone { model.agendaCalendar.zone }
    private var result: Result<[AgendaEntry], Error> { Result { try draft.entries(zone: zone) } }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Button("取消") { model.cancelEdit() }.keyboardShortcut(.cancelAction)
                Spacer()
                Text(draft.original == nil ? "新建日程" : "编辑日程").font(.headline)
                Spacer()
                Button("保存") { commit(deleting: false) }.keyboardShortcut(.return, modifiers: .command)
                    .buttonStyle(PrimaryActionStyle(palette:palette)).buttonFocus(radius: 16)
                    .disabled(draft.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }.padding(.horizontal, 18).frame(height: 52)
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 13) {
                    ZStack(alignment: .topLeading) {
                        if draft.text.isEmpty {
                            Text(draft.recognize && !draft.rule.annual ? "明天下午3点开会\n半小时后取快递" : "输入日程标题")
                                .font(.system(size: 14)).foregroundStyle(palette.subtle).padding(.horizontal, 5)
                        }
                        TextEditor(text: $model.draft.text).scrollContentBackground(.hidden)
                            .font(.system(size: 14)).frame(height: draft.original == nil ? 78 : 56).focused($editing)
                            .onChange(of: draft.text) { _ in
                                model.draft.reference = Date()
                                error = ""
                            }
                    }.padding(10).background(palette.wash, in: RoundedRectangle(cornerRadius: 10))
                    if draft.original == nil && !draft.rule.annual {
                        HStack {
                            Toggle("识别日期和时间", isOn: $model.draft.recognize)
                            Spacer()
                            Text("每行一条").font(.caption).foregroundStyle(palette.subtle)
                        }
                    }
                    HStack {
                        Text("类型")
                        Spacer()
                        Picker("类型", selection: $model.draft.rule) {
                            ForEach(AgendaRule.allCases, id: \.self) { rule in Text(rule.rawValue).tag(rule) }
                        }.labelsHidden().frame(width: 170, alignment: .trailing)
                        .onChange(of: draft.rule) { new in
                            guard new.annual else { return }
                            if new == .lunar, let lunar = zoneLunar {
                                model.draft.month = lunar.month
                                model.draft.day = lunar.day
                            } else {
                                model.draft.month = draft.base.month
                                model.draft.day = draft.base.day
                            }
                        }
                    }
                    if draft.rule.annual {
                        HStack {
                            Text(draft.rule == .lunar ? "农历生日或纪念日" : "公历生日或纪念日")
                            Spacer()
                            Picker("月", selection: $model.draft.month) {
                                ForEach(1...12, id: \.self) { Text("\($0) 月").tag($0) }
                            }.labelsHidden().frame(width: 76)
                            Picker("日", selection: $model.draft.day) {
                                ForEach(1...31, id: \.self) { Text("\($0) 日").tag($0) }
                            }.labelsHidden().frame(width: 76)
                        }
                    } else {
                        HStack {
                            Text(draft.recognize ? "未写日期时使用" : (draft.rule == .countdown ? "目标日期" : "开始日期"))
                            Spacer()
                            dayPicker($model.draft.base)
                        }
                        if draft.rule == .once {
                            HStack {
                                Toggle("跨天", isOn: $model.draft.multiple)
                                Spacer()
                                if draft.multiple { Text("至"); dayPicker($model.draft.end) }
                            }
                        }
                    }
                    HStack {
                        Toggle(draft.recognize && !draft.rule.annual ? "为未写时间的日程指定时间" : "指定时间", isOn: $model.draft.timed)
                        Spacer()
                        if draft.timed { TimeInput(minute: $model.draft.minute) }
                        else { Text(draft.recognize && !draft.rule.annual ? "默认全天" : "全天").foregroundStyle(palette.subtle) }
                    }
                    HStack {
                        Text("定时提醒")
                        Spacer()
                        LeadInput(lead: $model.draft.lead, inherit: true)
                    }
                    HStack {
                        Text("额外提前提醒")
                        Spacer()
                        Stepper(draft.advance == 0 ? "关闭" : "提前 \(draft.advance) 天", value: $model.draft.advance, in: 0...99)
                            .fixedSize()
                    }
                    preview
                    if let original = draft.original {
                        if original.rule.recurring {
                            Text("修改或删除将应用到整条重复规则。").font(.caption).foregroundStyle(palette.subtle)
                        }
                        Button("删除日程…", role: .destructive) { confirmDelete = true }
                            .foregroundStyle(.red)
                            .alert("删除这条日程？", isPresented: $confirmDelete) {
                                Button("取消", role: .cancel) {}
                                Button("删除日程", role: .destructive) { commit(deleting: true) }
                            } message: {
                                Text("「\(original.title)」" + (original.rule.recurring ? "的整个重复规则将被删除。" : "将被删除。") +
                                     "对应提醒会取消，已启用的双向同步也可能移除云端记录。")
                            }
                    }
                }.padding(18)
            }
            if !error.isEmpty {
                Text(error).font(.caption).foregroundStyle(palette.orange).padding(.horizontal).padding(.bottom, 10)
            }
        }
        .frame(width: Panel.width, height: Panel.height)
        .onAppear { editing = true }
    }

    private var zoneLunar: LunarDay? { model.agendaCalendar.almanac.lunar(draft.base) }

    private func dayPicker(_ day: Binding<Day>) -> some View {
        let utc = TimeZone(secondsFromGMT: 0)!
        let date = Binding(get: { day.wrappedValue.instant(720, in: utc)! },
                           set: { day.wrappedValue = Day($0, zone: utc) })
        let range = Day.bounds.lowerBound.instant(0, in: utc)!...Day.bounds.upperBound.instant(1439, in: utc)!
        return DatePicker("日期", selection: date, in: range, displayedComponents: .date)
            .datePickerStyle(.stepperField).labelsHidden().environment(\.timeZone, utc)
    }

    @ViewBuilder private var preview: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("保存预览 · " + ClockOptions.name(model.options.primary))
                .font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.violet)
            switch result {
            case .failure(let issue):
                Text(issue.localizedDescription).foregroundStyle(draft.text.isEmpty ? palette.subtle : palette.orange)
            case .success(let entries):
                let dates = entries.map { model.agendaCalendar.firstDate($0, today: model.today) }
                ForEach(Array(entries.enumerated()), id: \.offset) { index, entry in
                    let date = dates[index]
                    Text(entry.dateLabel + "  " + (entry.minute.map(Day.clock) ?? "全天") + "  " + entry.title)
                    if entry.rule.annual { Text("下次 · " + (date?.iso ?? "日历范围内无此日期")) }
                    if entry.rule == .workday && date != entry.start {
                        Text("首次 · " + (date?.iso ?? "日历范围内无可用工作日"))
                    }
                    if let date, let minute = entry.minute, model.rows(on: date).contains(where: {
                        $0.minute == minute && (draft.original == nil || $0.local != draft.original)
                    }) || entries.indices.contains(where: {
                        $0 != index && dates[$0] == date && entries[$0].minute == minute
                    }) {
                        Text("这个时间已有其他安排").foregroundStyle(palette.orange)
                    }
                }
                if !model.alerts.enabled || model.permissionDenied {
                    Text("通知已关闭，仍可保存日程。").foregroundStyle(palette.orange)
                }
            }
        }
        .font(.system(size: 12)).frame(maxWidth: .infinity, alignment: .leading)
        .padding(12).background(palette.wash, in: RoundedRectangle(cornerRadius: 10))
    }

    private func commit(deleting: Bool) {
        do { try model.save(deleting ? [] : result.get(), replacing: draft.original) }
        catch { self.error = error.localizedDescription }
    }
}

struct TimeInput: View {
    @Binding var minute: Int
    var body: some View {
        let utc = TimeZone(secondsFromGMT: 0)!
        let value = Binding(get: { Day(2000,1,1).instant(minute, in: utc)! },
                            set: { minute = Day.minute($0, in: utc) })
        DatePicker("时间", selection: value, displayedComponents: .hourAndMinute)
            .datePickerStyle(.stepperField).labelsHidden().environment(\.timeZone, utc)
    }
}

struct LeadInput: View {
    @Binding var lead: Int
    let inherit: Bool
    var body: some View {
        Picker("提前分钟", selection: $lead) {
            if inherit { Text("跟随设置").tag(-1) }
            ForEach(Array(Set(ReminderOptions.leads + (lead >= 0 ? [lead] : []))).sorted(), id: \.self) { value in
                Text(value == 0 ? "准时提醒" : "提前 \(value) 分钟").tag(value)
            }
        }.labelsHidden().frame(width: 170, alignment: .trailing)
    }
}

struct AgendaImportView: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    @State private var error = ""
    @FocusState private var editing: Bool

    var body: some View {
        let batch = AgendaImport(model.draft.text, existing: model.agenda.entries)
        VStack(alignment: .leading, spacing: 14) {
            HStack {
                Button("取消") { model.menuBar?.returnToSettings(.agenda) }.keyboardShortcut(.cancelAction)
                Spacer()
                Text("导入 Windows 日程").font(.headline)
                Spacer()
                Button("导入") {
                    do {
                        try model.save(batch.additions, replacing: nil)
                        model.showAgenda(.all)
                    } catch { self.error = error.localizedDescription }
                }.disabled(batch.additions.isEmpty || !batch.invalidLines.isEmpty)
                    .buttonStyle(.borderedProminent).keyboardShortcut(.return, modifiers: .command)
            }
            Text("粘贴 Windows 版 agenda.txt 的内容。日程按主时区解释，重复项会跳过，已有日程会保留。")
                .foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            TextEditor(text: $model.draft.text).font(.system(size: 12, design: .monospaced))
                .scrollContentBackground(.hidden).padding(10).frame(height: 174)
                .background(palette.wash, in: RoundedRectangle(cornerRadius: 10)).focused($editing)
            Text("新增 \(batch.additions.count) 项 · 跳过 \(batch.duplicates) 项重复")
                .font(.headline).foregroundStyle(palette.violet)
            if !batch.invalidLines.isEmpty {
                Text("请先修正或移除无法识别的行（\(batch.invalidLines.prefix(8).map(String.init).joined(separator: "、"))）。")
                    .foregroundStyle(palette.orange)
            }
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 9) {
                    ForEach(batch.additions) { entry in
                        Text(entry.line).textSelection(.enabled)
                        Divider()
                    }
                }
            }
            if !error.isEmpty { Text(error).font(.caption).foregroundStyle(palette.orange) }
        }.padding(18).frame(width: Panel.width, height: Panel.height)
        .onAppear { editing = true }
    }
}
