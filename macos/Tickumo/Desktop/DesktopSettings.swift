import SwiftUI

struct DesktopSettings: View {
    @ObservedObject var model: ClockModel
    @ObservedObject var companion: CompanionController
    @ObservedObject var store: QuotaStore
    let palette: Palette

    var body: some View {
        SettingsGroup(name: "桌面卡片", palette: palette, spacing: 12) {
            ForEach(CardKind.allCases) { kind in
                HStack {
                    Image(systemName: kind.symbol).frame(width: 19)
                        .foregroundStyle(kind == .countdown ? palette.orange : palette.violet)
                    Text(kind.title)
                    Spacer()
                    Toggle(kind.title, isOn: $model.widgets[kind].enabled)
                        .labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
                }.frame(height: 24)
            }
            if !model.widgets.enabled.isEmpty {
                HStack {
                    Button(model.desktopPeeking ? "结束查看" : "临时查看") { model.desktop?.togglePeek() }
                    Button("排成一列") { model.desktop?.arrange() }.disabled(model.widgets.enabled.count < 2)
                    Button("恢复位置") { model.desktop?.arrange(reset: true) }
                }
            }
            Divider()
            SettingsLink(title: "卡片内容与外观", icon: "slider.horizontal.3", palette: palette) {
                if let first = model.widgets.enabled.first, !model.widgets[model.cardSelection].enabled {
                    model.cardSelection = first
                }
                model.showSettings(.cards)
            }
        }
        SettingsGroup(name: "桌面伙伴与额度", palette: palette, spacing: 12) {
            HStack {
                SettingsLink(title: "桌面伙伴", icon: "pawprint.fill", palette: palette) {
                    model.showSettings(.companion)
                }
                Toggle("显示桌面伙伴", isOn: $companion.options.enabled)
                    .labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
            }
            Divider()
            HStack {
                SettingsLink(title: "订阅额度", icon: "chart.bar.fill", palette: palette) {
                    model.showSettings(.quota)
                }
                Toggle("显示订阅额度", isOn: $store.options.enabled)
                    .labelsHidden().toggleStyle(SettingsToggleStyle(.switchOnly))
            }
            Text("开启后会读取本机 CC Switch 配置，用所选凭据向供应商查询额度。可先点「订阅额度」选择来源。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            if companion.options.enabled || store.options.enabled {
                Divider()
                HStack {
                    Toggle("保持置顶", isOn: $companion.options.onTop)
                    Spacer()
                    Button("恢复位置") { companion.resetPosition() }
                }
            }
        }
    }
}

struct CardSettings: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    private var selected: CardKind { model.cardSelection }
    private var style: Binding<CardStyle> { $model.widgets[selected] }
    private var prefs: DesktopOptions { model.widgets }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Picker("调整卡片", selection: $model.cardSelection) {
                ForEach(CardKind.allCases) { kind in Text(kind.title).tag(kind) }
            }.pickerStyle(.segmented).labelsHidden().frame(maxWidth: .infinity)
            SettingsGroup(name: "显示内容", palette: palette) {
                switch selected {
                case .today:
                    Toggle("显示日程标题", isOn: $model.widgets.todayTitles)
                        .help("只影响今日小卡，关闭时仍显示时间和倒计时。")
                    Toggle("展开今明两天的定时日程", isOn: $model.widgets.expanded)
                case .month:
                    Toggle("显示日程标题", isOn: $model.widgets.monthTitles)
                        .help("同时控制月视图悬停提示、三日视图和周视图。")
                    HStack {
                        Text("视图")
                        Spacer()
                        Picker("视图", selection: $model.widgets.period) {
                            ForEach(CardPeriod.allCases, id: \.self) { Text($0.title).tag($0) }
                        }.labelsHidden().pickerStyle(.segmented).frame(width: 192)
                    }
                    if model.widgets.period == .month {
                        Toggle("显示 ISO 周数", isOn: $model.options.weekNumbers)
                            .help("与菜单栏月历共用设置，以每行的星期一计算。")
                    }
                case .countdown:
                    countdownSettings
                }
            }
            SettingsGroup(name: "外观与交互", palette: palette) {
                HStack {
                    percent("预设大小", value: Binding(get: { prefs[selected].size }, set: { value in
                        var new = prefs[selected]
                        new.size = value
                        new.manual = nil
                        model.widgets[selected] = new
                    }), range: [90, 100, 115, 130, 150])
                    percent("文字", value: style.typeSize, range: [90, 100, 110, 120])
                }
                if prefs[selected].manual != nil {
                    Button("恢复预设大小") { model.widgets[selected].manual = nil }
                }
                HStack {
                    Text("圆角")
                    Slider(value: style.radius, in: 0...32, step: 1)
                    Text(String(Int(prefs[selected].radius))).monospacedDigit().frame(width: 24)
                }
                Divider()
                Toggle("单独设置这张卡的交互与透明度", isOn: Binding(
                    get: { prefs[selected].independent },
                    set: { enabled in
                        var new = prefs[selected]
                        if enabled { new.interaction = prefs.common }
                        new.independent = enabled
                        model.widgets[selected] = new
                    }))
                interaction(prefs[selected].independent ? style.interaction : $model.widgets.common)
                HStack {
                    note("鼠标穿透后，可通过菜单栏右键或临时查看快捷键操作。")
                    Spacer()
                    HelpButton(model: model, title: "如何移动和缩放卡片？",
                               text: "拖动顶部短横线移动卡片。拖任一边缘调整宽或高，拖四角同时调整宽高。按住 Shift 移动整列，按住 ⌥ 暂停吸附。")
                }
            }
        }
    }

    @ViewBuilder private var countdownSettings: some View {
        Toggle("列出最近三个重要日", isOn: $model.widgets.important)
        HStack {
            Text("倒数目标")
            Spacer()
            Menu {
                Button("下一个传统节日") { model.widgets.choose("festival") }
                Button("最近的倒数日") { model.widgets.choose("next") }
                if !prefs.previous.isEmpty {
                    Button("恢复上一个目标") { model.widgets.choose(prefs.previous) }
                }
                Divider()
                ForEach(model.agenda.entries) { entry in
                    Button(entry.title + " · " + entry.dateLabel) { model.widgets.choose(entry.id) }
                }
            } label: {
                Text(targetName).lineLimit(1).truncationMode(.middle)
            }.frame(width: 195)
        }
        HStack {
            note("倒数日和重要日始终显示名称。")
            Spacer()
            HelpButton(model: model, title: "如何选择倒数目标？",
                       text: "选择目标会打开倒数日。也可以在日程列表中右键固定一项。")
        }
    }

    private var targetName: String {
        if prefs.target == "festival" { return "下一个传统节日" }
        if prefs.target == "next" { return "最近的倒数日" }
        return model.desktopCountdown?.title ?? "目标已失效"
    }

    @ViewBuilder private func interaction(_ value: Binding<CardInteraction>) -> some View {
        HStack(spacing: 15) {
            Toggle("置顶", isOn: value.onTop)
            Toggle("贴边隐藏", isOn: value.autoHide)
            Toggle("鼠标穿透", isOn: value.passThrough)
        }
        HStack {
            Text("不透明度")
            Slider(value: value.opacity, in: 0.3...1, step: 0.05)
            Text("\(Int((value.wrappedValue.opacity * 100).rounded()))%").monospacedDigit().frame(width: 42)
        }
    }

    private func percent(_ name: String, value: Binding<Int>, range: [Int]) -> some View {
        Picker(name, selection: value) {
            ForEach(range, id: \.self) { Text("\($0)%").tag($0) }
        }.frame(maxWidth: .infinity)
    }

    private func note(_ text: String) -> some View {
        Text(text).font(.system(size: 12)).foregroundStyle(palette.subtle)
            .fixedSize(horizontal: false, vertical: true)
    }
}
