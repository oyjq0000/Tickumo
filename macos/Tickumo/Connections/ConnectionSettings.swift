import SwiftUI

struct ConnectionSettings: View {
    @ObservedObject var model:ClockModel
    @ObservedObject var hub:CalendarHub
    let palette:Palette
    @State private var name = ""
    @State private var feed = ""
    @State private var endpoint = "https://caldav.icloud.com/"
    @State private var account = ""
    @State private var password = ""
    @State private var appID = ""
    @State private var secret = ""
    @State private var mobile = ""
    @State private var color = 0
    @State private var confirmation: ConnectionAlert?
    @State private var dialog: ConnectionSheet?
    @State private var readOnly = true
    @State private var copied: Bool?

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if model.settingsPage == .mcp {
                mcp
            } else if hub.locked && hub.busy {
                HStack { ProgressView().controlSize(.small); note("正在重新读取连接…") }
            } else if hub.locked {
                note(hub.message)
                Button("重新读取连接") { hub.start(model) }
            } else {
                if model.settingsPage != .agenda {
                    VStack(alignment: .leading, spacing: 10) {
                        switch model.settingsPage {
                        case .ics: subscription
                        case .dav: dav
                        case .feishu: feishu
                        default: EmptyView()
                        }
                    }.textFieldStyle(.roundedBorder).disabled(hub.busy)
                }
                if hub.busy {
                    HStack { ProgressView().controlSize(.small); note("正在连接日历服务…") }
                } else if !hub.message.isEmpty {
                    note(hub.message)
                }
                if model.settingsPage == .agenda {
                    ForEach(hub.displayedLinks) { link in connection(link) }
                } else {
                    note("连接凭据和只读缓存加密保存在此 Mac。双向日程会写入本地 agenda.txt，只能同时绑定一个双向日历。")
                }
            }
        }
        .sheet(item: $dialog) { ConnectionDetails(hub: hub, dialog: $0, palette: palette) }
        .alert(confirmation?.title ?? "", isPresented: Binding(
            get: { confirmation != nil }, set: { if !$0 { confirmation = nil } }), presenting: confirmation
        ) { action in
            Button("取消", role: .cancel) {}
            Button(action.button, role: action.destructive ? .destructive : nil) { perform(action) }
        } message: { action in
            Text(action.message)
        }
        .onChange(of: hub.links.count) { _ in
            if [.ics, .dav, .feishu].contains(model.settingsPage) { model.showSettings(.agenda) }
        }
        .onDisappear {
            confirmation = nil
            feed = ""
            password = ""
            secret = ""
            mobile = ""
            account = ""
            appID = ""
        }
    }

    private func note(_ text:String) -> some View {
        Text(text).font(.system(size:12)).foregroundStyle(palette.subtle)
            .fixedSize(horizontal:false,vertical:true).lineSpacing(2)
    }
    private var colors:some View {
        HStack(spacing:9) {
            Text("标记颜色").font(.caption)
            ForEach(0..<5) { index in
                Button {
                    color = index
                } label: {
                    Circle().fill(palette.source(index)).frame(width:17,height:17)
                        .overlay { if color == index { Image(systemName:"checkmark").font(.system(size:10,weight:.bold)).foregroundStyle(.white) } }
                }.quietButton().accessibilityLabel(["绿色","蓝色","橙色","粉色","紫色"][index])
            }
        }
    }
    @ViewBuilder private var subscription:some View {
        note("支持 Google 日历、课程表等的 iCal 订阅链接。只读显示过去约两个月至未来一年的日程，每 30 分钟刷新。")
        SecureField("https:// 或 webcal:// 订阅链接",text:$feed)
        TextField("名称（留空自动读取）",text:$name)
        HStack {
            colors
            Spacer()
            Button("添加订阅") { hub.addICS(feed,name:name,color:color) }
                .buttonStyle(.borderedProminent).disabled(feed.isEmpty)
        }
    }

    private var writer:CalendarLink? { hub.links.first(where:\.writable) }
    @ViewBuilder private var dav:some View {
        note("iCloud 请使用 Apple 账户和应用专用密码。也可以填写其他 CalDAV 服务的 HTTPS 地址。")
        TextField("服务器地址",text:$endpoint).onChange(of:endpoint) { _ in hub.resetDiscovery() }
        TextField("账号",text:$account).onChange(of:account) { _ in hub.resetDiscovery() }
        SecureField("密码",text:$password).onChange(of:password) { _ in hub.resetDiscovery() }
        HStack {
            Button("查找日历") {
                var link = CalendarLink(.dav,name:"",endpoint:endpoint)
                link.account = account
                link.secret = password
                hub.discover(link)
            }.buttonStyle(.borderedProminent).disabled(account.isEmpty || password.isEmpty || endpoint.isEmpty)
            if let catalog = hub.catalog,catalog.home != nil,!catalog.choices.contains(where:\.dedicated) {
                Button("创建「刻豆」日历") { hub.createCalendar() }
            }
        }
        if let catalog = hub.catalog {
            colors
            note("已有日历可只读订阅。双向同步只用于名为「刻豆」的专用日历，按当前主时区绑定。")
            ForEach(catalog.choices) { choice in
                HStack {
                    Text(choice.name).lineLimit(1)
                    Spacer()
                    Button("只读") { hub.saveDAV(choice,writable:false,color:color) }
                    if choice.dedicated && writer == nil {
                        Button("双向") { hub.saveDAV(choice,writable:true,color:color) }
                    }
                }
            }
        }
    }

    @ViewBuilder private var feishu:some View {
        HStack {
            Link("飞书开发者后台",destination:URL(string:"https://open.feishu.cn/app")!)
            Spacer()
            Link("打开飞书日历",destination:URL(string:"https://www.feishu.cn/calendar")!)
        }.font(.callout)
        Button { model.menuBar?.settings.showFeishuHelp() } label: {
            Label("接入步骤与权限", systemImage: "book")
        }.buttonStyle(.link)
        if let writer, writer.kind != .feishu { note("已有双向日历，请先断开后再连接飞书。") }
        else if let writer {
            note("已连接「"+writer.label+"」。请返回「日程」编辑凭据、检查同步记录或修复共享。")
        } else {
            note("使用已开启机器人的企业自建应用，需要日历与通讯录权限。")
            TextField("App ID",text:$appID)
            SecureField("App Secret",text:$secret)
            RecipientField(number:$mobile)
            let account = appID.trimmingCharacters(in:.whitespacesAndNewlines)
            note("请填写自己的飞书手机号。下一步将核对日历的共享对象。")
            Button("核对共享对象…") {
                if let number = FeishuClient.phone(mobile) { confirmation = .create(number) }
            }.buttonStyle(.borderedProminent)
                .disabled(account.isEmpty || secret.isEmpty || FeishuClient.phone(mobile) == nil)
        }
    }

    private func connection(_ link:CalendarLink) -> some View {
        VStack(alignment:.leading,spacing:8) {
            HStack {
                Circle().fill(palette.source(link.color)).frame(width:8,height:8)
                Text(link.label).font(.headline).lineLimit(1)
                Spacer()
                Text(link.kind.rawValue + (link.writable ? " · 双向" : " · 只读")).font(.caption).foregroundStyle(palette.subtle)
            }
            if let date = link.lastSuccess {
                let count = link.records.values.filter { !$0.line.isEmpty }.count + link.items.count
                note("上次成功 \(date.formatted(date:.abbreviated,time:.shortened)) · \(count) 项" +
                     (link.skipped > 0 ? "，跳过 \(link.skipped) 项" : ""))
            }
            if link.restored == true {
                Text(link.paused ? "备份还原后已暂停写入，核对后可继续。" : "正在核对还原后的数据，确认预览后再同步。")
                    .font(.caption).foregroundStyle(palette.orange).fixedSize(horizontal:false,vertical:true)
            }
            if link.paused { note("已暂停，保留上次缓存。") }
            else if link.needsShare == true {
                Label("日历已创建，修复共享后即可同步。", systemImage: "exclamationmark.triangle")
                    .font(.callout).foregroundStyle(palette.orange)
            } else if let status = hub.messages[link.id] {
                if !["已更新", "已同步", "等待确认"].contains(status) {
                    Text(status).font(.callout).foregroundStyle(hub.requiresAction(link) ? palette.orange : palette.subtle)
                        .fixedSize(horizontal: false, vertical: true)
                }
            } else if hub.requiresAction(link), let failure = link.failures?.first {
                Text(failure.message).font(.caption).foregroundStyle(palette.orange)
            }
            if let review = hub.reviews[link.id] {
                Button {
                    dialog = .review(link.id, review)
                } label: {
                    Label("查看同步变更…", systemImage: "arrow.triangle.2.circlepath")
                }.buttonStyle(.borderedProminent)
                if !review.removals.isEmpty {
                    Text("含 \(review.removals.count) 项移除，请先核对。").font(.caption).foregroundStyle(palette.orange)
                }
            }
            HStack(spacing:9) {
                if !link.items.isEmpty {
                    Button("查看日程") { model.menuBar?.settings.showPreview(link.id) }
                        .accessibilityLabel("查看日程，" + link.label)
                }
                if !link.paused && link.needsShare != true && hub.reviews[link.id] == nil {
                    Button(link.writable ? "同步" : "刷新") { hub.sync(link.id) }
                        .help(link.writable ? "同步本地与云端日程" : "重新读取订阅，不修改原日历")
                }
                if link.paused {
                    Button("继续") { var next = link; next.paused = false; hub.configure(next) }
                }
                if link.kind == .feishu && (link.needsShare == true || link.missingCalendar == true) {
                    Button("修复共享…") { confirmation = .share(link.id, link.mobile, link.endpoint) }
                }
                Spacer()
                Menu {
                    Button("编辑连接…") { hub.message = ""; hub.editing = link.id }
                    if !link.paused {
                        Button("暂停同步") { var next = link; next.paused = true; hub.configure(next) }
                    }
                    Menu("同步间隔 · \(link.interval) 分钟") {
                        ForEach(link.kind == .feishu ? [1,2,5,10,15,30,60,120] : [5,10,15,30,60,120], id: \.self) { minutes in
                            Button("每 \(minutes) 分钟") { var next = link; next.interval = minutes; hub.configure(next) }
                        }
                    }
                    if link.kind == .feishu && link.needsShare != true && link.missingCalendar != true {
                        Button("修复共享…") { confirmation = .share(link.id, link.mobile, link.endpoint) }
                    }
                    Divider()
                    Button("断开连接…") { confirmation = .disconnect(link.id, link.label) }
                } label: {
                    Image(systemName: "ellipsis.circle")
                }.menuStyle(.borderlessButton).fixedSize().accessibilityLabel("更多操作，" + link.label).help("编辑连接、同步间隔、暂停与断开")
            }.buttonStyle(.link).font(.system(size:12))
            if let failures = link.failures,!failures.isEmpty {
                Button("最近错误 · \(failures.count)") { dialog = .errors(link.id) }
                    .buttonStyle(.link).font(.caption)
            }
            if link.kind == .feishu && link.missingCalendar == true {
                note("原日历无法访问，已暂停自动重试。请先核对权限或修复共享。")
                Button("原日历已删除，重新连接…") {
                    confirmation = .replace(link.id, link.mobile, link.endpoint)
                }.buttonStyle(.link)
            }
        }.padding(12).background(palette.wash,in:RoundedRectangle(cornerRadius:12)).disabled(hub.busy)
    }

    private func perform(_ action: ConnectionAlert) {
        guard !hub.busy, !hub.locked else { return }
        switch action {
        case let .create(number):
            let account = appID.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !account.isEmpty, !secret.isEmpty, number == FeishuClient.phone(mobile), writer == nil else { return }
            var link = CalendarLink(.feishu, name: "刻豆 · 日程", endpoint: "")
            link.account = account
            link.secret = secret
            link.mobile = number
            hub.connectFeishu(link)
        case let .disconnect(id, name):
            guard hub.links.contains(where: { $0.id == id && $0.label == name }) else { return }
            hub.disconnect(id)
        case let .share(id, number, endpoint), let .replace(id, number, endpoint):
            guard let link = hub.links.first(where: { $0.id == id && $0.kind == .feishu }),
                  link.mobile == number, FeishuClient.phone(number) != nil, link.endpoint == endpoint else {
                hub.message = "共享对象或日历已变化，请核对连接中的手机号和日历。"
                return
            }
            if case .replace = action { hub.recreateFeishu(id, replacing: endpoint) }
            else { hub.connectFeishu(link) }
        }
    }

    static func copyPrompt(_ prompt: String, to pasteboard: NSPasteboard) -> Bool {
        pasteboard.clearContents()
        return pasteboard.setString(prompt, forType: .string)
    }

    @ViewBuilder private var mcp:some View {
        let prompt = AgendaBridge.setupPrompt(readOnly: readOnly)
        SettingsGroup(name: "选择 AI 可用的权限", palette: palette, spacing: 10) {
            Picker("访问方式", selection: $readOnly) {
                Text("只读 · 3 个工具").tag(true)
                Text("读写 · 6 个工具").tag(false)
            }.pickerStyle(.segmented).labelsHidden().onChange(of: readOnly) { _ in copied = nil }
            note(readOnly ? "只读模式可列出、搜索和查询下一项本地日程。" : "读写模式还可新增、修改和删除本地日程。")
            if !readOnly {
                Label("写入可能同步到飞书或 CalDAV，仅授权给可信客户端。", systemImage: "exclamationmark.triangle")
                    .font(.caption).foregroundStyle(palette.orange).fixedSize(horizontal: false, vertical: true)
            }
        }
        SettingsGroup(name: "接入 AI 客户端", palette: palette, spacing: 12) {
            Text("把提示词粘贴到支持 MCP 的 AI 客户端对话框，让它帮你完成配置。")
                .fixedSize(horizontal: false, vertical: true)
            if AgendaBridge.needsInstallWarning(Bundle.main.bundleURL) {
                note("建议先将刻豆移到「应用程序」。移动后需重新复制提示词。")
            }
            if let prompt {
                Button {
                    copied = Self.copyPrompt(prompt, to: .general)
                } label: {
                    Label(copied == true ? "已复制提示词" : "复制提示词", systemImage: copied == true ? "checkmark" : "doc.on.doc")
                }
                .buttonStyle(PrimaryActionStyle(palette: palette)).buttonFocus(radius: 16)
                .task(id: copied) {
                    guard copied != nil else { return }
                    do { try await Task.sleep(nanoseconds: 3_000_000_000) } catch { return }
                    copied = nil
                }
                if copied == false { note("无法写入剪贴板，请打开预览手动复制。") }
                Button { dialog = .prompt(prompt, readOnly) } label: {
                    Label("预览提示词", systemImage: "doc.text.magnifyingglass")
                }.buttonStyle(.link)
            } else {
                note("无法生成提示词，请检查应用和数据目录的路径中是否含有换行或控制字符。")
            }
            note("提示词包含本机路径，不含日程内容或账号凭据。")
        }
        note("退出刻豆后，客户端仍可按所选权限访问本地日程。接入后试着问 AI「这周有哪些日程？」")
    }
}

private struct RecipientField: View {
    @Binding var number:String
    @State private var reveal = false

    var body:some View {
        HStack {
            if reveal { TextField("飞书手机号",text:$number) }
            else { SecureField("飞书手机号",text:$number) }
            Button { reveal.toggle() } label: { Image(systemName:reveal ? "eye.slash" : "eye") }
                .help(reveal ? "隐藏手机号" : "核对手机号").accessibilityLabel(reveal ? "隐藏手机号" : "核对手机号")
        }
        if !number.isEmpty && FeishuClient.phone(number) == nil {
            Text("请输入 11 位手机号，国际号码请加国家代码。").font(.caption).foregroundStyle(.orange)
        }
    }
}

struct ConnectionEditor: View {
    @State private var mobile = ""
    @ObservedObject var hub: CalendarHub
    let link: CalendarLink
    let palette: Palette
    @State private var name = ""
    @State private var endpoint = ""
    @State private var account = ""
    @State private var secret = ""
    @State private var color = 0
    @State private var reveal = false

    var body:some View {
        VStack(alignment:.leading,spacing:11) {
            TextField("日历名称",text:$name)
            if link.kind == .ics {
                HStack {
                    if reveal { TextField("订阅链接",text:$endpoint) }
                    else { SecureField("订阅链接",text:$endpoint) }
                    Button { reveal.toggle() } label: {
                        Image(systemName:reveal ? "eye.slash" : "eye")
                    }.help(reveal ? "隐藏链接" : "显示链接")
                }
                info("修改链接时会先读取新日历。验证失败时保留原链接和缓存。")
            } else {
                if link.kind == .dav { TextField("日历集合 HTTPS 地址",text:$endpoint) }
                TextField(link.kind == .dav ? "账号" : "App ID",text:$account)
                SecureField(link.kind == .dav ? "密码（不变可留空）" : "App Secret（不变可留空）",text:$secret)
                if link.kind == .dav {
                    info("更换集合地址或账号时需重新输入密码。更换后会重新比对日程，双向连接仅支持名为「刻豆」的专用日历。")
                } else if link.needsShare == true {
                    RecipientField(number:$mobile)
                    info("保存后请点「修复共享」核对号码。更正号码不会撤销已授予的权限，请在飞书核对共享名单。")
                } else { info("新凭据需能访问原日历。验证后保留原来的手机号与共享日历。") }
            }
            HStack(spacing:10) {
                Text("标记颜色").font(.caption)
                ForEach(0..<5) { index in
                    Button { color = index } label: {
                        Circle().fill(palette.source(index)).frame(width:18,height:18)
                            .overlay { if color == index { Image(systemName:"checkmark").font(.caption.bold()).foregroundStyle(.white) } }
                    }.quietButton().accessibilityLabel(["绿色","蓝色","橙色","粉色","紫色"][index])
                }
            }
            if hub.busy { ProgressView().controlSize(.small) }
            else if !hub.message.isEmpty { info(hub.message) }
            HStack {
                Spacer()
                Button("验证并保存") {
                    hub.edit(link.id,name:name,color:color,endpoint:endpoint,account:account,secret:secret,
                             mobile:link.needsShare == true ? mobile : nil)
                }.buttonStyle(.borderedProminent)
            }
        }
        .textFieldStyle(.roundedBorder)
        .disabled(hub.busy)
        .onAppear { name = link.name; endpoint = link.endpoint; account = link.account; color = link.color; mobile = link.mobile }
    }

    private func info(_ text:String) -> some View {
        Text(text).font(.callout).foregroundStyle(palette.subtle).fixedSize(horizontal:false,vertical:true)
    }
}
