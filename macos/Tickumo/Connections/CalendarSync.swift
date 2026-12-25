import Foundation
import CryptoKit

enum SyncChange: Equatable {
    case create(String,String,Date? = nil)
    case update(String,String)
    case delete(String)
}

struct SyncReview: Equatable {
    let proof: String
    let upload, download, updates, localDeletes, remoteDeletes: Int
    var removals: [String]
    var text: String {
        "上传 \(upload) 项，下载 \(download) 项，更新云端 \(updates) 项。\n移除本地旧记录 \(localDeletes) 项，删除云端 \(remoteDeletes) 项。"
    }
}

struct SyncPlan {
    var actions = [SyncChange]()
    var remove = Set<String>()
    var insert = Set<String>()
    var review: SyncReview?
    var remoteRemovals = 0
    var conflicts = 0

    static func digest(_ parts:[String]) -> String {
        var sha = SHA256()
        for text in parts {
            sha.update(data:Data("\(text.utf8.count):".utf8))
            sha.update(data:Data(text.utf8))
        }
        return sha.finalize().map { String(format:"%02x",$0) }.joined()
    }

    init(_ link:CalendarLink, file:AgendaFile, pull:CalendarPull) throws {
        try file.verify()
        let local = Set(file.entries.filter(\.syncEligible).map(\.line))
        let previous = Set(link.records.values.map(\.line)).subtracting([""])
        let newLocal = local.subtracting(previous)
        let remote = pull.remote
        let counts = Dictionary(grouping:remote.values,by:{ $0.record.line }).mapValues(\.count)
        let priorCounts = Dictionary(grouping:link.records.values,by:\.line).mapValues(\.count)
        var edits = [String:String](), deletes = [String](), retain = Set<String>()
        let trusted = link.editVersion == file.fingerprint ? link.edits :
            file.bridgeEdits(since:link.syncedVersion,previous:previous)
        var removedByServer = 0
        for id in link.records.keys.sorted() {
            guard let old = link.records[id], !old.line.isEmpty else { continue }
            guard let item = remote[id] else {
                if local.contains(old.line) { remove.insert(old.line); removedByServer += 1 }
                continue
            }
            let line = item.record.line
            if line.isEmpty {
                // A meeting, unsupported series or invitation now belongs to the remote calendar.
                if local.contains(old.line) { remove.insert(old.line); removedByServer += 1 }
                continue
            }
            if line != old.line {
                if local.contains(old.line) { remove.insert(old.line) }
                else if !local.contains(line) { conflicts += 1 }
                retain.insert(line)
                continue
            }
            if local.contains(line) { retain.insert(line); continue }
            let unchanged = old.revision == item.record.revision && !old.revision.isEmpty &&
                counts[line] == 1 && priorCounts[line] == 1
            let canPatch: Bool
            if link.kind == .feishu, let oldEntry = AgendaEntry.parse(line), oldEntry.rule.annual,
               let replacement = trusted[line].flatMap(AgendaEntry.parse) {
                canPatch = CalendarWire.sameTimes(oldEntry,replacement)
            } else { canPatch = true }
            if let next = trusted[line], canPatch, newLocal.contains(next), counts[next] == nil,
               !edits.values.contains(next), unchanged && item.canChange {
                edits[id] = next
                retain.insert(next)
            } else if unchanged && item.canRemove && newLocal.isEmpty && trusted[line] == nil && file.exists && file.warning == nil {
                deletes.append(id)
            } else {
                retain.insert(line)
                conflicts += 1
            }
        }
        for (id,item) in remote where link.records[id]?.line.isEmpty != false && !item.record.line.isEmpty {
            retain.insert(item.record.line)
        }
        remove.subtract(retain)
        insert = retain.subtracting(local)
        var creates = [String]()
        var existingStarts = [String:Set<Date>]()
        if link.recoveryStarts != nil {
            for item in remote.values {
                if let start = item.record.startUTC { existingStarts[item.record.line,default:[]].insert(start) }
            }
        }
        for line in newLocal.sorted() {
            if link.kind == .feishu, let starts = link.recoveryStarts?[line], !starts.isEmpty,
               let item = AgendaEntry.parse(line), !item.rule.annual {
                for start in starts.subtracting(existingStarts[line] ?? []).sorted() {
                    let key = String(Self.digest([link.id,link.endpoint,line,String(start.timeIntervalSince1970)]).prefix(32))
                    actions.append(.create(key,line,start))
                    creates.append(key)
                }
            } else if !retain.contains(line) {
                let key = String(Self.digest([link.id,line]).prefix(32))
                actions.append(.create(key,line))
                creates.append(key)
            }
        }
        for id in edits.keys.sorted() { actions.append(.update(id,edits[id]!)) }
        for id in deletes { actions.append(.delete(id)) }
        remoteRemovals = deletes.count
        let needsReview = link.restored == true || link.lastSuccess == nil || !deletes.isEmpty || removedByServer > 0 ||
            !file.exists || file.warning != nil
        if needsReview && (!actions.isEmpty || !remove.isEmpty || !insert.isEmpty) {
            var evidence = [link.id,link.endpoint,link.zone,file.fingerprint]
            for map in [link.records, remote.mapValues(\.record)] {
                for key in map.keys.sorted() {
                    let r = map[key]!
                    evidence += [key,r.line,r.revision,r.path,r.startUTC.map { String($0.timeIntervalSince1970) } ?? ""]
                }
            }
            evidence += creates + deletes + remove.sorted() + insert.sorted()
            for id in edits.keys.sorted() { evidence += [id,edits[id]!] }
            review = SyncReview(proof:Self.digest(evidence), upload:creates.count,download:insert.count,
                updates:edits.count,localDeletes:remove.count,remoteDeletes:deletes.count,
                removals:remove.sorted().map { "本地 · " + $0 } + deletes.compactMap { remote[$0].map { "云端 · " + $0.record.line } })
        }
    }

    func apply(to file:inout AgendaFile, preview:Bool = false) throws {
        let changes = try insert.sorted().map { row -> AgendaEntry in
            guard let entry = AgendaEntry.parse(row), entry.syncEligible && entry.line == row else {
                throw AgendaIssue("远端记录格式有误，本轮未合并。")
            }
            return entry
        }
        if !remove.isEmpty || !changes.isEmpty { try file.commit(removing:remove,adding:changes,preview:preview) }
        else { try file.verify() }
    }

    /// Never advance the baseline to unseen remote edits that raced this round.
    func verify(before:CalendarPull,after:CalendarPull) throws {
        // A change inside a wall minute (including the other 01:30) is still a remote edit.
        var checkStarts = before.remote
        for op in actions {
            switch op {
            case .delete(let id): checkStarts[id] = nil
            case .update(let id, let line):
                if let old = checkStarts[id].flatMap({ AgendaEntry.parse($0.record.line) }),
                   let updated = AgendaEntry.parse(line), !CalendarWire.sameTimes(old,updated) {
                    checkStarts[id] = nil
                }
            case .create: break
            }
        }
        guard checkStarts.allSatisfy({ after.remote[$0.key]?.record.startUTC == $0.value.record.startUTC })
        else { throw AgendaIssue("远端开始时间已变化，请重新同步。") }
        var expected = before.remote.mapValues { $0.record.line }
        var created = [String]()
        var verifiedStarts = [String:Set<Date>]()
        for (id,item) in after.remote where before.remote[id] == nil {
            if let stamp = item.record.startUTC { verifiedStarts[item.record.line,default:[]].insert(stamp) }
        }
        for change in actions {
            switch change {
            case .create(_,let line,let exact):
                if let exact, !verifiedStarts[line,default:[]].contains(exact) {
                    throw AgendaIssue("重建日历的开始时间与原记录不符，请重新核对。")
                }
                created.append(line)
            case .update(let id,let line): expected[id] = line
            case .delete(let id): expected[id] = nil
            }
        }
        let additional = after.remote.filter { expected[$0.key] == nil }.map { $0.value.record.line }
        guard expected.allSatisfy({ after.remote[$0.key]?.record.line == $0.value }),
              additional.sorted() == created.sorted() else {
            throw AgendaIssue("远端内容在同步时发生变化，未覆盖本地文件，请重新同步。")
        }
    }
}

struct SyncOutcome {
    var link: CalendarLink
    var plan: SyncPlan?
    var pending: SyncReview?
}

struct CalendarSync {
    let http: CalendarHTTP
    let zone: TimeZone
    let today: Day

    func run(_ initial:CalendarLink, file:AgendaFile, approval:String?) async throws -> SyncOutcome {
        var link = initial
        if link.writable && link.zone != zone.identifier { throw AgendaIssue("主时区已改变，请恢复绑定时区 \(link.zone) 后再同步。") }
        let dav = DavClient(http:http, link:link)
        let feishu = FeishuClient(http:http,link:link)
        let token = link.kind == .feishu ? try await feishu.token() : ""
        func read() async throws -> CalendarPull {
            switch initial.kind {
            case .ics: return try await http.feed(initial,today:today,zone:zone)
            case .dav: return try await dav.pull(today:today,zone:zone)
            case .feishu: return try await feishu.pull(token:token,today:today,zone:zone)
            }
        }
        var pull = try await read()
        var plan: SyncPlan?
        if link.writable {
            guard link.kind != .ics else { throw AgendaIssue("ICS 仅支持只读订阅") }
            try file.verify()
            let next = try SyncPlan(link,file:file,pull:pull)
            if let pending = next.review, pending.proof != approval {
                return SyncOutcome(link:link,pending:pending)
            }
            guard approval == nil || next.review?.proof == approval else { throw AgendaIssue("确认范围已变更，请重新预览。") }
            var local = file
            try next.apply(to:&local,preview:true)
            for op in next.actions {
                try Task.checkCancellation()
                try file.verify()
                if link.kind == .dav { try await dav.apply(op,from:pull,today:today,zone:zone) }
                else { try await feishu.apply(op,from:pull,token:token,today:today,zone:zone) }
            }
            if !next.actions.isEmpty {
                let final = try await read()
                try next.verify(before:pull,after:final)
                pull = final
            }
            plan = next
            link.records = pull.remote.mapValues(\.record)
            link.restored = nil
            link.recoveryStarts = nil
            link.edits.removeAll()
            link.editVersion = nil
        }
        try Task.checkCancellation()
        link.sourceZone = zone.identifier
        link.items = pull.feed
        link.skipped = pull.skipped
        if link.name.isEmpty { link.name = pull.title.isEmpty ? "订阅日历" : pull.title }
        link.lastSuccess = Date()
        return SyncOutcome(link:link,plan:plan)
    }
}
