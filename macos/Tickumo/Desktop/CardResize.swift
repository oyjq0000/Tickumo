import AppKit

/// AppKit coordinates, with the origin at the bottom left. Use the same regions
/// for tracking, cursor changes and hit testing, including the rounded corners.
enum CardEdge: CaseIterable {
    case left, right, top, bottom, topLeft, topRight, bottomLeft, bottomRight

    func zone(in size: CGSize) -> CGRect {
        let w = size.width, h = size.height
        let edge: CGFloat = 8, corner: CGFloat = 18
        switch self {
        case .left: return CGRect(x: 0, y: corner, width: edge, height: h - 2 * corner)
        case .right: return CGRect(x: w - edge, y: corner, width: edge, height: h - 2 * corner)
        case .top: return CGRect(x: corner, y: h - edge, width: w - 2 * corner, height: edge)
        case .bottom: return CGRect(x: corner, y: 0, width: w - 2 * corner, height: edge)
        case .topLeft: return CGRect(x: 0, y: h - corner, width: corner, height: corner)
        case .topRight: return CGRect(x: w - corner, y: h - corner, width: corner, height: corner)
        case .bottomLeft: return CGRect(x: 0, y: 0, width: corner, height: corner)
        case .bottomRight: return CGRect(x: w - corner, y: 0, width: corner, height: corner)
        }
    }

    static func at(_ point: CGPoint, in size: CGSize) -> Self? {
        allCases.first { $0.zone(in: size).contains(point) }
    }

    func resize(_ start: CGRect, delta: CGPoint, minimum: CGSize, area: CGRect) -> CGRect {
        var left = start.minX, right = start.maxX, bottom = start.minY, top = start.maxY
        if self == .left || self == .topLeft || self == .bottomLeft {
            left = max(area.minX, min(left + delta.x.rounded(), right - minimum.width))
        }
        if self == .right || self == .topRight || self == .bottomRight {
            right = min(area.maxX, max(right + delta.x.rounded(), left + minimum.width))
        }
        if self == .bottom || self == .bottomLeft || self == .bottomRight {
            bottom = max(area.minY, min(bottom + delta.y.rounded(), top - minimum.height))
        }
        if self == .top || self == .topLeft || self == .topRight {
            top = min(area.maxY, max(top + delta.y.rounded(), bottom + minimum.height))
        }
        return CGRect(x: left, y: bottom, width: right - left, height: top - bottom)
    }

    @MainActor var cursor: NSCursor {
        if #available(macOS 15, *) {
            let position: NSCursor.FrameResizePosition
            switch self {
            case .left: position = .left
            case .right: position = .right
            case .top: position = .top
            case .bottom: position = .bottom
            case .topLeft: position = .topLeft
            case .topRight: position = .topRight
            case .bottomLeft: position = .bottomLeft
            case .bottomRight: position = .bottomRight
            }
            return .frameResize(position: position, directions: .all)
        }
        switch self {
        case .left, .right: return .resizeLeftRight
        case .top, .bottom: return .resizeUpDown
        case .topLeft, .bottomRight: return Self.descending
        case .bottomLeft, .topRight: return Self.ascending
        }
    }

    @MainActor private static let ascending = diagonal("arrow.up.right.and.arrow.down.left")
    @MainActor private static let descending = diagonal("arrow.up.left.and.arrow.down.right")
    @MainActor private static func diagonal(_ symbol: String) -> NSCursor {
        guard let image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil) else { return .crosshair }
        return NSCursor(image: image, hotSpot: CGPoint(x: image.size.width / 2, y: image.size.height / 2))
    }
}

/// Sits above SwiftUI without taking hits anywhere inside the perimeter.
final class CardResizeGrip: NSView {
    var radius: CGFloat = 0
    var countdown = false
    private var drag: (edge: CardEdge, frame: CGRect, point: CGPoint, area: CGRect)?
    var resizing: Bool { drag != nil }
    private var highlighted = false {
        didSet { if oldValue != highlighted { needsDisplay = true } }
    }

    func clearHighlight() {
        guard highlighted && !resizing else { return }
        highlighted = false
        if let window, window.frame.contains(NSEvent.mouseLocation) { NSCursor.arrow.set() }
    }

    override var mouseDownCanMoveWindow: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func hitTest(_ point: NSPoint) -> NSView? {
        if let event = NSApp.currentEvent, event.type == .rightMouseDown ||
            (event.type == .leftMouseDown && event.modifierFlags.contains(.control)) { return nil }
        guard !isHidden, window?.ignoresMouseEvents != true,
              CardEdge.at(convert(point, from: superview), in: bounds.size) != nil else { return nil }
        return self
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for zone in trackingAreas { removeTrackingArea(zone) }
        guard bounds.width >= 36, bounds.height >= 36 else { return }
        for edge in CardEdge.allCases {
            addTrackingArea(NSTrackingArea(rect: edge.zone(in: bounds.size),
                options: [.activeAlways, .mouseEnteredAndExited, .cursorUpdate], owner: self, userInfo: nil))
        }
    }

    private func edge(at event: NSEvent) -> CardEdge? {
        CardEdge.at(convert(event.locationInWindow, from: nil), in: bounds.size)
    }

    override func cursorUpdate(with event: NSEvent) {
        guard window?.ignoresMouseEvents != true else { return }
        (drag?.edge ?? edge(at: event))?.cursor.set()
    }
    override func mouseEntered(with event: NSEvent) {
        guard window?.ignoresMouseEvents != true else { return }
        highlighted = true
        cursorUpdate(with: event)
    }
    override func mouseExited(with event: NSEvent) {
        if edge(at: event) == nil { clearHighlight() }
    }

    override func draw(_ dirtyRect: NSRect) {
        guard highlighted, window?.ignoresMouseEvents != true else { return }
        let color: NSColor = countdown ? .systemOrange : .systemPurple
        color.withAlphaComponent(resizing ? 0.78 : 0.5).setStroke()
        let inset: CGFloat = 1.5
        let r = max(0, radius - inset)
        let path = NSBezierPath(roundedRect: bounds.insetBy(dx: inset, dy: inset), xRadius: r, yRadius: r)
        path.lineWidth = 1.5
        path.stroke()
    }

    override func mouseDown(with event: NSEvent) {
        guard let window, let area = window.screen?.visibleFrame, !window.ignoresMouseEvents,
              let edge = edge(at: event) else { return }
        drag = (edge, window.frame, window.convertPoint(toScreen: event.locationInWindow), area)
        highlighted = true
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        guard let drag, let window else { return }
        let point = window.convertPoint(toScreen: event.locationInWindow)
        let delta = CGPoint(x: point.x - drag.point.x, y: point.y - drag.point.y)
        let next = drag.edge.resize(drag.frame, delta: delta, minimum: window.minSize, area: drag.area)
        if window.frame != next { window.setFrame(next, display: true) }
    }

    override func mouseUp(with event: NSEvent) {
        guard let start = drag, let window else { return }
        drag = nil
        if window.frame.size != start.frame.size {
            (window.delegate as? DesktopController)?.saveResize(window, from: start.frame)
        }
        highlighted = edge(at: event) != nil
        needsDisplay = true
    }
}
