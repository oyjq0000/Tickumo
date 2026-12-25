import AppKit
import SwiftUI

class CompanionGrip: NSView {
    weak var controller: CompanionController?
    private var start: CGPoint?
    private var dragged = false
    init(controller: CompanionController) {
        self.controller = controller
        super.init(frame: .zero)
    }
    required init?(coder: NSCoder) { fatalError() }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override var mouseDownCanMoveWindow: Bool { false }
    override func resetCursorRects() { addCursorRect(bounds, cursor: .openHand) }
    override func menu(for event: NSEvent) -> NSMenu? { controller?.contextMenu() }
    override func mouseDown(with event: NSEvent) {
        controller?.touch()
        start = window?.convertPoint(toScreen: event.locationInWindow)
        dragged = false
    }
    override func mouseDragged(with event: NSEvent) {
        guard let start, let point = window?.convertPoint(toScreen: event.locationInWindow) else { return }
        guard dragged || hypot(point.x - start.x, point.y - start.y) > 6 else { return }
        if !dragged {
            dragged = true
            controller?.beginMove(start)
        }
        controller?.move(point)
    }
    override func mouseUp(with event: NSEvent) {
        guard start != nil else { return }
        if dragged { controller?.endMove() } else { clicked(event) }
        start = nil
        dragged = false
    }
    override func viewWillMove(toWindow newWindow: NSWindow?) {
        super.viewWillMove(toWindow: newWindow)
        if newWindow == nil && dragged { controller?.endMove() }
    }
    func clicked(_ event: NSEvent) { controller?.toggleDetails() }
}

final class PetCanvas: CompanionGrip {
    private var pending: Timer?
    private var area: NSTrackingArea?
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let area { removeTrackingArea(area) }
        let current = NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
                                     owner: self, userInfo: nil)
        addTrackingArea(current)
        area = current
    }
    override func mouseEntered(with event: NSEvent) { controller?.approach() }
    override func mouseDown(with event: NSEvent) {
        pending?.invalidate()
        super.mouseDown(with: event)
    }
    override func clicked(_ event: NSEvent) {
        guard let controller else { return }
        if event.clickCount >= 2 { controller.calendar(); return }
        let head = convert(event.locationInWindow, from: nil).y >= (bounds.height - 30) * 0.58
        pending = Timer.scheduledTimer(withTimeInterval: NSEvent.doubleClickInterval, repeats: false) { [weak controller] _ in
            MainActor.assumeIsolated { controller?.click(head: head) }
        }
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let controller, let player = controller.player, let ctx = NSGraphicsContext.current?.cgContext else { return }
        ctx.clear(bounds)
        let canvas = NSRect(x: 0, y: 0, width: bounds.width, height: max(1, bounds.height - 30))
        ctx.interpolationQuality = .high
        ctx.draw(player.frame, in: canvas)
        if player.overlayDate, let day = controller.today?.day {
            let text = NSAttributedString(string: String(day), attributes: [
                .font: NSFont.monospacedDigitSystemFont(ofSize: 50 * canvas.width / 512, weight: .bold),
                .foregroundColor: NSColor(red: 0.34, green: 0.21, blue: 0.26, alpha: 1)])
            text.draw(at: NSPoint(x: canvas.width * 260 / 512 - text.size().width/2,
                                 y: canvas.height * (1 - 352.0/768) - text.size().height/2))
        } else if let message = player.action.message {
            let text = NSAttributedString(string: message, attributes: [
                .font: NSFont.systemFont(ofSize: min(11, (canvas.width - 12) / CGFloat(message.count)), weight: .medium),
                .foregroundColor: NSColor.labelColor])
            let size = text.size()
            let box = CGRect(x: (canvas.width - size.width - 12)/2, y: canvas.maxY + 1, width: size.width + 12, height: 24)
            NSColor.windowBackgroundColor.withAlphaComponent(0.96).setFill()
            NSBezierPath(roundedRect: box, xRadius: 11, yRadius: 11).fill()
            text.draw(at: CGPoint(x: box.minX + 6, y: box.midY - size.height / 2))
        }
    }
}

struct MeterGrip: NSViewRepresentable {
    let controller: CompanionController
    func makeNSView(context: Context) -> CompanionGrip { CompanionGrip(controller: controller) }
    func updateNSView(_ nsView: CompanionGrip, context: Context) {}
}

final class MeterHost: NSHostingView<QuotaWidget> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

extension QuotaOptions {
    func color(_ percent: Double?, palette: Palette) -> Color {
        let code: Int?
        let fallback: Color
        if let percent, percent <= 0 { code = empty; fallback = .red }
        else if let percent, percent < Double(threshold) { code = low; fallback = palette.orange }
        else { code = normal; fallback = palette.teal }
        guard let code else { return fallback }
        return Color(red: Double((code >> 16) & 255)/255, green: Double((code >> 8) & 255)/255, blue: Double(code & 255)/255)
    }
}

struct QuotaWidget: View {
    @ObservedObject var model: ClockModel
    @ObservedObject var companion: CompanionController
    @ObservedObject var store: QuotaStore
    @Environment(\.colorScheme) private var scheme
    private var palette: Palette { Palette(dark: scheme == .dark) }
    private var expanded: Bool { companion.expanded }

    static func time(_ when: Date?, zone: TimeZone, now: Date, date: Bool = false) -> String {
        guard let when else { return "—" }
        let day = Day(when, zone: zone)
        let prefix = date || day != Day(now, zone: zone) ? "\(day.month)/\(day.day) " : ""
        return prefix + Day.clock(Day.minute(when, in: zone))
    }

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 16, style: .continuous)
        VStack(spacing: 0) {
            HStack(spacing: 7) {
                Image(systemName: "bolt.fill").foregroundStyle(palette.violet).font(.system(size: 12))
                Button("订阅额度") { companion.toggleDetails() }.font(.system(size: 13, weight: .semibold))
                MeterGrip(controller: companion).frame(maxWidth: .infinity, minHeight: 20, maxHeight: 22)
                    .overlay(Capsule().fill(palette.subtle.opacity(0.32)).frame(width: 18, height: 3).allowsHitTesting(false))
                    .help("拖动伙伴与额度")
                if store.refreshing || store.scanning {
                    ProgressView().controlSize(.small).frame(width: 18)
                } else {
                    Button { store.refresh() } label: { Image(systemName: "arrow.clockwise").frame(width: 18) }
                        .help("立即刷新").accessibilityLabel("立即刷新")
                }
                Button { companion.toggleDetails() } label: {
                    Image(systemName: expanded ? "chevron.up" : "chevron.down").frame(width: 18)
                }.accessibilityLabel(expanded ? "收起详情" : "展开详情")
            }.frame(height: 28)
            if store.rows.isEmpty {
                Button { companion.quotaSettings() } label: {
                    Label(store.refreshing ? "正在更新…" : "选择订阅来源", systemImage: "slider.horizontal.3")
                        .foregroundStyle(palette.violet).frame(maxWidth: .infinity, maxHeight: .infinity)
                }.help(store.note)
                if expanded { Text(store.note).font(.caption).foregroundStyle(palette.subtle).lineLimit(2) }
            } else if expanded {
                ScrollView {
                    VStack(spacing: 0) { ForEach(store.rows) { row in meter(row) } }
                }
            } else {
                ForEach(store.rows) { row in meter(row) }
            }
            if expanded {
                Divider()
                HStack {
                    Text(ClockOptions.name(model.options.primary) + "时间 · 每 \(store.options.minutes) 分钟更新")
                    Spacer()
                    Button("订阅设置") { companion.quotaSettings() }.foregroundStyle(palette.violet)
                }.font(.caption).foregroundStyle(palette.subtle).frame(height: 27)
            }
        }
        .font(.system(size: 12)).foregroundStyle(palette.ink).buttonStyle(.plain)
        .padding(.vertical, 10).padding(.horizontal, 14)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .background {
            ZStack {
                palette.paper
                LinearGradient(colors: [palette.violet.opacity(0.10), .clear], startPoint: .topLeading, endPoint: .bottomTrailing)
            }
        }.clipShape(shape).overlay(shape.strokeBorder(palette.ink.opacity(0.12)))
        .contextMenu {
            Button("立即刷新") { store.refresh() }.disabled(store.refreshing)
            Button("订阅额度设置…") { companion.quotaSettings() }
            Button("桌面伙伴设置…") { companion.settings() }
            Toggle("保持置顶", isOn: $companion.options.onTop)
            Divider()
            Button("关闭订阅额度") { store.options.enabled = false }
        }
    }

    @ViewBuilder private func meter(_ row: QuotaRow) -> some View {
        let now = Date()
        let zone = model.agendaCalendar.zone
        let stale = row.stale(store.options, at: now)
        let tint = stale ? palette.subtle : store.options.color(row.minimum, palette: palette)
        let showing = expanded && companion.detail == row.id
        if expanded { Divider() }
        Button {
            if !expanded { companion.toggleDetails() }
            else if row.items.count > 1 { companion.toggleDetails(row.id) }
        } label: {
            VStack(spacing: 5) {
                HStack(spacing: 4) {
                    Text(row.source.name).lineLimit(1).truncationMode(.middle).fontWeight(.medium)
                    Spacer(minLength: 1)
                    if stale && !row.items.isEmpty { Text("旧").foregroundStyle(palette.subtle) }
                    Text(row.summary?.text ?? (row.error.isEmpty ? "—" : "失败"))
                        .monospacedDigit().fontWeight(.semibold).foregroundStyle(tint).fixedSize()
                    if expanded && row.items.count > 1 {
                        Image(systemName: showing ? "chevron.up" : "chevron.down").font(.system(size: 10))
                    }
                }
                if let percent = row.summary?.percent {
                    GeometryReader { geo in
                        Capsule().fill(palette.ink.opacity(0.09))
                            .overlay(alignment: .leading) {
                                Capsule().fill(tint).frame(width: geo.size.width * percent / 100)
                            }
                    }.frame(height: 4)
                }
                if expanded {
                    HStack {
                        Text(row.summary?.label ?? "尚未更新")
                        Spacer()
                        Text("更新于 " + Self.time(row.updated, zone: zone, now: now))
                    }.foregroundStyle(palette.subtle)
                    if !row.error.isEmpty { Text(row.error).foregroundStyle(palette.orange).lineLimit(1) }
                    else if let summary = row.summary {
                        Text(reset(summary, now: now)).foregroundStyle(palette.subtle)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
            }.frame(height: expanded ? 77 : 37).contentShape(Rectangle())
        }.help(row.error.isEmpty ? row.source.name + " · " + (row.summary?.label ?? "") : row.error)
        if showing {
            let primary = row.summaryIndex
            let extra = row.items.enumerated().filter { $0.offset != primary }
            ForEach(extra, id: \.offset) { _, item in
                HStack {
                    VStack(alignment: .leading) {
                        Text(item.label)
                        Text(reset(item, now: now)).font(.caption).foregroundStyle(palette.subtle)
                    }
                    Spacer()
                    Text(item.text).monospacedDigit().foregroundStyle(stale ? palette.subtle :
                        store.options.color(item.percent, palette: palette))
                }.padding(.horizontal, 9).frame(height: 44).background(palette.wash)
            }
        }
    }

    private func reset(_ item: QuotaWindow, now: Date) -> String {
        if item.currency != nil { return "按量账户余额" }
        guard let time = item.reset else { return "未提供重置时间" }
        return Self.time(time, zone: model.agendaCalendar.zone, now: now, date: true) + (time <= now ? " · 等待重置" : " 重置")
    }
}
