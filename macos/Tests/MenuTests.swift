import AppKit
import SwiftUI

extension CalendarTests {
    static func menuTests(almanac: Almanac) throws {
        func luminance(_ color: Color) -> Double {
            let rgb = NSColor(color).usingColorSpace(.sRGB)!
            func linear(_ channel: CGFloat) -> Double {
                let value = Double(channel)
                return value <= 0.04045 ? value / 12.92 : pow((value + 0.055) / 1.055, 2.4)
            }
            return 0.2126 * linear(rgb.redComponent) + 0.7152 * linear(rgb.greenComponent)
                + 0.0722 * linear(rgb.blueComponent)
        }
        check((luminance(Palette.todayFill) + 0.05) / (luminance(Palette.todayInk) + 0.05) >= 4.5,
              "contrast of today's date and lunar caption in both calendars")

        for accent in ClockOptions.Accent.allCases {
            for dark in [true, false] {
                let palette = Palette(dark: dark, accent: accent)
                let a = luminance(palette.violet), b = luminance(palette.paper)
                check((max(a,b) + 0.05) / (min(a,b) + 0.05) >= 4.5, "accent contrast \(accent) \(dark)")
            }
        }

        let parse = ISO8601DateFormatter()
        let christmas = parse.date(from: "2026-12-25T01:57:00Z")!
        let la = "America/Los_Angeles"
        var options = ClockOptions()
        func content(_ time: Date = christmas, _ zone: String = "America/Los_Angeles") -> MenuContent {
            let clock = options.reading(at: time, localZone: TimeZone(identifier: zone)!)
            return MenuContent(clock: clock, options: options, info: almanac.info(clock.main.day), mark: nil)
        }

        check(content().title == "北京 25日 09:57", "cross-date screenshot")
        check(content().details.contains("本地  2026年12月24日 周四  17:57"), "system in tooltip")
        check(content().details.contains("北京  2026年12月25日 周五  09:57"), "primary in tooltip")
        check(content().details.contains("丙午马年") && content().details.contains("圣诞节"), "lunar and holiday")
        check(content(christmas, "Asia/Shanghai").title.isEmpty, "local Beijing")
        check(content(christmas, "Asia/Singapore").title.isEmpty, "same wall time in a different city")
        check(content(christmas, "Asia/Tokyo").title == "北京 09:57", "same date, different time")
        check(content(parse.date(from: "2027-01-01T00:00:00Z")!).title == "北京 1月1日 08:00", "year rollover")
        check(content(parse.date(from: "2026-07-01T00:00:00Z")!).title == "北京 7月1日 08:00", "month rollover")
        options.primary = la
        check(content(christmas, ClockOptions.beijing).title == "洛杉矶 24日 17:57", "previous day")
        options.primary = "Europe/London"
        check(content(christmas, "UTC").title.isEmpty, "winter, same offset")
        check(content(parse.date(from: "2026-06-25T01:57:00Z")!, "UTC").title == "伦敦 02:57", "summer DST")
        options.primary = ClockOptions.local
        check(content().title.isEmpty && content().day == 24, "follow system day")
        options.primary = ClockOptions.beijing
        options.secondary = la
        check(content().title == "北京 25日 09:57" && content().details.contains("洛杉矶"), "popover-only second city")
        options.menu.second = true
        check(content().title == "北京 25日 09:57 · 洛杉矶 24日 17:57", "explicit dual")
        check(content(christmas, "Asia/Shanghai").title == "北京 25日 09:57 · 洛杉矶 24日 17:57", "pinned cross-day pair")
        options.menu.stacked = true
        check(content().title == "北京 25日 09:57\n洛杉矶 24日 17:57", "stacked clocks")
        options.secondary = options.primary
        check(content().title == "北京 25日 09:57", "same selected city once")
        options.secondary = ""
        options.menu = MenuOptions()
        options.menu.icon = .calendar
        check(content().title == "北京 09:57" && content().day == 25, "date already in icon")
        options.menu.icon = .hidden
        check(content(christmas, "Asia/Shanghai").icon != .hidden, "never empty in local zone")
        check(content().icon == .hidden, "text without logo")
        options.menu.mode = .minimal
        check(content().title.isEmpty && content().icon == .bean, "bean only")
        options.menu.mode = .dayIcon
        check(content().title.isEmpty && content().icon == .calendar, "day only")
        options.menu.mode = .lunar
        let cny = parse.date(from: "2027-02-05T16:00:00Z")!
        check(content(cny).title == "正月初一", "CNY midnight")
        check(content(cny.addingTimeInterval(-1)).title == "腊月廿九", "before CNY")
        check(content(parse.date(from: "2025-07-25T04:00:00Z")!).title == "闰六月初一", "leap month")
        options.menu.mode = .date
        check(content().title == "12月25日 周五", "Chinese date")
        options.menu.mode = .time
        check(content().title == "09:57", "time only")
        options.menu.mode = .full
        check(content().title == "12月25日 周五 09:57", "classic")
        options.menu.stacked = true
        check(content().title == "12月25日 周五\n09:57", "full stacked")
        options.menu.mode = .custom
        options.menu.city = false
        options.menu.date = false
        options.menu.weekday = false
        options.menu.time = false
        check(content().title.isEmpty && content().icon == .bean, "empty custom fallback")
        options.menu.lunar = true
        options.menu.special = true
        check(content(cny).title == "正月初一 春节", "custom combine")
        let spring = content(cny)
        check(spring.title == "正月初一 春节" && spring.details.contains("正月初一"), "consistent tooltip")
        options.menu.date = true
        options.menu.lunar = false
        let solstice = parse.date(from: "2026-12-22T03:00:00Z")!
        check(content(solstice).title.contains("冬至"), "solar term at primary day")
        let legacy = #"{"primary":"Asia/Tokyo","secondary":"UTC","showDate":false,"showWeekday":true,"mondayFirst":false,"theme":"深色"}"#
        let old = try JSONDecoder().decode(ClockOptions.self, from: Data(legacy.utf8))
        check(old.primary == "Asia/Tokyo" && old.secondary == "UTC" && old.theme == .dark && !old.mondayFirst, "upgrade")
        check(old.menu.mode == .custom && !old.menu.date && old.menu.weekday && old.menu.second, "migrate flags")
        let previous = try JSONDecoder().decode(ClockOptions.self, from: Data(#"{"showDate":true,"showWeekday":true}"#.utf8))
        check(previous == ClockOptions(), "old defaults upgrade to smart")
        let copy = try JSONDecoder().decode(ClockOptions.self, from: JSONEncoder().encode(options))
        check(copy == options, "new settings round trip")

        let v12 = #"{"menu":{"mode":"custom","icon":"calendar","monochrome":true,"second":true,"stacked":true,"city":true,"date":false,"weekday":false,"lunar":true,"special":true,"time":false}}"#
        let oldMenu = try JSONDecoder().decode(ClockOptions.self, from: Data(v12.utf8))
        check(oldMenu.menu.mode == .custom && oldMenu.menu.icon == .calendar && oldMenu.menu.stacked &&
              oldMenu.menu.second && oldMenu.menu.lunar && !oldMenu.menu.time && oldMenu.menu.format == nil &&
              oldMenu.accent == .violet && oldMenu.calendarType == .regular, "0.12 style retained")
        options = ClockOptions()
        options.menu.mode = .standard
        check(content().title == "09:57 周五" && !content().showsSeconds, "seconds off by default")
        options.menu.mode = .large
        options.menu.seconds = true
        check(content().large && content().title(at: christmas.addingTimeInterval(43)) == "09:57:43", "large clock")
        options.menu.mode = .solarLunar
        check(!content().showsSeconds && content(cny).title == "2月6日 周六\n正月初一", "solar and lunar")
        options.menu.mode = .traditional
        check(content(cny).title == "丁未年 正月初一", "traditional starts on Chinese New Year")
        options.menu.mode = .smart
        check(!content().showsSeconds && content(christmas, ClockOptions.beijing).title.isEmpty, "smart ignores seconds")
        options.menu.mode = .format
        options.menu.format = MenuFormat(top: "{城市} HH:mm:ss {星期}", bottom: "yyyy-MM-dd {干支年}{生肖} {农历}")
        let rendered = content(cny)
        check(rendered.showsSeconds && rendered.title(at: cny.addingTimeInterval(7)) ==
            "北京 00:00:07 周六\n2027-02-06 丁未年羊 正月初一", "custom fields rendered once")
        options.menu.format = MenuFormat(top: "{节气}", bottom: "{节日}")
        options.menu.icon = .hidden
        check(content(solstice).title == "冬至" && content(cny).title == "春节", "skip blank lines")
        let ordinary = content(cny.addingTimeInterval(10 * 86400))
        check(ordinary.title.isEmpty && ordinary.icon == .bean, "empty conditional format keeps menu accessible")
        for bad in ["", " ", "HH:", "HH:mm:s", "yyyy-M", "{不存在}", "a\nb", "x" + MenuFormat.secondMarker, String(repeating:"中",count:49)] {
            check(MenuFormat(top: bad).issue != nil, "reject invalid template \(bad)")
        }
        check(MenuFormat(top: "HH:mm", bottom: "{日期").issue != nil, "invalid second line")
        options.menu.format = MenuFormat(top: "HH:mm:ss", bottom: "{休班} {节日}")
        options.accent = .blue
        options.calendarType = .large
        var prefs = PortablePreferences()
        prefs.clock = options
        let archive = try BackupArchive.encode(BackupContent(preferences: prefs, overrides: [:], agenda: Data()))
        let decoded = try BackupArchive(archive, base: PortablePreferences()).content.preferences.clock
        check(decoded == options, "format and appearance backup round trip")
        prefs.clock.menu.format = MenuFormat(top: "HH:")
        check((try? prefs.validate()) == nil, "invalid format rejected before backup")
        for x in [-1440, -980, -730] {
            let parent = NSRect(x:x, y:50, width:520, height:620)
            let area = NSRect(x:-1440, y:0, width:1440, height:800)
            let frame = SettingsWindows.appearanceFrame(parent:parent, screen:area)
            check(area.contains(frame) && !frame.intersects(parent), "preview within second screen")
        }
    }

    static func menuImages(_ menu: MenuBar, directory: URL, now: Date) throws {
        let model = menu.model
        let saved = model.options
        defer { model.options = saved }
        let button = menu.item.button!
        func captureButton(_ name: String) throws {
            RunLoop.main.run(until: Date().addingTimeInterval(0.12))
            let rect = button.bounds
            check(rect.width > 0 && rect.height >= 20, "non-empty menu button")
            let rep = button.bitmapImageRepForCachingDisplay(in: rect)!
            button.cacheDisplay(in: rect, to: rep)
            if name == "stacked" {
                let edgesClear = [0, rep.pixelsHigh - 1].allSatisfy { y in
                    (0..<rep.pixelsWide).allSatisfy { x in (rep.colorAt(x: x, y: y)?.alphaComponent ?? 0) < 0.1 }
                }
                check(edgesClear, "stacked clock stays within the menu bar")
            }
            try rep.representation(using: .png, properties: [:])!.write(
                to: directory.appendingPathComponent("button-\(name).png"))
        }
        model.options.menu.mode = .format
        model.options.menu.format = MenuFormat(top:"HH:mm:ss",bottom:"{农历} {星期}")
        check(menu.showsSeconds && button.title.contains("\n"), "custom seconds timer active")
        try captureButton("custom-format")
        model.options.menu.mode = .large
        model.options.menu.seconds = true
        try captureButton("large")
        model.options.menu.mode = .dayIcon
        check(!menu.showsSeconds, "seconds timer stops immediately in icon mode")
        model.options.menu.seconds = nil
        model.tick(now)
        try captureButton("date")
        let before = button.image
        let previousDay = model.today
        model.options.menu.mode = .custom
        model.options.menu.special = true
        model.setOverride(.work, for: previousDay)
        check(button.title.contains("班") && button.toolTip?.contains("自定义上班") == true, "rest/work refresh")
        model.setOverride(nil, for: previousDay)
        model.options.menu.mode = .dayIcon
        model.tick(now.addingTimeInterval(86400))
        check(button.image !== before && button.image?.accessibilityDescription == "7日" && button.title.isEmpty, "live midnight icon")
        model.options.menu.monochrome = true
        check(button.image?.isTemplate == true, "template follows menu contrast")
        try captureButton("template")
        model.options.menu.mode = .full
        model.options.menu.stacked = true
        model.options.menu.icon = .hidden
        check(button.image == nil && button.title.contains("\n"), "button text only, stacked")
        try captureButton("stacked")
        model.options.menu.icon = .bean
        try captureButton("stacked-bean")
        model.options.menu = MenuOptions()
        model.tick(ISO8601DateFormatter().date(from: "2026-12-25T01:57:00Z")!)
        try captureButton("smart")
        check(button.image != nil && button.title == model.menuContent.title, "recover button")
        menu.reopen()
        RunLoop.main.run(until: Date().addingTimeInterval(0.15))
        let preferences = menu.settings.main
        check(preferences?.isVisible == true && !menu.popover.isShown, "reopen with independent settings window")
        menu.presentCalendar()
        check(preferences?.isVisible == true && menu.popover.isShown, "calendar and settings coexist")
        menu.popover.performClose(nil)
        menu.settings.close()
        let sample = ISO8601DateFormatter().date(from: "2026-12-25T01:57:00Z")!
        var options = ClockOptions()
        let almanac = model.agendaCalendar.almanac
        func content(_ day: Int, mono: Bool) -> MenuContent {
            options.menu.monochrome = mono
            let date = sample.addingTimeInterval(Double(day - 25) * 86400)
            let clock = options.reading(at: date, localZone: TimeZone(identifier: "America/Los_Angeles")!)
            return MenuContent(clock: clock, options: options, info: almanac.info(clock.main.day), mark: nil)
        }
        options.menu.mode = .dayIcon
        for day in 1...31 {
            for mono in [true, false] {
                let image = MenuDisplay.image(for: content(day, mono: mono))
                check(image?.isTemplate == mono && image?.accessibilityDescription == "\(day)日", "day \(day) template \(mono)")
            }
        }
        let iconDays = [1, 8, 10, 11, 22, 25, 28, 31]
        let rows = [false, true].map { mono in iconDays.map { content($0, mono: mono) } }
        let view = NSHostingView(rootView: VStack(spacing: 0) {
            ForEach(0..<2, id: \.self) { i in
                HStack(spacing: 12) {
                    ForEach(rows[i], id: \.day) { MenuPreview(content: $0) }
                }
                .frame(width: 320, height: 38)
                .foregroundStyle(i == 0 ? Color.black : Color.white)
                .background(i == 0 ? Color.white : Color(white: 0.14))
            }
        })
        let rect = NSRect(x: 0, y: 0, width: 320, height: 76)
        let window = NSWindow(contentRect: rect, styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = view
        view.frame = rect
        RunLoop.main.run(until: Date().addingTimeInterval(0.1))
        let rep = view.bitmapImageRepForCachingDisplay(in: rect)!
        view.cacheDisplay(in: rect, to: rep)
        try rep.representation(using: .png, properties: [:])!.write(to: directory.appendingPathComponent("date-icons.png"))
    }
}
