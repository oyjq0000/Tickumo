import Foundation
import CryptoKit

/// A portable copy deliberately excludes account selection, secrets and OS grants.
struct PortablePreferences: Codable, Equatable {
    var clock = ClockOptions()
    var alerts = ReminderOptions()
    var automaticHolidays = false
    var widgets = DesktopOptions()
    var positions = [CardKind:CardPlacement]()
    var pet = PetOptions()
    var petPosition: CompanionController.Placement?
    var quota = QuotaOptions()

    init() {}
    @MainActor init(_ model:ClockModel) {
        clock = model.options
        alerts = model.alerts
        automaticHolidays = model.automaticHolidays
        widgets = model.widgets
        positions = model.cardPositions
        pet = model.companion.options
        petPosition = model.companion.placement
        quota = model.companion.quota.options
        quota.selection = nil
        quota.enabled = false
    }

    func validate() throws {
        func validZone(_ id:String) -> Bool {
            id == ClockOptions.local || TimeZone(identifier:id) != nil
        }
        func validKey(_ key:String) -> Bool {
            key.isEmpty || (key.utf8.count == 1 && ("A"..."Z").contains(key))
        }
        func validOffset(_ p:CGPoint) -> Bool { abs(p.x) < 1_000_000 && abs(p.y) < 1_000_000 }
        let invalid = AgendaIssue("备份中的偏好值超出了支持范围。")
        guard clock.menu.format?.issue == nil, validZone(clock.primary),clock.secondary.isEmpty || validZone(clock.secondary),
              (0..<1440).contains(alerts.morning), (0...60).contains(alerts.lead),
              (65...160).contains(pet.scale), (1...1440).contains(quota.minutes),
              (0...99).contains(quota.threshold), quota.selection == nil, !quota.enabled,
              [quota.normal,quota.low,quota.empty].compactMap({ $0 }).allSatisfy({ (0...0xffffff).contains($0) }),
              validKey(widgets.peekKey), validKey(widgets.quickKey), validKey(widgets.calendarKey),
              widgets.calendarKey.isEmpty || ![widgets.peekKey,widgets.quickKey].contains(widgets.calendarKey),
              widgets.peekKey.isEmpty || widgets.peekKey != widgets.quickKey,
              Set(widgets.column).count == widgets.column.count,
              positions.values.allSatisfy({ validOffset($0.offset) }),
              petPosition.map({validOffset($0.offset)}) != false,
              (0.3...1).contains(widgets.common.opacity) else { throw invalid }
        for kind in CardKind.allCases {
            let card = widgets[kind]
            guard (80...200).contains(card.size), (80...150).contains(card.typeSize),
                  (0...32).contains(card.radius), (0.3...1).contains(card.interaction.opacity) else { throw invalid }
            if let size = card.manual {
                guard (1...32768).contains(size.width),(1...32768).contains(size.height) else { throw invalid }
            }
        }
    }
}

struct BackupContent: Codable, Equatable {
    var preferences: PortablePreferences
    var overrides: [String:HolidaySchedule.Kind]?
    var agenda: Data?

    init(preferences:PortablePreferences,overrides:[String:HolidaySchedule.Kind]?,agenda:Data?) {
        self.preferences = preferences
        self.overrides = overrides
        self.agenda = agenda
    }

    @MainActor init(_ model:ClockModel) {
        preferences = PortablePreferences(model)
        overrides = model.overrides
        agenda = model.agenda.originalData ?? Data()
    }

    func validate() throws {
        try preferences.validate()
        if let overrides {
            for key in overrides.keys {
                guard let d = Day(iso:key),Day.bounds.contains(d) else { throw AgendaIssue("备份中的休班日期无效。") }
            }
        }
        if let agenda {
            guard let text = String(data:agenda,encoding:.utf8), !text.contains("\0") else {
                throw AgendaIssue("日程数据必须是 UTF-8 文本。")
            }
        }
    }
}

struct BackupArchive {
    static let maxBytes = 32 * 1024 * 1024
    static let corrupt = AgendaIssue("备份不完整、版本不支持或校验失败，未修改本机数据。")
    private struct Envelope: Codable {
        let format: String
        let payload: Data
        let sha256: String
    }
    let content:BackupContent
    let source:String
    var retained = [String]()

    static func digest(_ bytes:Data) -> String {
        SHA256.hash(data:bytes).map { String(format:"%02x",$0) }.joined()
    }

    static func encode(_ content:BackupContent) throws -> Data {
        try content.validate()
        let payload = try JSONEncoder().encode(content)
        let envelope = Envelope(format:"Tickumo.macOS.1",payload:payload,sha256:digest(payload))
        let data = try JSONEncoder().encode(envelope)
        guard data.count <= maxBytes else { throw AgendaIssue("备份超过 32 MiB。") }
        return data
    }

    static func read(_ url:URL) throws -> Data {
        let file = try FileHandle(forReadingFrom:url)
        defer { try? file.close() }
        let data = try file.read(upToCount:maxBytes+1) ?? Data()
        guard data.count <= maxBytes else { throw AgendaIssue("文件超过 32 MiB。") }
        return data
    }

    init(_ bytes:Data,base:PortablePreferences) throws {
        guard bytes.count <= Self.maxBytes else { throw Self.corrupt }
        if let envelope = try? JSONDecoder().decode(Envelope.self,from:bytes) {
            guard envelope.format == "Tickumo.macOS.1", Self.digest(envelope.payload) == envelope.sha256,
                  let decoded = try? JSONDecoder().decode(BackupContent.self,from:envelope.payload),
                  decoded.overrides != nil,decoded.agenda != nil else { throw Self.corrupt }
            source = "Mac · 校验通过"
            content = decoded
        } else {
            let windows = try WindowsBackup(bytes,base:base)
            source = windows.legacy ? "Windows v1 · 旧版无校验" : "Windows v2 · 分段校验通过"
            content = windows.content
            retained = windows.retained
        }
        try content.validate()
    }

    /// Verify the staged file before changing an existing backup, even on a removable volume.
    static func write(_ content:BackupContent,to url:URL) throws {
        let bytes = try encode(content)
        let directory = url.deletingLastPathComponent()
        let staged = directory.appendingPathComponent(".tickumo-\(UUID().uuidString)")
        guard FileManager.default.createFile(atPath:staged.path,contents:bytes,attributes:[.posixPermissions:0o600]) else {
            throw AgendaIssue("无法创建备份文件。")
        }
        defer { try? FileManager.default.removeItem(at:staged) }
        let check = try read(staged)
        guard check == bytes,try BackupArchive(check,base:content.preferences).content == content else { throw corrupt }
        guard rename(staged.path,url.path) == 0 else { throw AgendaIssue("无法保存到所选位置，原备份已保留。") }
    }
}

struct RestorePreview {
    let archive: BackupArchive
    let before: BackupContent
    let file: AgendaFile
    let sourceURL: URL
    let sourceDigest: String
    let count,unrecognized: Int
    let clearsAgenda: Bool
    let writerID:String?

    @MainActor init(_ url:URL,model:ClockModel) throws {
        model.reloadAgenda()
        file = model.agenda
        try file.verify()
        before = BackupContent(model)
        writerID = model.connections.links.first(where:\.writable)?.id
        sourceURL = url
        let bytes = try BackupArchive.read(url)
        sourceDigest = BackupArchive.digest(bytes)
        archive = try BackupArchive(bytes,base:before.preferences)
        let imported = AgendaImport(String(decoding:archive.content.agenda ?? Data(),as:UTF8.self),existing:[])
        count = imported.additions.count
        unrecognized = imported.invalidLines.count + imported.duplicates
        clearsAgenda = archive.content.agenda != nil && count == 0 && !(file.originalData ?? Data()).isEmpty
    }
}

@MainActor
extension ClockModel {
    private func recoverySlot(_ alternate:Bool) -> URL {
        agenda.url.deletingLastPathComponent().appendingPathComponent(alternate ? "还原前-2.tickumo" : "还原前.tickumo")
    }
    var recoveryFile:URL { recoverySlot(alternateRecovery) }

    func exportBackup(to url:URL) throws {
        let path = url.resolvingSymlinksInPath().standardizedFileURL
        let folder = agenda.url.deletingLastPathComponent().resolvingSymlinksInPath().standardizedFileURL
        guard path.pathExtension.lowercased() == "tickumo",
              path != recoverySlot(true).resolvingSymlinksInPath(),path != recoverySlot(false).resolvingSymlinksInPath(),
              path != agenda.url.resolvingSymlinksInPath(),
              path != folder.appendingPathComponent("calendar-links.v1") else {
            throw AgendaIssue("请选择单独的 .tickumo 备份文件。")
        }
        reloadAgenda()
        try agenda.withVerifiedLock { try BackupArchive.write(BackupContent(self),to:url) }
    }

    func restoreBackup(_ preview:RestorePreview,allowClear:Bool = false,
                       readBack:(URL) throws -> Data = { try Data(contentsOf:$0) }) throws {
        guard !connections.busy,!connections.locked, !refreshing else {
            throw AgendaIssue("请等日历更新结束或解锁连接后再还原。")
        }
        guard !preview.clearsAgenda || allowClear else { throw AgendaIssue("还原会清空现有日程，请单独确认。") }
        let prior = connections.links.first(where:\.writable)
        guard prior?.id == preview.writerID, preview.file.url == agenda.url,
              BackupContent(self) == preview.before,
              try BackupArchive.digest(BackupArchive.read(preview.sourceURL)) == preview.sourceDigest else {
            throw AgendaIssue("备份或本机数据已变动，请重新预览。")
        }
        let restored = preview.archive.content
        try preview.file.withVerifiedLock {
            // Undoing a restore must not overwrite its source, even if a later step fails.
            let other = preview.sourceURL.resolvingSymlinksInPath().standardizedFileURL ==
                        recoverySlot(false).resolvingSymlinksInPath().standardizedFileURL
            try BackupArchive.write(preview.before,to:recoverySlot(other))
            alternateRecovery = other
            let old = preview.file.originalData
            if let old, restored.agenda != nil {
                try old.write(to:agenda.url.appendingPathExtension("bak"),options:.atomic)
            }
            try connections.pauseForRestore()
            do {
                try preview.file.verify()
                if let bytes = restored.agenda, bytes != old {
                    try bytes.write(to:agenda.url,options:.atomic)
                    do {
                        guard try readBack(agenda.url) == bytes else { throw BackupArchive.corrupt }
                    } catch {
                        // Do not replace an unrelated external edit during recovery.
                        if let current = try? Data(contentsOf:agenda.url), current != bytes {
                            throw AgendaIssue("日程文件被外部修改，原数据已另存为还原前备份。")
                        }
                        if let old { try old.write(to:agenda.url,options:.atomic) }
                        else { try FileManager.default.removeItem(at:agenda.url) }
                        throw error
                    }
                }
            } catch {
                if (try? preview.file.verify()) != nil { try connections.undoPause(prior) }
                throw error
            }
            // Only validated values remain. No network calls or user prompts inside the transaction.
            install(restored.preferences,overrides:restored.overrides)
        }
    }
}
