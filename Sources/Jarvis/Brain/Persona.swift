import Darwin
import Foundation
#if canImport(AppKit)
import AppKit
#endif

/// How Benson words its replies: a personality, and what it calls the person. Both are empty unless chosen,
/// and then nothing is added to any request. Neither changes what Benson does or when it asks.
public enum Persona: String, CaseIterable, Identifiable, Sendable {
    case none, butler, cheerful, blunt
    /// The person's own text, in persona.md.
    case own

    public static let choiceKey = "jarvis.persona"
    public static let callMeKey = "jarvis.callMe"
    static let longestName = 40
    static let longestStyle = 1_200

    static let heading = "HOW TO TALK (the user's choice; it changes only the wording of `say`: same actions, same questions, same length, and `say` stays empty where it would be):"

    public var id: String { rawValue }

    public var name: String {
        switch self {
        case .none: return "None"
        case .butler: return "Butler"
        case .cheerful: return "Cheerful"
        case .blunt: return "Blunt"
        case .own: return "My own"
        }
    }

    /// Ready-made styles; nil for none and for the person's own.
    public var style: String? {
        switch self {
        case .none, .own: return nil
        case .butler: return "Speak like an unflappable English butler: courteous, precise and quietly witty."
        case .cheerful: return "Speak like an upbeat friend: warm and lively, without gushing."
        case .blunt: return "Speak bluntly: no pleasantries, the plainest words that answer, dry humour welcome."
        }
    }

    /// One short line, whatever was typed or pasted.
    public static func cleanName(_ typed: String) -> String {
        let oneLine = typed
            .components(separatedBy: CharacterSet.whitespacesAndNewlines.union(.controlCharacters))
            .filter { !$0.isEmpty }
            .joined(separator: " ")
            .replacingOccurrences(of: "\"", with: "")
        return String(oneLine.prefix(longestName)).trimmingCharacters(in: .whitespaces)
    }

    /// What goes with the first message of a request, or nil when nothing was chosen.
    public static func prompt(_ persona: Persona, callMe: String, ownStyle: @autoclosure () -> String?) -> String? {
        var lines: [String] = []
        let name = cleanName(callMe)
        if !name.isEmpty { lines.append("The user's name is \"\(name)\". Leave it out of replies unless it is needed.") }
        let style = (persona == .own ? ownStyle() : persona.style)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        if !style.isEmpty { lines.append(String(style.prefix(longestStyle))) }
        return lines.isEmpty ? nil : ([heading] + lines).joined(separator: "\n")
    }

    /// As chosen in Settings.
    static func currentPrompt(defaults: UserDefaults = .standard, file: PersonaFile = .shared) -> String? {
        prompt(
            Persona(rawValue: defaults.string(forKey: choiceKey) ?? "") ?? .none,
            callMe: defaults.string(forKey: callMeKey) ?? "",
            ownStyle: file.style()
        )
    }
}

/// `persona.md`, beside memory.md: the person's own personality for Benson. Read only while "My own" is chosen.
public final class PersonaFile: Sendable {
    public static let shared = PersonaFile()
    public let url: URL

    public init(url: URL? = nil) {
        self.url = url ?? JarvisMemoryStore.shared.url.deletingLastPathComponent().appendingPathComponent("persona.md")
    }

    /// Written to a new file. Notes in <!-- --> are for the person and are never sent.
    static let starter = """
    <!-- How should Benson talk? Write it below in plain words, for example:
    Speak like a calm ship's computer from an old film. Now and then, a dry joke.
    It changes only how Benson words its replies, never what it does. -->

    """

    public func style() -> String? {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? handle.close() }
        guard let data = try? handle.read(upToCount: 64 * 1_024) else { return nil }
        let text = String(decoding: data, as: UTF8.self)
            .replacingOccurrences(of: "<!--[\\s\\S]*?(-->|\\z)", with: "", options: .regularExpression)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return text.isEmpty ? nil : PrivacyRedactor.redactText(text)
    }

    /// Makes the file, readable only by its owner, if there is none.
    func createIfMissing() {
        try? FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(), withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let fd = Darwin.open(url.path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW, 0o600)
        guard fd >= 0 else { return }
        try? FileHandle(fileDescriptor: fd, closeOnDealloc: true).write(contentsOf: Data(Self.starter.utf8))
    }

    @MainActor
    public func openInDefaultEditor() {
        createIfMissing()
        NSWorkspace.shared.open(url)
    }
}
