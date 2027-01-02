import Foundation

/// A small app that the user's AI wrote for them: one page in its own small window. It is sealed off (`MiniAppSeal`).
struct MiniApp: Codable, Equatable, Identifiable, Sendable {
    let id: UUID
    var name: String
    var html: String
    /// What the app keeps for itself, such as a list or a score.
    var saved: String?
    var width: Int
    var height: Int
    var changedAt: Date

    static let maxPageBytes = 400_000
    static let maxSavedBytes = 200_000
    static let maxNameLength = 40

    init(id: UUID = UUID(), name: String, html: String, saved: String? = nil, width: Int = 320, height: Int = 420, changedAt: Date = Date()) {
        (self.id, self.name, self.html, self.saved, self.width, self.height, self.changedAt) = (id, name, html, saved, width, height, changedAt)
    }

    enum Problem: Error, Equatable {
        case noPage
        case cutOff
        case tooBig
        case dailyLimit

        var text: String {
            switch self {
            case .noPage: return "The AI did not write an app."
            case .cutOff: return "The AI did not get the app finished. Try again, or ask for something smaller."
            case .tooBig: return "The app got too big. Ask for something smaller."
            case .dailyLimit: return "Today\u{2019}s spending limit is reached."
            }
        }
    }

    /// The page in what the AI wrote, with or without words or a code fence around it.
    init(reply: String, wasCutOff: Bool, name asked: String?, now: Date = Date()) throws {
        guard let start = reply.range(of: "<!doctype", options: .caseInsensitive) ?? reply.range(of: "<html", options: .caseInsensitive) else { throw Problem.noPage }
        guard let end = reply.range(of: "</html>", options: [.caseInsensitive, .backwards]), end.lowerBound > start.lowerBound, !wasCutOff else {
            throw Problem.cutOff
        }
        let page = String(reply[start.lowerBound..<end.upperBound])
        guard page.utf8.count <= Self.maxPageBytes else { throw Problem.tooBig }
        let title = page.firstMatch(of: /(?is)<title[^>]*>(.*?)<\/title>/).map { String($0.output.1) } ?? ""
        let size = page.firstMatch(of: /(?i)<meta\s+name=["']?size["']?\s+content=["']?(\d{2,4})\s*x\s*(\d{2,4})/)
        self.init(
            name: Self.name(asked) ?? Self.name(title) ?? "Mini app", html: page,
            width: min(900, max(200, size.flatMap { Int($0.output.1) } ?? 320)), height: min(800, max(140, size.flatMap { Int($0.output.2) } ?? 420)), changedAt: now
        )
    }

    /// One line, not too long, and nothing when there is no letter or digit in it.
    static func name(_ raw: String?) -> String? {
        let line = (raw ?? "").replacingOccurrences(of: "&amp;", with: "&").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        guard line.contains(where: { $0.isLetter || $0.isNumber }) else { return nil }
        return line.prefix(1).uppercased() + line.dropFirst().prefix(maxNameLength - 1)
    }
}

/// The apps that the user keeps, one file each in `~/Library/Application Support/Benson/Mini Apps` (`0600`).
@MainActor
final class MiniAppStore {
    static let shared = MiniAppStore(folder: FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Benson/Mini Apps", isDirectory: true))
    nonisolated static let didChange = Notification.Name("BensonMiniAppsDidChange")
    static let maxKept = 100

    private let folder: URL
    private lazy var kept: [UUID: MiniApp] = load()

    init(folder: URL) { self.folder = folder }

    /// By name.
    var all: [MiniApp] { kept.values.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending } }

    func isKept(_ id: UUID) -> Bool { kept[id] != nil }

    /// False when there is no room for one more, or it could not be written.
    @discardableResult
    func keep(_ app: MiniApp) -> Bool {
        guard kept[app.id] != nil || kept.count < Self.maxKept, let data = try? JSONEncoder().encode(app) else { return false }
        let file = file(app.id)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        guard (try? data.write(to: file, options: .atomic)) != nil else { return false }
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: file.path)
        kept[app.id] = app
        NotificationCenter.default.post(name: Self.didChange, object: nil)
        return true
    }

    func delete(_ id: UUID) {
        guard kept[id] != nil else { return }
        try? FileManager.default.removeItem(at: file(id))
        kept[id] = nil
        NotificationCenter.default.post(name: Self.didChange, object: nil)
    }

    private func file(_ id: UUID) -> URL { folder.appendingPathComponent("\(id.uuidString).json") }

    private func load() -> [UUID: MiniApp] {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? []
        let apps = files.filter { $0.pathExtension == "json" }.compactMap { try? JSONDecoder().decode(MiniApp.self, from: Data(contentsOf: $0)) }
        return Dictionary(apps.map { ($0.id, $0) }, uniquingKeysWith: { first, _ in first })
    }
}
