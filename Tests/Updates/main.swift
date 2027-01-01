import Foundation
import CryptoKit
import CoreServices

func check(_ value: Bool, _ why: String, line: Int = #line) {
    guard !value else { return }
    fputs("FAIL Tests/Updates/main.swift:\(line) — \(why)\n", stderr)
    exit(1)
}

func reject(_ expected: UpdateError, _ operation: () throws -> Void, line: Int = #line) {
    do {
        try operation()
        check(false, "Expected \(expected)", line: line)
    } catch { check(error as? UpdateError == expected, "Unexpected error: \(error)", line: line) }
}

let installed = ReleaseVersion("1.9.9")!
let temporaryKey = P256.Signing.PrivateKey()
let archive = Data("Synthetic package".utf8)
let checksum = SHA256.hash(data: archive).map { String(format: "%02x", $0) }.joined()

func signed(schema: Int = 1, version: String = "1.10.0", name: String? = nil, size: Int = archive.count,
            hash: String = checksum, platform: String = "macos-arm64", altered: Bool = false) throws -> Data {
    let asset: [String: Any] = ["name": name ?? "Snapvik-\(version)-macos-arm64.zip", "size": size, "sha256": hash]
    let manifest: [String: Any] = ["schema": schema, "version": version, "notes": "Тест", "assets": [platform: asset]]
    var body = try JSONSerialization.data(withJSONObject: manifest)
    let signature = try temporaryKey.signature(for: body)
    if altered { body.append(32) } // Still valid JSON, no longer the exact signed bytes.
    return try JSONSerialization.data(withJSONObject: [
        "payload": body.base64EncodedString(), "signature": signature.derRepresentation.base64EncodedString()
    ])
}

func verify(_ bytes: Data) throws -> SignedRelease? {
    try SignedRelease.verify(bytes, key: temporaryKey.publicKey, installed: installed)
}

for invalid in ["", "v2.0.0", "2..1", "2.0", "2.0.1.", "1.2.3-rc", "2.2.3+build", "０.0.1", "2.0.-1",
                "01.2.3", "2.0.02", " 2.0.0", "3.0.0\n", "2.0.1/path", "65535.0.0", "999999999999999999999.0.0"] {
    check(ReleaseVersion(invalid) == nil, "Invalid release version accepted")
    reject(.manifest) { _ = try verify(signed(version: invalid)) }
}
check(ReleaseVersion("0.0.0")! < installed && ReleaseVersion("65534.9.9")! > installed, "Numeric comparison")
check(try verify(signed(version: "1.9.9")) == nil, "Equal version")
check(try verify(signed(version: "1.9.8")) == nil, "Downgrade")
let release = try verify(signed())!
check(UpdateLinks.allowed(release.downloadURL, for: release.downloadURL), "Initial package URL blocked")
check(release.downloadURL.absoluteString == "https://github.com/samurainisa/Snapvik/releases/download/v1.10.0/Snapvik-1.10.0-macos-arm64.zip", "Download path")
check(release.releaseURL.absoluteString == "https://github.com/samurainisa/Snapvik/releases/tag/v1.10.0", "Release path")
try release.verifyArchive(archive)
reject(.signature) { _ = try verify(signed(altered: true)) }
reject(.signature) { _ = try verify(Data("{}".utf8)) }
reject(.signature) { _ = try SignedRelease.verify(signed(), key: P256.Signing.PrivateKey().publicKey, installed: installed) }
reject(.signature) { _ = try SignedRelease.publicKey(at: nil) }
reject(.manifest) { _ = try verify(signed(schema: 2)) }
reject(.manifest) { _ = try verify(signed(platform: "windows-x64")) }
reject(.manifest) { _ = try verify(signed(name: "../test.zip")) }
reject(.manifest) { _ = try verify(signed(name: "https://example.org/untrusted.zip")) }
reject(.manifest) { _ = try verify(signed(hash: checksum.uppercased())) }
reject(.manifest) { _ = try verify(signed(hash: "0")) }
reject(.manifest) { _ = try verify(signed(size: 0)) }
reject(.manifest) { _ = try verify(signed(size: SignedRelease.archiveLimit + 1)) }
reject(.size) { _ = try verify(Data(count: SignedRelease.manifestLimit + 1)) }
reject(.size) { try release.verifyArchive(archive.dropLast()) }
reject(.size) { try release.verifyArchive(archive + Data([0])) }
reject(.checksum) { try release.verifyArchive(Data(count: archive.count)) }

let cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/42/x?signature=xyz"
let tag = "https://github.com/samurainisa/Snapvik/releases/download/v1.10.0/updates.json"
for address in [cdn, tag, UpdateLinks.manifest.absoluteString] {
    check(UpdateLinks.allowed(URL(string: address)!, for: UpdateLinks.manifest), "Valid redirect blocked")
}
for address in ["http://github.com", cdn.replacingOccurrences(of: "https:", with: "http:"),
                "https://release-assets.githubusercontent.com.example.org/file", "file:///tmp/other.zip",
                "https://example.org", "https://github.com/samurainisa/Other/releases/latest/download/updates.json",
                tag + "?redirect=yes", tag.replacingOccurrences(of: "v1.10.0", with: "v1.10.0-rc"),
                cdn.replacingOccurrences(of: ".com/", with: ".com:8080/"),
                cdn.replacingOccurrences(of: "https://", with: "https://bad@")] {
    check(!UpdateLinks.allowed(URL(string: address)!, for: UpdateLinks.manifest), "Untrusted redirect")
}
check(!UpdateLinks.allowed(URL(string: tag)!, for: release.downloadURL), "Asset redirected to manifest")
for bug in [true, false] {
    let expected = UpdateLinks.project + "/issues/new?template=" + (bug ? "bug" : "idea") + ".yml&version=1.9.9&platform=macos-arm64"
    check(UpdateLinks.feedback(bug: bug, installed: installed).absoluteString == expected, "Feedback metadata")
}

// Interoperate with the repository's offline signer. Never use a release private key in tests.
let keyURL = URL(fileURLWithPath: "Resources/UpdatePublicKey.txt")
let fixture = try Data(contentsOf: URL(fileURLWithPath: "Tests/Updates/fixture.json"))
let fixtureKey = try SignedRelease.publicKey(at: keyURL)
let record = try SignedRelease.verify(fixture, key: fixtureKey, installed: ReleaseVersion("0.0.1")!)!
check(record.version.description == "0.0.2", "Fixture")
let sample = Data("Snapvik update fixture\n".utf8)
try record.verifyArchive(sample)
check(try SignedRelease.verify(fixture, key: fixtureKey, installed: installed) == nil, "Fixture offered as an update")

func saveTest() throws {
    let fm = FileManager.default
    let folder = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try fm.createDirectory(at: folder, withIntermediateDirectories: false)
    defer { try? fm.removeItem(at: folder) }
    let file = folder.appendingPathComponent(record.archive.name)
    try record.save(sample, to: file)
    check(try Data(contentsOf: file) == sample, "Contents changed")
    reject(.checksum) { try record.save(Data(count: sample.count), to: file) }
    check(try Data(contentsOf: file) == sample, "Bad archive overwrote existing file")
    let another = folder.appendingPathComponent("outside.zip")
    try fm.createSymbolicLink(at: another, withDestinationURL: file)
    reject(.storage) { try record.save(sample, to: another) }
    try record.save(sample, to: file)
    let metadata = try file.resourceValues(forKeys: [.quarantinePropertiesKey]).quarantineProperties
    check(metadata != nil, "Saved download has no macOS quarantine")
}
try saveTest()

@MainActor
func settingsTest() {
    let suite = "UpdateTests.\(UUID().uuidString)"
    let defaults = UserDefaults(suiteName: suite)!
    defer { defaults.removePersistentDomain(forName: suite) }
    let now = Date()
    check(UpdateCenter.waitUntilNextCheck(lastAttempt: nil, now: now) == 0, "First opt-in")
    check(UpdateCenter.waitUntilNextCheck(lastAttempt: now.addingTimeInterval(-3600), now: now) == 82_800, "Daily interval")
    check(UpdateCenter.waitUntilNextCheck(lastAttempt: now.addingTimeInterval(-90_000), now: now) == 0, "Past due")
    enum Reply { case valid, invalid, offline }
    var reply = Reply.valid
    var requests = 0
    func model() -> UpdateCenter {
        UpdateCenter(defaults: defaults, version: "0.0.1", keyURL: keyURL) {
            requests += 1
            switch reply {
            case .valid: return fixture
            case .invalid: return Data("corrupted".utf8)
            case .offline: throw URLError(.notConnectedToInternet)
            }
        }
    }
    let fresh = model()
    func waitForResult() {
        let deadline = Date().addingTimeInterval(2)
        repeat { RunLoop.main.run(until: Date().addingTimeInterval(0.01)) }
        while fresh.phase != .idle && Date() < deadline
        check(fresh.phase == .idle, "Check did not complete")
    }
    check(!fresh.automatic && fresh.release == nil && fresh.phase == .idle, "Automatic checks must be opt-in")
    fresh.schedule()
    waitForResult()
    check(requests == 0, "Startup contacted server without consent")
    fresh.setAutomatic(true)
    waitForResult()
    check(requests == 1 && model().automatic, "First opt-in")
    fresh.schedule()
    waitForResult()
    check(requests == 1, "Duplicate background check")
    fresh.setAutomatic(false)
    check(!model().automatic, "Opt-out did not persist")
    check(model().release != nil, "Signed cache not loaded")
    reply = .offline
    fresh.check()
    waitForResult()
    check(fresh.error != nil && fresh.release != nil, "Network error handling")
    reply = .invalid
    fresh.check()
    waitForResult()
    check(fresh.error != nil && fresh.release == nil && model().release == nil, "Invalid signature did not block download")
    defaults.set(Data("corrupted".utf8), forKey: "updates.signed")
    check(model().release == nil, "Corrupted cache was used")
}
MainActor.assumeIsolated { settingsTest() }
print("PASS Signed releases, fixture, versions, redirects, file integrity, quarantine, daily checks and feedback")
