import Foundation
import CoreGraphics

enum PetActivity: String, Codable, CaseIterable {
    case quiet = "安静", normal = "标准", lively = "活泼"
    var first: Double { self == .quiet ? 40 : self == .normal ? 15 : 10 }
    var interval: Double { self == .quiet ? 120 : self == .normal ? 45 : 30 }
}

struct PetOptions: Codable, Equatable {
    var enabled = false
    var activity = PetActivity.normal
    var scale = 100
    var onTop = true
}

/// One timeline, driven by the next frame deadline. Model tests drive it with a fixed clock.
struct CompanionPlayer {
    let art: CompanionArt
    private(set) var action = PetAction.idle
    private(set) var due = Date.distantPast
    private(set) var dragging = false
    private var step = 0
    private var working = false
    private var warning = false
    private var sleeping = false
    private var pending: PetAction?
    private var bodyIndex = 0
    private var idleIndex = 0
    private var lastTouch: Date
    private var nextIdle: Date
    private var nextPeek = Date.distantPast
    private var activity: PetActivity
    private var clip: PetClip { art.clips[action]! }
    var index: Int { clip.order[step] }
    var frame: CGImage { clip.frames[index] }
    var overlayDate: Bool { action == .calendar && !clip.custom && (7...9).contains(index) }
    var atRest: Bool { !dragging && !action.once && !working && !warning }

    init(art: CompanionArt, activity: PetActivity, now: Date) {
        self.art = art
        self.activity = activity
        lastTouch = now
        nextIdle = now.addingTimeInterval(activity.first)
        set(.greeting, now)
    }

    mutating func changeActivity(_ value: PetActivity, now: Date) {
        activity = value
        nextIdle = now.addingTimeInterval(value.first)
        nextPeek = now
    }

    private mutating func set(_ intended: PetAction, _ now: Date) {
        let next = art.clips[intended] == nil ? .idle : intended
        let blink = action != .idle && next == .idle
        action = next
        step = blink && !clip.custom && clip.frames.count == 6 ? 2 : 0
        due = now.addingTimeInterval(clip.times[index])
    }

    private var resting: PetAction {
        if dragging { return .drag }
        if working { return .working }
        if warning { return .warning }
        if sleeping { return .sleep }
        return .idle
    }

    @discardableResult
    mutating func play(_ event: PetAction, now: Date) -> Bool {
        guard event.once, art.clips[event] != nil else { return false }
        if dragging { pending = event; return true }
        if action == .reminder && event != .reminder { return false }
        set(event, now)
        return true
    }

    mutating func sync(working: Bool, warning: Bool, now: Date) {
        self.working = working
        self.warning = warning
        guard !action.once, !dragging else { return }
        let next = art.clips[resting] == nil ? .idle : resting
        if action != next { set(next, now) }
    }

    mutating func drag(_ value: Bool, now: Date) {
        guard value != dragging else { return }
        touch(now)
        dragging = value
        if !dragging, let event = pending {
            pending = nil
            set(event, now)
        } else { set(resting, now) }
    }

    mutating func touch(_ now: Date) {
        lastTouch = now
        sleeping = false
        if action == .sleep { set(resting, now) }
    }

    mutating func click(head: Bool, now: Date) {
        touch(now)
        guard action != .reminder else { return }
        if head && play(.pet, now: now) { return }
        let body: [PetAction] = [.happy,.shy,.love,.cheer,.stretch,.comfort,.water,.orange]
        for _ in body {
            let candidate = body[bodyIndex]
            bodyIndex = (bodyIndex + 1) % body.count
            if play(candidate, now: now) { return }
        }
    }

    mutating func approach(_ now: Date) {
        touch(now)
        if action == .idle && now >= nextPeek && play(.peek, now: now) {
            nextPeek = now.addingTimeInterval(activity.interval)
        }
    }

    static func nightKey(_ now: Date, zone: TimeZone = .current) -> String? {
        let hour = Day.minute(now, in: zone) / 60
        guard hour >= 23 || hour < 2 else { return nil }
        return Day(now, zone: zone).adding(days: hour < 2 ? -1 : 0).iso
    }

    mutating func ambient(now: Date, expanded: Bool, zone: TimeZone = .current) {
        sleeping = !expanded && !dragging && Day.minute(now, in: zone) < 360 && now.timeIntervalSince(lastTouch) >= 600
        sync(working: working, warning: warning, now: now)
        guard !expanded, atRest, !sleeping, action == .idle, now >= nextIdle else { return }
        let actions: [PetAction] = [.sit,.lean,.hair]
        for _ in actions {
            let candidate = actions[idleIndex]
            idleIndex = (idleIndex + 1) % actions.count
            if play(candidate, now: now) { break }
        }
        nextIdle = now.addingTimeInterval(activity.interval)
    }

    mutating func advance(_ now: Date) {
        guard now >= due else { return }
        if action.once && step == clip.order.count - 1 { set(resting, now); return }
        step = (step + 1) % clip.order.count
        var duration = clip.times[index]
        if action == .warning && step == clip.order.count - 1 { duration = max(duration, 4) }
        due = due.addingTimeInterval(duration)
        if now.timeIntervalSince(due) > 1 { due = now.addingTimeInterval(duration) }
    }
}
