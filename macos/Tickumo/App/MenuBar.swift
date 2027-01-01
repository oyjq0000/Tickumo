import AppKit
import EventKit
import SwiftUI

@MainActor
final class MenuBar: NSObject {
    let model: ClockModel
    let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
    let popover = NSPopover()
    lazy var settings = SettingsWindows(menu: self)
    private lazy var releases = ReleaseWindows(menu:self)
    private var updatesStarted = false
    private var cards: DesktopController?
    private var recoveryWindow: NSWindow?
    private var timer: Timer?
    private var syncTimer: Timer?
    private var secondsTimer: Timer?
    private var secondsContent: MenuContent?
    var showsSeconds: Bool { secondsTimer?.isValid == true }
    private var lastAgendaWrite: Date?
    private var keyMonitor: Any?

    init(model: ClockModel) {
        self.model = model
        super.init()
        popover.behavior = .transient
        popover.animates = false
        popover.contentViewController = NSHostingController(rootView: Panel(model: model))
        popover.contentSize = NSSize(width: Panel.width, height: Panel.height)
        if let button = item.button {
            button.target = self
            button.action = #selector(click)
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
        model.onChange = { [weak self] in self?.render() }
        model.menuBar = self
        model.showUpdates = { [weak self] in self?.presentUpdates() }
        model.showWelcome = { [weak self] in self?.presentWelcome() }
        render()
        let center = NotificationCenter.default
        for name in [NSNotification.Name.NSSystemTimeZoneDidChange, .NSSystemClockDidChange,
                     .NSCalendarDayChanged, .EKEventStoreChanged] {
            center.addObserver(self, selector: #selector(systemChanged(_:)), name: name, object: nil)
        }
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(systemChanged(_:)),
            name: NSWorkspace.didWakeNotification, object: nil)
        let interactions: NSEvent.EventTypeMask = [.keyDown, .leftMouseDown, .rightMouseDown, .otherMouseDown]
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: interactions) { [weak self] event in
            guard let self else { return event }
            guard event.type == .keyDown else {
                NavigationInput.shared.receive(event.type)
                return event
            }
            if !(event.window?.firstResponder is NSTextView) || event.keyCode == 48 {
                NavigationInput.shared.receive(.keyDown, key: event.keyCode)
            }
            guard let window = event.window, window.attachedSheet == nil,
                  event.modifierFlags.intersection([.option,.command,.control,.shift]).isEmpty else { return event }
            if window === self.settings.main && event.keyCode == 53 {
                self.model.backFromSettings()
                return nil
            }
            guard window == self.popover.contentViewController?.view.window || window == self.recoveryWindow else { return event }
            if self.model.calendarKey(event.keyCode) { return nil }
            guard self.popover.isShown, event.keyCode == 53, !self.model.composing else { return event }
            if self.model.screen == .calendar { self.popover.performClose(nil) }
            else { self.model.screen = .calendar }
            return nil
        }
    }

    func startUpdates(welcome: Bool, restored: Bool) {
        updatesStarted = true
        if welcome { presentWelcome() }
        else if restored {
            releases.showRollback()
            model.checkHolidayUpdates()
        } else { checkAutomaticUpdates() }
    }

    func checkAutomaticUpdates() {
        guard updatesStarted && !releases.welcoming else { return }
        model.checkHolidayUpdates()
        model.updates.tick()
    }

    @objc func presentUpdates() {
        popover.performClose(nil)
        releases.showUpdates()
    }

    @objc func presentWelcome() {
        popover.performClose(nil)
        releases.showWelcome()
    }

    func startDesktop() {
        model.connections.start(model)
        let sync = Timer(timeInterval: 5, target: self, selector: #selector(checkConnections), userInfo: nil, repeats: true)
        sync.tolerance = 1
        RunLoop.main.add(sync, forMode: .common)
        syncTimer = sync
        cards = DesktopController(menu: self)
        model.desktop = cards
        cards?.update(from: nil)
        model.companion.start(menu: self)
    }

    private func render() {
        if let button = item.button {
            let content = model.menuContent
            MenuDisplay.apply(content, to: button)
            updateSeconds(content)
            if let attention = model.connections.feishuAttention {
                button.toolTip = (button.toolTip ?? "") + "\n" + attention + "，右键查看"
            }
        }
        switch model.options.theme {
        case .system: popover.appearance = nil
        case .dark: popover.appearance = NSAppearance(named: .darkAqua)
        case .light: popover.appearance = NSAppearance(named: .aqua)
        }
        recoveryWindow?.appearance = popover.appearance
        releases.applyTheme(popover.appearance)
        settings.applyTheme(popover.appearance)
        cards?.applyTheme()
        model.companion.applyTheme()
    }

    // Keep the minute timer responsible for calendar, reminders and updates.
    // With seconds enabled, only the cached status title needs repainting.
    private func updateSeconds(_ content: MenuContent) {
        guard content.showsSeconds else {
            secondsTimer?.invalidate()
            secondsTimer = nil
            timer?.tolerance = 0.25
            secondsContent = nil
            return
        }
        timer?.tolerance = 0.01
        secondsContent = content
        guard !showsSeconds else { return }
        let fire = Date(timeIntervalSince1970: floor(Date().timeIntervalSince1970) + 1.08)
        let timer = Timer(fireAt: fire, interval: 1, target: self, selector: #selector(second), userInfo: nil, repeats: true)
        timer.tolerance = 0.05
        RunLoop.main.add(timer, forMode: .common)
        secondsTimer = timer
    }

    @objc private func second() {
        if let button = item.button, let content = secondsContent {
            MenuDisplay.applyTitle(content, to: button)
        }
    }

    func scheduleMinute() {
        timer?.invalidate()
        let seconds = Date().timeIntervalSince1970
        let next = Date(timeIntervalSince1970: (floor(seconds / 60) + 1) * 60 + 0.05)
        let timer = Timer(fireAt: next, interval: 60, target: self, selector: #selector(minute), userInfo: nil, repeats: true)
        timer.tolerance = showsSeconds ? 0.01 : 0.25
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    @objc private func checkConnections() {
        let values = try? model.agenda.url.resourceValues(forKeys:[.contentModificationDateKey])
        if lastAgendaWrite != values?.contentModificationDate {
            lastAgendaWrite = values?.contentModificationDate
            model.reloadAgenda()
        }
        model.connections.tick()
    }

    @objc private func minute() {
        model.reloadAgenda()
        model.tick()
        checkAutomaticUpdates()
    }

    // Selector notifications run on the posting thread. Midnight can arrive
    // off-main while the minute timer is already publishing the new date.
    @objc nonisolated private func systemChanged(_ notification: Notification) {
        let eventsOnly = notification.name == .EKEventStoreChanged
        let update: @MainActor @Sendable () -> Void = { [weak self] in
            if eventsOnly { self?.model.loadApple() }
            else { self?.refresh() }
        }
        if Thread.isMainThread { MainActor.assumeIsolated { update() } }
        else { DispatchQueue.main.async(execute: update) }
    }

    func refresh() {
        model.tick()
        model.refreshSources()
        checkAutomaticUpdates()
        scheduleMinute()
    }

    @objc private func click() {
        if NSApp.currentEvent?.type == .rightMouseUp || NSApp.currentEvent?.modifierFlags.contains(.control) == true {
            if popover.isShown { popover.performClose(nil) }
            let menu = NSMenu()
            for (name, action, key) in [("打开月历", #selector(presentCalendar), ""),
                                        ("新建日程…", #selector(newEntry), "n"),
                                        ("近期日程", #selector(upcoming), ""),
                                        ("设置…", #selector(presentSettings), ","),
                                        (model.updates.badge ? "发现新版本…" : "检查更新…", #selector(presentUpdates), ""),
                                        ("使用引导…", #selector(presentWelcome), ""),
                                        ("退出刻豆", #selector(NSApplication.terminate(_:)), "q")] {
                if key == "q" { menu.addItem(.separator()) }
                let command = menu.addItem(withTitle: name, action: action, keyEquivalent: key)
                command.target = key == "q" ? NSApp : self
            }
            let styles = NSMenu()
            for mode in MenuOptions.Mode.allCases {
                let option = styles.addItem(withTitle: mode.label, action: #selector(chooseStyle(_:)), keyEquivalent: "")
                option.target = self
                option.representedObject = mode.rawValue
                option.state = mode == model.options.menu.mode ? .on : .off
            }
            let entry = menu.insertItem(withTitle: "菜单栏样式", action: nil, keyEquivalent: "", at: 3)
            entry.submenu = styles
            if let cards {
                let widgets = menu.insertItem(withTitle: "桌面组件", action: nil, keyEquivalent: "", at: 4)
                widgets.submenu = cards.contextMenu()
            }
            let extras = menu.insertItem(withTitle: "桌面伙伴与额度", action: nil, keyEquivalent: "", at: 5)
            extras.submenu = model.companion.contextMenu()
            if let attention = model.connections.feishuAttention {
                let action = menu.insertItem(withTitle:attention + "…", action:#selector(openFeishu), keyEquivalent:"", at:6)
                action.target = self
            }
            item.menu = menu
            item.button?.performClick(nil)
            item.menu = nil
        } else if popover.isShown {
            popover.performClose(nil)
        } else {
            presentCalendar()
        }
    }

    @objc private func chooseStyle(_ sender: NSMenuItem) {
        if let raw = sender.representedObject as? String, let mode = MenuOptions.Mode(rawValue: raw) {
            model.options.menu.mode = mode
        }
    }

    // Finder can reopen the app even when macOS has squeezed the entire status item offscreen.
    func reopen() {
        if model.composing || model.screen == .backup {
            if popover.isShown { popover.performClose(nil) }
            showWindow()
        } else { presentSettings() }
    }

    func openSettings(_ page: ClockModel.SettingsPage? = nil) {
        if popover.isShown { popover.performClose(nil) }
        settings.show(page)
    }

    func openFromSettings(_ screen: ClockModel.Screen, day: Day? = nil) {
        if popover.isShown { popover.performClose(nil) }
        if !model.composing && model.screen != .backup {
            model.reloadAgenda()
            switch screen {
            case .importing:
                model.draft = AgendaDraft(day: model.today)
                model.screen = .importing
            case .agenda:
                if let day { model.select(day) }
                model.showAgenda(day == nil ? .all : .day)
            case .backup: model.screen = .backup
            case .calendar: model.showToday()
            default: return
            }
        }
        showWindow()
    }

    func returnToSettings(_ page: ClockModel.SettingsPage) {
        if model.screen == .importing { model.draft = AgendaDraft(day: model.today) }
        model.screen = .calendar
        recoveryWindow?.orderOut(nil)
        openSettings(page)
    }

    private func showWindow() {
        if recoveryWindow == nil {
            let window = NSWindow(contentViewController: NSHostingController(rootView: Panel(model: model)))
            window.title = "刻豆 · Tickumo"
            window.styleMask = [.titled, .closable]
            window.isReleasedWhenClosed = false
            window.setContentSize(NSSize(width: Panel.width, height: Panel.height))
            window.center()
            recoveryWindow = window
            NotificationCenter.default.addObserver(self, selector: #selector(closeTaskWindow),
                                                   name: NSWindow.willCloseNotification, object: window)
        }
        recoveryWindow?.appearance = popover.appearance
        NSApp.activate(ignoringOtherApps: true)
        recoveryWindow?.makeKeyAndOrderFront(nil)
    }

    @objc private func closeTaskWindow() {
        if model.screen == .backup { model.screen = .calendar }
    }

    func toggleCalendar() {
        if popover.isShown {
            popover.performClose(nil)
        } else if let window = recoveryWindow, window.isVisible, model.composing || model.screen == .backup {
            // Keep a draft or a backup preview attached to its existing window.
            showWindow()
        } else if let window = recoveryWindow, window.isKeyWindow, model.screen == .calendar {
            window.orderOut(nil)
        } else if item.button?.window?.isVisible == true, item.isVisible {
            presentCalendar()
        } else {
            model.tick()
            model.reloadAgenda()
            if !model.composing { model.showToday() }
            showWindow()
        }
    }

    @objc func presentCalendar() { present(.calendar) }
    @objc func presentSettings() { openSettings() }
    @objc private func openFeishu() { openSettings(.agenda) }

    @objc private func newEntry() {
        if model.screen == .backup { showWindow(); return }
        if !model.composing {
            model.showToday()
            model.scope = .day
            model.edit()
        }
        present(.editor)
    }
    @objc private func upcoming() {
        model.scope = .upcoming
        present(.agenda)
    }
    func desktopAction(_ action: CardAction, settings: ClockModel.SettingsPage = .desktop) {
        cards?.finishPeek()
        if case .settings = action { openSettings(settings); return }
        if model.screen == .backup { showWindow(); return }
        if popover.isShown { popover.performClose(nil) }
        model.tick()
        model.reloadAgenda()
        if !model.composing {
            switch action {
            case .settings: return
            case .agenda(let day, let focus):
                model.select(day)
                model.showAgenda()
                model.agendaFocus = focus
            case .create(let day):
                model.select(day)
                model.scope = .day
                model.edit()
            }
        }
        showWindow()
    }

    func showAgenda(_ date: Day) {
        if model.composing || model.screen == .backup { present(model.screen); return }
        model.select(date)
        model.agendaFocus = nil
        model.scope = .day
        present(.agenda)
    }

    private func present(_ screen: ClockModel.Screen) {
        if model.screen == .backup || (model.composing && recoveryWindow?.isVisible == true) { showWindow(); return }
        guard let button = item.button else { return }
        recoveryWindow?.orderOut(nil)
        model.tick()
        model.reloadAgenda()
        if !model.composing {
            if screen == .calendar { model.showToday() }
            else if screen == .agenda { model.showAgenda(model.scope) }
            else { model.screen = screen }
        }
        NSApp.activate(ignoringOtherApps: true)
        popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        popover.contentViewController?.view.window?.makeKey()
    }
}
