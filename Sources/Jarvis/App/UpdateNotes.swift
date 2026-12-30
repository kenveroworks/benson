import CryptoKit
import Foundation

/// What a release brings, in a few short lines for the people who use it.
///
/// `Resources/Shared/whats-new.json` holds them for every system. A copy that was just updated shows its own. The release
/// also puts them into the signed `benson-update.json`, so an older copy can say what a newer version brings before it
/// updates.
struct UpdateNotes: Equatable, Sendable {
    static let fileName = "whats-new.json"
    /// Seven, and "And more" when something was left out.
    static let mostLines = 8, longestLine = 120
    private static let mostBytes = 262_144

    let version: String
    /// What this update mends that should not wait, as a sentence. Nil for every other update.
    var important: String?
    var lines: [String] = []

    /// 1.2 for 1.2.0.
    var shortVersion: String {
        let parts = version.split(separator: ".")
        return parts.count == 3 && parts[2] == "0" ? parts.dropLast().joined(separator: ".") : version
    }

    init(version: String, important: String? = nil, lines: [String] = []) {
        func clean(_ text: String) -> String {
            String(text.split(whereSeparator: \.isWhitespace).joined(separator: " ").prefix(Self.longestLine))
        }
        self.version = version
        self.important = important.map(clean).flatMap { $0.isEmpty ? nil : $0 }
        self.lines = Array(lines.map(clean).filter { !$0.isEmpty }.prefix(Self.mostLines))
    }

    private init(version: String, words: Words?) {
        self.init(version: version, important: words?.important, lines: words?.mac ?? [])
    }

    private struct Words: Decodable {
        let version: String?, important: String?, mac: [String]?
    }

    /// The lines inside this app, under the version it has.
    static func own(version: String) -> UpdateNotes {
        let file = VoiceLexicon.sharedResourceDirectories().lazy.compactMap { try? Data(contentsOf: $0.appendingPathComponent(fileName)) }.first
        return UpdateNotes(version: version, words: file.flatMap { try? JSONDecoder().decode(Words.self, from: $0) })
    }

    private struct Envelope: Decodable {
        let manifest: Data, signature: Data
    }

    private struct Manifest: Decodable {
        let product: String, format: Int, version: String, notes: Words?
    }

    /// The version and the lines in a `benson-update.json`. Nil unless Benson's key signed it: nothing in it is looked at
    /// before that.
    static func signed(_ file: Data, publicKey: String) -> UpdateNotes? {
        guard file.count <= mostBytes, let bytes = Data(base64Encoded: publicKey),
              let key = try? Curve25519.Signing.PublicKey(rawRepresentation: bytes),
              let envelope = try? JSONDecoder().decode(Envelope.self, from: file),
              key.isValidSignature(envelope.signature, for: envelope.manifest),
              let manifest = try? JSONDecoder().decode(Manifest.self, from: envelope.manifest),
              manifest.product == "Benson", manifest.format == 1, UpdateChecker.parseVersion(manifest.version) != nil else { return nil }
        return UpdateNotes(version: manifest.version, words: manifest.notes)
    }

    /// What the newest release says about itself. It lies next to the feed that the updater reads, and is asked for the
    /// same way: without a word about the Mac, the version or the user.
    static func ofNewestRelease(_ info: [String: Any]? = Bundle.main.infoDictionary) async -> UpdateNotes? {
        guard let key = info?["SUPublicEDKey"] as? String, let feed = (info?["SUFeedURL"] as? String).flatMap(URL.init(string:)) else { return nil }
        let settings = URLSessionConfiguration.ephemeral
        settings.timeoutIntervalForRequest = 10
        settings.timeoutIntervalForResource = 20
        settings.httpShouldSetCookies = false
        settings.httpCookieAcceptPolicy = .never
        settings.urlCache = nil
        let session = URLSession(configuration: settings)
        defer { session.finishTasksAndInvalidate() }
        var request = URLRequest(url: feed.deletingLastPathComponent().appendingPathComponent("benson-update.json"))
        request.setValue("Benson", forHTTPHeaderField: "User-Agent")
        guard let (data, answer) = try? await session.data(for: request), (answer as? HTTPURLResponse)?.statusCode == 200 else { return nil }
        return signed(data, publicKey: key)
    }
}
