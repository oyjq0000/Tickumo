import Foundation
import Darwin

/// The watcher runs the installed executable without starting AppKit, opening
/// calendars or accepting paths. It can only be started by that same executable.
enum UpdateRestart {
    static let watching = "--finish-mac-update"
    static let updated = "--mac-update-started"
    static let restored = "--mac-update-restored"
    static let ack = Data([0x54])

    private static func waitForAck(_ handle: FileHandle, milliseconds: Int32) -> Bool {
        var descriptor = pollfd(fd:handle.fileDescriptor,events:Int16(POLLIN),revents:0)
        return poll(&descriptor,1,milliseconds) > 0 && handle.readData(ofLength:1) == ack
    }

    static func announceStart() {
        if CommandLine.arguments.dropFirst().first == updated {
            try? FileHandle.standardOutput.write(contentsOf:ack)
            _ = dup2(FileHandle.nullDevice.fileDescriptor, STDOUT_FILENO)
        }
    }

    private static func child(_ app: URL, _ args: [String]) -> Process {
        let task = Process()
        task.executableURL = app.appendingPathComponent("Contents/MacOS/Tickumo")
        task.arguments = args
        task.standardInput = FileHandle.nullDevice
        task.standardOutput = FileHandle.nullDevice
        task.standardError = FileHandle.nullDevice
        task.currentDirectoryURL = app.deletingLastPathComponent()
        return task
    }

    /// Wait for the helper before asking the main app to exit. A cancelled
    /// download, a closed window or a new draft must leave both paths intact.
    static func arm(_ job: StagedApplication) throws -> FileHandle {
        let watcher = child(job.target,[watching,job.id.uuidString,job.version.description])
        let control = Pipe(), ready = Pipe()
        watcher.standardInput = control
        watcher.standardOutput = ready
        try watcher.run()
        let ok = waitForAck(ready.fileHandleForReading,milliseconds:6000)
        guard ok,watcher.isRunning else {
            try? control.fileHandleForWriting.close()
            throw AgendaIssue("无法启动更新助手，已取消本次重启。")
        }
        return control.fileHandleForWriting
    }

    static func runWatcher() -> Int32 {
        let args = CommandLine.arguments
        let parent = getppid()
        var path = [CChar](repeating:0,count:4096)
        var parentFile = stat(), installed = stat()
        // Darwin reports /private/var while Foundation may use /var for the same file.
        guard args.count == 4, args[1] == watching, parent > 1,
              proc_pidpath(parent,&path,4096) > 0,
              let executable = Bundle.main.executableURL,
              stat(String(cString:path),&parentFile) == 0, stat(executable.path,&installed) == 0,
              parentFile.st_dev == installed.st_dev, parentFile.st_ino == installed.st_ino,
              let id = UUID(uuidString:args[2]), let version = MacVersion(args[3]) else { return 2 }
        let job = StagedApplication(target:Bundle.main.bundleURL.resolvingSymlinksInPath(),id:id,version:version)
        guard (try? FileHandle.standardOutput.write(contentsOf:ack)) != nil,
              waitForAck(.standardInput,milliseconds:30000) else { return 3 }
        let deadline = Date().addingTimeInterval(25)
        while kill(parent,0) == 0 && Date() < deadline { usleep(100000) }
        guard kill(parent,0) != 0 else { job.discard(); return 4 }
        return finish(job)
    }

    static func finish(_ job: StagedApplication, timeout: Int32 = 30000) -> Int32 {
        do {
            try job.validate()
            let result = try job.exchange { app in
                let launch = child(app,[updated])
                let ready = Pipe()
                launch.standardOutput = ready
                do { try launch.run() } catch { return false }
                if waitForAck(ready.fileHandleForReading,milliseconds:timeout), launch.isRunning { return true }
                // This PID was created solely for this handoff. Never stop another copy.
                if launch.isRunning {
                    launch.terminate()
                    let end = Date().addingTimeInterval(3)
                    while launch.isRunning && Date() < end { usleep(50000) }
                    if launch.isRunning { _ = kill(launch.processIdentifier,SIGKILL) }
                }
                launch.waitUntilExit()
                return false
            }
            switch result {
            case .updated: job.discard(); return 0
            case .needsRecovery: return 5 // Keep the original bundle in the private sibling folder.
            case .restored: break
            }
        } catch {
            // Validation or the initial atomic exchange failed. The installed app is still in place.
        }
        job.discard()
        do { try child(job.target,[restored]).run(); return 1 } catch { return 6 }
    }
}
