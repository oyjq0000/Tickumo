import SwiftUI

struct Palette {
    // Keep the small lunar caption legible on the same orange in either appearance.
    static let todayFill = Color(red: 1, green: 0.42, blue: 0.16)
    static let todayInk = Color(red: 0.14, green: 0.09, blue: 0.19)
    let dark: Bool
    var accent: ClockOptions.Accent = .violet
    var paper: Color { dark ? Color(white: 0.135) : Color(white: 0.998) }
    var ink: Color { dark ? .white : Color(red: 0.16, green: 0.12, blue: 0.21) }
    var orange: Color { dark ? Color(red: 1, green: 0.56, blue: 0.32) : Color(red: 0.78, green: 0.28, blue: 0.07) }
    var violet: Color {
        switch accent {
        case .violet: return dark ? Color(red: 0.78, green: 0.72, blue: 1) : Color(red: 0.39, green: 0.27, blue: 0.69)
        case .blue: return dark ? Color(red: 0.52, green: 0.78, blue: 1) : Color(red: 0.06, green: 0.34, blue: 0.67)
        case .green: return dark ? Color(red: 0.42, green: 0.86, blue: 0.69) : Color(red: 0.01, green: 0.40, blue: 0.31)
        case .rose: return dark ? Color(red: 1, green: 0.63, blue: 0.78) : Color(red: 0.65, green: 0.15, blue: 0.35)
        case .amber: return dark ? Color(red: 1, green: 0.74, blue: 0.41) : Color(red: 0.61, green: 0.27, blue: 0.02)
        }
    }
    var teal: Color { dark ? Color(red: 0.42, green: 0.87, blue: 0.76) : Color(red: 0.03, green: 0.49, blue: 0.39) }
    var subtle: Color { ink.opacity(dark ? 0.68 : 0.60) }
    func source(_ index: Int?) -> Color {
        switch index {
        case 0: return teal
        case 1: return .blue
        case 2: return orange
        case 3: return .pink
        case 4: return Palette(dark: dark).violet
        default: return violet
        }
    }
    func badge(_ text: String) -> Color {
        switch text {
        case "休": return teal
        case "班": return orange
        default: return Palette(dark: dark, accent: .rose).violet
        }
    }
    var wash: Color { violet.opacity(dark ? 0.12 : 0.075) }
}

struct PrimaryActionStyle: ButtonStyle {
    let palette: Palette
    @Environment(\.isEnabled) private var enabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label.font(.system(size: 13, weight: .semibold))
            .padding(.horizontal, 15).frame(height: 31)
            .foregroundStyle(palette.paper)
            .background(palette.violet, in: Capsule())
            .opacity(enabled ? (configuration.isPressed ? 0.78 : 1) : 0.45)
    }
}

struct Panel: View {
    @ObservedObject var model: ClockModel
    @Environment(\.colorScheme) private var scheme
    static let width: CGFloat = 400
    static let height: CGFloat = 592
    private var palette: Palette { Palette(dark: scheme == .dark, accent: model.options.accent) }

    var body: some View {
        Group {
            if model.screen == .almanac {
                AlmanacView(model: model, palette: palette)
            } else if model.screen == .backup {
                BackupView(model:model,hub:model.connections,palette:palette)
            } else if model.screen == .agenda {
                // A new request from a card must clear stale searches before scrolling to its row.
                AgendaList(model: model, palette: palette).id(model.agendaPresentation)
            } else if model.screen == .editor {
                AgendaEditor(model: model, palette: palette)
            } else if model.screen == .importing {
                AgendaImportView(model: model, palette: palette)
            } else {
                VStack(spacing: 0) {
                    clocks
                    Divider().padding(.horizontal, 18)
                    if model.screen == .months {
                        MonthPicker(model: model, palette: palette)
                    } else {
                        navigation
                        month
                        details
                        agendaBar
                    }
                }
            }
        }
        .frame(width: Self.width, height: Self.height)
        .background(palette.paper)
        .foregroundStyle(palette.ink)
        .tint(palette.violet)
        .environment(\.tickumoAccent, model.options.accent)
        .environment(\.locale, Locale(identifier: "zh_CN"))
    }

    private var clocks: some View {
        HStack(spacing: 10) {
            if let url = Bundle.main.url(forResource: "mark", withExtension: "svg"),
               let art = NSImage(contentsOf: url) {
                Image(nsImage: art).resizable().frame(width: 36, height: 36).accessibilityHidden(true)
            }
            city(model.reading.main)
            if let second = model.reading.second {
                Divider().frame(height: 26).padding(.horizontal, 2)
                city(second)
            }
            Spacer(minLength: 0)
            Button {
                model.menuBar?.presentSettings()
            } label: {
                Image(systemName: "gearshape").font(.system(size: 16)).frame(width: 28, height: 28)
            }
            .quietButton()
            .help("设置")
            .accessibilityLabel("设置")
            .keyboardShortcut(",", modifiers: .command)
        }
        .padding(.horizontal, 17)
        .frame(height: 62)
    }

    private func city(_ city: ClockReading.City) -> some View {
        HStack(spacing: 7) {
            Text(city.time)
                .font(.system(size: model.reading.second == nil ? 25 : 20, weight: .semibold, design: .rounded))
                .monospacedDigit()
            VStack(alignment: .leading, spacing: 1) {
                Text(city.title).font(.system(size: 11, weight: .medium))
                Text("\(city.day.month)/\(city.day.day) 周\(Day.weekdays[city.day.weekday])")
                    .font(.system(size: 10)).foregroundStyle(palette.subtle)
            }
        }.lineLimit(1).fixedSize()
    }

    private var navigation: some View {
        HStack(spacing: 6) {
            Button {
                model.screen = .months
            } label: {
                VStack(alignment: .leading, spacing: 1) {
                    HStack(spacing: 5) {
                        Text("\(String(model.selected.year))年\(model.selected.month)月").font(.system(size: 18, weight: .semibold))
                        Image(systemName: "chevron.down").font(.system(size: 10, weight: .semibold))
                    }
                    let year = model.almanac.monthYear(model.selected)
                    if !year.isEmpty { Text(year).font(.system(size: 11)).foregroundStyle(palette.subtle) }
                }
            }.quietButton().help("选择年月")
                .accessibilityLabel("选择年月，当前是\(String(model.selected.year))年\(model.selected.month)月")
            Spacer()
            Button { model.showToday() } label: {
                Text("今天").font(.system(size: 12, weight: .medium))
                    .foregroundStyle(palette.violet)
                    .padding(.horizontal, 11).frame(height: 26)
                    .background(palette.wash, in: Capsule()).contentShape(Capsule())
            }
            .quietButton(radius: 13)
            .keyboardShortcut("t", modifiers: [])
            arrow(-1, name: "上个月")
            arrow(1, name: "下个月")
        }
        .padding(.leading, 21).padding(.trailing, 16)
        .frame(height: 53)
    }

    private func arrow(_ offset: Int, name: String) -> some View {
        let next = model.selected.adding(months: offset)
        return Button {
            model.select(next)
        } label: {
            Image(systemName: offset < 0 ? "chevron.left" : "chevron.right")
                .font(.system(size: 13, weight: .semibold)).frame(width: 25, height: 28)
                .contentShape(Rectangle())
        }
        .quietButton().disabled(!Day.bounds.contains(next))
        .accessibilityLabel(name).help(name)

    }

    private var month: some View {
        VStack(spacing: 0) {
            Weekdays(model: model, palette: palette)
            MonthPages(model: model, viewport: model.viewport, palette: palette)
        }
        .background(CalendarWheelArea(model: model))
    }

    private var agendaBar: some View {
        let items = model.rows(on: model.selected)
        let upcoming = model.nextAgenda(in: items)
        let next = upcoming?.row ?? items.first
        return HStack(spacing: 12) {
            Button { model.showAgenda() } label: {
                HStack(spacing: 8) {
                    Image(systemName: "list.bullet.rectangle").font(.system(size: 16)).foregroundStyle(palette.violet)
                    VStack(alignment: .leading, spacing: 2) {
                        HStack(spacing: 4) {
                            Text(items.isEmpty ? "当日安排" : "当日安排 · \(items.count)项").font(.system(size: 13, weight: .medium))
                            if let upcoming {
                                Text(upcoming.compactRemaining).font(.system(size: 11, weight: .semibold))
                                    .foregroundStyle(palette.violet).monospacedDigit()
                            }
                            Image(systemName: "chevron.right").font(.caption2.weight(.semibold))
                                .foregroundStyle(palette.violet).accessibilityHidden(true)
                        }
                        .lineLimit(1).minimumScaleFactor(0.82)
                        if let next {
                            Text((next.minute.map { Day.clock($0) + "  " } ?? "") + next.title)
                                .lineLimit(1).font(.caption).foregroundStyle(palette.subtle)
                        } else if model.agenda.readError != nil || model.agenda.warning != nil {
                            Text("检查日程文件").font(.caption).foregroundStyle(palette.orange)
                        }
                    }
                }.frame(maxWidth: .infinity, alignment: .leading).contentShape(Rectangle())
            }.quietButton().help("查看当日安排")
            Button("近期日程") { model.showAgenda(.upcoming) }
                .quietButton().foregroundStyle(palette.violet).keyboardShortcut("l").help("查看未来 14 天的日程 ⌘L")
            Button { model.scope = .day; model.edit() } label: {
                Label("新建", systemImage: "plus")
                    .font(.system(size: 13, weight: .medium)).padding(.horizontal, 13).frame(height: 31)
                    .background(palette.violet, in: Capsule()).foregroundStyle(palette.paper)
            }.quietButton(radius: 16).keyboardShortcut("n").help("新建日程 ⌘N")
        }.padding(.horizontal, 20).padding(.bottom, 12).frame(height: 58)
    }

    private var details: some View {
        let item = model.detail
        let mark = model.schedule.mark(item, override: model.overrides[item.date.iso], includePeriod: true)
        let day = item.date
        let difference = model.today.days(to: day)
        let distance = difference == 0 ? "今天" : "\(abs(difference)) 天" + (difference < 0 ? "前" : "后")
        let reason = mark?.reason ?? (day.weekend ? "周末" : "工作日")
        let notes = (item.festivals + [item.term].compactMap { $0 }).filter { !reason.contains($0) }
        let hasSchedule = model.schedule.years.contains(day.year)
        return VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 7) {
                Text(day.label).font(.system(size: 14, weight: .semibold))
                Text(distance).font(.system(size: 11)).foregroundStyle(palette.subtle)
                Spacer()
                Text(item.lunar?.title ?? "超出农历范围")
                    .font(.system(size: 13, weight: .medium)).foregroundStyle(palette.violet)
            }
            HStack(spacing: 6) {
                if let mark {
                    Badge(text: model.badgeText(for: day, mark: mark), palette: palette)
                }
                Text((notes + [reason, mark?.period].compactMap { $0 }).joined(separator: " · "))
                    .lineLimit(1).minimumScaleFactor(0.8)
                Spacer(minLength: 0)
                if !hasSchedule {
                    let reason = model.holidayFailures[day.year]
                    Button {
                        model.refreshHolidays(year:day.year)
                    } label: {
                        Text(model.refreshing ? "正在更新…" : (reason.map { $0 + " · 重试" } ?? "暂无调休 · 获取"))
                            .font(.system(size:11,weight:.medium)).foregroundStyle(palette.violet)
                    }.quietButton().disabled(model.refreshing).fixedSize()
                        .help("从 holiday-cn 获取 \(day.year) 年调休，仅更新这一年")
                        .accessibilityLabel("获取 \(day.year) 年调休数据")
                }
            }
            .font(.system(size: 12)).foregroundStyle(palette.subtle)
            HStack(spacing: 6) {
                Text("第\(day.isoWeek)周 · 第\(day.dayOfYear)天 · 年进度 \(day.yearPercent)%")
                    .font(.system(size: 11)).foregroundStyle(palette.subtle)
                Spacer()
                Button { model.screen = .almanac } label: {
                    HStack(spacing: 3) {
                        Text("黄历详情").font(.system(size: 12, weight: .medium))
                        Image(systemName: "chevron.right").font(.system(size: 9, weight: .bold))
                    }.foregroundStyle(palette.violet).contentShape(Rectangle())
                }.quietButton().help("查看黄历详情 ↩")
            }
        }
        .padding(.horizontal, 14).frame(maxWidth: .infinity).frame(height: 85)
        .background(palette.wash, in: RoundedRectangle(cornerRadius: 14))
        .padding(.horizontal, 18).frame(maxHeight: .infinity)
    }
}

private struct Weekdays: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    var body: some View {
        HStack(spacing: 0) {
            if model.options.weekNumbers {
                WeekLabel(text: "周", height: 24, palette: palette)
                    .accessibilityLabel("ISO 周数").help("ISO 周数，以当行星期一为准")
            }
            ForEach(0..<7, id: \.self) { column in
                let weekday = (column + (model.options.mondayFirst ? 1 : 0)) % 7
                Text(Day.weekdays[weekday])
                    .accessibilityLabel("星期" + Day.weekdays[weekday])
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(weekday == 0 || weekday == 6 ? palette.orange : palette.subtle)
                    .frame(width: WeekLabel.dayWidth(showWeeks: model.options.weekNumbers), height: 24)
            }
        }
    }
}

/// Reuse the calendar cells without installing wheel monitors, changing the
/// selection, or loading the agenda editor into a second window.
struct CalendarAppearancePreview: View {
    @ObservedObject var model: ClockModel
    @Environment(\.colorScheme) private var scheme
    static let size = NSSize(width: 400, height: 400)

    var body: some View {
        let palette = Palette(dark: scheme == .dark, accent: model.options.accent)
        VStack(spacing: 0) {
            HStack {
                Text("\(String(model.selected.year))年\(model.selected.month)月").font(.headline)
                Spacer()
                Text("月历预览").font(.callout).foregroundStyle(palette.violet)
            }.padding(.horizontal, 23).frame(height: 46)
            Weekdays(model: model, palette: palette)
            MonthPage(model: model, palette: palette, month: model.selected.first, days: model.grid)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .background(palette.paper).foregroundStyle(palette.ink)
        .allowsHitTesting(false)
    }
}

private struct WeekLabel: View {
    let text: String
    let height: CGFloat
    let palette: Palette
    var current = false

    static func dayWidth(showWeeks: Bool) -> CGFloat { showWeeks ? 49 : 52 }

    var body: some View {
        Text(text)
            .font(.system(size: 10.5, weight: current ? .bold : .medium, design: .rounded))
            .monospacedDigit()
            .foregroundStyle(current ? palette.violet : palette.subtle)
            .offset(y: text == "周" ? 0 : -7)
            .frame(width: 15, height: height, alignment: .trailing)
            .padding(.trailing, 6)
            .overlay(alignment: .trailing) {
                Rectangle().fill(palette.ink.opacity(0.10)).frame(width: 1)
            }
    }
}

private struct MonthPages: View {
    @ObservedObject var model: ClockModel
    @ObservedObject var viewport: MonthViewport
    let palette: Palette

    var body: some View {
        let height = MonthWheel.height
        let offset = viewport.offset
        return ZStack {
            MonthPage(model: model, palette: palette, month: model.selected.first, days: model.grid)
                .offset(y: -offset)
            if offset != 0 {
                let direction = offset > 0 ? 1 : -1
                let adjacent = model.selected.first.adding(months: direction)
                MonthPage(model: model, palette: palette, month: adjacent,
                          days: direction > 0 ? model.followingGrid : model.precedingGrid)
                    .offset(y: CGFloat(direction) * height - offset)
            }
        }.frame(width: 364, height: height).clipped().contentShape(Rectangle())
    }
}

private struct MonthPage: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    let month: Day
    let days: [DayInfo]

    var body: some View {
        let rows = days.count / 7
        let continuous = !model.options.wheelByMonth
        let height = (MonthWheel.height - (continuous ? 22 : 0)) / CGFloat(max(1, rows))
        return VStack(spacing: 0) {
            if continuous {
                HStack(spacing: 10) {
                    Rectangle().fill(palette.wash).frame(height: 1)
                    Text("\(String(month.year)) 年 \(month.month) 月")
                        .font(.system(size: 11, weight: .semibold)).foregroundStyle(palette.violet).fixedSize()
                    Rectangle().fill(palette.wash).frame(height: 1)
                }.frame(height: 22)
            }
            ForEach(0..<rows, id: \.self) { week in
                HStack(spacing: 0) {
                    if model.options.weekNumbers {
                        let monday = days[week * 7 + (model.options.mondayFirst ? 0 : 1)].date
                        let current = days[week * 7].date <= model.today && model.today <= days[week * 7 + 6].date
                        WeekLabel(text: String(monday.isoWeek), height: height, palette: palette, current: current)
                            .accessibilityLabel("第\(monday.isoWeek)周")
                    }
                    ForEach(0..<7, id: \.self) { column in
                        cell(days[week * 7 + column], height: height)
                    }
                }
            }
        }.frame(width: 364, height: MonthWheel.height)
    }

    private func cell(_ info: DayInfo, height: CGFloat) -> some View {
        let mark = model.mark(for: info)
        return DayButton(info: info, mark: mark, badge: mark.map { model.badgeText(for: info.date, mark: $0) },
                  type: model.options.calendarType, hasEvents: model.hasEvents(info),
                  source: model.externalRows[info.date]?.first?.externalColor, today: model.today,
                  selected: model.selected, month: month, width: WeekLabel.dayWidth(showWeeks: model.options.weekNumbers),
                  height: height, palette: palette) {
            model.select(info.date)
        }
        .contextMenu {
            Button("黄历详情") { model.select(info.date); model.screen = .almanac }
            Button("新建日程") {
                model.select(info.date)
                model.scope = .day
                model.edit()
            }
            Button("查看当日安排") { model.select(info.date); model.showAgenda() }
            Divider()
            Button("标记为休息日") { model.setOverride(.rest, for: info.date) }
            Button("标记为上班日") { model.setOverride(.work, for: info.date) }
            Divider()
            Button("恢复默认") { model.setOverride(nil, for: info.date) }
                .disabled(model.overrides[info.date.iso] == nil)
        }
        .disabled(!Day.bounds.contains(info.date))
    }
}

private struct Badge: View {
    let text: String
    let palette: Palette

    var body: some View {
        let color = palette.badge(text)
        Text(text)
            .font(.system(size: 9, weight: .semibold))
            .frame(width: 13, height: 13)
            .foregroundStyle(color)
            .background(color.opacity(0.13), in: RoundedRectangle(cornerRadius: 4))
    }
}

private struct DayButton: View {
    let info: DayInfo
    let mark: HolidaySchedule.Mark?
    let badge: String?
    let type: ClockOptions.CalendarType
    let hasEvents: Bool
    let source: Int?
    let today: Day
    let selected: Day
    let month: Day
    let width, height: CGFloat
    let palette: Palette
    let choose: () -> Void
    @State private var hover = false
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        let current = info.date == today
        let picked = info.date == selected
        let numberSize: CGFloat = type == .large ? 18 : type == .compact ? 14 : 16
        let captionSize: CGFloat = type == .large ? 12 : type == .compact ? 10 : 10.5
        let adjacent = !current && !picked && info.date.month != month.month
        let rest = mark.map { $0.kind == .rest } ?? info.date.weekend
        let shape = RoundedRectangle(cornerRadius: 11, style: .continuous)
        let fill = current ? Palette.todayFill : (hover || picked ? palette.wash : .clear)
        Button(action: choose) {
            VStack(spacing: 1) {
                Text("\(info.date.day)")
                    .font(.system(size: numberSize, weight: current || picked ? .bold : .medium, design: .rounded))
                    .foregroundStyle(current ? Palette.todayInk : rest ? palette.orange : palette.ink)
                Text(info.caption)
                    .font(.system(size: captionSize, weight: info.notable ? .medium : .regular))
                    .foregroundStyle(current ? Palette.todayInk : info.notable ? palette.violet : adjacent ? palette.ink : palette.subtle)
                    .lineLimit(1).minimumScaleFactor(0.8)
            }
            .frame(width: width - 4, height: min(61, height - 5))
            .background(fill, in: shape)
            .overlay { if picked && !current { shape.stroke(palette.violet, lineWidth: 1.2) } }
            .overlay(alignment: .topLeading) {
                if hasEvents {
                    Circle().fill(current ? Palette.todayInk : palette.source(source)).frame(width: 5, height: 5).padding(5)
                }
            }
            .overlay(alignment: .topTrailing) {
                if let badge {
                    Badge(text: badge, palette: palette)
                        .background(palette.paper, in: RoundedRectangle(cornerRadius: 4))
                        .offset(x: type == .large ? 2 : 1, y: -1)
                }
            }
            .frame(width: width, height: height)
            .opacity(adjacent ? (contrast == .increased ? 0.85 : 0.56) : 1)
            .contentShape(Rectangle())
        }
        .quietButton(hover: false, radius: 11, inset: 0)
        .onHover { hover = $0 }
        .accessibilityLabel([current ? "今天" : nil, info.date.label, info.lunar?.title, info.caption, mark?.reason, hasEvents ? "有日程" : nil]
            .compactMap { $0 }.joined(separator: "，"))
        .accessibilityAddTraits(picked ? .isSelected : [])
    }
}

private struct MonthPicker: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    @State private var input = ""
    @FocusState private var enteringYear: Bool
    private var picker: MonthSelection { model.monthPicker }

    private func lunarYear(_ year: Int) -> (name: String, festival: String) {
        guard let cny = model.almanac.solarDate(lunarYear: year, month: 1, day: 1),
              let title = model.almanac.lunar(cny)?.yearTitle else { return ("", "") }
        return (title, "\(cny.month)月\(cny.day)日春节")
    }

    var body: some View {
        VStack(spacing: 18) {
            HStack {
                Button { model.backFromMonthPicker() } label: {
                    Label(picker.choosingYear ? "选月" : "月历", systemImage: "chevron.left")
                }.quietButton()
                Spacer()
                Button("今天") { model.showToday() }.quietButton().keyboardShortcut("t", modifiers: [])
            }
            .foregroundStyle(palette.violet)
            .overlay { Text(picker.choosingYear ? "选择年份" : "选择月份").font(.headline) }
            HStack {
                step(-1)
                Spacer()
                if picker.choosingYear {
                    Text("\(String(picker.range.lowerBound)) – \(String(picker.range.upperBound)) 年")
                        .font(.system(size: 19, weight: .semibold)).monospacedDigit()
                } else {
                    Button { model.monthPicker.showYears() } label: {
                        HStack(spacing: 7) {
                            Text("\(String(picker.year)) 年").font(.system(size: 20, weight: .semibold)).monospacedDigit()
                            Image(systemName: "chevron.down").font(.system(size: 11, weight: .bold))
                        }.foregroundStyle(palette.violet)
                            .padding(.horizontal, 16).frame(height: 36).background(palette.wash, in: Capsule())
                    }.quietButton().help("选择年份")
                        .accessibilityLabel("选择年份，当前为\(String(picker.year))年")
                }
                Spacer()
                step(1)
            }.frame(height: 36)
            if picker.choosingYear {
                yearGrid.background(CalendarWheelArea(model: model))
                yearEntry
            } else {
                let info = lunarYear(picker.year)
                Text(info.name + " · " + info.festival)
                    .font(.callout).foregroundStyle(palette.subtle)
                monthGrid.background(CalendarWheelArea(model: model))
                Text("点上方年份可按十年浏览，也可直接输入年份")
                    .font(.caption).foregroundStyle(palette.subtle)
            }
        }
        .padding(.horizontal, 22).frame(maxHeight: .infinity)
        .onChange(of: picker.decade) { _ in input = "" }
    }

    private func step(_ direction: Int) -> some View {
        let title = picker.choosingYear ? (direction < 0 ? "前十年" : "后十年") : (direction < 0 ? "上一年" : "下一年")
        return Button { model.monthPicker.step(direction) } label: {
            Image(systemName: direction < 0 ? "chevron.left" : "chevron.right")
                .font(.system(size: 14, weight: .semibold)).frame(width: 36, height: 36)
                .background(palette.wash, in: Circle()).contentShape(Rectangle())
        }
        .quietButton().disabled(!picker.canStep(direction))
        .accessibilityLabel(Text(title)).help(title + "（" + (direction < 0 ? "Page Up" : "Page Down") + "）")
    }

    private var monthGrid: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.flexible()), count: 3), spacing: 10) {
            ForEach(1...12, id: \.self) { month in
                let active = model.selected.year == picker.year && model.selected.month == month
                let current = model.today.year == picker.year && model.today.month == month
                Button { model.chooseMonth(month) } label: {
                    Text("\(month) 月").font(.system(size: 16, weight: .medium))
                        .frame(maxWidth: .infinity).frame(height: 64)
                }
                .buttonStyle(PickerCellStyle(palette: palette, active: active, current: current)).buttonFocus(radius: 12)
                .accessibilityAddTraits(active ? .isSelected : [])
            }
        }
    }

    private var yearGrid: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.flexible()), count: 3), spacing: 10) {
            ForEach(Array(picker.cells), id: \.self) { value in
                let info = lunarYear(value)
                let active = picker.year == value
                Button { model.monthPicker.choose(value) } label: {
                    VStack(spacing: 3) {
                        Text(String(value)).font(.system(size: 16, weight: .semibold)).monospacedDigit()
                        Text(info.name).font(.caption).opacity(0.85)
                    }.frame(maxWidth: .infinity).frame(height: 64)
                }
                .buttonStyle(PickerCellStyle(palette: palette, active: active, current: model.today.year == value,
                                             adjacent: !picker.range.contains(value))).buttonFocus(radius: 12)
                .help(info.festival)
                .accessibilityLabel("\(String(value))年，\(info.name)，\(info.festival)")
                .accessibilityAddTraits(active ? .isSelected : [])
            }
        }
    }

    private var yearEntry: some View {
        let target = MonthSelection.typedYear(input)
        return HStack(spacing: 10) {
            TextField("输入年份", text: $input).frame(width: 94)
                .focused($enteringYear)
                .task {
                    // Wait until SwiftUI has replaced the focused year button with this field.
                    await Task.yield()
                    if !Task.isCancelled { enteringYear = true }
                }
                .onSubmit { if let target { model.monthPicker.choose(target) } }
            Button("前往") { if let target { model.monthPicker.choose(target) } }.disabled(target == nil)
            Text("1901 – 2100 年").font(.caption)
                .foregroundStyle(input.count >= 4 && target == nil ? palette.orange : palette.subtle)
        }.frame(height: 30)
    }
}

private struct PickerCellStyle: ButtonStyle {
    let palette: Palette
    let active: Bool
    let current: Bool
    var adjacent = false

    func makeBody(configuration: Configuration) -> some View {
        let shape = RoundedRectangle(cornerRadius: 12)
        return configuration.label
            .foregroundStyle(active ? palette.paper : (adjacent ? palette.subtle : palette.violet))
            .background(active ? palette.violet : palette.wash, in: shape)
            .overlay { if current && !active { shape.strokeBorder(palette.orange, lineWidth: 1.5) } }
            .contentShape(shape)
            .opacity(configuration.isPressed ? 0.72 : 1)
    }
}
