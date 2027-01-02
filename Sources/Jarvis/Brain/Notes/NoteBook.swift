import Foundation
import os

/// Something that was said, by whom and when, in seconds from the start of the notes.
struct NoteLine: Equatable, Sendable {
    var from: Double
    var to: Double
    var who: String
    var text: String
    /// Whose voice it was, until the others in a call are told apart by it at the end.
    var voice: CallerVoice.Heard?
}

/// What was said while Benson takes notes, as text. The sound itself is never kept.
final class NoteBook: Sendable {
    static let you = "You", others = "Others"
    /// Two sayings of one person this close together are one.
    static let sameBreath = 4.0
    /// The two sources are not heard at quite the same moment, and cut at other places.
    private static let late = 1.0

    private let all = OSAllocatedUnfairLock(initialState: [NoteLine]())

    /// The microphone and the Mac's sound are written down one after the other, so a line may come late.
    func add(_ who: String, _ text: String, from: Double, to: Double, voice: CallerVoice.Heard? = nil) {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        all.withLock { lines in
            let at = lines.lastIndex { $0.from <= from }.map { $0 + 1 } ?? 0
            lines.insert(NoteLine(from: from, to: to, who: who, text: text, voice: voice), at: at)
        }
    }

    /// Once everything is written down: the others in a call become "Person 1", "Person 2" and so on where their voices show
    /// whose line it is. The rest stays "Others". What the voices were told by is gone afterwards.
    func tellOthersApart() {
        all.withLock { lines in
            let others = lines.indices.filter { lines[$0].who == Self.others }
            for (i, person) in zip(others, NoteVoices.people(others.map { lines[$0].voice })) {
                lines[i].who = person.map { "Person \($0 + 1)" } ?? Self.others
                lines[i].voice = nil
            }
        }
    }

    /// Some lines have a "Person 1" or "Person 2".
    var areToldApart: Bool { all.withLock { $0.contains { $0.who != Self.you && $0.who != Self.others } } }

    /// How many words there are.
    var words: Int { heard.reduce(0) { $0 + DesktopCommand.split($1.text).count } }

    /// How many lines were left out because the microphone had heard the others.
    var doubles: Int { all.withLock { $0.count } - heard.count }

    var isEmpty: Bool { all.withLock { $0.isEmpty } }

    /// Without headphones the microphone hears the others too, and they would stand there twice, once as the user. Such a line
    /// was said while they talked, and in their words.
    private var heard: [NoteLine] {
        let lines = all.withLock { $0 }
        return lines.filter { line in
            guard line.who == Self.you else { return true }
            let others = lines.filter { $0.who != Self.you && $0.from < line.to + Self.late && $0.to > line.from - Self.late }
            let during = others.reduce(0) { $0 + max(0, min($1.to + Self.late, line.to) - max($1.from - Self.late, line.from)) }
            guard !others.isEmpty, during >= 0.6 * (line.to - line.from) else { return true }
            let own = DesktopCommand.split(line.text), theirs = Set(others.flatMap { DesktopCommand.split($0.text) })
            let same = own.count(where: theirs.contains)
            return own.count < 3 ? same < own.count : Double(same) < 0.6 * Double(own.count)
        }
    }

    /// Whether most of these words, whatever their endings, were said by the user. A task that only others spoke of is their
    /// text, not the user's.
    func isInOwnWords(_ text: String) -> Bool {
        var words = DesktopCommand.split(text)
        if words.contains(where: { $0.count > 3 }) { words.removeAll { $0.count <= 3 } }
        let own = heard.filter { $0.who == Self.you }.flatMap { DesktopCommand.split($0.text) }
        return 2 * words.count(where: { word in own.contains { $0.hasPrefix(word.prefix(4)) } }) >= words.count
    }

    /// The lines in order, with what one person said in one go put together.
    var lines: [NoteLine] {
        heard.reduce(into: []) { all, line in
            guard let last = all.last, last.who == line.who, line.from - last.to <= Self.sameBreath else { return all.append(line) }
            all[all.count - 1].to = max(last.to, line.to)
            all[all.count - 1].text += " " + line.text
        }
    }

    /// "[1:05] You: …". Without names where only one person talks.
    var inWords: String {
        let lines = lines, hasNames = lines.contains { $0.who != Self.you }
        return lines.map { "[\(Self.clock($0.from))] \(hasNames ? $0.who + ": " : "")\($0.text)" }.joined(separator: "\n")
    }

    static func clock(_ seconds: Double) -> String {
        let all = Int(seconds), hours = all / 3_600, rest = String(format: ":%02d", all % 60)
        return hours > 0 ? "\(hours)" + String(format: ":%02d", all / 60 % 60) + rest : "\(all / 60)" + rest
    }
}
