import SwiftUI

struct DesktopCard: View {
    @ObservedObject var model: ClockModel
    let kind: CardKind
    @Environment(\.colorScheme) private var scheme
    private var palette: Palette { Palette(dark: scheme == .dark) }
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
                HStack(spacing: 7) {
                    Image(systemName: kind.symbol).foregroundStyle(accent)
                    switch kind {
                    case .today:
                        Button(model.today.label) { open(.agenda(model.today, nil)) }.font(font(15, .semibold))
                        dragSpace
                        action("plus", "新建日程") { open(.create(model.today)) }
                        action(model.widgets.expanded ? "chevron.up" : "chevron.down",
                               model.widgets.expanded ? "收起日程" : "展开日程") { model.widgets.expanded.toggle() }
                    case .countdown:
                        Button(model.widgets.important ? "最近三个重要日" : "倒数日") {
                            model.widgets.important.toggle()
                        }.font(font(14, .semibold))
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
                            let title = model.widgets.period == .month ? model.almanac.monthYear(model.desktopStart,compact:true) : ""
                            VStack(alignment: .leading, spacing: 0) {
                                HStack(spacing: 4) {
                                    Text(periodTitle).font(font(title.isEmpty ? 15 : 13, .semibold))
                                    Image(systemName:"arrow.triangle.2.circlepath").font(font(10))
                                        .foregroundStyle(palette.violet).accessibilityHidden(true)
                                }
                                if !title.isEmpty {
                                    Text(title).font(.system(size: min(10,10*scale))).foregroundStyle(palette.subtle)
                                }
                            }.frame(maxHeight: 28)
                        }.help("切换月、三日和周视图").accessibilityHint("切换月、三日和周视图")
                        dragSpace
                        action("chevron.left", "上一页") { model.turnDesktop(-1) }
                        Button("今天") { model.desktopAnchor = nil }.foregroundStyle(palette.violet)
                        action("chevron.right", "下一页") { model.turnDesktop(1) }
                    }
                    Menu { commands } label: { Image(systemName: "ellipsis").frame(width: 18, height: 20) }
                        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                        .accessibilityLabel("组件选项")
                }
                .font(font(12, .medium)).lineLimit(1).minimumScaleFactor(0.75).frame(height: 25)
                .padding(.bottom, 7)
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
            .overlay(alignment: .bottomTrailing) {
                CardResizeGrip().frame(width: 18, height: 18)
                    .overlay(Image(systemName: "line.diagonal").font(.system(size: 9))
                        .foregroundStyle(palette.subtle.opacity(0.55)).allowsHitTesting(false))
                    .help("拖动调整大小")
            }
            .contentShape(shape)
            .contextMenu { commands }
        }
        .buttonStyle(.plain).foregroundStyle(palette.ink).tint(palette.violet)
        .environment(\.locale, Locale(identifier: "zh_CN"))
    }

    private var dragSpace: some View {
        CardGrip().frame(minWidth: 10, maxWidth: .infinity, minHeight: 22)
            .overlay(Capsule().fill(palette.subtle.opacity(0.26)).frame(width: 23, height: 4).allowsHitTesting(false))
            .help("拖动移动卡片，按住 Shift 移动整列，按住 ⌥ 暂停吸附")
    }

    private func action(_ image: String, _ label: String, perform: @escaping () -> Void) -> some View {
        Button(action: perform) {
            Image(systemName: image).frame(width: 19, height: 21).contentShape(Rectangle())
        }.accessibilityLabel(label).help(label)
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
        let rows = model.coming
        let visible = model.widgets.expanded ? max(3, Int((size.height - 118 * scale) / (26 * scale))) : 1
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
                        Text(model.reading.main.time).font(font(26, .bold)).monospacedDigit()
                        Text(model.reading.main.title).font(font(11)).foregroundStyle(palette.subtle)
                    }
                }.contentShape(Rectangle())
            }
            .help("查看当日安排")
            Spacer(minLength: 3)
            if rows.isEmpty {
                Button { open(.create(day)) } label: {
                    Label("暂无后续定时日程，点按新建", systemImage: "plus.circle")
                        .font(font(12)).foregroundStyle(palette.subtle)
                        .frame(maxWidth: .infinity, alignment: .leading).frame(height: 25)
                }
                if model.widgets.expanded { Spacer() }
            } else {
                ForEach(Array(rows.prefix(visible))) { row in
                    Button { open(.agenda(row.day, row.id)) } label: {
                        HStack(spacing: 8) {
                            Text(row.day == day ? "今天" : "明天")
                            Text(row.minute.map(Day.clock) ?? "").monospacedDigit()
                            Text(model.desktopLabel(row)).foregroundStyle(palette.ink)
                            Spacer(minLength: 0)
                            Image(systemName: "chevron.right").font(font(10)).foregroundStyle(palette.subtle)
                        }.font(font(12, .medium)).foregroundStyle(palette.violet)
                         .frame(height: 26 * scale).contentShape(Rectangle())
                    }
                }
            }
            if let milestone = model.desktopMilestone {
                Spacer(minLength: 4)
                Divider().padding(.bottom, 5)
                Button { open(.agenda(milestone.day, nil)) } label: {
                    HStack {
                        Text(milestone.title).foregroundStyle(palette.subtle)
                        Spacer()
                        Text(milestone.distance(from: day)).foregroundStyle(palette.orange)
                    }.font(font(12, .medium)).contentShape(Rectangle())
                }
            }
        }.lineLimit(1).minimumScaleFactor(0.78)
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
                        Text(item.title).font(font(13, .medium)).lineLimit(1)
                        Spacer(minLength: 0)
                        Text(item.distance(from: model.today)).font(font(12, .semibold)).foregroundStyle(palette.orange)
                    }.frame(maxHeight: .infinity).contentShape(Rectangle())
                }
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
                        Text("今天").font(font(24, .bold)).foregroundStyle(palette.orange)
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
            }.minimumScaleFactor(0.7)
        } else { noTarget }
    }

    private var noTarget: some View {
        Button { open(.settings) } label: {
            Label(model.widgets.target == "next" ? "暂无倒数日，选择其他目标" : "未找到目标，重新选择",
                  systemImage: "pin").font(font(13)).foregroundStyle(palette.subtle)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private var periodTitle: String {
        let start = model.desktopStart
        if model.widgets.period == .month { return "\(start.year)年\(start.month)月" }
        let end = start.adding(days: model.widgets.period.rawValue - 1)
        return "\(start.month)/\(start.day) – \(end.month)/\(end.day)"
    }

    private func monthBody(_ size: CGSize) -> some View {
        let days = model.desktopDays
        let columns = CGFloat(7)
        let w = max(1, (size.width - 32) / columns)
        let h = max(1, (size.height - 82) / CGFloat(days.count / 7))
        let lunar = h >= 37 * scale && w >= 39 * scale
        return VStack(spacing: 0) {
            HStack(spacing: 0) {
                ForEach(0..<7, id: \.self) { offset in
                    let index = (offset + (model.options.mondayFirst ? 1 : 0)) % 7
                    Text(Day.weekdays[index]).font(font(11, .medium))
                        .foregroundStyle(index == 0 || index == 6 ? palette.orange : palette.subtle)
                        .frame(width: w, height: 24)
                }
            }
            ForEach(0..<(days.count / 7), id: \.self) { row in
                HStack(spacing: 0) {
                    ForEach(0..<7, id: \.self) { column in
                        dayCell(days[7 * row + column], lunar: lunar, size: CGSize(width: w, height: h))
                    }
                }
            }
        }
    }

    private func dayCell(_ day: Day, lunar: Bool, size: CGSize) -> some View {
        let info = model.agendaCalendar.almanac.info(day)
        let mark = model.mark(for: info)
        let current = day == model.today
        let rest = mark.map { $0.kind == .rest } ?? day.weekend
        let rows = model.rows(on: day)
        let preview = model.desktopPreview(day, items: rows)
        return Button { open(.agenda(day, nil)) } label: {
            VStack(spacing: 0) {
                Text(String(day.day)).font(font(14, current ? .bold : .medium))
                    .foregroundStyle(current ? Palette.todayInk : rest ? palette.orange : palette.ink)
                if lunar {
                    Text(info.caption).font(font(10)).lineLimit(1).minimumScaleFactor(0.72)
                        .foregroundStyle(current ? Palette.todayInk : info.notable ? palette.violet : palette.subtle)
                }
            }
            .frame(width: max(1, size.width - 2), height: min(lunar ? 46 * scale : 32 * scale, max(1, size.height - 2)))
            .background(current ? Palette.todayFill : .clear, in: RoundedRectangle(cornerRadius: 9))
            .overlay(alignment: .topLeading) {
                if !rows.isEmpty { Circle().fill(current ? Palette.todayInk : palette.source(rows.compactMap(\.externalColor).first)).frame(width: 4, height: 4).padding(3) }
            }
            .overlay(alignment: .topTrailing) {
                if let mark {
                    Text(mark.kind.rawValue).font(font(8, .bold)).padding(2)
                        .foregroundStyle(current ? Palette.todayInk : mark.kind == .rest ? palette.teal : palette.orange)
                }
            }
            .frame(width: size.width, height: size.height).contentShape(Rectangle())
            .opacity(day.month == model.desktopStart.month || current ? 1 : 0.4)
        }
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

    private func periodBody(_ size: CGSize) -> some View {
        let days = model.desktopDays
        let height = max(1, (size.height - 58) / CGFloat(days.count))
        let limit = Self.periodRowLimit(height:height,scale:scale)
        return VStack(spacing: 0) {
            ForEach(days, id: \.self) { day in
                let today = day == model.today
                let items = model.rows(on: day)
                let mark = model.mark(for: model.agendaCalendar.almanac.info(day))
                HStack(spacing: 9) {
                    Button { open(.agenda(day, nil)) } label: {
                        HStack(spacing: 4) {
                            Text("\(day.month)/\(day.day)").font(font(13, .semibold))
                            Text(today ? "今天" : "周" + Day.weekdays[day.weekday]).font(font(11))
                            if let mark {
                                Text(mark.kind.rawValue).font(font(9, .semibold))
                                    .foregroundStyle(mark.kind == .rest ? palette.teal : palette.orange)
                            }
                        }.foregroundStyle(today ? palette.orange : palette.violet)
                            .lineLimit(1).minimumScaleFactor(0.8)
                            .frame(width: 87 * scale, alignment: .leading)
                    }
                    VStack(alignment: .leading, spacing: 1) {
                        if items.isEmpty { Text("暂无安排").foregroundStyle(palette.subtle) }
                        ForEach(Array(items.prefix(limit))) { row in
                            Button { open(.agenda(day, row.id)) } label: {
                                Text((row.minute.map(Day.clock) ?? "全天") + "   " + model.desktopLabel(row))
                                    .monospacedDigit().lineLimit(1)
                            }
                        }
                    }.font(font(12)).frame(maxWidth: .infinity, alignment: .leading)
                    if items.count > limit {
                        Button("+\(items.count - limit)") { open(.agenda(day, nil)) }.font(font(11))
                    }
                    action("plus", "新建日程") { open(.create(day)) }
                }
                .padding(.horizontal, 5).frame(height: height)
                .background(today ? palette.orange.opacity(0.09) : .clear, in: RoundedRectangle(cornerRadius: 9))
                .overlay(alignment: .bottom) { if day != days.last && !today { Divider() } }
                .disabled(!Day.bounds.contains(day)).contextMenu { dayCommands(day) }
            }
        }
    }

    static func periodRowLimit(height:CGFloat,scale:CGFloat) -> Int {
        // A 12 pt label needs one line plus the stack's 1 pt spacing.
        max(1, Int((height - 6) / (ceil(16 * scale) + 1)))
    }
}
