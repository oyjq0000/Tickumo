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
    @State private var confirm = ""
    @State private var readOnly = true
    @State private var copied = false
    @State private var copiedScopes = false
    @State private var future = true
    @State private var limit = 30

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if model.settingsPage == .mcp {
                mcp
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
        .onChange(of: mobile) { _ in confirm = "" }
        .onChange(of: appID) { _ in confirm = "" }
        .onChange(of: hub.links.count) { _ in
            if [.ics, .dav, .feishu].contains(model.settingsPage) { model.showSettings(.agenda) }
        }
        .onDisappear {
            confirm = ""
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
                }.buttonStyle(.plain).accessibilityLabel(["绿色","蓝色","橙色","粉色","紫色"][index])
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
        DisclosureGroup("接入步骤与权限") {
            VStack(alignment:.leading,spacing:7) {
                note("1. 创建企业自建应用并添加机器人。")
                note("2. 在权限管理中批量导入日历和手机号查询权限，按需发布并完成审批。")
                Button(copiedScopes ? "已复制权限 JSON" : "复制权限 JSON") {
                    NSPasteboard.general.clearContents()
                    copiedScopes = NSPasteboard.general.setString(#"{"scopes":{"tenant":["calendar:calendar","contact:user.id:readonly"]}}"#,forType:.string)
                }
                note("3. 连接成功后，在飞书日历里订阅「刻豆 · 日程」。")
            }.padding(.top,6)
        }.font(.callout)
        if let writer, writer.kind != .feishu { note("已有双向日历，请先断开后再连接飞书。") }
        else if let writer {
            note("已连接「"+writer.label+"」。请返回「日程」编辑凭据、检查同步记录或修复共享。")
        } else {
            note("使用已开启机器人的企业自建应用，需要日历与通讯录权限。")
            TextField("App ID",text:$appID)
            SecureField("App Secret",text:$secret)
            RecipientField(number:$mobile)
            let account = appID.trimmingCharacters(in:.whitespacesAndNewlines)
            if confirm == "create", let number = FeishuClient.phone(mobile), !secret.isEmpty {
                note("将新建「刻豆 · 日程」，并向" + FeishuClient.recipient(number) + " 的飞书用户授予编辑权限。请核对接收人。")
                HStack {
                    Button("取消") { confirm = "" }
                    Button("确认创建并共享") {
                        confirm = ""
                        var link = CalendarLink(.feishu,name:"刻豆 · 日程",endpoint:"")
                        link.account = account
                        link.secret = secret
                        link.mobile = number
                        hub.connectFeishu(link)
                    }.buttonStyle(.borderedProminent)
                }
            } else {
                note("请填写自己的飞书手机号。下一步将核对日历的共享对象。")
                Button("核对共享对象…") { confirm = "create" }.buttonStyle(.borderedProminent)
                    .disabled(account.isEmpty || secret.isEmpty || FeishuClient.phone(mobile) == nil)
            }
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
                note("\(date.formatted(date:.abbreviated,time:.shortened)) · \(count) 项" +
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
                Text(status).font(.callout).foregroundStyle(hub.requiresAction(link) ? palette.orange : palette.subtle)
                    .fixedSize(horizontal: false, vertical: true)
            } else if hub.requiresAction(link), let failure = link.failures?.first {
                Text(failure.message).font(.caption).foregroundStyle(palette.orange)
            }
            if let review = hub.reviews[link.id] {
                note(review.text)
                if link.lastSuccess == nil { note("确认后会持续同步符合条件的本地日程，含 MCP 写入的记录。时区为 \(link.zone)。") }
                if !review.removals.isEmpty {
                    ForEach(review.removals,id:\.self) { row in Text(row).font(.caption).foregroundStyle(palette.orange) }
                }
                Button("确认并同步") { hub.sync(link.id,approval:review.proof) }.buttonStyle(.borderedProminent)
            }
            HStack(spacing:9) {
                if !link.paused && link.needsShare != true {
                    Button("同步") { hub.sync(link.id) }
                    if !link.items.isEmpty {
                        Button(hub.preview == link.id ? "收起" : "预览") {
                            hub.preview = hub.preview == link.id ? nil : link.id
                            limit = 30
                        }
                    }
                }
                if link.paused {
                    Button("继续") { var next = link; next.paused = false; hub.configure(next) }
                }
                if link.kind == .feishu && (link.needsShare == true || link.missingCalendar == true) {
                    Button("修复共享…") { confirm = "share-" + link.id }
                }
                Button("编辑") { confirm = ""; hub.message = ""; hub.editing = link.id }
                Spacer()
                Menu {
                    if !link.paused {
                        Button("暂停同步") { var next = link; next.paused = true; hub.configure(next) }
                    }
                    Menu("同步间隔 · \(link.interval) 分钟") {
                        ForEach(link.kind == .feishu ? [1,2,5,10,15,30,60,120] : [5,10,15,30,60,120], id: \.self) { minutes in
                            Button("每 \(minutes) 分钟") { var next = link; next.interval = minutes; hub.configure(next) }
                        }
                    }
                    if link.kind == .feishu && link.needsShare != true && link.missingCalendar != true {
                        Button("修复共享…") { confirm = "share-" + link.id }
                    }
                    Divider()
                    Button("断开连接…") { confirm = link.id }
                } label: {
                    Image(systemName: "ellipsis.circle")
                }.menuStyle(.borderlessButton).fixedSize().accessibilityLabel("更多日历操作").help("同步间隔、暂停与断开")
            }.buttonStyle(.link).font(.system(size:12))
            if let failures = link.failures,!failures.isEmpty {
                DisclosureGroup("最近错误 · \(failures.count)") {
                    VStack(alignment:.leading,spacing:6) {
                        ForEach(Array(failures.enumerated()),id:\.offset) { _,failure in
                            note(failure.date.formatted(date:.abbreviated,time:.standard) + "  " + failure.message)
                        }
                        Button("清除记录") { hub.clearHistory(link.id) }.buttonStyle(.link)
                    }.padding(.top,5)
                }.font(.caption)
            }
            if link.kind == .feishu && confirm == "share-" + link.id {
                note("将向" + FeishuClient.recipient(link.mobile) + " 的飞书用户授予此日历的编辑权限。")
                HStack {
                    Button("取消") { confirm = "" }
                    Button("确认共享") { confirm = ""; hub.connectFeishu(link) }
                        .disabled(FeishuClient.phone(link.mobile) == nil)
                }
            }
            if link.kind == .feishu && link.missingCalendar == true {
                if confirm == "replace-" + link.id {
                    note("将再次核对原日历。若仍找不到，会新建日历并向" + FeishuClient.recipient(link.mobile) + " 的用户授予编辑权。保留本机日程，上传前需另行确认。")
                    HStack {
                        Button("取消") { confirm = "" }
                        Button("确认新建并共享") {
                            confirm = ""
                            hub.recreateFeishu(link.id,replacing:link.endpoint)
                        }
                    }
                } else {
                    note("原日历无法访问，已暂停自动重试。请先核对权限或修复共享。")
                    Button("原日历已删除，重新连接…") { confirm = "replace-" + link.id }.buttonStyle(.link)
                }
            }
            if confirm == link.id {
                note("仅清除本机的连接、凭据与缓存，保留已写入的本地和云端日程。")
                HStack {
                    Button("取消") { confirm = "" }
                    Button("确认断开",role:.destructive) { hub.disconnect(link.id); confirm = "" }
                }
            }
            if hub.preview == link.id { eventPreview(link) }
        }.padding(12).background(palette.wash,in:RoundedRectangle(cornerRadius:12)).disabled(hub.busy)
    }

    private func eventPreview(_ link:CalendarLink) -> some View {
        let events = link.items.filter { !future || $0.end >= model.today }.sorted {
            ($0.start,$0.minute ?? -1) < ($1.start,$1.minute ?? -1)
        }
        return VStack(alignment:.leading,spacing:7) {
            Picker("预览范围",selection:$future) {
                Text("今天起").tag(true); Text("全部").tag(false)
            }.labelsHidden().pickerStyle(.segmented)
            if events.isEmpty { note("这个范围内没有只读日程。") }
            ForEach(Array(events.prefix(limit).enumerated()),id:\.offset) { _,event in
                Button {
                    model.select(max(future ? model.today : ICalendar.range(model.today).lowerBound,event.start))
                    model.showAgenda()
                } label: {
                    HStack {
                        Text(event.start.iso + (event.minute.map { " "+Day.clock($0) } ?? "")).monospacedDigit()
                        Text(event.title).lineLimit(1)
                        Spacer()
                        Image(systemName:"chevron.right")
                    }
                }.buttonStyle(.plain).font(.caption)
            }
            if events.count > limit { Button("显示更多") { limit += 30 } }
        }
    }

    @ViewBuilder private var mcp:some View {
        note("客户端通过标准输入输出访问本地日程。退出刻豆后仍可用，不读取订阅链接或密码。")
        Picker("访问方式",selection:$readOnly) {
            Text("只读 · 3 个工具").tag(true)
            Text("读写 · 6 个工具").tag(false)
        }.pickerStyle(.segmented).labelsHidden().onChange(of:readOnly) { _ in copied = false }
        note(readOnly ? "可列出、搜索和查询下一项日程。" : "还可新增、修改和删除。写入会参与已启用的双向同步，请只交给可信客户端。")
        if AgendaBridge.needsInstallWarning(Bundle.main.bundleURL) {
            Label("建议先把刻豆移到「应用程序」再复制，移动后原路径会失效。",systemImage:"folder.badge.questionmark")
                .font(.caption).foregroundStyle(palette.orange)
        }
        if !readOnly {
            Label("修改和删除可能同步到云端。请先用 dry_run 预览，再用 ref 确认目标。",systemImage:"exclamationmark.triangle")
                .font(.caption).foregroundStyle(palette.orange)
        }
        Text(AgendaBridge.config(readOnly:readOnly)).font(.system(size:11,design:.monospaced))
            .textSelection(.enabled).fixedSize(horizontal:false,vertical:true).frame(maxWidth:.infinity,alignment:.leading)
            .padding(10).background(palette.wash,in:RoundedRectangle(cornerRadius:10))
        Button(copied ? "已复制配置" : (readOnly ? "复制只读配置" : "复制读写配置")) {
            NSPasteboard.general.clearContents()
            copied = NSPasteboard.general.setString(AgendaBridge.config(readOnly:readOnly),forType:.string)
        }.buttonStyle(.borderedProminent)
        note("合并到客户端的 mcpServers 后重启客户端。移动应用后请重新复制。")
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
                    }.buttonStyle(.plain).accessibilityLabel(["绿色","蓝色","橙色","粉色","紫色"][index])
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
