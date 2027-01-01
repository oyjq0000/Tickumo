import AppKit
import SwiftUI

/// Kept at the button's native point size. AppKit re-rasterizes the paths for each screen scale.
@MainActor
enum MenuDisplay {
    static let font = NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .medium)
    static let largeFont = NSFont.monospacedDigitSystemFont(ofSize: 16, weight: .semibold)
    static let smallFont = NSFont.monospacedDigitSystemFont(ofSize: 9, weight: .semibold)
    private static var dates = [Int: NSImage]()
    private static let bean: NSImage = {
        guard let url = Bundle.main.url(forResource: "mark", withExtension: "svg"),
              let art = NSImage(contentsOf: url) else { return templateBean }
        art.size = NSSize(width: 19, height: 19)
        return art
    }()

    // Preserve the eyes and page fold as transparent cuts in the single-color silhouette.
    private static let templateBean: NSImage = {
        let image = NSImage(size: NSSize(width: 19, height: 19), flipped: true) { _ in
            NSColor.black.setFill()
            let path = NSBezierPath()
            path.move(to: .init(x: 14.7, y: 10))
            path.curve(to: .init(x: 11, y: 2.2), controlPoint1: .init(x: 15, y: 7),
                       controlPoint2: .init(x: 12, y: 3))
            path.curve(to: .init(x: 2.3, y: 12.7), controlPoint1: .init(x: 7.8, y: 1),
                       controlPoint2: .init(x: 2, y: 9))
            path.curve(to: .init(x: 14.8, y: 11.7), controlPoint1: .init(x: 2.4, y: 17.4),
                       controlPoint2: .init(x: 11.9, y: 15.9))
            path.curve(to: .init(x: 14.7, y: 10), controlPoint1: .init(x: 18.6, y: 10),
                       controlPoint2: .init(x: 16.1, y: 7.1))
            path.fill()
            for x in [4.5, 10] {
                NSBezierPath(roundedRect: NSRect(x: x, y: 14, width: 2.3, height: 3),
                             xRadius: 1, yRadius: 1).fill()
            }
            let cg = NSGraphicsContext.current!.cgContext
            cg.setBlendMode(.clear)
            cg.fillEllipse(in: CGRect(x: 6.5, y: 8.4, width: 1.6, height: 2.5))
            cg.fillEllipse(in: CGRect(x: 9.8, y: 8.5, width: 2.5, height: 1.7))
            cg.move(to: .init(x: 10.4, y: 3.8))
            cg.addLine(to: .init(x: 10.4, y: 6))
            cg.addLine(to: .init(x: 12.8, y: 6.5))
            cg.fillPath()
            return true
        }
        image.isTemplate = true
        return image
    }()

    static func image(for content: MenuContent) -> NSImage? {
        switch content.icon {
        case .hidden: return nil
        case .bean: return content.monochrome ? templateBean : bean
        case .calendar:
            let key = content.monochrome ? -content.day : content.day
            if let cached = dates[key] { return cached }
            let image = calendar(day: content.day, template: content.monochrome)
            dates[key] = image
            return image
        }
    }

    // The folded corner and feet echo the Tickumo mark. Give the date the full face.
    private static func calendar(day: Int, template: Bool) -> NSImage {
        let image = NSImage(size: NSSize(width: 23, height: 20), flipped: false) { _ in
            let ink = NSColor(srgbRed: 0.16, green: 0.11, blue: 0.21, alpha: 1)
            let orange = NSColor(srgbRed: 1, green: 0.48, blue: 0.18, alpha: 1)
            (template ? NSColor.black : ink).setFill()
            for x in [5.0, 14.0] {
                NSBezierPath(roundedRect: NSRect(x: x, y: 0, width: 3.5, height: 3.5),
                             xRadius: 1.3, yRadius: 1.3).fill()
            }
            let face = NSBezierPath()
            face.move(to: .init(x: 5, y: 2))
            face.curve(to: .init(x: 1, y: 6), controlPoint1: .init(x: 2, y: 2),
                       controlPoint2: .init(x: 1, y: 3))
            face.line(to: .init(x: 1, y: 14))
            face.curve(to: .init(x: 6, y: 19), controlPoint1: .init(x: 1, y: 17.5),
                       controlPoint2: .init(x: 2.5, y: 19))
            face.line(to: .init(x: 16.5, y: 19))
            face.line(to: .init(x: 22, y: 14))
            face.line(to: .init(x: 22, y: 7))
            face.curve(to: .init(x: 17, y: 2), controlPoint1: .init(x: 22, y: 3.5),
                       controlPoint2: .init(x: 20.5, y: 2))
            face.close()
            (template ? NSColor.black : orange).setFill()
            face.fill()
            let fold = NSBezierPath()
            fold.move(to: .init(x: 16.5, y: 19))
            fold.curve(to: .init(x: 22, y: 14), controlPoint1: .init(x: 16, y: 14.4),
                       controlPoint2: .init(x: 17.2, y: 14))
            if !template {
                NSColor(srgbRed: 1, green: 0.92, blue: 0.55, alpha: 1).setFill()
                fold.fill()
                ink.setStroke()
                face.lineJoinStyle = .round
                face.lineWidth = 1
                face.stroke()
            }
            let cg = NSGraphicsContext.current!.cgContext
            cg.saveGState()
            if template { cg.setBlendMode(.destinationOut) }
            fold.lineWidth = 1
            fold.stroke()
            let digits = NSAttributedString(string: String(day), attributes: [
                .font: NSFont.monospacedDigitSystemFont(ofSize: 12, weight: .heavy),
                .foregroundColor: ink
            ])
            let size = digits.size()
            digits.draw(at: NSPoint(x: (23 - size.width) / 2, y: 9.75 - size.height / 2))
            cg.restoreGState()
            return true
        }
        image.isTemplate = template
        image.accessibilityDescription = "\(day)日"
        return image
    }

    static func text(_ title: String) -> NSAttributedString {
        guard title.contains("\n") else {
            return NSAttributedString(string: title, attributes: [.font: font])
        }
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = .center
        paragraph.minimumLineHeight = 10
        paragraph.maximumLineHeight = 10
        // NSStatusBarButton centers a single baseline. Lower the pair to keep both rows
        // clear of the top and bottom edges even on the 22-point menu bar.
        return NSAttributedString(string: title, attributes: [
            .font: smallFont, .paragraphStyle: paragraph, .baselineOffset: -4.0
        ])
    }

    static func width(_ content: MenuContent) -> CGFloat {
        let size = content.large ? (content.title as NSString).size(withAttributes: [.font:largeFont]) : text(content.title).size()
        return size.width + (content.icon == .hidden ? 0 : 24)
    }

    static func applyTitle(_ content: MenuContent, to button: NSStatusBarButton) {
        let title = content.title
        if title.contains("\n") {
            button.attributedTitle = text(title)
        } else {
            button.title = title
            button.font = content.large ? largeFont : font
        }
    }

    static func apply(_ content: MenuContent, to button: NSStatusBarButton) {
        button.image = image(for: content)
        applyTitle(content, to: button)
        button.imagePosition = button.image == nil ? .noImage : content.title.isEmpty ? .imageOnly : .imageLeading
        button.toolTip = "刻豆 · Tickumo\n" + content.details + "\n左键查看月历，右键打开菜单"
        button.setAccessibilityLabel("刻豆，" + content.details.replacingOccurrences(of: "\n", with: "，"))
    }
}

struct MenuPreview: View {
    let content: MenuContent

    var body: some View {
        if content.showsSeconds {
            TimelineView(.periodic(from: .now, by: 1)) { context in
                preview(content.title(at: context.date))
            }
        } else { preview(content.title) }
    }

    private func preview(_ title: String) -> some View {
        HStack(spacing: 5) {
            if let image = MenuDisplay.image(for: content) {
                Image(nsImage: image)
                    .renderingMode(image.isTemplate ? .template : .original)
            }
            if !title.isEmpty {
                Text(verbatim: title)
                    .font(Font(title.contains("\n") ? MenuDisplay.smallFont : content.large ? MenuDisplay.largeFont : MenuDisplay.font))
                    .multilineTextAlignment(.center).lineLimit(content.title.contains("\n") ? 2 : 1).minimumScaleFactor(0.75)
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("菜单栏预览，" + content.details)
    }
}
