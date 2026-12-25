import SwiftUI

private struct OptionGroup<Content: View>: View {
    let name: String
    let palette: Palette
    @ViewBuilder var content: () -> Content
    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(name).font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.subtle)
            VStack(alignment: .leading, spacing: 12) { content() }
                .padding(13).frame(maxWidth: .infinity, alignment: .leading)
                .background(palette.wash, in: RoundedRectangle(cornerRadius: 13))
        }
    }
}

struct CompanionSettings: View {
    @ObservedObject var companion: CompanionController
    let palette: Palette
    @State private var preview: CGImage?

    var body: some View {
        OptionGroup(name: "桌面伙伴", palette: palette) {
            HStack(spacing: 12) {
                if let preview {
                    Image(decorative: preview, scale: 2).resizable().scaledToFit().frame(width: 58, height: 87)
                }
                VStack(alignment: .leading, spacing: 8) {
                    Toggle("显示桌面伙伴", isOn: $companion.options.enabled).toggleStyle(.switch)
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
            HStack {
                Toggle("伙伴与额度保持置顶", isOn: $companion.options.onTop)
                Spacer()
                Button("恢复位置") { companion.resetPosition() }
            }
            Text("拖动人物或额度条顶部的短横线，可以一起移动。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
        }
        OptionGroup(name: "自定义形象", palette: palette) {
            Text(companion.artNote).font(.caption).foregroundStyle(palette.subtle)
            HStack {
                Button("资源目录") { companion.openDirectory() }
                Button("重新加载") { companion.reload() }
                Spacer()
                Button("试试互动") { companion.click(head: false) }.disabled(companion.player == nil)
            }
            Text("支持 Windows 版的 manifest.json 和透明 PNG。可只替换部分动作，其他动作继续使用内置形象。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
        }
    }
}

struct QuotaSettings: View {
    @ObservedObject var companion: CompanionController
    @ObservedObject var store: QuotaStore
    let palette: Palette

    var body: some View {
        OptionGroup(name: "订阅额度", palette: palette) {
            Toggle("显示订阅额度", isOn: $store.options.enabled).toggleStyle(.switch)
            Text("开启后，刻豆将只读访问本机 CC Switch，使用所选来源的凭据向供应商查询。首次优先选中当前使用的来源，最多三个。")
                .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("重新扫描") { store.scan() }.disabled(store.scanning || store.refreshing)
                Button("立即刷新") { store.refresh() }.disabled(!store.options.enabled || store.refreshing)
                Spacer()
                Button("恢复位置") { companion.resetPosition() }
            }
            Text(store.note).font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
        }
        if store.hasScanned && (!store.sources.isEmpty || !store.selected.isEmpty) {
            OptionGroup(name: "展示订阅 · \(store.selected.count)/3", palette: palette) {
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
        OptionGroup(name: "提醒与显示", palette: palette) {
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
            HStack {
                swatch("正常", $store.options.normal, palette.teal)
                swatch("偏低", $store.options.low, palette.orange)
                swatch("耗尽", $store.options.empty, .red)
            }
            HStack {
                Button("恢复主题色") {
                    store.options.normal = nil
                    store.options.low = nil
                    store.options.empty = nil
                }
                Spacer()
                Toggle("保持置顶", isOn: $companion.options.onTop)
            }
        }
        Text("内置 CC Switch 适配器 · 仅支持已识别的套餐和余额模板，不执行 JavaScript。")
            .font(.caption).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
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
