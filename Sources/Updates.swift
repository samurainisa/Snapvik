import Foundation
import CryptoKit
import CoreServices
import os

enum UpdateError: LocalizedError, Equatable {
    case signature, manifest, size, checksum, source, unavailable, storage

    var errorDescription: String? {
        switch self {
        case .signature: "Не удалось подтвердить подпись выпуска. Загрузка заблокирована."
        case .manifest: "Не удалось прочитать описание выпуска. Проверьте обновления позже."
        case .size: "Размер файла не совпадает с ожидаемым. Загрузка остановлена."
        case .checksum: "Контрольная сумма SHA-256 не совпадает. Архив не сохранён."
        case .source: "Неожиданный адрес загрузки. Соединение остановлено."
        case .unavailable: "Не удалось получить файл с GitHub. Проверьте подключение и повторите попытку."
        case .storage: "Не удалось сохранить ZIP. Проверьте свободное место и доступ к папке."
        }
    }
}

/// Release tags are exactly vX.Y.Z. Never put unchecked strings into URLs.
struct ReleaseVersion: Comparable, CustomStringConvertible {
    private let parts: [Int]
    let description: String

    init?(_ text: String) {
        let fields = text.split(separator: ".", omittingEmptySubsequences: false)
        guard fields.count == 3, fields.allSatisfy({ field in
            !field.isEmpty && (field == "0" || !field.hasPrefix("0")) &&
            field.utf8.allSatisfy { (48...57).contains($0) }
        }) else { return nil }
        parts = fields.compactMap { Int($0) }
        guard parts.count == 3, parts.allSatisfy({ $0 <= 65_534 }) else { return nil }
        description = text
    }

    static func < (lhs: Self, rhs: Self) -> Bool { lhs.parts.lexicographicallyPrecedes(rhs.parts) }
}

enum UpdateLinks {
    static let project = "https://github.com/samurainisa/Snapvik"
    static let manifest = URL(string: "\(project)/releases/latest/download/updates.json")!
    static let latest = URL(string: "\(project)/releases/latest")!
    static let platform = "macos-arm64"

    static func feedback(bug: Bool, installed: ReleaseVersion) -> URL {
        let form = bug ? "bug.yml" : "idea.yml"
        return URL(string: "\(project)/issues/new?template=\(form)&version=\(installed)&platform=\(platform)")!
    }

    // GitHub resolves /latest through the release tag and then issues a signed CDN redirect.
    static func allowed(_ url: URL, for source: URL) -> Bool {
        guard url.scheme == "https", url.user == nil, url.password == nil, url.fragment == nil,
              url.port == nil || url.port == 443 else { return false }
        switch url.host {
        case "github.com":
            guard url.query == nil else { return false }
            if url == manifest { return source == manifest }
            let prefix = "\(project)/releases/download/v"
            let address = url.absoluteString
            guard address.hasPrefix(prefix),
                  let tag = address.dropFirst(prefix.count).split(separator: "/").first,
                  let version = ReleaseVersion(String(tag)) else { return false }
            if source == manifest { return address == "\(prefix)\(version)/updates.json" }
            return url == source && address == "\(prefix)\(version)/Snapvik-\(version)-\(platform).zip"
        case "release-assets.githubusercontent.com", "objects.githubusercontent.com":
            return url.path.hasPrefix("/github-production-release-asset/") && !url.pathComponents.contains("..")
        default: return false
        }
    }
}

struct SignedRelease {
    struct Asset: Decodable {
        let name: String
        let size: Int
        let sha256: String
    }

    private struct Envelope: Decodable {
        let payload: Data
        let signature: Data
    }

    private struct Payload: Decodable {
        let schema: Int
        let version: String
        let notes: String
        let assets: [String: Asset]
    }

    static let manifestLimit = 128 * 1024
    static let archiveLimit = 64 * 1024 * 1024
    let version: ReleaseVersion
    let notes: String
    let archive: Asset
    var releaseURL: URL { URL(string: "\(UpdateLinks.project)/releases/tag/v\(version)")! }
    var downloadURL: URL { URL(string: "\(UpdateLinks.project)/releases/download/v\(version)/\(archive.name)")! }

    private init(version: ReleaseVersion, notes: String, archive: Asset) {
        self.version = version
        self.notes = notes
        self.archive = archive
    }

    static func publicKey(at url: URL?) throws -> P256.Signing.PublicKey {
        guard let url, let encoded = try? String(contentsOf: url, encoding: .utf8),
              let der = Data(base64Encoded: encoded.trimmingCharacters(in: .whitespacesAndNewlines)),
              let key = try? P256.Signing.PublicKey(derRepresentation: der)
        else { throw UpdateError.signature }
        return key
    }

    static func verify(_ data: Data, key: P256.Signing.PublicKey, installed: ReleaseVersion) throws -> Self? {
        guard data.count <= manifestLimit else { throw UpdateError.size }
        let decoder = JSONDecoder()
        guard let envelope = try? decoder.decode(Envelope.self, from: data),
              let signature = try? P256.Signing.ECDSASignature(derRepresentation: envelope.signature),
              key.isValidSignature(signature, for: envelope.payload)
        else { throw UpdateError.signature }
        guard !envelope.payload.contains(0), String(data: envelope.payload, encoding: .utf8) != nil,
              let info = try? decoder.decode(Payload.self, from: envelope.payload),
              info.schema == 1, let version = ReleaseVersion(info.version), info.notes.unicodeScalars.count <= 4096,
              let archive = info.assets[UpdateLinks.platform],
              archive.name == "Snapvik-\(version)-\(UpdateLinks.platform).zip",
              (1...archiveLimit).contains(archive.size),
              archive.sha256.utf8.count == 64,
              archive.sha256.utf8.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) })
        else { throw UpdateError.manifest }
        guard version > installed else { return nil }
        return Self(version: version, notes: info.notes, archive: archive)
    }

    func verifyArchive(_ data: Data) throws {
        guard data.count == archive.size else { throw UpdateError.size }
        let digest = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        guard digest == archive.sha256 else { throw UpdateError.checksum }
    }

    // Stage on the destination volume. Keep the existing file intact until both
    // integrity verification and macOS download quarantine have succeeded.
    func save(_ data: Data, to destination: URL) throws {
        try verifyArchive(data)
        guard destination.isFileURL, destination.pathExtension.lowercased() == "zip" else { throw UpdateError.storage }
        let fm = FileManager.default
        do {
            let folder = try fm.url(for: .itemReplacementDirectory, in: .userDomainMask,
                                    appropriateFor: destination, create: true)
            defer { try? fm.removeItem(at: folder) }
            var staged = folder.appendingPathComponent(archive.name)
            try data.write(to: staged, options: .withoutOverwriting)
            var metadata = URLResourceValues()
            metadata.quarantineProperties = [
                kLSQuarantineTypeKey as String: kLSQuarantineTypeWebDownload,
                kLSQuarantineDataURLKey as String: downloadURL,
                kLSQuarantineOriginURLKey as String: releaseURL
            ]
            try staged.setResourceValues(metadata)
            staged.removeAllCachedResourceValues()
            guard try staged.resourceValues(forKeys: [.quarantinePropertiesKey]).quarantineProperties != nil
            else { throw UpdateError.storage }
            try Task.checkCancellation()
            if fm.fileExists(atPath: destination.path) {
                let kind = try destination.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey])
                guard kind.isRegularFile == true, kind.isSymbolicLink != true else { throw UpdateError.storage }
                _ = try fm.replaceItemAt(destination, withItemAt: staged, options: .usingNewMetadataOnly)
            } else {
                try fm.moveItem(at: staged, to: destination)
            }
        } catch { throw UpdateError.storage }
    }
}

/// Applies to the signed manifest and to the one package named in it.
private final class GitHubRedirects: NSObject, URLSessionTaskDelegate {
    let source: URL
    private let hops = OSAllocatedUnfairLock(initialState: 0)
    init(source: URL) { self.source = source }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        let count = hops.withLock { $0 += 1; return $0 }
        guard count <= 5, [301, 302, 303, 307, 308].contains(response.statusCode),
              let url = request.url, UpdateLinks.allowed(url, for: source),
              request.httpMethod == "GET"
        else { completionHandler(nil); return }
        completionHandler(request)
    }
}

enum UpdateTransfer {
    static func manifest() async throws -> Data {
        try await fetch(UpdateLinks.manifest, size: nil) { _ in }
    }

    static func download(_ release: SignedRelease, to destination: URL, progress: @Sendable (Double) async -> Void) async throws {
        let data = try await fetch(release.downloadURL, size: release.archive.size, progress: progress)
        try Task.checkCancellation()
        try release.save(data, to: destination)
    }

    private static func fetch(_ url: URL, size: Int?, progress: @Sendable (Double) async -> Void) async throws -> Data {
        guard UpdateLinks.allowed(url, for: url), url.host == "github.com" else { throw UpdateError.source }
        let config = URLSessionConfiguration.ephemeral
        config.urlCache = nil
        config.httpCookieStorage = nil
        config.urlCredentialStorage = nil
        config.requestCachePolicy = .reloadIgnoringLocalCacheData
        config.timeoutIntervalForRequest = size == nil ? 12 : 25
        config.timeoutIntervalForResource = size == nil ? 25 : 180
        config.httpAdditionalHeaders = ["Accept-Encoding": "identity", "User-Agent": "Snapvik"]
        let session = URLSession(configuration: config, delegate: GitHubRedirects(source: url), delegateQueue: nil)
        defer { session.invalidateAndCancel() }
        let (bytes, response) = try await session.bytes(from: url)
        guard let http = response as? HTTPURLResponse, let target = http.url,
              UpdateLinks.allowed(target, for: url), !(300...399).contains(http.statusCode)
        else { throw UpdateError.source }
        guard http.statusCode == 200 else { throw UpdateError.unavailable }
        let limit = size ?? SignedRelease.manifestLimit
        let declared = response.expectedContentLength
        guard declared <= limit, declared < 0 || size == nil || declared == limit else { throw UpdateError.size }
        var result = Data()
        result.reserveCapacity(limit)
        for try await byte in bytes {
            guard result.count < limit else { throw UpdateError.size }
            result.append(byte)
            if result.count.isMultiple(of: 65_536) {
                try Task.checkCancellation()
                if let size { await progress(Double(result.count) / Double(size)) }
            }
        }
        try Task.checkCancellation()
        if let size, result.count != size { throw UpdateError.size }
        return result
    }
}
