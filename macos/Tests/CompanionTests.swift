import AppKit

extension CalendarTests {
    static func companionTests(resources: URL, temp: URL, now: Date) throws {
        let custom = temp.appendingPathComponent("art")
        let art = try CompanionArt.load(resources: resources, custom: custom)
        check(art.clips.count == 26, "26 bundled scenes")
        check(art.clips.values.map(\.frames.count).reduce(0,+) == 210, "210 bundled frames")
        for action in PetAction.allCases {
            let clip = art.clips[action]!
            check(clip.order.allSatisfy { clip.frames.indices.contains($0) && clip.times[$0] > 0 }, "valid sequence \(action)")
            for image in clip.frames {
                check(image.width == 256 && image.height == 384, "decoded \(action) at correct dimensions")
            }
        }
        let zone = TimeZone(secondsFromGMT: 0)!
        let eve = Day(2027,2,5).instant(23*60, in: zone)!
        check(CompanionPlayer.nightKey(eve, zone: zone) == "2027-02-05", "late reminder")
        check(CompanionPlayer.nightKey(eve.addingTimeInterval(7200), zone: zone) == "2027-02-05", "no duplicate after midnight")
        check(CompanionPlayer.nightKey(eve.addingTimeInterval(10800), zone: zone) == nil, "night end")
        var p = CompanionPlayer(art: art, activity: .normal, now: now)
        func finish() {
            for _ in 0..<128 where p.action.once { p.advance(p.due) }
        }
        check(p.action == .greeting, "greeting")
        p.sync(working:true, warning:true, now:now)
        check(p.action == .greeting, "refresh waits for greeting")
        finish()
        check(p.action == .working, "working")
        p.sync(working:false, warning:true, now:now)
        check(p.action == .warning, "all low")
        for _ in 0..<2 { p.advance(p.due) }
        let due = p.due
        p.advance(due)
        check(p.due.timeIntervalSince(due) >= 4, "gentle warning")
        p.sync(working:false, warning:false, now:now)
        check(p.action == .idle && p.index == 2, "blink on return")
        p.click(head:true, now:now)
        check(p.action == .pet, "head click")
        let body: [PetAction] = [.happy,.shy,.love,.cheer,.stretch,.comfort,.water,.orange]
        for a in body { p.click(head:false, now:now); check(p.action == a, "body pool \(a)") }
        p.play(.reminder, now:now)
        p.click(head:true, now:now)
        check(p.action == .reminder, "reminder priority")
        p.drag(true, now:now)
        p.play(.calendar, now:now)
        p.play(.writing, now:now)
        check(p.action == .drag, "drag dominates")
        p.drag(false, now:now)
        check(p.action == .writing, "last event after release")
        p.play(.calendar, now:now)
        var dates = [Int]()
        while p.action == .calendar {
            if p.overlayDate { dates.append(p.index) }
            p.advance(p.due)
        }
        check(dates == [7,8,9], "date overlay frames")
        p.approach(now)
        check(p.action == .peek, "peek on approach")
        finish()
        p.approach(now.addingTimeInterval(10))
        check(p.action == .idle, "peek cooldown")
        p.ambient(now: now.addingTimeInterval(15), expanded: false, zone:zone)
        check(p.action == .sit, "first ambient")
        finish()
        p.ambient(now: now.addingTimeInterval(60), expanded: false, zone:zone)
        check(p.action == .lean, "second ambient")
        finish()
        p.ambient(now: now.addingTimeInterval(105), expanded: false, zone:zone)
        check(p.action == .hair, "third ambient")
        finish()
        p.ambient(now:eve.addingTimeInterval(7200), expanded:false, zone:zone)
        check(p.action == .sleep, "sleep after ten minutes")
        p.touch(eve.addingTimeInterval(7201))
        check(p.action == .idle, "wake")
        let fm = FileManager.default
        try fm.createDirectory(at: custom, withIntermediateDirectories: true)
        let outside = temp.appendingPathComponent("outside.png")
        let context = CGContext(data:nil,width:512,height:768,bitsPerComponent:8,bytesPerRow:2048,
            space:CGColorSpaceCreateDeviceRGB(),bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
        context.draw(art.clips[.idle]!.frames[0], in: CGRect(x:0,y:0,width:512,height:768))
        let png = NSBitmapImageRep(cgImage: context.makeImage()!).representation(using:.png, properties:[:])!
        try png.write(to: outside)
        try png.write(to: custom.appendingPathComponent("pose.png"))
        try fm.createSymbolicLink(at: custom.appendingPathComponent("escape.png"), withDestinationURL: outside)
        let json = """
        {"animations":{
          "idle":{"enabled":false},"pet":{"enabled":false},
          "happy":{"frames":["pose.png"],"frameDurationsMs":[130]},
          "love":{"frames":["../outside.png"],"frameDurationsMs":[130]},
          "water":{"frames":["escape.png"],"frameDurationsMs":[130]},
          "orange":{"frames":["pose.png"],"frameDurationsMs":[10]}
        }}
        """
        try Data(json.utf8).write(to:custom.appendingPathComponent("manifest.json"))
        let replacement = try CompanionArt.load(resources: resources,custom: custom)
        check(replacement.clips[.idle] != nil && replacement.clips[.pet] == nil, "idle required, optional disable")
        check(replacement.errors == 4 && replacement.customCount == 1 && replacement.skipped == 1, "custom sandbox and per-action fallback")
        var customPlayer = CompanionPlayer(art:replacement,activity:.quiet,now:now)
        customPlayer.click(head:true,now:now)
        check(customPlayer.action == .happy && customPlayer.due.timeIntervalSince(now) < 0.14, "custom first frame and timing")
    }

    static func companionImages(menu: MenuBar, directory: URL, now: Date) throws {
        let model = menu.model, pet = model.companion
        func grab(_ view: NSView?, _ name: String) throws {
            RunLoop.main.run(until:Date().addingTimeInterval(0.12))
            guard let view, let rep = view.bitmapImageRepForCachingDisplay(in:view.bounds) else { fatalError("missing " + name) }
            view.layoutSubtreeIfNeeded()
            view.cacheDisplay(in:view.bounds, to:rep)
            let data = rep.representation(using:.png, properties:[:])!
            check(data.count > 3000, "render " + name)
            try data.write(to:directory.appendingPathComponent(name + ".png"))
        }
        model.tick(now)
        model.options.theme = .light
        check(pet.visibleCount == 0 && pet.player == nil, "no extras by default")
        pet.quota.options.enabled = true
        until("quota only") { !pet.quota.refreshing && pet.quota.rows.count == 3 }
        check(pet.visibleCount == 1 && pet.player == nil, "quota without artwork")
        try grab(pet.meterView, "quota-bars")
        pet.options.enabled = true
        until("both visible") { pet.visibleCount == 2 && pet.player != nil }
        try grab(pet.petView, "companion")
        pet.beginMove(CGPoint(x:10,y:20))
        pet.move(CGPoint(x:45,y:38))
        check(pet.player?.action == .drag, "window drag")
        pet.endMove()
        check(pet.player?.action != .drag, "window release")
        pet.toggleDetails()
        pet.toggleDetails(pet.quota.rows[0].id)
        model.options.theme = .dark
        try grab(pet.meterView, "quota-details")
        check(pet.meterView!.window!.frame.minX == pet.petView!.window!.frame.maxX, "shared position")
        let saved = pet.placement
        let missing = CompanionController.Placement(screen:"missing-display",offset:CGPoint(x:4900,y:2600))
        pet.restorePlacement(missing)
        NotificationCenter.default.post(name:NSApplication.didChangeScreenParametersNotification,object:NSApp)
        let pair = pet.meterView!.window!.frame.union(pet.petView!.window!.frame)
        check(NSScreen.screens.first!.visibleFrame.contains(pair) && pet.placement == missing,
              "monitor fallback keeps companion and expanded meter visible without losing placement")
        pet.restorePlacement(saved)
        pet.quota.options.enabled = false
        check(pet.visibleCount == 1 && pet.player != nil, "pet only")
        pet.cue(.calendar)
        until("calendar display") { pet.player?.overlayDate == true }
        try grab(pet.petView, "companion-calendar")
        pet.click(head: true)
        check(pet.player?.action == .pet, "interactive window")
        model.edit()
        let sample = AgendaEntry.parse("2027-02-18|日程联动测试")!
        try model.save([sample], replacing: nil)
        check(pet.player?.action == .writing, "editor save triggers writing")
        pet.click(head: true)
        try model.save([], replacing: sample)
        check(pet.player?.action == .pet, "delete doesn't trigger writing")
        pet.cue(.reminder)
        try grab(pet.petView, "companion-reminder")
        pet.resetPosition()
        pet.options.enabled = false
        check(pet.visibleCount == 0 && pet.player == nil, "unload")
    }
}
