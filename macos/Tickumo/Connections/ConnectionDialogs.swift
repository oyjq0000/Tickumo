import SwiftUI

enum ConnectionAlert {
    case create(String)
    case share(String, String, String)
    case replace(String, String, String)
    case disconnect(String, String)

    var title: String {
        switch self {
        case .create: return "创建并共享飞书日历？"
        case .share: return "授予日历编辑权限？"
        case .replace: return "重新创建飞书日历？"
        case .disconnect: return "断开日历连接？"
        }
    }

    var button: String {
        switch self {
        case .create: return "创建并共享"
        case .share: return "确认共享"
        case .replace: return "重新创建并共享"
        case .disconnect: return "断开连接"
        }
    }

    var destructive: Bool {
        if case .disconnect = self { return true }
        return false
    }

    var message: String {
        switch self {
        case let .create(number):
            return "将新建「刻豆 · 日程」，并向 \(FeishuClient.recipient(number)) 的飞书用户授予编辑权限。请核对接收人。"
        case let .share(_, number, _):
            return "将向 \(FeishuClient.recipient(number)) 的飞书用户授予此日历的编辑权限。请核对接收人。"
        case let .replace(_, number, _):
            return "将再次核对原日历。若仍找不到，会新建日历并向 \(FeishuClient.recipient(number)) 的用户授予编辑权。保留本机日程，上传前需另行确认。"
        case let .disconnect(_, name):
            return "仅清除「\(name)」在本机的连接、凭据和缓存。已写入的本地和云端日程会保留。"
        }
    }
}

struct FeishuHelp: View {
    let close: () -> Void
    @State private var copied: Bool?
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        let palette = Palette(dark: scheme == .dark)
        VStack(alignment: .leading, spacing: 16) {
            Text("接入步骤与权限").font(.title3.bold())
            SettingsGroup(name: "1   创建应用", palette: palette) {
                Text("创建企业自建应用，添加机器人。将 App ID 和 App Secret 填入刻豆的飞书设置。")
                    .fixedSize(horizontal: false, vertical: true)
                Link("打开飞书开发者后台 ↗", destination: URL(string: "https://open.feishu.cn/app")!)
            }
            SettingsGroup(name: "2   开通权限", palette: palette) {
                Text("在权限管理中批量导入日历和手机号查询权限，按需发布并完成审批。")
                    .fixedSize(horizontal: false, vertical: true)
                HStack {
                    Button("复制权限 JSON") {
                        copied = ConnectionSettings.copyPrompt(#"{"scopes":{"tenant":["calendar:calendar","contact:user.id:readonly"]}}"#, to: .general)
                    }
                    if let copied { Text(copied ? "已复制" : "复制失败").font(.caption) }
                }
            }
            SettingsGroup(name: "3   订阅日历", palette: palette) {
                Text("在刻豆核对手机号并确认共享。连接成功后，在飞书日历订阅「刻豆 · 日程」。")
                    .fixedSize(horizontal: false, vertical: true)
                Link("打开飞书日历 ↗", destination: URL(string: "https://www.feishu.cn/calendar")!)
            }
            HStack { Spacer(); Button("完成", action: close).keyboardShortcut(.cancelAction) }
        }
        .padding(22).frame(width: 410)
        .background(palette.paper).foregroundStyle(palette.ink).tint(palette.violet)
    }
}

struct CalendarPreview: View {
    @ObservedObject var model: ClockModel
    @ObservedObject var hub: CalendarHub
    let id: String
    let close: () -> Void
    let select: (Day) -> Void
    @State private var future = true
    @State private var query = ""
    @Environment(\.colorScheme) private var scheme

    static func rows(_ items: [FeedEvent], today: Day, future: Bool, query: String) -> [FeedEvent] {
        let filter = query.trimmingCharacters(in: .whitespacesAndNewlines)
        return items.filter {
            (!future || $0.end >= today) && (filter.isEmpty || $0.title.localizedCaseInsensitiveContains(filter))
        }.sorted { ($0.start, $0.minute ?? -1) < ($1.start, $1.minute ?? -1) }
    }

    var body: some View {
        let palette = Palette(dark: scheme == .dark)
        let link = hub.locked ? nil : hub.links.first { $0.id == id }
        let events = Self.rows(link?.items ?? [], today: model.today, future: future, query: query)
        VStack(spacing: 14) {
            HStack {
                Text(link?.label ?? "日历不可用").font(.headline).lineLimit(1)
                Spacer()
                Text("\(events.count) 项").foregroundStyle(palette.subtle)
                Picker("预览范围", selection: $future) {
                    Text("今天起").tag(true)
                    Text("全部").tag(false)
                }.labelsHidden().pickerStyle(.segmented).frame(width: 145)
            }
            TextField("搜索日程标题", text: $query).textFieldStyle(.roundedBorder)
            if events.isEmpty {
                Spacer()
                Image(systemName: "calendar").font(.largeTitle).foregroundStyle(palette.violet)
                Text(link == nil ? "连接已断开或暂时不可用" : "没有符合条件的日程").foregroundStyle(palette.subtle)
                Spacer()
            } else {
                ScrollView {
                    LazyVStack(spacing: 0) {
                        ForEach(events.indices, id: \.self) { index in
                            let event = events[index]
                            Button {
                                let first = future ? model.today : ICalendar.range(model.today).lowerBound
                                select(max(first, event.start))
                            } label: {
                                HStack(spacing: 12) {
                                    Text(event.start.iso).monospacedDigit().foregroundStyle(palette.subtle)
                                    Text(event.minute.map(Day.clock) ?? "全天").monospacedDigit()
                                        .foregroundStyle(palette.violet).frame(width: 52)
                                    Text(event.title).lineLimit(2).multilineTextAlignment(.leading)
                                    Spacer()
                                    Image(systemName: "chevron.right").font(.caption).foregroundStyle(palette.subtle)
                                }.padding(.vertical, 10).contentShape(Rectangle())
                            }.quietButton().disabled(model.composing || model.screen == .backup)
                            Divider()
                        }
                    }.padding(.trailing, 6)
                }.id(query).id(future)
            }
            HStack {
                Text(model.composing || model.screen == .backup ? "请先完成当前编辑或备份。" : "只读预览，点一项查看当日日程。")
                    .font(.caption).foregroundStyle(palette.subtle)
                Spacer()
                Button("完成", action: close).keyboardShortcut(.cancelAction)
            }
        }.padding(20).frame(width: 510, height: 530)
            .background(palette.paper).foregroundStyle(palette.ink).tint(palette.violet)
    }
}

enum ConnectionSheet: Identifiable {
    case errors(String)
    case review(String, SyncReview)
    case prompt(String, Bool)
    var id: String {
        switch self {
        case .errors(let id): return "errors-" + id
        case .review(let id, _): return "review-" + id
        case .prompt: return "prompt"
        }
    }
}

struct ConnectionDetails: View {
    @ObservedObject var hub: CalendarHub
    let dialog: ConnectionSheet
    let palette: Palette
    @State private var copied: Bool?

    @ViewBuilder var body: some View {
        switch dialog {
        case let .prompt(prompt, readOnly):
            SettingsSheet(title: "预览提示词 · " + (readOnly ? "只读" : "读写"), icon: "terminal") {
                ScrollView {
                    Text(prompt).font(.callout).textSelection(.enabled).lineSpacing(4)
                        .frame(maxWidth: .infinity, alignment: .leading).padding(12)
                }.frame(height: 295).background(palette.wash, in: RoundedRectangle(cornerRadius: 10))
                HStack {
                    Button("复制提示词") { copied = ConnectionSettings.copyPrompt(prompt, to: .general) }
                    if let copied { Text(copied ? "已复制" : "复制失败，请选中文字手动复制").font(.callout) }
                }
            }
        case let .errors(id):
            let link = hub.links.first { $0.id == id }
            let failures = link?.failures ?? []
            SettingsSheet(title: "最近错误", icon: "exclamationmark.triangle") {
                Text(link?.label ?? "连接已断开").lineLimit(1)
                ScrollView {
                    VStack(alignment: .leading, spacing: 12) {
                        if failures.isEmpty { Text("暂无错误记录").foregroundStyle(palette.subtle) }
                        ForEach(failures.indices, id: \.self) { index in
                            let failure = failures[index]
                            Text(failure.date.formatted(date: .abbreviated, time: .standard))
                                .font(.caption).foregroundStyle(palette.subtle)
                            Text(failure.message).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                            Divider()
                        }
                    }.frame(maxWidth: .infinity, alignment: .leading)
                }.frame(height: 235)
                Button("清除记录") { hub.clearHistory(id) }.disabled(hub.busy || hub.locked || failures.isEmpty)
            }
        case let .review(id, review):
            let link = hub.links.first { $0.id == id }
            let valid = link != nil && !hub.locked && hub.reviews[id] == review
            SettingsSheet(title: "同步变更预览", icon: "arrow.triangle.2.circlepath", done: "确认并同步",
                          disabled: !valid || hub.busy, commit: {
                guard !hub.busy, !hub.locked, hub.reviews[id] == review else { return }
                hub.sync(id, approval: review.proof)
            }) {
                Text(link?.label ?? "连接已断开").font(.headline).lineLimit(1)
                if !valid {
                    Text("同步范围已变化，请取消并重新查看预览。").foregroundStyle(palette.orange)
                } else {
                    Text(review.text).lineSpacing(4).fixedSize(horizontal: false, vertical: true)
                    if let link, link.lastSuccess == nil {
                        Text("确认后将持续同步符合条件的本地日程，含 MCP 写入的记录。时区为 \(link.zone)。")
                            .font(.callout).foregroundStyle(palette.subtle).fixedSize(horizontal: false, vertical: true)
                    }
                    if !review.removals.isEmpty {
                        Text("将移除 \(review.removals.count) 项").font(.headline).foregroundStyle(palette.orange)
                        ScrollView {
                            LazyVStack(alignment: .leading, spacing: 8) {
                                ForEach(review.removals.indices, id: \.self) { index in
                                    Text(review.removals[index]).font(.callout).textSelection(.enabled)
                                }
                            }.frame(maxWidth: .infinity, alignment: .leading).padding(12)
                        }.frame(height: 192).background(palette.wash, in: RoundedRectangle(cornerRadius: 10))
                    }
                }
            }
        }
    }
}
