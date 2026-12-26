import AppKit
import SwiftUI

extension NSScreen {
    var displayKey: String {
        guard let id = deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber,
              let uuid = CGDisplayCreateUUIDFromDisplayID(id.uint32Value)?.takeRetainedValue() else { return "default" }
        return CFUUIDCreateString(nil, uuid) as String
    }
}

struct CardGrip: NSViewRepresentable {
    final class Grip: NSView {
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
        override func resetCursorRects() { addCursorRect(bounds, cursor: .openHand) }
        override func mouseDown(with event: NSEvent) {
            guard let panel = window as? CardPanel else { return }
            panel.moveStart?(event.modifierFlags)
            panel.performDrag(with: event)
        }
    }
    func makeNSView(context: Context) -> Grip { Grip() }
    func updateNSView(_ view: Grip, context: Context) {}
}

/// The diagonal handle also works inside the rounded corner, beyond AppKit's thin resize border.
struct CardResizeGrip: NSViewRepresentable {
    final class Grip: NSView {
        private var start: (frame: CGRect, point: CGPoint)?
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
        override var mouseDownCanMoveWindow: Bool { false }
        override func resetCursorRects() { addCursorRect(bounds, cursor: .crosshair) }
        override func mouseDown(with event: NSEvent) {
            guard let window else { return }
            start = (window.frame, window.convertPoint(toScreen: event.locationInWindow))
        }
        override func mouseDragged(with event: NSEvent) {
            guard let start, let window, let area = window.screen?.visibleFrame else { return }
            let point = window.convertPoint(toScreen: event.locationInWindow)
            let width = max(window.minSize.width, min(start.frame.width + point.x - start.point.x,
                                                      area.maxX - start.frame.minX))
            let height = max(window.minSize.height, min(start.frame.height + start.point.y - point.y,
                                                        start.frame.maxY - area.minY))
            window.setFrame(CGRect(x: start.frame.minX, y: start.frame.maxY - height,
                                   width: width, height: height).integral, display: true)
        }
        override func mouseUp(with event: NSEvent) {
            defer { start = nil }
            guard let start, let window, window.frame.size != start.frame.size else { return }
            (window.delegate as? DesktopController)?.saveResize(window)
        }
    }
    func makeNSView(context: Context) -> Grip { Grip() }
    func updateNSView(_ view: Grip, context: Context) {}
}

private final class CardHost: NSHostingView<DesktopCard> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

private final class CardPanel: NSPanel {
    let kind: CardKind
    var moveStart: ((NSEvent.ModifierFlags) -> Void)?
    var scroll: ((Int) -> Void)?
    private var distance: CGFloat = 0
    private var lastScroll: TimeInterval = 0
    private let host: NSHostingView<DesktopCard>
    private(set) var fullFrame: NSRect?
    var restingFrame: NSRect { fullFrame ?? frame }

    init(_ kind: CardKind, model: ClockModel) {
        self.kind = kind
        host = CardHost(rootView: DesktopCard(model: model, kind: kind))
        super.init(contentRect: NSRect(origin: .zero, size: model.widgets.size(kind)),
                   styleMask: [.borderless, .nonactivatingPanel, .resizable], backing: .buffered, defer: false)
        title = "刻豆 · " + kind.title
        isReleasedWhenClosed = false
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        hidesOnDeactivate = false
        isMovableByWindowBackground = true
        collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        host.sizingOptions = []
        contentView = host
        animationBehavior = .none
    }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .scrollWheel, let scroll {
            if event.timestamp - lastScroll > 0.3 { distance = 0 }
            lastScroll = event.timestamp
            let dx = event.scrollingDeltaX, dy = event.scrollingDeltaY
            distance += abs(dx) > abs(dy) ? dx : dy
            if abs(distance) >= (event.hasPreciseScrollingDeltas ? 38 : 1) {
                scroll(distance > 0 ? -1 : 1)
                distance = 0
            }
            return
        }
        super.sendEvent(event)
    }

    // A narrow independent view keeps the card from sticking out onto the neighbouring display.
    func fold(left: Bool) {
        guard fullFrame == nil else { return }
        let full = frame
        fullFrame = full
        let tab = NSView()
        tab.wantsLayer = true
        tab.layer?.backgroundColor = NSColor.systemOrange.cgColor
        tab.layer?.cornerRadius = 4
        contentView = tab
        minSize = NSSize(width: 7, height: 36)
        setFrame(NSRect(x: left ? full.minX : full.maxX - 8, y: full.midY - 32,
                        width: 8, height: 64), display: true)
    }

    func unfold(minimum: CGSize) {
        if let full = fullFrame {
            setFrame(full, display: true)
            contentView = host
            fullFrame = nil
        }
        minSize = minimum
    }
}

@MainActor
final class DesktopController: NSObject, NSWindowDelegate {
    private weak var menu: MenuBar?
    private let model: ClockModel
    private let keys = DesktopKeys()
    private var panels = [CardKind: CardPanel]()
    private var positions: [CardKind: CardPlacement]
    private var arranging = false
    private var edgeTimer: Timer?
    private var awaySince = [CardKind: Date]()
    private var dragging: CardKind?
    private var dragFrames = [CardKind: CGRect]()
    private var groupDrag = false
    private var localKey: Any?
    private var outside: Any?
    private let gap: CGFloat = 10
    var peeking: Bool { model.desktopPeeking }

    init(menu: MenuBar) {
        self.menu = menu
        model = menu.model
        positions = model.cardPositions
        super.init()
        NotificationCenter.default.addObserver(self, selector: #selector(screensChanged),
            name: NSApplication.didChangeScreenParametersNotification, object: nil)
        keys.action = { [weak self] id in
            guard let self else { return }
            switch id {
            case 0: self.togglePeek()
            case 1: self.open(.create(self.model.today))
            case 2: self.finishPeek(); self.menu?.toggleCalendar()
            default: break
            }
        }
    }

    var visibleCount: Int { panels.values.filter(\.isVisible).count }
    func frame(_ kind: CardKind) -> CGRect? { panels[kind]?.restingFrame }
    func open(_ action: CardAction) { menu?.desktopAction(action) }
    func configure(_ kind: CardKind) {
        model.cardSelection = kind
        menu?.desktopAction(.settings, settings: .cards)
    }

    func applyTheme() {
        for panel in panels.values { panel.appearance = menu?.popover.appearance }
    }

    func update(from old: DesktopOptions?) {
        let options = model.widgets
        let enabled = options.enabled
        for kind in CardKind.allCases {
            if !enabled.contains(kind) {
                panels.removeValue(forKey: kind)?.orderOut(nil)
            } else if panels[kind] == nil {
                let panel = CardPanel(kind, model: model)
                panel.delegate = self
                panel.moveStart = { [weak self] flags in self?.beginDrag(kind, flags: flags) }
                panels[kind] = panel
            }
        }
        if enabled.isEmpty { finishPeek() }
        awaySince.removeAll()
        if old?.peekKey != options.peekKey || old?.quickKey != options.quickKey || old?.calendarKey != options.calendarKey ||
            old?.enabled.isEmpty != enabled.isEmpty {
            model.desktopKeyError = keys.register(peek: enabled.isEmpty ? "" : options.peekKey, quick: options.quickKey, calendar: options.calendarKey)
        }
        panels[.month]?.scroll = options.period == .month ? nil : { [weak model] step in
            model?.turnDesktop(step, singleDay: true)
        }
        applyTheme()
        layout()
        edgeTimer?.invalidate()
        edgeTimer = nil
        if enabled.contains(where: { options.interaction($0).autoHide }) {
            edgeTimer = Timer.scheduledTimer(withTimeInterval: 0.22, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated {
                    if NSEvent.pressedMouseButtons == 0 {
                        self?.checkEdges(pointer: NSEvent.mouseLocation, now: Date())
                    }
                }
            }
        }
    }

    @objc private func screensChanged() { layout() }

    private func screen(for rect: CGRect) -> NSScreen? {
        NSScreen.screens.max {
            let a = $0.visibleFrame.intersection(rect), b = $1.visibleFrame.intersection(rect)
            return a.width * a.height < b.width * b.height
        }
    }

    private func remember(_ panel: CardPanel) {
        let frame = panel.restingFrame
        guard let screen = screen(for: frame) else { return }
        positions[panel.kind] = CardPlacement(frame: frame, screen: screen.displayKey, area: screen.visibleFrame)
    }

    private func apply(_ panel: CardPanel) {
        let interaction = model.widgets.interaction(panel.kind)
        panel.level = peeking || interaction.onTop ? .floating :
            NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)
        panel.ignoresMouseEvents = !peeking && interaction.passThrough
        panel.alphaValue = peeking ? 1 : min(1, max(0.3, interaction.opacity))
    }

    private func layout() {
        guard !arranging, let primary = NSScreen.screens.first else { return }
        arranging = true
        defer { arranging = false }
        let prefs = model.widgets
        let column = prefs.column.filter { panels[$0] != nil }
        let enabled = prefs.enabled
        let corner = primary.visibleFrame.insetBy(dx: 18, dy: 18)
        var top = corner.maxY
        var right = corner.maxX
        var widest: CGFloat = 0
        var prior: CGRect?
        var columnArea: CGRect?
        var occupied = CGRect.null
        for kind in column + enabled.filter({ !column.contains($0) }) {
            guard let panel = panels[kind] else { continue }
            panel.unfold(minimum: prefs.minimum(kind))
            apply(panel)
            let size = prefs.size(kind)
            let saved = positions[kind]
            let screen = NSScreen.screens.first { $0.displayKey == saved?.screen } ?? primary
            let area = screen.visibleFrame
            var frame: CGRect
            if column.contains(kind), let above = prior, let bounds = columnArea {
                let nextY = above.minY - gap - size.height
                let left = occupied.minX - gap - size.width
                let wrapX = left >= bounds.minX ? left : occupied.maxX + gap
                let start = nextY >= bounds.minY ? CGPoint(x: above.maxX - size.width, y: nextY)
                    : CGPoint(x: wrapX, y: bounds.maxY - 18 - size.height)
                frame = CardPlacement.fit(CGRect(origin: start, size: size), in: bounds)
            } else if let saved {
                frame = saved.rect(size: size, in: area)
            } else {
                if top - size.height < corner.minY && widest > 0 {
                    top = corner.maxY
                    right -= widest + gap
                    widest = 0
                }
                frame = CardPlacement.fit(CGRect(x: right - size.width, y: top - size.height,
                                                  width: size.width, height: size.height), in: primary.visibleFrame)
            }
            if column.contains(kind) {
                prior = frame
                columnArea = columnArea ?? area
                occupied = occupied.union(frame)
            }
            if screen == primary { top = min(top, frame.minY - gap); widest = max(widest, size.width) }
            if panel.frame != frame { panel.setFrame(frame, display: true) }
            if saved == nil || (column.contains(kind) && saved?.screen == screen.displayKey && area == columnArea) {
                remember(panel)
            }
            if !panel.isVisible || peeking { panel.orderFrontRegardless() }
        }
        if model.cardPositions != positions { model.cardPositions = positions }
    }

    func restorePositions(_ saved:[CardKind:CardPlacement]) {
        finishPeek()
        positions = saved
        model.cardPositions = saved
        layout()
    }

    func arrange(reset: Bool = false) {
        for kind in model.widgets.enabled { positions[kind] = nil }
        if reset { positions.removeAll() }
        model.widgets.column = reset ? CardKind.allCases : model.widgets.enabled
        layout()
    }

    private func beginDrag(_ kind: CardKind, flags: NSEvent.ModifierFlags) {
        guard dragging == nil else { return }
        dragging = kind
        dragFrames = panels.mapValues(\.restingFrame)
        groupDrag = flags.contains(.shift) && model.widgets.column.contains(kind)
        if groupDrag {
            for member in model.widgets.column { panels[member]?.unfold(minimum: model.widgets.minimum(member)) }
        }
        // Native window drags can consume the final mouse-up event.
        DispatchQueue.main.async { [weak self] in self?.waitForEndOfDrag() }
    }

    private func waitForEndOfDrag() {
        guard dragging != nil else { return }
        if NSEvent.pressedMouseButtons & 1 == 0 { endDrag(); return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) { [weak self] in self?.waitForEndOfDrag() }
    }

    func windowWillMove(_ notification: Notification) {
        if let panel = notification.object as? CardPanel, !arranging && panel.fullFrame == nil {
            beginDrag(panel.kind, flags: NSEvent.modifierFlags)
        }
    }

    func windowDidMove(_ notification: Notification) {
        guard !arranging, let kind = dragging, groupDrag, let panel = notification.object as? CardPanel,
              panel.kind == kind, let start = dragFrames[kind] else { return }
        arranging = true
        for other in model.widgets.column where other != kind {
            guard let card = panels[other], let origin = dragFrames[other] else { continue }
            card.setFrame(origin.offsetBy(dx: panel.frame.minX - start.minX, dy: panel.frame.minY - start.minY), display: true)
        }
        arranging = false
    }

    private func endDrag() {
        guard let kind = dragging else { return }
        dragging = nil
        guard let panel = panels[kind], let origin = dragFrames[kind], panel.frame.origin != origin.origin else { return }
        var column = model.widgets.column
        if groupDrag {
            if let start = dragFrames[kind] {
                arranging = true
                for member in column where member != kind {
                    if let old = dragFrames[member] {
                        panels[member]?.setFrame(old.offsetBy(dx: panel.frame.minX - start.minX,
                                                             dy: panel.frame.minY - start.minY), display: true)
                    }
                }
                arranging = false
            }
            for member in column { if let card = panels[member] { remember(card) } }
        } else {
            column.removeAll { $0 == kind }
            let rect = panel.frame
            if !NSEvent.modifierFlags.contains(.option) {
                for other in model.widgets.enabled where other != kind {
                    guard let nearby = panels[other]?.restingFrame, abs(rect.maxX - nearby.maxX) < 36 else { continue }
                    let below = abs(rect.maxY + gap - nearby.minY) < 24
                    let above = abs(nearby.maxY + gap - rect.minY) < 24
                    guard below || above else { continue }
                    if !column.contains(other) { column = [other] }
                    let index = column.firstIndex(of: other)!
                    column.insert(kind, at: below ? index + 1 : index)
                    if above && index == 0 {
                        panel.setFrameOrigin(NSPoint(x: nearby.maxX - rect.width, y: nearby.maxY + gap))
                    }
                    break
                }
            }
            remember(panel)
        }
        model.widgets.column = column
        layout()
    }

    func windowDidEndLiveResize(_ notification: Notification) {
        if let window = notification.object as? NSWindow { saveResize(window) }
    }

    fileprivate func saveResize(_ window: NSWindow) {
        guard !arranging, let panel = window as? CardPanel, panel.fullFrame == nil else { return }
        remember(panel)
        model.widgets[panel.kind].manual = panel.frame.size
        layout()
    }

    func checkEdges(pointer: CGPoint, now: Date) {
        guard !arranging, !peeking, dragging == nil else { return }
        for (kind, panel) in panels where model.widgets.interaction(kind).autoHide && !panel.inLiveResize {
            guard let area = screen(for: panel.restingFrame)?.visibleFrame else { continue }
            let rect = panel.restingFrame
            let left = rect.minX <= area.minX + 4
            guard left || rect.maxX >= area.maxX - 4 else { awaySince[kind] = nil; continue }
            if panel.frame.contains(pointer) {
                awaySince[kind] = nil
                panel.unfold(minimum: model.widgets.minimum(kind))
            } else if panel.fullFrame == nil {
                let time = awaySince[kind] ?? now
                awaySince[kind] = time
                if now.timeIntervalSince(time) > 0.7 { panel.fold(left: left) }
            }
        }
    }

    func togglePeek() {
        if peeking { finishPeek(); return }
        guard !panels.isEmpty else { return }
        model.desktopPeeking = true
        layout()
        NSApp.activate(ignoringOtherApps: true)
        localKey = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard event.keyCode == 53 else { return event }
            self?.finishPeek()
            return nil
        }
        outside = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in
            self?.finishPeek()
        }
        NotificationCenter.default.addObserver(self, selector: #selector(finishPeek),
            name: NSApplication.didResignActiveNotification, object: nil)
    }

    @objc func finishPeek() {
        guard peeking else { return }
        model.desktopPeeking = false
        if let localKey { NSEvent.removeMonitor(localKey) }
        if let outside { NSEvent.removeMonitor(outside) }
        localKey = nil
        outside = nil
        NotificationCenter.default.removeObserver(self, name: NSApplication.didResignActiveNotification, object: nil)
        for panel in panels.values { apply(panel) }
    }

    func contextMenu() -> NSMenu {
        let list = NSMenu()
        list.autoenablesItems = false
        for kind in CardKind.allCases {
            let item = list.addItem(withTitle: kind.title, action: #selector(toggle(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = kind.rawValue
            item.state = model.widgets[kind].enabled ? .on : .off
        }
        list.addItem(.separator())
        for (title, action) in [(peeking ? "结束临时查看" : "临时查看", #selector(peekFromMenu)),
                                ("排成一列", #selector(alignFromMenu)), ("组件设置…", #selector(settingsFromMenu))] {
            let item = list.addItem(withTitle: title, action: action, keyEquivalent: "")
            item.target = self
            if action == #selector(peekFromMenu) { item.isEnabled = !panels.isEmpty }
            if action == #selector(alignFromMenu) { item.isEnabled = panels.count > 1 }
        }
        return list
    }

    @objc private func toggle(_ item: NSMenuItem) {
        if let key = item.representedObject as? String, let kind = CardKind(rawValue: key) {
            model.widgets[kind].enabled.toggle()
        }
    }
    @objc private func peekFromMenu() { togglePeek() }
    @objc private func alignFromMenu() { arrange() }
    @objc private func settingsFromMenu() { open(.settings) }
}
