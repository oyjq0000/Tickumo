import AppKit
import UserNotifications

@main
@MainActor
final class Tickumo: NSObject, NSApplicationDelegate {
    private var menuBar: MenuBar?

    static func main() {
        // Read-only diagnostics. This must not start sync, request access or change pending alerts.
        if CommandLine.arguments.dropFirst().first == "--check-permissions" {
            let calendar = SystemCalendar.authorized
            UNUserNotificationCenter.current().getNotificationSettings { settings in
                let state: String
                switch settings.authorizationStatus {
                case .notDetermined: state = "not-determined"
                case .authorized: state = "authorized"
                case .provisional: state = "provisional"
                case .denied: state = "denied"
                default: state = "unavailable"
                }
                print("notifications=\(state) apple-calendar-read=\(calendar)")
                exit(0)
            }
            DispatchQueue.global().asyncAfter(deadline:.now()+10) { exit(75) }
            dispatchMain()
        }
        if CommandLine.arguments.dropFirst().first == UpdateRestart.watching {
            exit(UpdateRestart.runWatcher())
        }
        if CommandLine.arguments.dropFirst().first == "--mcp" {
            let flags = Array(CommandLine.arguments.dropFirst(2))
            guard flags.isEmpty || flags == ["--read-only"] else { exit(64) }
            AgendaBridge.run(readOnly: !flags.isEmpty)
            return
        }
        let application = NSApplication.shared
        let delegate = Tickumo()
        application.delegate = delegate
        application.setActivationPolicy(.accessory)
        withExtendedLifetime(delegate) { application.run() }
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        do {
            guard let resources = Bundle.main.resourceURL else { throw CocoaError(.fileNoSuchFile) }
            let cache = AgendaFile.directory.appendingPathComponent("holidays", isDirectory: true)
            let model = try ClockModel(resources: resources, cache: cache,
                                       agendaURL: cache.deletingLastPathComponent().appendingPathComponent("agenda.txt"))
            let mode = CommandLine.arguments.dropFirst().first
            let fromUpdate = mode == UpdateRestart.updated || mode == UpdateRestart.restored
            model.syncLogin()
            let welcome = model.beginWelcome(directory:AgendaFile.directory,
                login:model.loginStatus == .enabled,afterUpdate:fromUpdate)
            let bar = MenuBar(model: model)
            menuBar = bar
            model.reminders = ReminderService(model)
            model.reminders?.open = { [weak bar] day in bar?.showAgenda(day) }
            let main = NSMenu()
            let edit = NSMenu(title: "编辑")
            for (label, action, key) in [("撤销", "undo:", "z"), ("剪切", "cut:", "x"),
                                        ("复制", "copy:", "c"), ("粘贴", "paste:", "v"), ("全选", "selectAll:", "a")] {
                edit.addItem(withTitle: label, action: NSSelectorFromString(action), keyEquivalent: key)
            }
            let appMenu = NSMenu()
            appMenu.addItem(withTitle: "设置…", action: #selector(MenuBar.presentSettings), keyEquivalent: ",").target = bar
            appMenu.addItem(withTitle: "关闭窗口", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
            appMenu.addItem(.separator())
            appMenu.addItem(withTitle: "退出刻豆", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
            for menu in [appMenu, edit] {
                let item = NSMenuItem()
                main.addItem(item)
                item.submenu = menu
            }
            NSApp.mainMenu = main
            bar.startDesktop()
            bar.scheduleMinute()
            bar.startUpdates(welcome:welcome,restored:mode == UpdateRestart.restored)
            if mode == UpdateRestart.updated {
                DispatchQueue.main.asyncAfter(deadline:.now() + 1.5) { UpdateRestart.announceStart() }
            }
        } catch {
            if CommandLine.arguments.dropFirst().first == UpdateRestart.updated { exit(1) }
            let alert = NSAlert()
            alert.messageText = "无法载入刻豆日历数据"
            alert.informativeText = "请重新安装完整的 Tickumo.app。\n" + error.localizedDescription
            alert.runModal()
            NSApp.terminate(nil)
        }
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        menuBar?.model.syncLogin()
        menuBar?.refresh()
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        menuBar?.reopen()
        return true
    }
}
