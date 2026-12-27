import SwiftUI

struct CompanionSettings: View {
    @ObservedObject var companion: CompanionController
    let palette: Palette
    @State private var preview: CGImage?
    @State private var showArt = false

    var body: some View {
        SettingsGroup(name: "互动与外观", palette: palette, spacing: 12) {
            HStack(spacing: 12) {
                if let preview {
                    Image(decorative: preview, scale: 2).resizable().scaledToFit().frame(width: 58, height: 87)
                }
                VStack(alignment: .leading, spacing: 8) {
                    Toggle("显示桌面伙伴", isOn: $companion.options.enabled).toggleStyle(SettingsToggleStyle(.labeledSwitch))
                    Text("单击摸头或切换动作，双击打开月历。保存日程和收到提醒时，伙伴也会回应。")
                        .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
                }
            }
            .onAppear { preview = companion.preview }
            .onChange(of: companion.artNote) { _ in preview = companion.preview }
            Divider()
            Picker("活跃度", selection: $companion.options.activity) {
                ForEach(PetActivity.allCases, id: \.self) { Text($0.rawValue).tag($0) }
            }.pickerStyle(.segmented)
            HStack {
                Text("大小")
                Slider(value: Binding(get: { Double(companion.options.scale) },
                    set: { companion.options.scale = Int($0) }), in: 70...150, step: 5)
                Text("\(companion.options.scale)%").monospacedDigit().frame(width: 44)
            }
            Button("试试互动") { companion.click(head: false) }.disabled(companion.player == nil)
            Text("拖动人物或额度条的短横线可一起移动，在「桌面」中可置顶或恢复位置。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
        }
        SettingsGroup(palette: palette) {
            SettingsLink(title: "自定义形象", icon: "photo.on.rectangle", palette: palette) { showArt = true }
        }.sheet(isPresented: $showArt) {
            SettingsSheet(title: "自定义形象", icon: "photo.on.rectangle") {
                HStack(spacing: 16) {
                    if let preview {
                        Image(decorative: preview, scale: 2).resizable().scaledToFit().frame(width: 65, height: 94)
                    }
                    VStack(alignment: .leading, spacing: 8) {
                        Text("在资源目录放入 manifest.json 和透明 PNG，然后重新加载。未替换的动作使用内置形象。")
                            .fixedSize(horizontal: false, vertical: true)
                        Text(companion.artNote).font(.caption).foregroundStyle(palette.subtle)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                HStack {
                    Button("打开资源目录") { companion.openDirectory() }
                    Button("重新加载") { companion.reload(); preview = companion.preview }
                }
            }
        }
        Text(companion.artNote).font(.caption).foregroundStyle(palette.subtle)
    }
}

struct QuotaSettings: View {
    @ObservedObject var store: QuotaStore
    @State private var showColors = false
    let palette: Palette

    var body: some View {
        SettingsGroup(name: "CC Switch 来源", palette: palette, spacing: 12) {
            Toggle("显示订阅额度", isOn: $store.options.enabled).toggleStyle(SettingsToggleStyle(.labeledSwitch))
            Text("开启后，刻豆将只读访问本机 CC Switch，使用所选来源的凭据向供应商查询。首次优先选中当前使用的来源，最多三个。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("重新扫描") { store.scan() }.disabled(store.scanning || store.refreshing)
                Button("立即刷新") { store.refresh() }.disabled(!store.options.enabled || store.refreshing)
            }
            Text(store.note).font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
        }
        if store.hasScanned && (!store.sources.isEmpty || !store.selected.isEmpty) {
            SettingsGroup(name: "展示订阅 · \(store.selected.count)/3", palette: palette, spacing: 12) {
                ForEach(store.sources) { info in
                    let picked = store.selected.contains(info.id)
                    Toggle(isOn: Binding(get: { picked }, set: { store.select(info.id, enabled: $0) })) {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(info.name + (info.current ? " · 当前" : "")).lineLimit(2)
                            if !info.supported { Text(info.reason).font(.caption).foregroundStyle(palette.orange) }
                        }
                    }.disabled(!picked && (!info.supported || store.selected.count >= 3))
                }
                ForEach(store.selected.filter { id in !store.sources.contains { $0.id == id } }, id: \.self) { id in
                    Toggle("未找到已选来源，取消勾选可移除", isOn: Binding(get: { true },
                        set: { _ in store.select(id, enabled: false) }))
                }
            }
        }
        SettingsGroup(name: "提醒与显示", palette: palette, spacing: 12) {
            HStack {
                Text("自动刷新间隔")
                Spacer()
                Picker("自动刷新间隔", selection: $store.options.minutes) {
                    ForEach(Array(Set([1,5,10,30,60,store.options.minutes])).sorted(), id: \.self) {
                        Text("\($0) 分钟").tag($0)
                    }
                }.labelsHidden().frame(width: 120)
            }
            Stepper("低额提醒　\(store.options.threshold)%", value: $store.options.threshold, in: 0...99)
            Text("低于阈值时改变颜色。设为 0 时仅提示耗尽。全部已选订阅都确认偏低时，伙伴会进入低能量状态。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            Divider()
            SettingsLink(title: "状态配色", icon: "paintpalette", palette: palette,
                         summary: store.options.normal == nil && store.options.low == nil && store.options.empty == nil ? "跟随主题" : "自定义") {
                showColors = true
            }.sheet(isPresented: $showColors) { QuotaColors(store: store, palette: palette, draft: store.options) }
        }
        Text("内置 CC Switch 适配器 · 仅支持已识别的套餐和余额模板，不执行 JavaScript。")
            .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
    }

}

struct QuotaColors: View {
    @ObservedObject var store: QuotaStore
    let palette: Palette
    @State var draft: QuotaOptions

    var body: some View {
        SettingsSheet(title: "状态配色", icon: "paintpalette", commit: {
            var next = store.options
            next.normal = draft.normal
            next.low = draft.low
            next.empty = draft.empty
            store.options = next
        }) {
            SettingsGroup(palette: palette) {
                HStack {
                    swatch("正常", $draft.normal, palette.teal)
                    Spacer()
                    swatch("偏低", $draft.low, palette.orange)
                    Spacer()
                    swatch("耗尽", $draft.empty, .red)
                }
            }
            Button("恢复主题色") { draft.normal = nil; draft.low = nil; draft.empty = nil }
        }
    }

    private func swatch(_ label: String, _ binding: Binding<Int?>, _ fallback: Color) -> some View {
        ColorPicker(label, selection: Binding(get: {
            guard let code = binding.wrappedValue else { return fallback }
            return Color(red: Double((code >> 16) & 255)/255, green: Double((code >> 8) & 255)/255, blue: Double(code & 255)/255)
        }, set: { color in
            guard let rgb = NSColor(color).usingColorSpace(.sRGB) else { return }
            func byte(_ v: CGFloat) -> Int { Int((min(1, max(0,v)) * 255).rounded()) }
            binding.wrappedValue = (byte(rgb.redComponent) << 16) | (byte(rgb.greenComponent) << 8) | byte(rgb.blueComponent)
        }), supportsOpacity: false)
    }
}
