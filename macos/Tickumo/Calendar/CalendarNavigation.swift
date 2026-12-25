import SwiftUI

/// Scroll-wheel detents and trackpad deltas have different units. In paging
/// mode, coalesce a complete trackpad gesture (including inertia) into one page.
struct MonthWheel {
    static let height: CGFloat = 300
    private var sum: CGFloat = 0
    private var previous: TimeInterval = -.infinity
    private var paged = false

    mutating func movement(delta: CGFloat, precise: Bool, timestamp: TimeInterval,
                           began: Bool, momentum: Bool, byMonth: Bool) -> CGFloat {
        if began || timestamp - previous > 0.28 { sum = 0; paged = false }
        previous = timestamp
        if !byMonth { return -delta * (precise ? 1 : 64) }
        guard !momentum, !precise || !paged else { return 0 }
        sum -= delta
        guard abs(sum) >= (precise ? 38 : 1) else { return 0 }
        paged = precise
        defer { sum = 0 }
        return sum > 0 ? Self.height : -Self.height
    }
}

/// Pixel offsets affect only the viewport, not the menu, widgets or companion.
@MainActor
final class MonthViewport: ObservableObject {
    @Published var offset: CGFloat = 0
}

extension ClockModel {
    func monthGrid(_ date: Day) -> [DayInfo] {
        guard Day.bounds.contains(date) else { return [] }
        return CardPeriod.month.days(from: date, mondayFirst: options.mondayFirst).map(almanac.info)
    }

    func scrollMonth(_ movement: CGFloat) {
        guard screen == .calendar, movement != 0 else { return }
        let page = MonthWheel.height
        let distance = monthOffset + min(page,max(-page,movement))
        let direction = distance > 0 ? 1 : -1
        let target = selected.adding(months: direction)
        guard Day.bounds.contains(target) else { monthOffset = 0; return }
        if abs(distance) >= page / 2 {
            select(target)
            monthOffset = distance - CGFloat(direction) * page
        } else {
            monthOffset = distance
        }
    }

    func calendarKey(_ code: UInt16) -> Bool {
        guard screen == .calendar || screen == .almanac else { return false }
        switch code {
        case 123: select(selected.adding(days:-1))
        case 124: select(selected.adding(days:1))
        case 125: select(selected.adding(days:7))
        case 126: select(selected.adding(days:-7))
        case 116: select(selected.adding(months:-1))
        case 121: select(selected.adding(months:1))
        case 36, 76: screen = .almanac
        case 53 where screen == .almanac: screen = .calendar
        default: return false
        }
        return true
    }
}

/// Limit interception to the visible month grid. Other pages retain native scrolling.
struct CalendarWheelArea: NSViewRepresentable {
    let model: ClockModel
    func makeNSView(context: Context) -> Tracker { Tracker(model) }
    func updateNSView(_ nsView: Tracker, context: Context) {}

    final class Tracker: NSView {
        weak var model: ClockModel?
        private var monitor: Any?
        init(_ model: ClockModel) {
            self.model = model
            super.init(frame: .zero)
        }
        required init?(coder: NSCoder) { nil }
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let monitor { NSEvent.removeMonitor(monitor); self.monitor = nil }
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { [weak self] e in
                guard let self, let model = self.model, model.screen == .calendar,
                      let window = self.window, window.isVisible,
                      e.window == nil || e.window == window,
                      abs(e.scrollingDeltaY) >= abs(e.scrollingDeltaX) else { return e }
                let point = e.window == nil ? window.convertPoint(fromScreen:e.locationInWindow) : e.locationInWindow
                guard self.bounds.intersection(self.visibleRect).contains(self.convert(point,from:nil)) else { return e }
                let delta = model.wheel.movement(delta:e.scrollingDeltaY,precise:e.hasPreciseScrollingDeltas,
                    timestamp:e.timestamp,began:e.phase.contains(.began), momentum: !e.momentumPhase.isEmpty,
                    byMonth:model.options.wheelByMonth)
                model.scrollMonth(delta)
                return nil
            }
        }
        deinit { if let monitor { NSEvent.removeMonitor(monitor) } }
    }
}
