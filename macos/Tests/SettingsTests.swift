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

    private static func insertionTests() {
        let window = NSWindow(contentRect: NSRect(x:0,y:0,width:400,height:100),
                              styleMask: [.titled], backing: .buffered, defer: false)
        let field = NSTextField(string: "HH:mm {星期}"), other = NSTextField(string: "M/d")
        let insertion = FormatInsertion()
        field.delegate = insertion
        insertion.field = field
        for (index, input) in [field, other].enumerated() {
            input.frame = NSRect(x:10,y:index * 40,width:350,height:25)
            window.contentView?.addSubview(input)
        }
        window.makeFirstResponder(field)
        field.currentEditor()?.selectedRange = NSRange(location:0,length:5)
        window.makeFirstResponder(other)
        insertion.insert("{城市}")
        check(field.stringValue == "{城市} {星期}", "insert honors a selection even after moving to another input")
        field.currentEditor()?.selectedRange = NSRange(location:1,length:1)
        insertion.reset("HH:mm")
        insertion.insert("{城市}")
        check(field.stringValue == "HH:mm{城市}", "reset discards stale text selection")
        field.currentEditor()?.selectedRange = NSRange(location:5,length:0)
        insertion.insert(" · ")
        check(field.stringValue == "HH:mm · {城市}", "insert uses caret")
        window.makeFirstResponder(nil)
    }

    static func settingsImages(_ menu: MenuBar, directory: URL) throws {
        let model = menu.model
        insertionTests()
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
        for (name, dialog) in [("format", PreferencesDialog.format), ("reminders", PreferencesDialog.reminders), ("shortcuts", .shortcuts), ("holidays", .holidays)] {
            try capture("dialog-" + name, PreferencesSheet(model: model, dialog: dialog, palette: palette))
        }
        try capture("dialog-colors", QuotaColors(store: quota, palette: palette, draft: colors))
        let prompt = AgendaBridge.setupPrompt(readOnly: true, executable: "/Applications/Tickumo.app/Contents/MacOS/Tickumo",
                                              dataDirectory: nil)!
        try capture("dialog-prompt", ConnectionDetails(hub: model.connections, dialog: .prompt(prompt, true), palette: palette))
        try capture("dialog-feishu", FeishuHelp(close: {}))
        check(model.alerts == alerts && model.widgets == widgets && quota.options == colors, "viewing dialogs does not apply changes")
        menu.openSettings(.general)
        let selected = model.selected, screen = model.screen
        let key = NSApp.keyWindow
        menu.settings.toggleAppearance()
        let live = menu.settings.appearancePreview
        check(live?.isVisible == true && live?.parent === menu.settings.main && live?.ignoresMouseEvents == true,
              "appearance preview belongs to settings")
        check(NSApp.keyWindow === key && selected == model.selected && screen == model.screen,
              "appearance preview does not steal keyboard focus or change selected screen")
        model.options.accent = .green
        model.options.calendarType = .large
        try capture("calendar-preview", CalendarAppearancePreview(model: model))
        model.options.accent = .violet
        model.options.calendarType = .regular
        menu.openSettings(.feishu)
        check(live?.isVisible == false && !model.previewingAppearance && menu.settings.appearancePreview == nil,
              "changing settings tabs dismisses calendar preview")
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
