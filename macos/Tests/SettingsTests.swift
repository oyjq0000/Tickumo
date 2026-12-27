import SwiftUI

extension CalendarTests {
    static func focusImages(_ model: ClockModel, directory: URL) throws {
        guard NSApp.isFullKeyboardAccessEnabled else { return }
        // The test app may be inactive while the display is asleep.
        let view = NSHostingView(rootView: SettingsView(model: model, hub: model.connections)
            .environment(\.controlActiveState, .key))
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: SettingsView.size), styleMask: [.titled],
                              backing: .buffered, defer: false)
        window.contentView = view
        window.makeKeyAndOrderFront(nil)
        defer { window.orderOut(nil) }
        RunLoop.main.run(until: Date().addingTimeInterval(0.12))
        func capture(_ name: String) throws {
            RunLoop.main.run(until: Date().addingTimeInterval(0.15))
            view.layoutSubtreeIfNeeded()
            let rect = NSRect(x: 0, y: view.isFlipped ? 0 : view.bounds.height - 65, width: view.bounds.width, height: 65)
            let rep = view.bitmapImageRepForCachingDisplay(in: rect)!
            view.cacheDisplay(in: rect, to: rep)
            let data = rep.representation(using: .png, properties: [:])!
            try data.write(to: directory.appendingPathComponent(name + ".png"))
        }
        let selected = model.settingsPage
        for index in 1...3 {
            let before = window.firstResponder
            let event = NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [],
                timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber,
                context: nil, characters: "\t", charactersIgnoringModifiers: "\t", isARepeat: false, keyCode: 48)!
            NSApp.sendEvent(event)
            try capture("focus-keyboard-\(index)")
            check(window.firstResponder !== before && NavigationInput.shared.keyboard && model.settingsPage == selected,
                  "Tab advances focus without switching settings pages")
        }
        let responder = window.firstResponder
        NavigationInput.shared.receive(.leftMouseDown)
        try capture("focus-pointer")
        check(!NavigationInput.shared.keyboard && responder === window.firstResponder, "pointer mode keeps keyboard target")
    }

    static func settingsImages(_ menu: MenuBar, directory: URL) throws {
        let model = menu.model
        let palette = Palette(dark: false)
        func capture<V: View>(_ name: String, _ content: V) throws {
            let view = NSHostingView(rootView: content.environment(\.colorScheme, .light))
            let size = view.fittingSize
            check(size.width >= 350 && size.height >= 120 && size.height < 600, "sheet fits window \(name) \(size)")
            let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless],
                                  backing: .buffered, defer: false)
            window.contentView = view
            view.frame = NSRect(origin: .zero, size: size)
            RunLoop.main.run(until: Date().addingTimeInterval(0.12))
            view.layoutSubtreeIfNeeded()
            let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds)!
            view.cacheDisplay(in: view.bounds, to: rep)
            let bytes = rep.representation(using: .png, properties: [:])!
            check(bytes.count > 4000, "render \(name)")
            try bytes.write(to: directory.appendingPathComponent(name + ".png"))
        }
        let alerts = model.alerts, widgets = model.widgets, quota = model.companion.quota
        let colors = quota.options
        for (name, dialog) in [("reminders", PreferencesDialog.reminders), ("shortcuts", .shortcuts), ("holidays", .holidays)] {
            try capture("dialog-" + name, PreferencesSheet(model: model, dialog: dialog, palette: palette))
        }
        try capture("dialog-colors", QuotaColors(store: quota, palette: palette, draft: colors))
        let prompt = AgendaBridge.setupPrompt(readOnly: true, executable: "/Applications/Tickumo.app/Contents/MacOS/Tickumo",
                                              dataDirectory: nil)!
        try capture("dialog-prompt", ConnectionDetails(hub: model.connections, dialog: .prompt(prompt, true), palette: palette))
        try capture("dialog-feishu", FeishuHelp(close: {}))
        check(model.alerts == alerts && model.widgets == widgets && quota.options == colors, "viewing dialogs does not apply changes")
        menu.openSettings(.feishu)
        menu.settings.showFeishuHelp()
        let guide = menu.settings.help
        menu.settings.showFeishuHelp()
        check(guide != nil && menu.settings.help === guide && menu.settings.main?.isVisible == true,
              "help can stay open alongside form")
        menu.openSettings(.general)
        check(model.settingsPage == .feishu, "external requests do not overwrite form")
        guide?.close()
        menu.settings.close()
        check(menu.settings.help == nil && !model.editingSettings, "closing settings releases sensitive form")
        menu.openSettings(.agenda)
        menu.openFromSettings(.importing)
        check(model.composing && menu.settings.main?.isVisible == true &&
              NSApp.windows.contains(where: { $0.title == "刻豆 · Tickumo" && $0.isVisible }), "import opens alongside settings")
        menu.returnToSettings(.agenda)
        check(!model.composing && model.settingsPage == .agenda && menu.settings.main?.isVisible == true,
              "cancel import returns to settings without a hidden draft")
        menu.settings.close()
        menu.settings.showPreview("unavailable")
        let preview = menu.settings.preview
        menu.settings.showPreview("second")
        check(preview != nil && preview === menu.settings.preview, "calendar preview reuses separate window")
        preview?.close()
        check(menu.settings.preview == nil, "preview released on close")
    }
}
