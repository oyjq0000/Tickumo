import Foundation
import ImageIO
import CoreGraphics

enum PetAction: String, CaseIterable, Sendable {
    case idle, happy, working, success, warning, greeting, night, stretch, water, cheer, comfort, error
    case shy, love, calendar, reminder, writing, sit, lean, peek, pet, drag, sleep, hair, orange, birthday

    var once: Bool { ![.idle, .working, .warning, .drag, .sleep].contains(self) }
    var message: String? {
        switch self {
        case .night: return "夜深了，早点休息呀"
        case .birthday: return "生日快乐，愿你今天开心！"
        case .writing: return "日程记好啦"
        case .reminder: return "别忘了接下来的安排"
        case .error: return "额度更新遇到了问题"
        default: return nil
        }
    }

    // Matches CompanionMotion on Windows. Repeat the middle gesture without repeating the entry or exit.
    func sequence(count: Int, custom: Bool) -> [Int] {
        let frames = Array(0..<count)
        guard !custom else { return frames }
        let range: (Int, Int, Int, Int)
        switch self {
        case .pet: range = (8,3,5,3)
        case .happy: range = (6,2,5,3)
        case .shy: range = (7,2,5,3)
        case .love: range = (8,5,7,3)
        case .cheer: range = (9,4,7,3)
        case .stretch: range = (9,4,5,3)
        case .comfort: range = (7,3,5,3)
        case .water: range = (8,3,5,3)
        case .orange: range = (12,2,9,3)
        case .sit, .lean: range = (8,0,7,3)
        case .hair: range = (8,2,6,3)
        case .calendar: range = (10,2,6,3)
        case .writing: range = (9,2,6,4)
        case .reminder: range = (10,3,8,5)
        case .greeting: range = (9,3,6,3)
        case .night: range = (9,3,5,3)
        case .birthday: range = (10,6,9,3)
        default: return frames
        }
        let (expected, first, last, passes) = range
        guard expected == count else { return frames }
        var result = Array(0..<first)
        for pass in 0..<passes {
            if pass > 0 && [.pet, .happy, .greeting].contains(self) {
                result += ((first+1)..<last).reversed()
            }
            result += first...last
        }
        return result + ((last+1)..<count)
    }
}

struct PetClip: Sendable {
    let frames: [CGImage]
    let order: [Int]
    let times: [Double]
    let custom: Bool
    init(_ action: PetAction, _ frames: [CGImage], _ durations: [Int], custom: Bool) {
        self.frames = frames
        self.custom = custom
        order = action.sequence(count: frames.count, custom: custom)
        times = durations.map { Double($0) / 1000 }
    }
}

struct CompanionArt: Sendable {
    var clips: [PetAction: PetClip]
    var skipped = 0
    var errors = 0
    var customCount: Int { clips.values.filter(\.custom).count }
    var status: String {
        if skipped == 0 && errors == 0 && customCount == 0 { return "内置 \(clips.count) 组动作，已就绪" }
        return "自定义 \(customCount) 组 · 停用 \(skipped) 组 · 回退 \(errors) 组"
    }

    private enum Invalid: Error { case resource }
    private struct Animation: Decodable {
        let frameDurationsMs: [Int]?
        let frames: [String]?
        let enabled: Bool?
    }

    private static func entries(_ url: URL) throws -> [String: Any] {
        let data = try bounded(url, max: 1024 * 1024)
        guard let root = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let entries = root["animations"] as? [String: Any] else { throw Invalid.resource }
        return entries
    }

    private static func bounded(_ url: URL, max: Int) throws -> Data {
        let attrs = try url.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
        guard attrs.isRegularFile == true, let size = attrs.fileSize, size > 0, size <= max else { throw Invalid.resource }
        let file = try FileHandle(forReadingFrom: url)
        defer { try? file.close() }
        guard let data = try file.read(upToCount: max + 1), data.count == size else { throw Invalid.resource }
        return data
    }

    private static func localFile(_ name: String, root: URL) throws -> URL {
        let path = name.replacingOccurrences(of: "\\", with: "/")
        guard !path.hasPrefix("/"), !path.contains(":"), !path.contains("\0"),
              !path.split(separator: "/").contains("..") else { throw Invalid.resource }
        let file = root.appendingPathComponent(path).resolvingSymlinksInPath().standardizedFileURL
        guard file.path.hasPrefix(root.path + "/") else { throw Invalid.resource }
        return file
    }

    private static func png(_ file: URL, width: Int, height: Int) throws -> CGImage {
        let data = try bounded(file, max: 4 * 1024 * 1024)
        guard data.count > 32, data[24] == 8, data[25] == 6,
              let source = CGImageSourceCreateWithData(data as CFData, nil),
              CGImageSourceGetType(source) as String? == "public.png", CGImageSourceGetCount(source) == 1,
              let properties = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              properties[kCGImagePropertyPixelWidth] as? Int == width,
              properties[kCGImagePropertyPixelHeight] as? Int == height,
              let image = CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCacheImmediately: true] as CFDictionary)
        else { throw Invalid.resource }
        return image
    }

    private static func frame(_ file: URL) throws -> CGImage {
        let image = try png(file, width: 512, height: 768)
        let w = 256, h = 384
        guard let context = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
            let pixels = context.data?.assumingMemoryBound(to: UInt8.self) else { throw Invalid.resource }
        context.interpolationQuality = .high
        context.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        guard [0, w-1, (h-1)*w, w*h-1].allSatisfy({ pixels[$0*4+3] == 0 }),
              (0..<(w*h)).contains(where: { pixels[$0*4+3] > 0 }),
              let result = context.makeImage() else { throw Invalid.resource }
        return result
    }

    private static func clip(_ action: PetAction, spec: Any, root: URL, custom: Bool) throws -> PetClip? {
        guard JSONSerialization.isValidJSONObject(spec) else { throw Invalid.resource }
        let entry = try JSONDecoder().decode(Animation.self, from: JSONSerialization.data(withJSONObject: spec))
        if entry.enabled == false && action != .idle { return nil }
        guard entry.enabled != false, let times = entry.frameDurationsMs, (1...32).contains(times.count),
              times.allSatisfy({ (50...60000).contains($0) }) else { throw Invalid.resource }
        let frames: [CGImage]
        if custom {
            guard let files = entry.frames, files.count == times.count else { throw Invalid.resource }
            frames = try files.map { path in
                try Task.checkCancellation()
                return try autoreleasepool { try frame(localFile(path, root: root)) }
            }
        } else {
            let image = try png(root.appendingPathComponent(action.rawValue + ".png"), width: 256 * times.count, height: 384)
            frames = times.indices.compactMap { image.cropping(to: CGRect(x: $0 * 256, y: 0, width: 256, height: 384)) }
            guard frames.count == times.count else { throw Invalid.resource }
        }
        return PetClip(action, frames, times, custom: custom)
    }

    static func preview(resources: URL) -> CGImage? {
        let file = resources.appendingPathComponent("Companion/greeting.png")
        return try? png(file, width: 9 * 256, height: 384).cropping(to: CGRect(x: 4 * 256, y: 0, width: 256, height: 384))
    }

    static func load(resources: URL, custom: URL) throws -> Self {
        let builtIn = resources.appendingPathComponent("Companion")
        let specs = try entries(builtIn.appendingPathComponent("animations.json"))
        let root = custom.resolvingSymlinksInPath().standardizedFileURL
        var art = Self(clips: [:])
        var overrides: [String: Any] = [:]
        if FileManager.default.fileExists(atPath: root.appendingPathComponent("manifest.json").path) {
            do { overrides = try entries(localFile("manifest.json", root: root)) }
            catch { art.errors += 1 }
        }
        for action in PetAction.allCases {
            try Task.checkCancellation()
            if let spec = overrides[action.rawValue] {
                do {
                    if let custom = try clip(action, spec: spec, root: root, custom: true) { art.clips[action] = custom }
                    else { art.skipped += 1 }
                    continue
                } catch { art.errors += 1 }
            }
            if let spec = specs[action.rawValue] {
                art.clips[action] = try? autoreleasepool { try clip(action, spec: spec, root: builtIn, custom: false) }
            }
        }
        guard art.clips[.idle] != nil else { throw Invalid.resource }
        return art
    }
}
