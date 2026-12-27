import SwiftUI

/// These windows outlive the transient menu bar calendar. A form belongs to
/// the settings window and is released on close, never on loss of key status.
@MainActor
final class SettingsWindows: NSObject, NSWindowDelegate {
    private weak var menu: MenuBar?
    private(set) var main: NSWindow?
    private(set) var help: NSWindow?
    private(set) var preview: NSWindow?

    init(menu: MenuBar) { self.menu = menu }

    func applyTheme(_ appearance: NSAppearance?) {
        for window in [main, help, preview].compactMap({ $0 }) {
            window.appearance = appearance
            window.attachedSheet?.appearance = appearance
        }
    }

    private func make<Content: View>(_ title: String, _ view: Content) -> NSWindow {
        let window = NSWindow(contentViewController: NSHostingController(rootView: view))
        window.title = title
        window.styleMask = [.titled, .closable, .miniaturizable]
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.delegate = self
        window.appearance = menu?.popover.appearance
        window.center()
        if let parent = main, let screen = parent.screen {
            let right = parent.frame.maxX + 12
            let left = parent.frame.minX - window.frame.width - 12
            let x = right + window.frame.width <= screen.visibleFrame.maxX ? right : max(screen.visibleFrame.minX, left)
            window.setFrameTopLeftPoint(NSPoint(x: x, y: parent.frame.maxY))
        }
        return window
    }

    private func activate(_ window: NSWindow?) {
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    func show(_ page: ClockModel.SettingsPage? = nil) {
        guard let model = menu?.model else { return }
        if let page, main == nil || (main?.attachedSheet == nil && !model.editingSettings) {
            model.showSettings(page)
        }
        if main == nil {
            main = make("刻豆设置", SettingsView(model: model, hub: model.connections))
        }
        activate(main)
    }

    func close() { main?.performClose(nil) }

    func showFeishuHelp() {
        if help == nil {
            help = make("飞书接入指南", FeishuHelp { [weak self] in self?.help?.close() })
        }
        activate(help)
    }

    func showPreview(_ id: String) {
        guard let menu else { return }
        let content = CalendarPreview(model: menu.model, hub: menu.model.connections, id: id,
            close: { [weak self] in self?.preview?.close() },
            select: { [weak menu] day in menu?.openFromSettings(.agenda, day: day) })
        if let preview {
            preview.contentViewController = NSHostingController(rootView: content)
        } else {
            preview = make("日历预览", content)
        }
        activate(preview)
    }

    func windowWillClose(_ notification: Notification) {
        guard let window = notification.object as? NSWindow else { return }
        if window === main {
            main = nil
            menu?.model.endSettings()
        } else if window === help {
            help = nil
        } else if window === preview {
            preview = nil
        }
    }
}
