import Foundation
import Security
import Darwin

/// The original bundle and the verified replacement stay on the same volume.
struct StagedApplication: Sendable {
    let target: URL
    let id: UUID
    let version: MacVersion
    var directory: URL {
        target.deletingLastPathComponent().appendingPathComponent(".tickumo-update-" + id.uuidString, isDirectory:true)
    }
    var replacement: URL { directory.appendingPathComponent("Tickumo.app",isDirectory:true) }
    static let identity = "io.github.oyjq0000.Tickumo"
    static let invalid = AgendaIssue("应用身份、版本、系统要求或签名校验失败，原版已保留。")
    static let unwritable = AgendaIssue("无法在当前位置更新。请将刻豆移到可写的“应用程序”文件夹后重试。")

    static func preflight(_ url: URL) throws {
        let path = url.standardizedFileURL.path
        let data = AgendaFile.directory.resolvingSymlinksInPath().path
        guard url.pathExtension == "app", url.resolvingSymlinksInPath().path == path,
              !path.hasPrefix("/Volumes/"), !path.contains("/AppTranslocation/"),
              !path.contains("/.tickumo-update-"), data != path, !data.hasPrefix(path + "/"),
              FileManager.default.isWritableFile(atPath:url.deletingLastPathComponent().path),
              FileManager.default.isWritableFile(atPath:path),
              try url.resourceValues(forKeys:[.isDirectoryKey]).isDirectory == true else { throw unwritable }
    }

    static func publicKey(_ app: URL) throws -> Data {
        let file = app.appendingPathComponent("Contents/Resources/update-key.pub")
        guard let text = try? String(contentsOf:file,encoding:.utf8),
              let key = Data(base64Encoded:text.trimmingCharacters(in:.whitespacesAndNewlines)), key.count == 32 else {
            throw AgendaIssue("未找到更新验证公钥，请手动下载。")
        }
        return key
    }

    private static func command(_ executable: String, _ arguments: [String]) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath:executable)
        process.arguments = arguments
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw invalid }
    }

    private static func team(_ url: URL) throws -> String? {
        var code: SecStaticCode?
        var info: CFDictionary?
        guard SecStaticCodeCreateWithPath(url as CFURL,[],&code) == errSecSuccess, let code,
              SecCodeCopySigningInformation(code, SecCSFlags(rawValue:kSecCSSigningInformation),&info) == errSecSuccess,
              let info else { throw invalid }
        return (info as NSDictionary)[kSecCodeInfoTeamIdentifier] as? String
    }

    private static func metadata(_ url: URL) throws -> (MacVersion, Int) {
        let data = try Data(contentsOf:url.appendingPathComponent("Contents/Info.plist"))
        guard let dict = try PropertyListSerialization.propertyList(from:data,format:nil) as? [String:Any],
              dict["CFBundleIdentifier"] as? String == identity, dict["CFBundleExecutable"] as? String == "Tickumo",
              dict["CFBundlePackageType"] as? String == "APPL",
              let text = dict["CFBundleShortVersionString"] as? String, let version = MacVersion(text),
              let build = Int(dict["CFBundleVersion"] as? String ?? ""), build > 0,
              let minimum = dict["LSMinimumSystemVersion"] as? String else { throw invalid }
        let parts = minimum.components(separatedBy:".")
        let numbers = parts.compactMap(Int.init)
        guard numbers.count == parts.count, (2...3).contains(numbers.count), numbers.allSatisfy({ (0...999).contains($0) }),
              ProcessInfo.processInfo.isOperatingSystemAtLeast(OperatingSystemVersion(
                majorVersion:numbers[0],minorVersion:numbers[1],patchVersion:numbers.count == 3 ? numbers[2] : 0)) else {
            throw AgendaIssue("新版本不支持此 macOS 版本。")
        }
        return (version,build)
    }

    func validate() throws {
        try Self.preflight(target)
        let fm = FileManager.default
        let root = replacement.standardizedFileURL
        guard root.resolvingSymlinksInPath().path == root.path,
              fm.isExecutableFile(atPath:root.appendingPathComponent("Contents/MacOS/Tickumo").path) else { throw Self.invalid }
        // Tickumo is self-contained. An update never needs links or special files.
        var unreadable = false
        guard let files = fm.enumerator(at:root,includingPropertiesForKeys:[.isRegularFileKey,.isDirectoryKey,.isSymbolicLinkKey],
                                        errorHandler:{ _,_ in unreadable = true; return false }) else { throw Self.invalid }
        for case let file as URL in files {
            let type = try file.resourceValues(forKeys:[.isRegularFileKey,.isDirectoryKey,.isSymbolicLinkKey])
            guard type.isSymbolicLink == false, type.isDirectory == true || type.isRegularFile == true else { throw Self.invalid }
        }
        guard !unreadable else { throw Self.invalid }
        let (old,build) = try Self.metadata(target)
        let (new,revision) = try Self.metadata(root)
        guard old < new, version == new, revision > build,
              try Self.publicKey(root) == Self.publicKey(target),
              let archs = Bundle(url:root)?.executableArchitectures?.map({ $0.intValue }),
              archs.contains(Int(CPU_TYPE_ARM64)), archs.contains(Int(CPU_TYPE_X86_64)) else { throw Self.invalid }
        for item in [target,root] {
            try Self.command("/usr/bin/codesign",["--verify","--strict","--deep","--all-architectures",item.path])
        }
        // A Developer ID installation must keep its signing team and pass system assessment.
        if let team = try Self.team(target) {
            guard try Self.team(root) == team else { throw Self.invalid }
            try Self.command("/usr/sbin/spctl",["--assess","--type","execute",root.path])
        }
        _ = try Almanac(resources:root.appendingPathComponent("Contents/Resources"))
    }

    /// The caller has authenticated the image with its pinned Ed25519 key before this step.
    static func prepare(image: Data, version: MacVersion, target: URL) throws -> StagedApplication {
        try preflight(target)
        let job = StagedApplication(target:target,id:UUID(),version:version)
        let fm = FileManager.default
        let scratch = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString,isDirectory:true)
        let mount = scratch.appendingPathComponent("image",isDirectory:true)
        let dmg = scratch.appendingPathComponent("update.dmg")
        try fm.createDirectory(at:scratch,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        // Never recursively remove a mount point, even if a detach fails.
        defer { try? fm.removeItem(at:dmg); _ = rmdir(mount.path); _ = rmdir(scratch.path) }
        try image.write(to:dmg,options:.withoutOverwriting)
        try fm.createDirectory(at:mount,withIntermediateDirectories:false)
        try Task.checkCancellation()
        try command("/usr/bin/hdiutil",["attach","-readonly","-nobrowse","-noautoopen","-mountpoint",mount.path,dmg.path])
        defer { try? command("/usr/bin/hdiutil",["detach",mount.path]) }
        let app = mount.appendingPathComponent("Tickumo.app",isDirectory:true)
        guard app.resolvingSymlinksInPath().path == app.path else { throw invalid }
        try fm.createDirectory(at:job.directory,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        do {
            try Task.checkCancellation()
            try fm.copyItem(at:app,to:job.replacement)
            try job.validate()
            try Task.checkCancellation()
            return job
        } catch {
            job.discard()
            throw error
        }
    }

    func discard() { try? FileManager.default.removeItem(at:directory) }

    enum Outcome { case updated, restored, needsRecovery }

    /// Exchange both directory entries atomically. Only undo our own exchange.
    func exchange(start: (URL) -> Bool) throws -> Outcome {
        func inode(_ url: URL) throws -> UInt64 {
            let attrs = try FileManager.default.attributesOfItem(atPath:url.path)
            guard attrs[.type] as? FileAttributeType == .typeDirectory,
                  let number = attrs[.systemFileNumber] as? NSNumber else { throw Self.invalid }
            return number.uint64Value
        }
        let original = try inode(target), incoming = try inode(replacement)
        guard original != incoming, renamex_np(target.path,replacement.path,UInt32(RENAME_SWAP)) == 0 else {
            throw Self.unwritable
        }
        if start(target) { return .updated }
        guard (try? inode(target)) == incoming, (try? inode(replacement)) == original,
              renamex_np(target.path,replacement.path,UInt32(RENAME_SWAP)) == 0 else { return .needsRecovery }
        return .restored
    }
}
