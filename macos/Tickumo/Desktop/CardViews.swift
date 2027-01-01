import SwiftUI

struct DesktopCard: View {
    @ObservedObject var model: ClockModel
    let kind: CardKind
    @Environment(\.colorScheme) private var scheme
    @Environment(\.colorSchemeContrast) private var contrast
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @ObservedObject private var navigation = NavigationInput.shared
    private var palette: Palette { Palette(dark: scheme == .dark, accent: model.options.accent) }
    private var scale: CGFloat { CGFloat(model.widgets[kind].typeSize) / 100 }
    private var style: CardStyle { model.widgets[kind] }
    private var accent: Color { kind == .countdown ? palette.orange : palette.violet }

    private func font(_ size: CGFloat, _ weight: Font.Weight = .regular) -> Font {
        .system(size: size * scale, weight: weight, design: .rounded)
    }

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: style.radius, style: .continuous)
        GeometryReader { proxy in
            VStack(spacing: 0) {
                header
                switch kind {
                case .today: todayBody(proxy.size)
                case .countdown: countdownBody
                case .month:
                    if model.widgets.period == .month { monthBody(proxy.size) }
                    else { periodBody(proxy.size) }
                }
            }
            .padding(.horizontal, 16).padding(.vertical, 13)
            .frame(width: proxy.size.width, height: proxy.size.height, alignment: .top)
            .background {
                ZStack {
                    palette.paper
                    LinearGradient(colors: [accent.opacity(palette.dark ? 0.14 : 0.09), .clear],
                                   startPoint: .topLeading, endPoint: .bottomTrailing)
                }
            }
            .clipShape(shape)
            .overlay(shape.strokeBorder(palette.ink.opacity(0.11), lineWidth: 1))
            .contentShape(shape)
            .contextMenu { commands }
        }
        .buttonStyle(QuietButtonStyle()).foregroundStyle(palette.ink).tint(palette.violet)
        .environment(\.tickumoAccent, model.options.accent)
        .environment(\.locale, Locale(identifier: "zh_CN"))
    }

    private var headerHeight: CGFloat {
        kind == .month && model.widgets.period == .month ? ceil(16 * scale) + 12 : 25
    }

    // Top and bottom padding, header spacing, and the actual header height.
    private var chromeHeight: CGFloat { 26 + 7 + headerHeight }

    private var header: some View {
        HStack(spacing: 7) {
            Image(systemName: kind.symbol).foregroundStyle(accent)
            switch kind {
            case .today:
                Button(model.today.label) { open(.agenda(model.today, nil)) }.font(font(15, .semibold)).buttonFocus()
                dragSpace
                action("plus", "新建日程") { open(.create(model.today)) }
                action(model.widgets.expanded ? "chevron.up" : "chevron.down",
                       model.widgets.expanded ? "收起日程" : "展开日程") { model.widgets.expanded.toggle() }
            case .countdown:
                Button(model.widgets.important ? "最近三个重要日" : "倒数日") {
                    model.widgets.important.toggle()
                }.font(font(14, .semibold)).buttonFocus()
                dragSpace
                action(model.widgets.important ? "rectangle" : "list.bullet", "切换单项和重要日列表") {
                    model.widgets.important.toggle()
                }
            case .month:
                Button {
                    switch model.widgets.period {
                    case .month: model.widgets.period = .three
                    case .three: model.widgets.period = .week
                    case .week: model.widgets.period = .month
                    }
                } label: {
                    periodHeading
                }.buttonFocus().help("切换月、三日和周视图")
                    .accessibilityLabel(periodTitle).accessibilityHint("切换月、三日和周视图")
                    .layoutPriority(1)
                dragSpace
                action("chevron.left", "上一页") { model.turnDesktop(-1) }
                Button("今天") { model.desktopAnchor = nil }.foregroundStyle(palette.violet).fixedSize().buttonFocus()
                action("chevron.right", "下一页") { model.turnDesktop(1) }
            }
            Menu { commands } label: { Image(systemName: "ellipsis").frame(width: 18, height: 20) }
                .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                .accessibilityLabel("组件选项")
        }
        .font(font(12, .medium)).lineLimit(1).minimumScaleFactor(0.75).frame(height: headerHeight)
        .padding(.bottom, 7)
    }

    private var periodHeading: some View {
        let start = model.desktopStart
        let month = model.widgets.period == .month
        let year = month ? model.almanac.monthYear(start, compact: true) : ""
        let end = start.adding(days: max(0, model.widgets.period.rawValue - 1))
        return VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 4) {
                ViewThatFits(in: .horizontal) {
                    Text(periodTitle).fixedSize()
                    if month {
                        Text(String(format: "%04d.%02d", start.year, start.month)).fixedSize()
                        Text("\(start.month)月")
                    } else {
                        Text("\(start.month)/\(start.day)–\(end.month)/\(end.day)")
                    }
                }.font(font(year.isEmpty ? 14 : 13, .semibold))
                Image(systemName: "arrow.triangle.2.circlepath").font(font(10))
                    .foregroundStyle(palette.violet).accessibilityHidden(true)
            }
            if !year.isEmpty {
                Text(year).font(.system(size: min(10, 10 * scale))).foregroundStyle(palette.subtle)
            }
        }.frame(maxHeight: headerHeight)
    }

    private var dragSpace: some View {
        CardGrip().frame(minWidth: 23, maxWidth: .infinity, minHeight: 22)
            .overlay(Capsule().fill(palette.subtle.opacity(0.26)).frame(width: 23, height: 4).allowsHitTesting(false))
            .help("拖动移动卡片，按住 Shift 移动整列，按住 ⌥ 暂停吸附")
            .layoutPriority(-1)
    }

    private func action(_ image: String, _ label: String, perform: @escaping () -> Void) -> some View {
        Button(action: perform) {
            Image(systemName: image).frame(width: 19, height: 21).contentShape(Rectangle())
        }.buttonFocus().accessibilityLabel(label).help(label)
    }

    private func open(_ action: CardAction) { model.desktop?.open(action) }

    @ViewBuilder private var commands: some View {
        if model.desktopPeeking { Button("结束临时查看") { model.desktop?.finishPeek() } }
        Button("快捷新建日程") { open(.create(model.today)) }
        if kind == .month {
            Picker("视图", selection: $model.widgets.period) {
                ForEach(CardPeriod.allCases, id: \.self) { Text($0.title + "视图").tag($0) }
            }.pickerStyle(.inline)
            Button("回到今天") { model.desktopAnchor = nil }
        }
        if kind == .countdown {
            Divider()
            Toggle("最近三个重要日", isOn: $model.widgets.important)
            Button("下一个传统节日") { model.widgets.choose("festival") }
            Button("最近的倒数日") { model.widgets.choose("next") }
            if !model.widgets.previous.isEmpty {
                Button("恢复上一个目标") { model.widgets.choose(model.widgets.previous) }
            }
        }
        Divider()
        if model.widgets.enabled.count > 1 { Button("排成一列") { model.desktop?.arrange() } }
        Button("恢复预设大小") { model.widgets[kind].manual = nil }
        Button("外观与交互…") { model.desktop?.configure(kind) }
        Button("关闭" + kind.title) { model.widgets[kind].enabled = false }
    }

    private func todayBody(_ size: CGSize) -> some View {
        let day = model.today
        let info = model.agendaCalendar.almanac.info(day)
        let holiday = model.mark(for: info)
        let timeline = model.desktopTimeline
        let rows = timeline.upcoming
        let milestone = model.desktopMilestone
        let available = size.height - chromeHeight - 3 - ceil(46 * scale) - (milestone == nil ? 0 : 10 + ceil(15 * scale))
        let visible = model.widgets.expanded ? max(1, Int(available / (26 * scale))) : 1
        let notes = (info.festivals + [info.term].compactMap { $0 }).filter { holiday?.reason.contains($0) != true }
        let names = (notes + [holiday?.reason].compactMap { $0 }).joined(separator: " · ")
        return VStack(alignment: .leading, spacing: 0) {
            Button { open(.agenda(day, nil)) } label: {
                HStack(spacing: 10) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(info.lunar?.title ?? day.iso).font(font(14, .semibold))
                        Text(names.isEmpty ? (day.weekend ? "周末" : "工作日") : names)
                            .font(font(12, .medium)).foregroundStyle(palette.orange)
                    }
                    Spacer(minLength: 2)
                    VStack(alignment: .trailing, spacing: 1) {
                        Text(model.reading.main.time).font(font(26, .bold)).monospacedDigit().fixedSize()
                        Text(model.reading.main.title).font(font(11)).foregroundStyle(palette.subtle)
                    }
                }.contentShape(Rectangle())
            }
            .buttonFocus().help("查看当日安排")
            Spacer(minLength: 3)
            if rows.isEmpty {
                Button { open(.create(day)) } label: {
                    Label("暂无后续定时日程，点按新建", systemImage: "plus.circle")
                        .font(font(12)).foregroundStyle(palette.subtle)
                        .frame(maxWidth: .infinity, alignment: .leading).frame(height: 25)
                }.buttonFocus()
                if model.widgets.expanded { Spacer() }
            } else {
                ForEach(Array(rows.prefix(visible))) { row in
                    todayRow(row, next: timeline.next)
                }
            }
            if let milestone {
                Spacer(minLength: 4)
                Divider().padding(.bottom, 5)
                Button { open(.agenda(milestone.day, nil)) } label: {
                    HStack {
                        Text(milestone.title).foregroundStyle(palette.subtle)
                        Spacer()
                        Text(milestone.distance(from: day)).foregroundStyle(palette.orange).fixedSize()
                    }.font(font(12, .medium)).contentShape(Rectangle())
                }.buttonFocus()
            }
        }.lineLimit(1).minimumScaleFactor(0.78)
    }

    private func todayRow(_ row: AgendaRow, next: NextAgenda?) -> some View {
        let remaining = next.flatMap { $0.row.id == row.id ? $0.compactRemaining : nil }
        return Button { open(.agenda(row.day, row.id)) } label: {
            HStack(spacing: 6) {
                if model.widgets.expanded || remaining == nil {
                    Text(row.day == model.today ? "今天" : "明天").fixedSize()
                }
                Text(row.minute.map(Day.clock) ?? "").monospacedDigit().fixedSize()
                Text(model.desktopLabel(row, on: .today)).foregroundStyle(palette.ink)
                Spacer(minLength: 0)
                if let remaining {
                    Text(remaining).font(font(11, .semibold)).monospacedDigit().fixedSize()
                        .accessibilityLabel("下一项，" + remaining)
                } else {
                    Image(systemName: "chevron.right").font(font(10)).foregroundStyle(palette.subtle)
                }
            }
            .font(font(12, remaining == nil ? .medium : .semibold)).foregroundStyle(palette.violet)
            .padding(.horizontal, 5).frame(height: 26 * scale)
            .background(remaining == nil ? Color.clear : palette.wash, in: RoundedRectangle(cornerRadius: 7))
            .contentShape(Rectangle())
        }.buttonFocus(inset: 0)
    }

    @ViewBuilder private var countdownBody: some View {
        let target = model.desktopCountdown
        if model.widgets.important {
            let items = model.agendaCalendar.important(target, entries: model.agenda.entries, today: model.today)
            if items.isEmpty { noTarget }
            ForEach(items) { item in
                Divider()
                Button { open(.agenda(item.day, nil)) } label: {
                    HStack(spacing: 9) {
                        Text("\(item.day.month)/\(item.day.day)").font(font(12)).monospacedDigit()
                            .foregroundStyle(palette.subtle).frame(width: 38 * scale, alignment: .leading)
                        Text(item.title).font(font(13, .medium)).lineLimit(1).minimumScaleFactor(0.8)
                        Spacer(minLength: 0)
                        Text(item.distance(from: model.today)).font(font(12, .semibold)).foregroundStyle(palette.orange).fixedSize()
                    }.frame(maxHeight: .infinity).contentShape(Rectangle())
                }.buttonFocus(inset: 0)
            }
            if items.count < 3 { Spacer() }
        } else if let target {
            let delta = model.today.days(to: target.day)
            Button { open(.agenda(target.day, nil)) } label: {
                HStack(spacing: 5) {
                    VStack(alignment: .leading, spacing: 7) {
                        Text(target.title).font(font(19, .bold)).lineLimit(2)
                        Text(target.day.iso + "  周" + Day.weekdays[target.day.weekday])
                            .font(font(11)).foregroundStyle(palette.subtle).lineLimit(1)
                    }
                    Spacer(minLength: 2)
                    if delta == 0 {
                        Text("今天").font(font(24, .bold)).foregroundStyle(palette.orange).fixedSize()
                    } else {
                        VStack(alignment: .trailing, spacing: 0) {
                            Text(delta > 0 ? "还有" : "已过").font(font(11)).foregroundStyle(palette.subtle)
                            HStack(alignment: .firstTextBaseline, spacing: 3) {
                                Text(String(abs(delta))).font(font(34, .bold)).monospacedDigit()
                                Text("天").font(font(13, .medium))
                            }.foregroundStyle(palette.orange)
                        }.layoutPriority(1)
                    }
                }.frame(maxWidth: .infinity, maxHeight: .infinity).contentShape(Rectangle())
            }.minimumScaleFactor(0.7).buttonFocus()
        } else { noTarget }
    }

    private var noTarget: some View {
        Button { open(.settings) } label: {
            Label(model.widgets.target == "next" ? "暂无倒数日，选择其他目标" : "未找到目标，重新选择",
                  systemImage: "pin").font(font(13)).foregroundStyle(palette.subtle)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        }.buttonFocus()
    }

    private var periodTitle: String {
        let start = model.desktopStart
        if model.widgets.period == .month { return "\(start.year)年\(start.month)月" }
        let end = start.adding(days: model.widgets.period.rawValue - 1)
        return "\(start.month)/\(start.day) – \(end.month)/\(end.day)"
    }

    private func monthBody(_ size: CGSize) -> some View {
        let days = model.desktopDays
        let layout = DesktopMonthLayout(width: size.width - 32, height: size.height - chromeHeight - 24,
                                        rows: days.count / 7, scale: scale, weeks: model.options.weekNumbers)
        return VStack(spacing: 0) {
            HStack(spacing: 0) {
                if layout.weekWidth > 0 {
                    weekLabel("周", width: layout.weekWidth, height: 24)
                        .accessibilityLabel("ISO 周数")
                }
                ForEach(0..<7, id: \.self) { offset in
                    let index = (offset + (model.options.mondayFirst ? 1 : 0)) % 7
                    Text(Day.weekdays[index]).font(font(11, .medium))
                        .accessibilityLabel("星期" + Day.weekdays[index])
                        .foregroundStyle(index == 0 || index == 6 ? palette.orange : palette.subtle)
                        .frame(width: layout.cell.width, height: 24)
                }
            }
            ForEach(0..<(days.count / 7), id: \.self) { row in
                HStack(spacing: 0) {
                    if layout.weekWidth > 0 {
                        let week = DesktopMonthLayout.week(starting: days[row * 7])
                        let current = days[row * 7] <= model.today && model.today <= days[row * 7 + 6]
                        weekLabel(String(week), width: layout.weekWidth, height: layout.cell.height,
                                  current: current, lunar: layout.lunar)
                            .accessibilityLabel("第\(week)周")
                    }
                    ForEach(0..<7, id: \.self) { column in
                        dayCell(days[7 * row + column], lunar: layout.lunar, size: layout.cell)
                    }
                }
            }
        }
    }

    private func weekLabel(_ text: String, width: CGFloat, height: CGFloat,
                           current: Bool = false, lunar: Bool = false) -> some View {
        Text(text).font(font(10.5, current ? .bold : .medium)).monospacedDigit()
            .foregroundStyle(current ? palette.violet : palette.subtle)
            .offset(y: lunar ? -ceil(13 * scale) / 2 : 0)
            .padding(.trailing, 5 * scale)
            .frame(width: width, height: height, alignment: .trailing)
            .overlay(alignment: .trailing) {
                Rectangle().fill(palette.ink.opacity(0.10)).frame(width: 1)
            }
            .allowsHitTesting(false)
    }

    private func dayCell(_ day: Day, lunar: Bool, size: CGSize) -> some View {
        let info = model.agendaCalendar.almanac.info(day)
        let mark = model.mark(for: info)
        let current = day == model.today
        let adjacent = !current && day.month != model.desktopStart.month
        let rest = mark.map { $0.kind == .rest } ?? day.weekend
        let rows = model.rows(on: day)
        let preview = model.desktopPreview(day, items: rows)
        return Button { open(.agenda(day, nil)) } label: {
            VStack(spacing: 0) {
                Text(String(day.day)).font(font(14, current ? .bold : .medium))
                    .foregroundStyle(current ? Palette.todayInk : rest ? palette.orange : palette.ink)
                if lunar {
                    Text(info.caption).font(font(10)).lineLimit(1).minimumScaleFactor(0.72)
                        .frame(height: ceil(13 * scale))
                        .foregroundStyle(current ? Palette.todayInk : info.notable ? palette.violet : adjacent ? palette.ink : palette.subtle)
                }
            }
            .frame(width: max(1, size.width - 2), height: min(lunar ? 46 * scale : 32 * scale, max(1, size.height - 2)))
            .background(current ? Palette.todayFill : .clear, in: RoundedRectangle(cornerRadius: 9))
            .overlay(alignment: .topLeading) {
                if !rows.isEmpty { Circle().fill(current ? Palette.todayInk : palette.source(rows.compactMap(\.externalColor).first)).frame(width: 4, height: 4).padding(3) }
            }
            .overlay(alignment: .topTrailing) {
                if let mark {
                    let text = model.badgeText(for: day, mark: mark)
                    Text(text).font(font(size.width < 38 * scale ? 7.5 : 8, .bold))
                        .foregroundStyle(current ? Palette.todayInk : palette.badge(text))
                        .padding(current ? 2.5 : 1)
                        .offset(x: current ? 0 : 1, y: current ? 0 : -1)
                }
            }
            .frame(width: size.width, height: size.height).contentShape(Rectangle())
            .opacity(adjacent ? (contrast == .increased ? 0.85 : 0.56) : 1)
        }
        .buttonFocus(radius: 9, inset: 0)
        .disabled(!Day.bounds.contains(day)).help(preview).accessibilityLabel(preview)
        .contextMenu { dayCommands(day) }
    }

    @ViewBuilder private func dayCommands(_ day: Day) -> some View {
        Text(day.label)
        Button("新建日程") { open(.create(day)) }
        Button("查看当日安排") { open(.agenda(day, nil)) }
        Divider()
        commands
    }

    @State private var hoveredDay: Day?
    @FocusState private var addFocus: Day?

    private func periodBody(_ size: CGSize) -> some View {
        let days = model.desktopDays
        let height = max(1, (size.height - chromeHeight) / CGFloat(days.count))
        let limit = Self.periodRowLimit(height:height,scale:scale)
        return VStack(spacing: 0) {
            ForEach(days, id: \.self) { day in
                let today = day == model.today
                let items = model.rows(on: day)
                let mark = model.mark(for: model.agendaCalendar.almanac.info(day))
                let showAdd = voiceOver || hoveredDay == day || (addFocus == day && navigation.keyboard)
                HStack(spacing: 6) {
                    Button { open(.agenda(day, nil)) } label: {
                        HStack(spacing: 4) {
                            Text("\(day.month)/\(day.day)").font(font(13, .semibold))
                            Text(today ? "今天" : "周" + Day.weekdays[day.weekday]).font(font(11))
                            if let mark {
                                let text = model.badgeText(for: day, mark: mark)
                                Text(text).font(font(9, .semibold)).foregroundStyle(palette.badge(text))
                            }
                        }.foregroundStyle(today ? palette.orange : items.isEmpty ? palette.subtle : palette.ink)
                            .lineLimit(1).minimumScaleFactor(0.8)
                            .frame(width: 87 * scale, alignment: .leading)
                            .contentShape(Rectangle())
                    }.quietButton(hover: false).accessibilityLabel(model.desktopPreview(day, items: items))
                    VStack(alignment: .leading, spacing: 1) {
                        ForEach(Array(items.prefix(limit))) { row in
                            Button { open(.agenda(day, row.id)) } label: {
                                HStack(spacing: 6) {
                                    Text(row.minute.map(Day.clock) ?? "全天").monospacedDigit().fixedSize()
                                    Text(model.desktopLabel(row, on: .month)).lineLimit(1)
                                }.frame(maxWidth: .infinity, alignment: .leading).contentShape(Rectangle())
                            }.quietButton(hover: false, radius: 4, inset: 0)
                        }
                    }.font(font(12)).frame(maxWidth: .infinity, alignment: .leading)
                    if items.count > limit {
                        Button("+\(items.count - limit)") { open(.agenda(day, nil)) }.font(font(11))
                            .fixedSize().buttonFocus().help("查看当日全部 \(items.count) 项日程")
                            .accessibilityLabel("\(day.label)，还有 \(items.count - limit) 项日程")
                    }
                    Button { open(.create(day)) } label: {
                        Image(systemName: "plus").font(font(12, .semibold))
                            .foregroundStyle(palette.violet)
                            .opacity(showAdd ? 1 : 0)
                            .frame(width: 22, height: 22).contentShape(Rectangle())
                    }
                    .buttonFocus().focused($addFocus, equals: day)
                    .accessibilityLabel(day.label + "，新建日程").help("新建日程")
                }
                .padding(.horizontal, 5).frame(height: height)
                .contentShape(Rectangle())
                .onHover { inside in
                    if inside { hoveredDay = day } else if hoveredDay == day { hoveredDay = nil }
                }
                .background(today ? palette.orange.opacity(0.10) : hoveredDay == day ? palette.wash : .clear,
                            in: RoundedRectangle(cornerRadius: 9))
                .overlay(alignment: .bottom) {
                    if day != days.last && !today && day.adding(days: 1) != model.today {
                        Divider().opacity(0.42)
                    }
                }
                .disabled(!Day.bounds.contains(day)).contextMenu { dayCommands(day) }
            }
        }
    }

    static func periodRowLimit(height:CGFloat,scale:CGFloat) -> Int {
        // A 12 pt label needs one line plus the stack's 1 pt spacing.
        max(1, Int((height - 6) / (ceil(16 * scale) + 1)))
    }
}

/// Weekday headings, buttons and hit regions use the same seven equal columns.
struct DesktopMonthLayout {
    let weekWidth: CGFloat
    let cell: CGSize
    let lunar: Bool

    init(width: CGFloat, height: CGFloat, rows: Int, scale: CGFloat, weeks: Bool) {
        weekWidth = weeks ? ceil(21 * scale) : 0
        cell = CGSize(width: max(1, (width - weekWidth) / 7), height: max(1, height / CGFloat(max(1, rows))))
        lunar = cell.height >= 37 * scale && cell.width >= 35 * scale
    }

    static func week(starting first: Day) -> Int {
        (first.weekday == 0 ? first.adding(days: 1) : first).isoWeek
    }
}
