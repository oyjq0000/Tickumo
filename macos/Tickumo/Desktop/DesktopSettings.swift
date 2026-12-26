import SwiftUI

struct DesktopSettings: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    private var selected: CardKind { model.cardSelection }
    private var style: Binding<CardStyle> { $model.widgets[selected] }
    private var prefs: DesktopOptions { model.widgets }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            section("桌面卡片") {
                ForEach(CardKind.allCases) { kind in
                    HStack {
                        Image(systemName: kind.symbol).frame(width: 19)
                            .foregroundStyle(kind == .countdown ? palette.orange : palette.violet)
                        Text(kind.title)
                        Spacer()
                        Toggle(kind.title, isOn: $model.widgets[kind].enabled)
                            .labelsHidden().toggleStyle(.switch).controlSize(.small)
                    }.frame(height: 24)
                }
                Divider()
                HStack {
                    Button(model.desktopPeeking ? "结束查看" : "临时查看") { model.desktop?.togglePeek() }
                        .disabled(prefs.enabled.isEmpty)
                    Button("排成一列") { model.desktop?.arrange() }.disabled(prefs.enabled.count < 2)
                    Button("恢复位置") { model.desktop?.arrange(reset: true) }.disabled(prefs.enabled.isEmpty)
                }
                note("拖动顶部短横线移动卡片，拖动边缘缩放。按住 Shift 移动整列，按住 ⌥ 暂停吸附。")
            }

            section("显示内容") {
                Toggle("显示日程标题", isOn: $model.widgets.titles)
                note("普通日程默认只显示时间和类型。倒数日和重要日始终显示目标名称。")
                Toggle("展开今明两天的定时日程", isOn: $model.widgets.expanded)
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
                note("选择目标会打开倒数日。也可以在日程列表中右键固定一项。")
                HStack {
                    Text("常驻月历")
                    Spacer()
                    Picker("视图", selection: $model.widgets.period) {
                        ForEach(CardPeriod.allCases, id: \.self) { Text($0.title).tag($0) }
                    }.labelsHidden().pickerStyle(.segmented).frame(width: 192)
                }
            }
            section("外观与交互") {
                Picker("单卡设置", selection: $model.cardSelection) {
                    ForEach(CardKind.allCases) { kind in Text(kind.title).tag(kind) }
                }.pickerStyle(.segmented).labelsHidden()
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
                note("置顶会浮在其他窗口上方。开启穿透后，用临时查看快捷键或右键菜单栏图标恢复操作。")
            }

            section("全局快捷键") {
                shortcut("临时查看", key: $model.widgets.peekKey, other: prefs.quickKey)
                shortcut("快捷新建日程", key: $model.widgets.quickKey, other: prefs.peekKey)
                if !model.desktopKeyError.isEmpty { Text(model.desktopKeyError).font(.caption).foregroundStyle(palette.orange) }
                note("临时查看时，按 Esc 或切回其他应用即可退出。快捷新建无需开启卡片，按 ⌘Return 保存。")
            }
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

    private func shortcut(_ name: String, key: Binding<String>, other: String) -> some View {
        HStack {
            Text(name)
            Spacer()
            Picker(name, selection: key) {
                Text("关闭").tag("")
                ForEach(DesktopKeys.codes.keys.sorted(), id: \.self) { letter in
                    Text("⌃⌥" + letter).tag(letter).disabled(other == letter || letter == prefs.calendarKey)
                }
            }.frame(width: 128).labelsHidden()
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).font(.system(size: 12)).foregroundStyle(palette.subtle)
            .fixedSize(horizontal: false, vertical: true)
    }

    private func section<Content: View>(_ name: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(name).font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.subtle)
            VStack(alignment: .leading, spacing: 9) { content() }
                .padding(.horizontal, 13).padding(.vertical, 11)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(palette.wash, in: RoundedRectangle(cornerRadius: 12))
        }
    }
}
