// Standalone simulated application. Never loads the real app, defaults or calendars.
import Foundation
import CryptoKit

let args = CommandLine.arguments
let bundle = Bundle.main.bundleURL.resolvingSymlinksInPath()
let work = URL(fileURLWithPath:ProcessInfo.processInfo.environment["TICKUMO_FIXTURE_DIR"]!).resolvingSymlinksInPath()
func mark(_ name: String) throws {
    try Data(MacRelease.current.utf8).write(to:work.appendingPathComponent(name),options:.atomic)
}
switch args[1] {
case UpdateRestart.watching: exit(UpdateRestart.runWatcher())
case UpdateRestart.updated:
    if MacRelease.current == "3.0.0" { exit(1) } // simulate a failed start
    try mark("boot")
    UpdateRestart.announceStart()
    usleep(500000)
case UpdateRestart.restored: try mark("restored")
case "prepare", "reject", "cancel":
    let version = MacVersion(args[2])!
    let dmg = work.appendingPathComponent(ProcessInfo.processInfo.environment["FIXTURE_DMG"]!)
    let image = try Data(contentsOf:dmg)
    let digest = SHA256.hash(data:image).map { String(format:"%02x",$0) }.joined()
    let tag = dmg.deletingPathExtension().lastPathComponent.dropFirst("tickumo-macos-v".count)
    let release = MacRelease(version:MacVersion(String(tag))!,notes:"",digest:digest,size:image.count)
    let signature = try release.validateSidecars(Data(contentsOf:dmg.appendingPathExtension("sha256")),
                                                 Data(contentsOf:dmg.appendingPathExtension("sig")))
    let pin = try StagedApplication.publicKey(bundle)
    try release.verify(image,signature:signature,publicKey:pin)
    do {
        let job = try StagedApplication.prepare(image:image,version:version,target:bundle)
        if args[1] == "reject" { job.discard(); exit(11) }
        let handle = try UpdateRestart.arm(job)
        if args[1] == "cancel" {
            try handle.close()
            job.discard()
            exit(0)
        }
        try handle.write(contentsOf:UpdateRestart.ack)
        try handle.close()
    } catch {
        if args[1] == "reject" { exit(0) }
        FileHandle.standardError.write(Data("Fixture staging failed \(error)\n".utf8))
        exit(12)
    }
default: exit(13)
}
