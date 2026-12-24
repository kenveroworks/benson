import Foundation

/// What was taken as talk between people, kept for two minutes. The user may have meant Benson after all ("why haven't
/// you written it?"), and without the words Benson can't know what "it" is.
struct HeardAside {
    static let keepFor: TimeInterval = 120
    static let most = 3
    /// Goes outside the untrusted block: it quotes nothing.
    static let note = "JUST HEARD (below) is what you took as talk between people and did nothing with. If the user means it now, for example by asking why nothing happened, do it as they said it. Otherwise leave it."

    private var said: [(text: String, at: Date)] = []

    mutating func heard(_ text: String, at now: Date = Date()) {
        said.append((String(text.prefix(400)), now))
        said = Array(said.suffix(Self.most))
    }

    mutating func forget() { said.removeAll() }

    func recent(at now: Date = Date()) -> [String] {
        said.filter { now.timeIntervalSince($0.at) < Self.keepFor }.map(\.text)
    }

    /// The words themselves, for the untrusted block: anyone in the room could have said them.
    static func list(_ said: [String]) -> String {
        said.isEmpty ? "" : "JUST HEARD:\n" + said.map { "- \"\($0)\"" }.joined(separator: "\n")
    }
}
