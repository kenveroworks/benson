import Foundation

/// Whether an app, site or program that Benson does not know is an AI. The model in use is asked once about each, by its name
/// alone, and anything but a clear yes counts as people: then Benson asks before a message goes there.
@MainActor
final class AssistantJudge {
    static let shared = AssistantJudge()

    nonisolated static let instructions = """
    Someone types a message in the named app, website or command line program and sends it. Who gets it?
    ai: only an AI, such as a chatbot, an assistant or a coding agent.
    people: a person, a group or the public, also when an AI reads along.
    Answer with one word: ai, people or unsure.
    """

    private var known: [String: Bool] = [:]

    nonisolated static func isAI(_ answer: String) -> Bool { answer.lowercased().split { !$0.isLetter }.map(String.init) == ["ai"] }

    /// `ask` gives the model's answer, or nil when it could not be asked: then it is asked again the next time.
    func isAssistant(_ name: String, ask: () async -> String?) async -> Bool {
        let key = name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !key.isEmpty else { return false }
        if let known = known[key] { return known }
        guard let answer = await ask() else { return false }
        known[key] = Self.isAI(answer)
        return known[key] == true
    }
}
