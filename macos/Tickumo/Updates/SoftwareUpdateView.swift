import SwiftUI

struct SoftwareUpdateView: View {
    static let size = NSSize(width:440,height:424)
    @ObservedObject var updates: AppUpdates
    let close: () -> Void
    let install: () -> Void
    @Environment(\.colorScheme) private var scheme
    @State private var copied = ""
    private var palette: Palette { Palette(dark:scheme == .dark) }

    private var headline: String {
        if updates.busy { return updates.phase.rawValue }
        if let next = updates.newer { return "发现新版本 v\(next.version)" }
        if !updates.checked { return updates.message.isEmpty ? "软件更新" : "暂时无法检查更新" }
        if updates.release == nil { return "暂无 Mac 正式版" }
        return "已是最新版本"
    }

    private var note: String {
        if updates.phase == .checking { return "正在从 GitHub 读取 Mac 发布信息…" }
        if let release = updates.release {
            return release.notes.isEmpty ? "此版本没有填写更新说明。" : release.notes
        }
        if !updates.checked { return "检查时只读取刻豆公开发布的版本信息。" }
        return updates.prefs.automatic ? "目前可以继续使用这个本地版本。正式版发布后，刻豆会在设置和右键菜单中提示你。" : "目前可以继续使用这个本地版本。你已关闭自动检查，可随时在此手动检查。"
    }

    private var hint: String {
        if !updates.message.isEmpty { return updates.message }
        if updates.busy && updates.phase != .checking { return "关闭窗口可取消本次更新。原应用会保留到新版成功启动。" }
        if let item = updates.newer {
            if item.digest == nil { return "此版本缺少完整的校验信息，可前往发布页查看。" }
            return "确认后下载 \(ByteCountFormatter.string(fromByteCount:Int64(item.size),countStyle:.file))，校验通过后重新启动。日程和设置会保留。"
        }
        return "上次检查  " + updates.lastCheck
    }

    var body: some View {
        VStack(alignment:.leading,spacing:14) {
            HStack(spacing:13) {
                ZStack {
                    RoundedRectangle(cornerRadius:14).fill(palette.wash)
                    if updates.busy { ProgressView().controlSize(.small) }
                    else {
                        Image(systemName: updates.newer != nil ? "arrow.down.circle" :
                                (updates.checked ? (updates.release == nil ? "info.circle" : "checkmark.circle") : "arrow.triangle.2.circlepath"))
                            .font(.system(size:26,weight:.medium)).foregroundStyle(palette.violet)
                    }
                }.frame(width:52,height:52)
                VStack(alignment:.leading,spacing:4) {
                    Text(headline).font(.system(size:19,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.83)
                    Text("刻豆 · macOS    当前版本 v" + updates.current.description)
                        .font(.system(size:12)).foregroundStyle(palette.subtle)
                }
            }
            VStack(alignment:.leading,spacing:9) {
                HStack {
                    Text(updates.release == nil ? "Mac 发布渠道" : "更新日志")
                        .font(.system(size:13,weight:.semibold))
                    Spacer()
                    if let release = updates.release {
                        Text("v"+release.version.description).font(.caption).foregroundStyle(palette.subtle)
                    }
                }
                ScrollView {
                    Text(verbatim:note).lineSpacing(6).textSelection(.enabled)
                        .frame(maxWidth:.infinity,alignment:.leading).fixedSize(horizontal:false,vertical:true)
                }.id(updates.release?.tag)
            }.padding(15).background(palette.wash,in:RoundedRectangle(cornerRadius:14))
            Toggle("每天自动检查更新",isOn:Binding(get:{updates.prefs.automatic},set:{updates.automatic($0)}))
                .toggleStyle(SettingsToggleStyle(.check))
            Text(copied.isEmpty ? hint : copied).font(.system(size:12))
                .foregroundStyle(updates.message.isEmpty ? palette.subtle : palette.orange)
                .fixedSize(horizontal:false,vertical:true).frame(minHeight:32,alignment:.topLeading)
            Divider()
            HStack(spacing:9) {
                more
                Spacer()
                if updates.busy {
                    if updates.phase == .downloading || updates.phase == .preparing {
                        Button("取消更新") { updates.cancelInstall() }
                    }
                } else if let release = updates.newer {
                    Button("明天提醒") { updates.deferVersion(skip:false); close() }
                    if release.digest == nil {
                        Button("查看发布页") { NSWorkspace.shared.open(release.page) }.buttonStyle(.borderedProminent)
                    } else {
                        Button("确认更新并重启",action:install).buttonStyle(.borderedProminent)
                    }
                } else {
                    Button("重新检查") { copied = ""; updates.check() }
                    Button("完成",action:close).buttonStyle(.borderedProminent).keyboardShortcut(.defaultAction)
                }
            }.frame(height:30)
        }
        .padding(22).frame(width:Self.size.width,height:Self.size.height)
        .background(palette.paper).foregroundStyle(palette.ink).tint(palette.violet)
        .environment(\.locale,Locale(identifier:"zh_CN"))
        .onChange(of:updates.phase) { _ in copied = "" }
    }

    private var more: some View {
        Menu("更多") {
            if !updates.busy {
                if updates.newer != nil {
                    Button("跳过此版") { updates.deferVersion(skip:true); close() }
                    Button("重新检查") { updates.check() }
                    Divider()
                }
            }
            Link("打开发布页", destination:updates.release?.page ?? MacRelease.releases)
            Button("复制诊断信息") {
                let board = NSPasteboard.general
                board.clearContents()
                copied = board.setString(updates.diagnostics,forType:.string) ?
                    "已复制版本、系统和检查时间，不含日程、账号或路径。" : "暂时无法访问剪贴板。"
            }
            Link("使用指南",destination:URL(string:MacRelease.repository + "/blob/main/macos/README.md")!)
            Link("反馈问题",destination:URL(string:MacRelease.repository + "/issues")!)
        }.fixedSize()
    }
}
