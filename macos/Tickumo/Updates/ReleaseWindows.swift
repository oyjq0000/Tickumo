import SwiftUI
import ServiceManagement

@MainActor
final class ReleaseWindows: NSObject, NSWindowDelegate {
    private weak var menu: MenuBar?
    private var introduction: NSWindow?
    private var updates: NSWindow?
    var welcoming: Bool { introduction != nil }

    init(menu: MenuBar) { self.menu = menu }

    func applyTheme(_ appearance: NSAppearance?) {
        introduction?.appearance = appearance
        updates?.appearance = appearance
    }

    private func make<Content: View>(_ title: String, content: Content, size: NSSize) -> NSWindow {
        let window = NSWindow(contentViewController:NSHostingController(rootView:content))
        window.title = title
        window.styleMask = [.titled,.closable,.miniaturizable]
        window.isReleasedWhenClosed = false
        window.appearance = menu?.popover.appearance
        window.delegate = self
        window.setContentSize(size)
        window.center()
        return window
    }

    private func bringForward(_ window: NSWindow?) {
        NSApp.activate(ignoringOtherApps:true)
        window?.makeKeyAndOrderFront(nil)
    }

    func showWelcome() {
        guard let model = menu?.model else { return }
        if introduction == nil {
            model.syncLogin()
            let content = WelcomeView(model:model,updates:model.updates) { [weak self] openCalendar in
                self?.introduction?.close()
                if openCalendar && !model.composing && model.screen != .backup { self?.menu?.presentCalendar() }
            }
            introduction = make("欢迎使用刻豆",content:content,size:WelcomeView.size)
        }
        bringForward(introduction)
    }

    func showUpdates() {
        guard let model = menu?.model else { return }
        if updates == nil {
            let view = SoftwareUpdateView(updates:model.updates,close:{ [weak self] in self?.updates?.close() },
                install:{ [weak self, weak model] in
                    model?.updates.install { [weak self, weak model] in
                        self?.updates?.isVisible != true || self?.welcoming == true || model?.updateBlocked != false
                    }
                })
            updates = make("软件更新",content:view,size:SoftwareUpdateView.size)
            model.updates.check()
        }
        bringForward(updates)
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        sender !== updates || menu?.model.updates.phase != .restarting
    }

    func windowWillClose(_ notification: Notification) {
        guard let window = notification.object as? NSWindow else { return }
        if window === introduction {
            introduction = nil
            menu?.checkAutomaticUpdates()
        } else if window === updates {
            menu?.model.updates.cancelInstall()
            updates = nil
        }
    }

    func showRollback() {
        let alert = NSAlert()
        alert.messageText = "未能完成更新，已继续使用原版刻豆"
        alert.informativeText = "已保留原应用、日程与设置。请稍后重试，或在发布页手动下载。"
        alert.runModal()
    }
}

struct VersionButton: View {
    @ObservedObject var updates: AppUpdates
    let action: () -> Void
    var body: some View {
        HStack(spacing:8) {
            Text("刻豆 v" + updates.current.description).foregroundStyle(.secondary)
            Button(action:action) {
                HStack(spacing:3) {
                    if updates.badge { Circle().fill(.orange).frame(width:6,height:6) }
                    Text(updates.badge ? "发现新版本" : "检查更新")
                }
            }.buttonStyle(.link)
        }.font(.system(size:12)).fixedSize()
    }
}

struct AutomaticUpdateSwitch: View {
    @ObservedObject var updates: AppUpdates
    var body: some View {
        Toggle("每天检查软件更新",isOn:Binding(get:{updates.prefs.automatic},set:{updates.automatic($0)}))
            .toggleStyle(SettingsToggleStyle(.switchOnly)).labelsHidden()
    }
}

struct WelcomeView: View {
    static let size = NSSize(width:424,height:464)
    @ObservedObject var model: ClockModel
    @ObservedObject var updates: AppUpdates
    let close: (Bool) -> Void
    @Environment(\.colorScheme) private var scheme
    private var palette: Palette { Palette(dark:scheme == .dark) }
    @State private var login = false
    @State private var changedLogin = false
    @State private var loginFailed = false
    @State private var softwareChoice: Bool?
    @State private var holidayChoice: Bool?

    var body: some View {
        VStack(alignment:.leading,spacing:17) {
            HStack(spacing:14) {
                if let path = Bundle.main.url(forResource:"mark",withExtension:"svg"),
                   let art = NSImage(contentsOf:path) {
                    Image(nsImage:art).resizable().frame(width:58,height:58).accessibilityHidden(true)
                }
                VStack(alignment:.leading,spacing:4) {
                    Text("欢迎使用刻豆").font(.system(size:23,weight:.semibold))
                    Text("你的日历就在屏幕顶部的菜单栏里。").foregroundStyle(palette.subtle)
                }
            }.padding(.top,1)
            VStack(alignment:.leading,spacing:15) {
                tip("calendar","打开月历",model.widgets.calendarKey.isEmpty ? "点菜单栏图标打开月历。选中日期后按回车查看黄历。" : "点菜单栏图标或按全局快捷键。选好日期按回车看黄历。",
                    model.widgets.calendarKey.isEmpty ? "" : "⌃⌥" + model.widgets.calendarKey)
                tip("square.and.pencil","在月历里新建日程","点「新建」，输入「明天下午三点开会」即可。","⌘N")
                tip("clock","从月历打开设置","主时区为" + ClockOptions.name(model.options.primary) + "。智能显示会省去和系统重复的时间。","⌘,")
            }.padding(16).frame(maxWidth:.infinity,alignment:.leading)
                .background(palette.wash,in:RoundedRectangle(cornerRadius:15))
            VStack(alignment:.leading,spacing:7) {
                Toggle("登录 Mac 时启动刻豆",isOn:Binding(get:{ login },set:{ login = $0; changedLogin = true }))
                Toggle("每天联网检查软件更新",isOn:Binding(
                    get:{ softwareChoice ?? updates.prefs.automatic }, set:{ softwareChoice = $0 }))
                Toggle("每天联网更新中国节假日",isOn:Binding(
                    get:{ holidayChoice ?? model.automaticHolidays }, set:{ holidayChoice = $0 }))
                Text("点「开始使用」后生效。以后可在设置中修改或手动更新。")
                    .font(.caption).foregroundStyle(palette.subtle).padding(.leading,20)
            }
            if loginFailed {
                Text("登录项设置失败，请将刻豆移到“应用程序”后重试。").font(.caption).foregroundStyle(palette.orange)
            } else if model.loginStatus == .requiresApproval {
                Button("在系统设置中允许登录启动") { SMAppService.openSystemSettingsLoginItems() }.buttonStyle(.link)
            }
            Spacer(minLength:0)
            HStack {
                Button("跳过，不保存更改") { close(false) }.quietButton().foregroundStyle(palette.subtle)
                    .keyboardShortcut(.cancelAction).help("下次启动不再显示，可从菜单栏右键菜单重新打开")
                Spacer()
                Button("开始使用") {
                    if changedLogin {
                        model.setLogin(login)
                        if !model.loginError.isEmpty || model.loginStatus == .requiresApproval {
                            loginFailed = !model.loginError.isEmpty
                            changedLogin = false
                            login = model.loginStatus == .enabled || model.loginStatus == .requiresApproval
                            return
                        }
                    }
                    if let holidayChoice { model.automaticHolidays = holidayChoice }
                    if let softwareChoice { updates.automatic(softwareChoice) }
                    close(true)
                }.keyboardShortcut(.defaultAction).buttonStyle(PrimaryActionStyle(palette:palette)).buttonFocus(radius: 16)
            }
        }
        .toggleStyle(SettingsToggleStyle(.check))
        .onAppear { login = model.loginStatus == .enabled || model.loginStatus == .requiresApproval }
        .padding(24).frame(width:Self.size.width,height:Self.size.height)
        .background(palette.paper).foregroundStyle(palette.ink).tint(palette.violet)
        .environment(\.locale,Locale(identifier:"zh_CN"))
    }

    private func tip(_ icon:String,_ title:String,_ body:String,_ key:String) -> some View {
        HStack(alignment:.top,spacing:10) {
            Image(systemName:icon).font(.system(size:16)).foregroundStyle(palette.violet).frame(width:21,height:20)
            VStack(alignment:.leading,spacing:3) {
                HStack {
                    Text(title).font(.system(size:14,weight:.semibold))
                    Spacer()
                    Text(key).font(.system(size:12,weight:.medium)).foregroundStyle(palette.violet)
                }
                Text(body).font(.system(size:12)).foregroundStyle(palette.subtle)
                    .fixedSize(horizontal:false,vertical:true)
            }
        }
    }
}
