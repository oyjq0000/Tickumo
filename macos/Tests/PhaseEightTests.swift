import AppKit
import SwiftUI
import CryptoKit

extension CalendarTests {
    static func feedItem(_ version:String = "0.10.0",draft:Bool = false,preview:Bool = false,
                         digest:String? = String(repeating:"a",count:64),size:Int = 18500000) -> JSONObject {
        let tag = "macos-v"+version
        let name = "tickumo-"+tag+".dmg"
        let file = MacRelease.repository + "/releases/download/"+tag+"/"+name
        let assets: [JSONObject] = ["",".sha256",".sig"].map { suffix in
            var row: JSONObject = ["name":name+suffix,"browser_download_url":file+suffix,
                                   "size":suffix.isEmpty ? size : 98,"state":"uploaded"]
            if let digest { row["digest"] = "sha256:"+digest }
            return row
        }
        return ["tag_name":tag,"draft":draft,"prerelease":preview,"html_url":MacRelease.repository+"/releases/tag/"+tag,
                "body":"## 示例更新\n- 优化月历翻页体验\n- 改进日程提醒和假日显示\n- 修复跨时区日期切换问题","assets":assets]
    }

    static func testFeed(_ rows:[JSONObject]) throws -> Data {
        try JSONSerialization.data(withJSONObject:rows)
    }
    static func testUpdateModel(_ prefs:UserDefaults,bytes:Data) -> AppUpdates {
        AppUpdates(defaults:prefs,current:"0.9.0",source:UpdateSource(fetch:{ url,_ in
            precondition(url == MacRelease.feed)
            return bytes
        }))
    }

    static func updateTests(_ temp:URL, resources:URL) throws {
        let name = "TickumoUpdates." + UUID().uuidString
        let prefs = UserDefaults(suiteName:name)!
        defer { prefs.removePersistentDomain(forName:name) }
        let folder = temp.appendingPathComponent("first-run")
        func welcome(_ login:Bool = false, _ update:Bool = false) -> Bool {
            WelcomePolicy.begin(defaults:prefs,directory:folder,login:login,afterUpdate:update)
        }
        let fresh = try ClockModel(resources:resources,defaults:prefs,cache:folder.appendingPathComponent("holidays"),
                                   agendaURL:folder.appendingPathComponent("agenda.txt"))
        check(fresh.beginWelcome(directory:folder,login:false,afterUpdate:false) && !welcome(),
              "first launch only once including window close")
        check(!fresh.updates.prefs.automatic && !fresh.automaticHolidays,"fresh install waits for consent")
        fresh.checkHolidayUpdates()
        fresh.updates.tick()
        check(!fresh.updates.busy && !fresh.refreshing && prefs.object(forKey:"holidayAttempt") == nil,
              "skipping introduction sends no background requests")
        let reopened = try ClockModel(resources:resources,defaults:prefs,cache:folder.appendingPathComponent("holidays"))
        check(!reopened.automaticHolidays && !reopened.updates.prefs.automatic,"both choices persist")
        prefs.removeObject(forKey:AppUpdates.key)
        prefs.removeObject(forKey:WelcomePolicy.seenKey)
        let upgrade = try ClockModel(resources:resources,defaults:prefs,cache:folder.appendingPathComponent("holidays"))
        check(!upgrade.beginWelcome(directory:folder,login:false,afterUpdate:false) &&
              !upgrade.automaticHolidays && upgrade.updates.prefs.automatic,"keep existing independent choices")
        prefs.removeObject(forKey:"autoHolidays")
        prefs.removeObject(forKey:WelcomePolicy.seenKey)
        check(!welcome(true) && !welcome(),"no welcome on login")
        prefs.removeObject(forKey:WelcomePolicy.seenKey)
        check(!welcome(false,true),"no welcome on update")
        prefs.removeObject(forKey:WelcomePolicy.seenKey)
        prefs.set(true,forKey:"desktop")
        check(!welcome(),"existing settings stay quiet")
        prefs.removeObject(forKey:"desktop")
        prefs.removeObject(forKey:WelcomePolicy.seenKey)
        try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:false)
        check(!welcome(),"existing data stays quiet")
        fresh.screen = .editor
        check(fresh.updateBlocked,"draft prevents restarting")
        fresh.screen = .backup
        check(fresh.updateBlocked,"backup prevents restarting")
        fresh.screen = .calendar
        let current = MacVersion("0.9.0")!
        check(MacVersion("0.10.0")! > current && MacVersion("1.0.0")! > MacVersion("0.99.9")!, "numeric version order")
        for value in ["1","1.2","1.2.3-beta","0.01.0","0.-1.0","0.0.0\n","0.9.0/../../","1.0.10000"] {
            check(MacVersion(value) == nil,"reject malformed version")
        }
        var windows = feedItem("8.1.2")
        windows["tag_name"] = "v8.1.2"
        var foreign = feedItem("9.9.9")
        foreign["html_url"] = "https://example.com"
        let ignored = [windows,foreign,feedItem("10.0.0",draft:true),feedItem("11.0.0",preview:true),
                       feedItem("12.0.0-preview")] // Even a mislabelled preview must never be installed.
        let empty = try MacRelease.latest(testFeed(ignored))
        check(empty == nil,"ignore Windows, foreign, draft and prerelease")
        let bytes = try testFeed(ignored + [feedItem("0.9.7"),feedItem(),feedItem("0.9.1")])
        let match = try MacRelease.latest(bytes)!
        check(match.version == MacVersion("0.10.0") && match.digest != nil,"choose newest validated Mac candidate")
        check(match.notes.contains("•") && !match.notes.contains("##"),"plain notes")
        check(!MacRelease.plainNotes("A\u{202e}B\0").contains("\u{202e}"),"strip controls")
        var wrong = feedItem()
        var assets = wrong["assets"] as! [JSONObject]
        assets[0]["browser_download_url"] = "https://example.com/pkg.dmg"
        wrong["assets"] = assets
        var unsigned = feedItem()
        unsigned["assets"] = Array((unsigned["assets"] as! [JSONObject]).dropLast())
        var duplicate = feedItem()
        duplicate["assets"] = assets + assets
        for row in [wrong,unsigned,duplicate,feedItem(digest:nil),feedItem(digest:"invalid"),feedItem(size:MacRelease.maximumSize+1)] {
            let result = try MacRelease.latest(testFeed([row]))
            check(result != nil && result?.digest == nil,"manual mode when verification unavailable")
        }
        for url in ["https://github.com.example.org","https://user@objects.githubusercontent.com/",
                    "http://release-assets.githubusercontent.com/a","https://objects.githubusercontent.com:80/"] {
            check(!UpdateTransfer.allowedRedirect(URL(string:url)!),"untrusted redirect")
        }
        check(UpdateTransfer.allowedRedirect(URL(string:"https://release-assets.githubusercontent.com/a?token=temporary")!), "asset CDN")
        let package = Data("test package".utf8)
        let key = Curve25519.Signing.PrivateKey()
        let signature = try key.signature(for:package)
        let digest = BackupArchive.digest(package)
        let release = try MacRelease.latest(testFeed([feedItem(digest:digest,size:package.count)]))!
        let checksum = Data((digest + "  " + release.fileName + "\n").utf8)
        let signed = try release.validateSidecars(checksum,signature.base64EncodedData())
        try release.verify(package,signature:signed,publicKey:key.publicKey.rawRepresentation)
        let bad = try? release.validateSidecars(Data((digest+"  changed.dmg").utf8),signature.base64EncodedData())
        check(bad == nil,"checksum must name exact artifact")
        let mismatch: Void? = try? release.verify(package,signature:signed,publicKey:Curve25519.Signing.PrivateKey().publicKey.rawRepresentation)
        let modified: Void? = try? release.verify(Data("test Package".utf8),signature:signed,publicKey:key.publicKey.rawRepresentation)
        check(mismatch == nil && modified == nil,"reject different signer and modified payload")
        let source = UpdateSource(fetch:{ url, limit in
            let files = ["sha256":checksum,"sig":signature.base64EncodedData(),"dmg":package]
            guard url.deletingLastPathComponent() == release.package.deletingLastPathComponent(),
                  let data = files[url.pathExtension], data.count <= limit else { throw URLError(.badURL) }
            return data
        })
        let transfer = Task { try await source.package(for:release,publicKey:key.publicKey.rawRepresentation) }
        var received: Data?
        Task { received = try? await transfer.value }
        until("verified download") { received != nil }
        check(received == package,"verify exact package from signed sidecars")

        let now = Date(timeIntervalSince1970:1_800_000_000)
        let next = now.addingTimeInterval(86400)
        let pending = testUpdateModel(prefs,bytes:bytes)
        pending.tick(now:now)
        pending.automatic(false)
        until("cancel background check") { !pending.busy }
        check(!pending.checked && !pending.badge && pending.message.isEmpty,"disable discards automatic response")
        prefs.removeObject(forKey:AppUpdates.key)
        let model = testUpdateModel(prefs,bytes:bytes)
        check(model.prefs.automatic && model.prefs.due(now),"initial check")
        model.tick(now:now)
        model.tick(now:next)
        until("coalesced check") { !model.busy }
        check(model.badge && model.newer == match && model.checked && model.prefs.checkedAt == now,"new badge")
        check(!model.prefs.due(next.addingTimeInterval(-1)) && model.prefs.due(next) &&
              model.prefs.due(now.addingTimeInterval(-1)),"24 hour interval and backwards clock correction")
        model.install { true }
        check(!model.busy && model.message.contains("草稿"),"no downloads while editing")
        model.deferVersion(skip:false,now:now)
        check(!model.badge && !model.prefs.shouldNotify(current:current,now:next.addingTimeInterval(-1)) &&
              model.prefs.shouldNotify(current:current,now:next),"remind tomorrow")
        model.deferVersion(skip:true,now:now)
        model.check(now:next)
        until("manual check after skip") { !model.busy }
        check(model.newer == match && !model.badge,"manual install still offered for skipped version")
        model.automatic(false)
        let newer = testUpdateModel(prefs,bytes:try testFeed([feedItem("1.0.0")]))
        newer.tick(now:.distantFuture)
        check(!newer.busy && !newer.badge && newer.prefs == model.prefs,"skip and disable persist")
        newer.check(now:next)
        until("manual check when disabled") { !newer.busy }
        check(newer.badge && newer.prefs.known == "1.0.0","newer release still eligible")
        check(!newer.diagnostics.contains("/") && !newer.diagnostics.contains("示例更新"),"bounded diagnostic fields")
        let equal = testUpdateModel(prefs,bytes:try testFeed([feedItem("0.9.0")]))
        equal.check()
        until("current version") { !equal.busy }
        check(equal.checked && equal.newer == nil && equal.release != nil && !equal.badge,"already current")
        let emptyFeed = testUpdateModel(prefs,bytes:try testFeed(ignored))
        emptyFeed.check()
        until("no public Mac release") { !emptyFeed.busy }
        check(emptyFeed.checked && emptyFeed.release == nil && !emptyFeed.badge,"explicit empty Mac feed")
        let failure = testUpdateModel(prefs,bytes:Data("bad feed".utf8))
        failure.check()
        until("invalid response") { !failure.busy }
        check(!failure.checked && !failure.message.isEmpty && failure.newer == nil,"failure never claims latest")
        if ProcessInfo.processInfo.environment["TICKUMO_LIVE_RELEASE_FEED"] == "1" {
            let live = AppUpdates(defaults:prefs)
            live.check()
            until("live GitHub release",timeout:45) { !live.busy }
            check(live.checked,"public Mac release feed: "+live.message)
            print("Live Mac release:",live.prefs.known ?? "none")
        }
    }

    static func releaseImages(menu:MenuBar,directory:URL) throws {
        let model = menu.model
        model.updates.automatic(false)
        model.automaticHolidays = false
        menu.startUpdates(welcome:true,restored:false)
        model.showWelcome?()
        menu.presentWelcome()
        RunLoop.main.run(until:Date().addingTimeInterval(0.2))
        let windows = NSApp.windows.filter { $0.title == "欢迎使用刻豆" && $0.isVisible }
        check(windows.count == 1,"welcome menu and settings share a single native window")
        windows.first?.performClose(nil)
        check(!model.updates.busy && windows.first?.isVisible == false,"close introduction with automatic updates disabled")

        let name = "TickumoImages." + UUID().uuidString
        let prefs = UserDefaults(suiteName:name)!
        defer { prefs.removePersistentDomain(forName:name) }
        func capture<V: View>(_ title:String,_ content:V,_ size:NSSize,dark:Bool = false) throws {
            let controller = NSHostingController(rootView:content)
            let window = NSWindow(contentRect:NSRect(origin:.zero,size:size),styleMask:.borderless,backing:.buffered,defer:false)
            window.appearance = NSAppearance(named:dark ? .darkAqua : .aqua)
            window.contentViewController = controller
            window.setContentSize(size)
            RunLoop.main.run(until:Date().addingTimeInterval(0.18))
            let view = controller.view
            view.layoutSubtreeIfNeeded()
            check(view.bounds.size == size,"window size \(title)")
            let image = view.bitmapImageRepForCachingDisplay(in:view.bounds)!
            view.cacheDisplay(in:view.bounds,to:image)
            try image.representation(using:.png,properties:[:])!.write(to:directory.appendingPathComponent(title+".png"))
        }
        let demo = testUpdateModel(prefs,bytes:try testFeed([feedItem()]))
        demo.automatic(false)
        let intro = WelcomeView(model:model,updates:demo) { _ in }
        try capture("welcome",intro,WelcomeView.size)
        try capture("welcome-dark",intro,WelcomeView.size,dark:true)
        demo.check()
        until("update sample") { !demo.busy }
        try capture("updates",SoftwareUpdateView(updates:demo,close:{},install:{}),SoftwareUpdateView.size)
        let empty = testUpdateModel(prefs,bytes:try testFeed([]))
        empty.check()
        until("empty sample") { !empty.busy }
        try capture("updates-empty",SoftwareUpdateView(updates:empty,close:{},install:{}),SoftwareUpdateView.size,dark:true)
    }
}
