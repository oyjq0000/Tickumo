import Foundation
import CryptoKit

struct MacVersion: Comparable, CustomStringConvertible {
    let parts: [Int]
    init?(_ value: String) {
        let words = value.split(separator: ".", omittingEmptySubsequences: false)
        guard words.count == 3 else { return nil }
        let numbers = words.compactMap { Int($0) }
        guard numbers.count == 3, numbers.allSatisfy({ (0...9999).contains($0) }),
              numbers.map(String.init).joined(separator: ".") == value else { return nil }
        parts = numbers
    }
    static func < (lhs: Self, rhs: Self) -> Bool { lhs.parts.lexicographicallyPrecedes(rhs.parts) }
    var description: String { parts.map(String.init).joined(separator: ".") }
}

struct MacRelease: Equatable {
    static let repository = "https://github.com/oyjq0000/Tickumo"
    static let releases = URL(string:repository + "/releases")!
    static let feed = URL(string:"https://api.github.com/repos/oyjq0000/Tickumo/releases?per_page=100")!
    static let prefix = "macos-v"
    static let maximumSize = 96 * 1024 * 1024
    static let current = Bundle.main.object(forInfoDictionaryKey:"CFBundleShortVersionString") as? String ?? "0.0.0"
    let version: MacVersion
    let notes: String
    let digest: String?
    let size: Int
    var tag: String { Self.prefix + version.description }
    var fileName: String { "tickumo-" + tag + ".dmg" }
    var page: URL { URL(string: Self.repository + "/releases/tag/" + tag)! }
    var package: URL { URL(string:Self.repository + "/releases/download/" + tag + "/" + fileName)! }

    private struct Listing: Decodable {
        struct Asset: Decodable {
            let name: String
            let browser_download_url: String
            let digest: String?
            let size: Int
            let state: String
        }
        let draft, prerelease: Bool
        let tag_name, html_url: String
        let body: String?
        let assets: [Asset]
    }

    static func plainNotes(_ input: String) -> String {
        let stripped = input.prefix(16000).unicodeScalars.filter { scalar in
            scalar == "\n" || (!CharacterSet.controlCharacters.contains(scalar) &&
                !(0x202a...0x202e).contains(scalar.value) && !(0x2066...0x2069).contains(scalar.value))
        }
        return String(stripped).components(separatedBy:"\n").compactMap { line -> String? in
            var text = line.trimmingCharacters(in:.whitespaces)
            if text.isEmpty || text.hasPrefix("**Full Changelog**") { return nil }
            text = text.trimmingCharacters(in:CharacterSet(charactersIn:"# "))
                .replacingOccurrences(of:"**",with:"").replacingOccurrences(of:"\u{60}",with:"")
            if text.hasPrefix("- ") || text.hasPrefix("* ") { text = "•  " + text.dropFirst(2) }
            return text
        }.joined(separator:"\n")
    }

    /// Use only the Mac tag namespace. A missing signature must never cause a silent downgrade.
    static func latest(_ bytes: Data) throws -> MacRelease? {
        guard bytes.count <= 6*1024*1024, let rows = try? JSONDecoder().decode([Listing].self,from:bytes) else {
            throw AgendaIssue("无法读取 GitHub 发布信息，请稍后重试。")
        }
        var best: MacRelease?
        for row in rows where !row.draft && !row.prerelease && row.tag_name.hasPrefix(prefix) {
            guard let v = MacVersion(String(row.tag_name.dropFirst(prefix.count))),
                  best == nil || v > best!.version else { continue }
            let info = MacRelease(version:v, notes:plainNotes(row.body ?? ""),digest:nil,size:0)
            guard info.page.absoluteString == row.html_url else { continue }
            best = info
            func asset(_ suffix: String) -> Listing.Asset? {
                let matches = row.assets.filter { $0.name == info.fileName + suffix }
                guard matches.count == 1, let a = matches.first, a.state == "uploaded",
                      a.browser_download_url == info.package.absoluteString + suffix else { return nil }
                return a
            }
            guard let dmg = asset(""), (1...maximumSize).contains(dmg.size),
                  let hash = dmg.digest, hash.hasPrefix("sha256:"),
                  let sidecar = asset(".sha256"), (1...1024).contains(sidecar.size),
                  let signature = asset(".sig"), (1...1024).contains(signature.size) else { continue }
            let digest = hash.dropFirst(7).lowercased()
            guard digest.utf8.count == 64, digest.allSatisfy({ $0.isASCII && $0.isHexDigit }) else { continue }
            best = MacRelease(version:v,notes:info.notes,digest:digest,size:dmg.size)
        }
        return best
    }

    func validateSidecars(_ checksum: Data, _ signature: Data) throws -> Data {
        guard let digest, checksum.count <= 1024, signature.count <= 1024,
              let text = String(data:checksum,encoding:.utf8)?.trimmingCharacters(in:.newlines),
              text == digest + "  " + fileName,
              let encoded = String(data:signature,encoding:.utf8)?.trimmingCharacters(in:.newlines),
              let bytes = Data(base64Encoded:encoded), bytes.count == 64 else {
            throw AgendaIssue("更新包的校验文件或签名不完整，已停止。")
        }
        return bytes
    }

    func verify(_ bytes: Data, signature: Data, publicKey: Data) throws {
        guard bytes.count == size, (1...Self.maximumSize).contains(size),
              let digest, SHA256.hash(data:bytes).map({ String(format:"%02x",$0) }).joined() == digest,
              let key = try? Curve25519.Signing.PublicKey(rawRepresentation:publicKey),
              key.isValidSignature(signature,for:bytes) else {
            throw AgendaIssue("更新包大小、SHA-256 或发布签名不匹配，已停止安装。")
        }
    }
}

struct UpdateSource {
    var fetch: @Sendable (URL, Int) async throws -> Data = { url,limit in
        try await UpdateTransfer.download(url,limit:limit)
    }
    func latest() async throws -> MacRelease? {
        try MacRelease.latest(await fetch(MacRelease.feed,6*1024*1024))
    }

    func package(for release: MacRelease, publicKey: Data) async throws -> Data {
        guard release.digest != nil, (1...MacRelease.maximumSize).contains(release.size) else {
            throw AgendaIssue("缺少完整的安装校验信息，请查看发布页。")
        }
        let url = release.package
        let checksum = try await fetch(url.appendingPathExtension("sha256"),1024)
        let signed = try await fetch(url.appendingPathExtension("sig"),1024)
        let signature = try release.validateSidecars(checksum,signed)
        try Task.checkCancellation()
        let bytes = try await fetch(url,release.size)
        try Task.checkCancellation()
        try release.verify(bytes,signature:signature,publicKey:publicKey)
        return bytes
    }
}

final class UpdateTransfer: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    // The session invokes callbacks on a serial operation queue.
    private let limit: Int
    private var redirects = 0
    init(limit: Int) { self.limit = limit }

    static func allowedRedirect(_ url: URL) -> Bool {
        url.scheme == "https" && (url.port ?? 443) == 443 && url.user == nil && url.password == nil &&
            url.fragment == nil && ["release-assets.githubusercontent.com","objects.githubusercontent.com"].contains(url.host)
    }

    func urlSession(_ session: URLSession,task: URLSessionTask,willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest,completionHandler: @escaping (URLRequest?) -> Void) {
        redirects += 1
        guard task.originalRequest?.url != MacRelease.feed, redirects <= 2,
              let url = request.url, Self.allowedRedirect(url) else { completionHandler(nil); return }
        completionHandler(request)
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask,didFinishDownloadingTo location: URL) {}
    func urlSession(_ session: URLSession,downloadTask: URLSessionDownloadTask,didWriteData bytesWritten: Int64,
                    totalBytesWritten: Int64,totalBytesExpectedToWrite: Int64) {
        if totalBytesWritten > limit || totalBytesExpectedToWrite > limit { downloadTask.cancel() }
    }

    static func download(_ url: URL, limit: Int) async throws -> Data {
        let config = URLSessionConfiguration.ephemeral
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil
        config.urlCache = nil
        config.timeoutIntervalForRequest = 25
        config.timeoutIntervalForResource = 180
        let delegate = UpdateTransfer(limit:limit)
        let session = URLSession(configuration:config,delegate:delegate,delegateQueue:nil)
        defer { session.invalidateAndCancel() }
        var request = URLRequest(url:url,cachePolicy:.reloadIgnoringLocalCacheData)
        request.setValue("Tickumo-macOS/" + MacRelease.current, forHTTPHeaderField:"User-Agent")
        let (file,response) = try await session.download(for:request)
        defer { try? FileManager.default.removeItem(at:file) }
        guard let http = response as? HTTPURLResponse else { throw URLError(.badServerResponse) }
        if [403,429].contains(http.statusCode) { throw AgendaIssue("GitHub 请求受限，请稍后再试。") }
        guard http.statusCode == 200, response.expectedContentLength <= limit else {
            throw AgendaIssue("无法获取发布文件，请稍后重试或前往发布页。")
        }
        let reader = try FileHandle(forReadingFrom:file)
        defer { try? reader.close() }
        let data = try reader.read(upToCount:limit+1) ?? Data()
        guard data.count <= limit else { throw AgendaIssue("更新数据过大，已停止。") }
        return data
    }
}
