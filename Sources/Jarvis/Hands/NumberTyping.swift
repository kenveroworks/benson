import CoreGraphics
import Foundation

/// Typing into a number field. Such a field takes only what it likes, so what was typed counts once the field shows it. The
/// same as `ScreenWatch.Numbers.cs` and `JarvisOrchestrator.Numbers.cs` on Windows and Linux.
struct NumberTyping {
    /// An app shows within `madeMs` what it made of the keys. A field that does not tell is not waited for that long, and nor
    /// is one that held the same before. A box that is full passes the keyboard on within `passOnMs`.
    static let madeMs = 500, silentMs = 100, passOnMs = 100, lookMs = 15

    /// What the step before did where the keyboard is now.
    enum Before: Sendable { case nothing, typed, wentToWriteOn }

    /// Where the keyboard is: in which box of the row, or in something else.
    enum Keyboard: Equatable, Sendable { case notTold, elsewhere, box(Int) }

    struct Made: Equatable, Sendable {
        /// nil when the field does not tell.
        var took: Bool?
        /// What is in the field now.
        var holds: String
        /// The old number that stood in the way.
        var instead: String?
        /// Which box of the row it went into, or the last part of it.
        var box = 0
    }

    let text: String
    let isInPage: Bool
    /// What is in the field and in the number fields behind it in its row, as in the boxes of a week. Empty when nothing is
    /// in one, and nil when it does not tell.
    let row: () -> [String?]
    /// Types the text, over all that is in the field when told so.
    let type: (_ overAll: Bool) -> Void
    let keyboard: () -> Keyboard
    var nowMs: () -> Int = { Int(ProcessInfo.processInfo.systemUptime * 1000) }
    var sleep: (Int) -> Void = { usleep(UInt32($0) * 1000) }

    /// What goes into the field, and what comes behind it from the first Tab or line break on. That one leaves the field or
    /// sends a form, so it is typed once the field has taken its part. nil for a text that has none for the field.
    static func split(_ text: String) -> (inside: String, behind: String)? {
        let first = text.prefix { !$0.unicodeScalars.contains { $0.properties.generalCategory == .control } }
        let inside = first.trimmingCharacters(in: .whitespaces)
        return inside.isEmpty ? nil : (inside, String(text[first.endIndex...]))
    }

    /// The number fields that stand in a row with the one at `index` and close to each other, from left to right.
    static func row(of index: Int, in frames: [CGRect]) -> [Int] {
        let field = frames[index]
        let row = frames.indices.filter { abs(frames[$0].midY - field.midY) < field.height / 2 }.sorted { frames[$0].minX < frames[$1].minX }
        guard let at = row.firstIndex(of: index) else { return [index] }
        func isClose(_ left: Int, _ right: Int) -> Bool { frames[row[right]].minX - frames[row[left]].maxX <= 2 * frames[row[left]].height }
        var first = at, last = at
        while first > 0, isClose(first - 1, first) { first -= 1 }
        while last + 1 < row.count, isClose(last, last + 1) { last += 1 }
        return Array(row[first...last])
    }

    /// How a number reads that an app does not tell as a text. A browser keeps seven digits or so of it, and what is the same
    /// as `typed` there is that.
    static func text(_ number: Double, typed: String) -> String {
        if let asked = Double(typed), Float(asked) == Float(number) { return typed }
        return number == number.rounded() && abs(number) < 1e15 ? String(Int(number)) : "\(Float(number))"
    }

    /// `isNamed`: the text is for this very field, and not for wherever the keyboard is.
    func run(overAll: Bool = false, isNamed: Bool, after before: Before = .nothing) -> Made {
        let was = row()
        type(overAll)
        var made = look(since: was, isNamed: isNamed)
        guard made.took == false, NumberText.isMixed(text, was: was.first ?? nil, now: made.holds) else { return made }
        switch isNamed ? .nothing : before {
        // Where the app keeps the old number, "3" makes "23" of a 2.
        case .nothing:
            type(true)
            made = look(since: [made.holds], isNamed: true)
            made.instead = was.first ?? nil
        // With a key such as End the steps went there to write on.
        case .wentToWriteOn: made.took = true
        // The number of the step before is not wiped out. This one can have been for the next field, so it is told.
        case .typed: break
        }
        return made
    }

    /// Waits for what the field makes of the text.
    private func look(since was: [String?], isNamed: Bool) -> Made {
        let start = nowMs(), isOne = NumberText.isPlain(text), old = was.first ?? nil
        var last: String?
        while true {
            let row = row(), now = row.first ?? nil, waited = nowMs() - start
            let took = NumberText.took(text, was: old, now: now, isInPage: isInPage)
            // More than a number is still on its way as long as the field goes on changing. And where the same was in it
            // already, the keys may not have got there yet.
            if took == true, now == old ? waited >= Self.silentMs : isOne || now == last { return Made(took: true, holds: now ?? "") }
            if took != true, let box = boxThatTook(row, was, isNamed: isNamed) { return Made(took: true, holds: row[box] ?? "", box: box) }
            let isMixed = took == false && now == last && NumberText.isMixed(text, was: old, now: now)
            if isMixed || waited >= (now == nil ? Self.silentMs : Self.madeMs) {
                // The text went to wherever the keyboard is, and that is not here.
                let isElsewhere = !isNamed && (now ?? "") == (old ?? "") && keyboard() == .elsewhere
                return Made(took: isElsewhere ? nil : took, holds: now ?? "")
            }
            last = now
            sleep(Self.lookMs)
        }
    }

    /// "27/2027" and "272027" go through the boxes of a week, and each of them shows its part. Or the keyboard had gone on to
    /// the next one already, and the app had not said so yet.
    private func boxThatTook(_ row: [String?], _ was: [String?], isNamed: Bool) -> Int? {
        guard row.count > 1 else { return nil }
        if let last = NumberText.lastPart(of: text, in: row) {
            // While the keyboard is in a box before the last one, the text has not gone through all of them.
            if case .box(let at) = keyboard(), at < last { return nil }
            return last
        }
        return isNamed ? nil : row.indices.dropFirst().first { was.indices.contains($0) && row[$0] != was[$0] && NumberText.holds(row[$0], text) }
    }
}
