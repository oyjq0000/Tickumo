import AppKit
import SwiftUI

@MainActor
final class CompanionController: NSObject, ObservableObject {
    let quota: QuotaStore
    let directory: URL
    private let resources: URL
    private let defaults: UserDefaults
    private weak var menu: MenuBar?
    private var petPanel: NSPanel?
    private var meterPanel: NSPanel?
    struct Placement: Codable, Equatable {
        let screen: String
        let offset: CGPoint
    }
    private(set) var placement: Placement?
    func restorePlacement(_ value:Placement?) {
        placement = value
        if let value { defaults.set(try? JSONEncoder().encode(value),forKey:"petPosition") }
        else { defaults.removeObject(forKey:"petPosition") }
        layout()
    }
    private var dragStart: (origin: CGPoint, mouse: CGPoint)?
    private var generation = 0
    private var loading: Task<CompanionArt, Error>?
    private var timer: Timer?
    private var careDay: Day?
    private var birthday = false
    private(set) var player: CompanionPlayer?
    @Published private(set) var artNote = "开启后自动加载内置形象和自定义资源。"
    @Published private(set) var expanded = false
    @Published private(set) var detail: String?
    @Published var options: PetOptions {
        didSet {
            guard options != oldValue else { return }
            defaults.set(try? JSONEncoder().encode(options), forKey: "pet")
            guard menu != nil else { return }
            if options.enabled != oldValue.enabled {
                if options.enabled { reload() } else { unload() }
            }
            if options.activity != oldValue.activity { player?.changeActivity(options.activity, now: Date()) }
            layout()
        }
    }

    init(defaults: UserDefaults, resources: URL, directory: URL, client: QuotaClient?) {
        self.defaults = defaults
        self.resources = resources
        self.directory = directory
        quota = QuotaStore(defaults: defaults, client: client ?? .local(resources))
        options = defaults.data(forKey: "pet").flatMap { try? JSONDecoder().decode(PetOptions.self, from: $0) } ?? PetOptions()
        placement = defaults.data(forKey: "petPosition").flatMap { try? JSONDecoder().decode(Placement.self, from: $0) }
        super.init()
    }

    var today: Day? { menu?.model.today }
    var preview: CGImage? {
        if let clip = player?.art.clips[.greeting] ?? player?.art.clips[.idle] {
            return clip.frames[min(4,clip.frames.count - 1)]
        }
        return CompanionArt.preview(resources: resources)
    }
    var visibleCount: Int { [petPanel, meterPanel].compactMap { $0 }.filter(\.isVisible).count }
    var petView: NSView? { petPanel?.contentView }
    var meterView: NSView? { meterPanel?.contentView }

    func start(menu: MenuBar) {
        self.menu = menu
        NotificationCenter.default.addObserver(self, selector: #selector(layout),
            name: NSApplication.didChangeScreenParametersNotification, object: nil)
        quota.changed = { [weak self] in
            guard let self else { return }
            if !self.quota.options.enabled { self.expanded = false; self.detail = nil }
            if !self.quota.rows.contains(where: { $0.id == self.detail }) { self.detail = nil }
            self.layout()
            self.sync()
        }
        quota.completed = { [weak self] success in
            guard let self, let player = self.player, !player.action.once && !player.dragging else { return }
            self.cue(success ? .success : .error)
        }
        quota.start(afterGreeting: options.enabled)
        if options.enabled { reload() }
        layout()
    }

    func openDirectory() {
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            if !NSWorkspace.shared.open(directory) { artNote = "无法在访达中打开资源目录" }
        } catch { artNote = "无法创建自定义资源目录" }
    }

    func reload() {
        guard options.enabled else { artNote = "开启伙伴后会自动加载资源"; return }
        loading?.cancel()
        generation += 1
        let version = generation
        quota.waitForGreeting()
        artNote = "正在加载形象…"
        let work = Task.detached(priority: .userInitiated) { [resources,directory] in
            try CompanionArt.load(resources: resources, custom: directory)
        }
        loading = work
        Task { [weak self] in
            let result = await work.result
            guard let self, self.generation == version else { return }
            self.loading = nil
            switch result {
            case .success(let art):
                self.player = CompanionPlayer(art: art, activity: self.options.activity, now: Date())
                self.artNote = art.status
                self.layout()
                self.sync()
            case .failure:
                self.artNote = "形象资源加载失败，请检查资源目录或重新安装"
                self.quota.greeted()
            }
        }
    }

    private func unload() {
        generation += 1
        loading?.cancel()
        loading = nil
        timer?.invalidate()
        timer = nil
        player = nil
        petPanel?.orderOut(nil)
        petPanel = nil
        artNote = "开启后自动加载内置形象和自定义资源。"
        quota.greeted()
    }

    func applyTheme() {
        petPanel?.appearance = menu?.popover.appearance
        meterPanel?.appearance = menu?.popover.appearance
        petView?.needsDisplay = true
    }

    private func sync() {
        guard player != nil else { return }
        player?.sync(working: quota.refreshing, warning: quota.allLow, now: Date())
        drawNext()
    }

    func cue(_ action: PetAction) {
        if player?.play(action, now: Date()) == true { drawNext() }
    }

    func approach() { player?.approach(Date()); drawNext() }
    func touch() { player?.touch(Date()); drawNext() }
    func click(head: Bool) { player?.click(head: head, now: Date()); drawNext() }
    @objc func calendar() { cue(.calendar); menu?.presentCalendar() }

    private func drawNext() {
        if let player, player.action != .greeting { quota.greeted() }
        timer?.invalidate()
        guard let player else { return }
        petView?.needsDisplay = true
        let timer = Timer(timeInterval: max(0.015, player.due.timeIntervalSinceNow), repeats: false) { [weak self] _ in
            MainActor.assumeIsolated { self?.advance() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    func agendaChanged() { careDay = nil }

    private func advance() {
        let now = Date()
        guard player != nil, let model = menu?.model else { return }
        if dragStart != nil && NSEvent.pressedMouseButtons & 1 == 0 { endMove(); return }
        player?.advance(now)
        player?.sync(working: quota.refreshing, warning: quota.allLow, now: now)
        if player?.atRest == true && !expanded {
            if careDay != model.today {
                careDay = model.today
                birthday = model.agenda.entries.contains {
                    $0.rule.annual && $0.title.contains("生日") && model.agendaCalendar.occurs($0, on: model.today)
                }
            }
            if birthday, defaults.string(forKey: "petBirthday") != model.today.iso,
               player?.play(.birthday, now: now) == true {
                defaults.set(model.today.iso, forKey: "petBirthday")
            } else if let night = CompanionPlayer.nightKey(now), defaults.string(forKey: "petNight") != night,
                      player?.play(.night, now: now) == true {
                defaults.set(night, forKey: "petNight")
            }
        }
        player?.ambient(now: now, expanded: expanded)
        drawNext()
    }

    func toggleDetails(_ id: String? = nil) {
        touch()
        if let id { detail = detail == id ? nil : id }
        else { expanded.toggle(); detail = nil }
        layout()
    }

    private func panel(_ title: String, view: NSView) -> NSPanel {
        let panel = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel],
                            backing: .buffered, defer: false)
        panel.title = title
        panel.isReleasedWhenClosed = false
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        panel.animationBehavior = .none
        panel.contentView = view
        return panel
    }

    private var petSize: CGSize {
        guard player != nil && options.enabled else { return .zero }
        let w = (CGFloat(min(160, max(65, options.scale))) * 1.28).rounded()
        return CGSize(width: w, height: (w * 1.5).rounded() + 30)
    }

    private var meterSize: CGSize {
        guard quota.options.enabled else { return .zero }
        if !expanded { return CGSize(width: 212, height: 50 + max(1, quota.rows.count) * 37) }
        let count = max(0, (quota.rows.first { $0.id == detail }?.items.count ?? 0) - 1)
        let rows = max(1, quota.rows.count)
        return CGSize(width: 312, height: min(480, 90 + rows * 78 + count * 44))
    }

    private var size: CGSize {
        CGSize(width: petSize.width + meterSize.width, height: max(petSize.height, meterSize.height))
    }

    private func place(_ origin: CGPoint) {
        let pet = petSize, meter = meterSize
        petPanel?.setFrame(CGRect(origin: origin, size: pet), display: true)
        let y = origin.y + max(0, floor((pet.height - 30 - meter.height) / 2))
        meterPanel?.setFrame(CGRect(x: origin.x + pet.width, y: y, width: meter.width, height: meter.height), display: true)
    }

    @objc func layout() {
        guard let menu, let primary = NSScreen.screens.first else { return }
        if player != nil && petPanel == nil {
            petPanel = panel("刻豆 · 桌面伙伴", view: PetCanvas(controller: self))
        }
        if quota.options.enabled, meterPanel == nil {
            let host = MeterHost(rootView: QuotaWidget(model: menu.model, companion: self, store: quota))
            host.sizingOptions = []
            meterPanel = panel("刻豆 · 订阅额度", view: host)
        } else if !quota.options.enabled {
            meterPanel?.orderOut(nil)
            meterPanel = nil
        }
        guard petPanel != nil || meterPanel != nil else { return }
        let screen = NSScreen.screens.first { $0.displayKey == placement?.screen } ?? primary
        let area = screen.visibleFrame
        // Anchor the pair at the feet, so a taller quota detail doesn't lift the character.
        let offset = placement?.offset ?? CGPoint(x: 24, y: 24)
        let rect = CGRect(origin: CGPoint(x: area.minX + offset.x, y: area.minY + offset.y), size: size)
        place(CardPlacement.fit(rect, in: area).origin)
        applyTheme()
        for window in [petPanel, meterPanel].compactMap({ $0 }) {
            window.level = options.onTop ? .floating : NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)
            if !window.isVisible { window.orderFrontRegardless() }
        }
    }

    func resetPosition() {
        placement = nil
        defaults.removeObject(forKey: "petPosition")
        layout()
    }

    func beginMove(_ point: CGPoint) {
        guard let origin = (petPanel ?? meterPanel)?.frame.origin else { return }
        dragStart = (origin, point)
        player?.drag(true, now: Date())
        drawNext()
    }
    func move(_ point: CGPoint) {
        guard let start = dragStart else { return }
        place(CGPoint(x: start.origin.x + point.x - start.mouse.x, y: start.origin.y + point.y - start.mouse.y))
    }
    func endMove() {
        guard dragStart != nil else { return }
        dragStart = nil
        player?.drag(false, now: Date())
        drawNext()
        guard let window = petPanel ?? meterPanel, let screen = window.screen ?? NSScreen.main else { return }
        let area = screen.visibleFrame
        let origin = CardPlacement.fit(CGRect(origin: window.frame.origin, size: size), in: area).origin
        placement = Placement(screen: screen.displayKey, offset: CGPoint(x: origin.x - area.minX, y: origin.y - area.minY))
        defaults.set(try? JSONEncoder().encode(placement), forKey: "petPosition")
        layout()
    }

    @objc func settings() { menu?.desktopAction(.settings, settings: .companion) }
    @objc func quotaSettings() { menu?.desktopAction(.settings, settings: .quota) }
    @objc private func refresh() { quota.refresh() }
    @objc private func closePet() { options.enabled = false }
    @objc private func closeQuota() { quota.options.enabled = false }
    @objc private func toggleTop() { options.onTop.toggle() }
    func contextMenu() -> NSMenu {
        let list = NSMenu()
        func add(_ title: String, _ action: Selector) -> NSMenuItem {
            let item = list.addItem(withTitle: title, action: action, keyEquivalent: "")
            item.target = self
            return item
        }
        _ = add("打开月历", #selector(calendar))
        if quota.options.enabled { _ = add("刷新订阅额度", #selector(refresh)) }
        add("保持置顶", #selector(toggleTop)).state = options.onTop ? .on : .off
        list.addItem(.separator())
        _ = add("桌面伙伴设置…", #selector(settings))
        _ = add("订阅额度设置…", #selector(quotaSettings))
        list.addItem(.separator())
        if options.enabled { _ = add("关闭桌面伙伴", #selector(closePet)) }
        if quota.options.enabled { _ = add("关闭订阅额度", #selector(closeQuota)) }
        return list
    }
}
