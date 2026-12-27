import SwiftUI
import UniformTypeIdentifiers

struct BackupView: View {
    @ObservedObject var model:ClockModel
    @ObservedObject var hub:CalendarHub
    let palette:Palette
    @State private var preview:RestorePreview?
    @State private var confirmReset = false
    @State private var confirmClear = false
    @State private var result = ""
    @State private var error = ""
    @State private var saved:URL?

    var body:some View {
        VStack(spacing:0) {
            HStack {
                Button { model.menuBar?.returnToSettings(.general) } label: {
                    Label("通用",systemImage:"chevron.left")
                }.quietButton()
                Spacer()
                Text("数据与备份").font(.headline)
                Spacer()
                Button("完成") { model.menuBar?.returnToSettings(.general) }
            }.padding(.horizontal,20).frame(height:54)
            Divider()
            ScrollView {
                VStack(alignment:.leading,spacing:16) {
                    if let preview {
                        restore(preview)
                    } else {
                        summary
                        VStack(alignment:.leading,spacing:9) {
                            Text("本机备份").font(.headline)
                            note("包含日程原文、手动休班、时钟、提醒、组件和伙伴等偏好。备份未加密，请妥善保存。")
                            HStack {
                                Button("导出备份…") { export() }.buttonStyle(.borderedProminent)
                                Button("从文件还原…") { choose() }
                            }
                            if FileManager.default.fileExists(atPath:model.recoveryFile.path) {
                                Button("预览还原前的副本") { load(model.recoveryFile) }.buttonStyle(.link)
                            }
                            note("支持 Mac 备份及 Windows v1 / v2 备份。Windows 仅迁移可对应的设置。账号、连接密钥、订阅缓存和系统授权不会随备份迁移。")
                        }
                        Divider()
                        VStack(alignment:.leading,spacing:8) {
                            Text("恢复默认设置").font(.headline)
                            note("重置显示、提醒、组件、伙伴和额度外观，关闭节假日自动更新。保留日程、休班、日历连接、登录启动及本机账号选择。")
                            Button("重置偏好…") { clear(); confirmReset = true }
                                .disabled(hub.busy)
                                .alert("重置刻豆偏好？", isPresented: $confirmReset) {
                                    Button("取消", role: .cancel) {}
                                    Button("重置偏好", role: .destructive) {
                                        guard !hub.busy else { return }
                                        model.install(PortablePreferences(),overrides:nil)
                                        result = "偏好已重置。"
                                    }
                                } message: {
                                    Text("显示、提醒和桌面外观将恢复默认，节假日自动更新将关闭。日程、休班和日历连接会保留。")
                                }
                        }
                    }
                    if !error.isEmpty {
                        Text(error).font(.callout).foregroundStyle(palette.orange).fixedSize(horizontal:false,vertical:true)
                    }
                    if !result.isEmpty {
                        Text(result).font(.callout).foregroundStyle(palette.teal).fixedSize(horizontal:false,vertical:true)
                        if let saved {
                            Button("在访达中显示备份") { NSWorkspace.shared.activateFileViewerSelecting([saved]) }.buttonStyle(.link)
                        }
                    }
                }.frame(maxWidth:.infinity,alignment:.leading).padding(20)
            }
        }
    }

    private var summary:some View {
        HStack(spacing:14) {
            Image(systemName:"externaldrive.badge.timemachine").font(.system(size:26)).foregroundStyle(palette.violet)
            VStack(alignment:.leading,spacing:4) {
                Text("本地日程 \(model.agenda.entries.count) 条 · 休班 \(model.overrides.count) 天").font(.headline)
                note(model.agenda.warning ?? model.agenda.readError ?? "上次保存前的日程另有一份自动备份。")
            }
            Spacer(minLength:0)
        }.padding(14).background(palette.wash,in:RoundedRectangle(cornerRadius:12))
    }

    @ViewBuilder private func restore(_ value:RestorePreview) -> some View {
        Label("还原预览",systemImage:"doc.text.magnifyingglass").font(.headline)
        Text(value.sourceURL.lastPathComponent).lineLimit(2).truncationMode(.middle)
        let content = value.archive.content
        VStack(alignment:.leading,spacing:10) {
            Text(value.archive.source).foregroundStyle(palette.violet).font(.headline)
            Text(content.agenda == nil ? "日程保持不变" : "本地日程  \(value.file.entries.count) → \(value.count) 条")
            Text(content.overrides.map { "手动休班  \(model.overrides.count) → \($0.count) 天" } ?? "休班保持不变")
            Text("主时区  \(ClockOptions.name(content.preferences.clock.primary))  ·  \(content.preferences.clock.theme.rawValue)")
            if value.archive.source.hasPrefix("Windows") {
                let prefs = content.preferences
                Text("定时提醒  " + (prefs.alerts.lead == 0 ? "准时" : "提前 \(prefs.alerts.lead) 分钟"))
                note("保留 Mac 的屏幕位置、登录项、账号、日历连接和系统授权。")
                if !value.archive.retained.isEmpty {
                    note("无法对应，保留原值：" + value.archive.retained.joined(separator:"、"))
                }
            }
            if value.unrecognized > 0 { note("另有 \(value.unrecognized) 行无法识别或重复，将原样保留。") }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(14).background(palette.wash,in:RoundedRectangle(cornerRadius:12))
        note("还原会替换以上本机数据，并先保存当前副本。系统登录、Apple 日历授权与额度账号保留。")
        if value.writerID != nil {
            Text("双向同步将暂停。核对本地与云端后，请到「日程」的日历来源中手动继续。").foregroundStyle(palette.orange)
                .fixedSize(horizontal:false,vertical:true)
        }
        if value.clearsAgenda {
            Toggle("我确认清空当前本地日程",isOn:$confirmClear).foregroundStyle(palette.orange)
        }
        if model.refreshing || hub.busy { note("正在更新日历，请稍后确认。") }
        HStack {
            Button("取消") { clear() }
            Spacer()
            Button("确认还原") {
                do {
                    try model.restoreBackup(value,allowClear:confirmClear)
                    clear()
                    saved = model.recoveryFile
                    result = value.writerID == nil ? "已还原，原数据已留副本。" : "已还原，双向同步已暂停。"
                } catch { report(error) }
            }.buttonStyle(.borderedProminent)
                .disabled(model.refreshing || hub.busy || (value.clearsAgenda && !confirmClear))
        }
    }

    private func note(_ text:String) -> some View {
        Text(text).font(.system(size:12)).foregroundStyle(palette.subtle).lineSpacing(2)
            .fixedSize(horizontal:false,vertical:true)
    }

    private func clear() {
        confirmClear = false
        confirmReset = false
        error = ""
        result = ""
        preview = nil
        saved = nil
    }

    private func report(_ failure:Error) {
        error = (failure as? AgendaIssue)?.message ?? "无法读写文件，请检查文件格式与目录权限。"
    }

    private func export() {
        clear()
        let panel = NSSavePanel()
        if let type = UTType(filenameExtension:"tickumo") { panel.allowedContentTypes = [type] }
        panel.nameFieldStringValue = "刻豆-\(model.today.iso).tickumo"
        panel.title = "导出刻豆备份"
        panel.prompt = "导出"
        panel.begin { reply in
            guard reply == .OK,let url = panel.url else { return }
            do {
                try model.exportBackup(to:url)
                saved = url
                result = "已导出并回读校验。"
            } catch { report(error) }
        }
    }

    private func choose() {
        clear()
        let panel = NSOpenPanel()
        panel.title = "选择刻豆备份"
        panel.prompt = "预览"
        panel.allowsMultipleSelection = false
        panel.canChooseDirectories = false
        panel.begin { reply in
            if reply == .OK,let url = panel.url { load(url) }
        }
    }

    private func load(_ url:URL) {
        clear()
        do { preview = try RestorePreview(url,model:model) }
        catch { report(error) }
    }
}
