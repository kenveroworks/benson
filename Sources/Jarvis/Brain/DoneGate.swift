import CoreGraphics
import Foundation

/// Checks "finished" against the screen (rule 3). The model says it before it has seen what its last step did, and that
/// step may have opened a question ("Delete 3 photos?") or a page with one more button to press. Then the task goes on
/// once, with what is there. Every dialog and button sends it back a single time, so this never goes round in circles.
/// The same as `DoneGate.cs` on Windows and Linux. One per task.
struct DoneGate {
    private var raised: Set<String> = []
    private var known: Set<String> = []
    /// Buttons that finish something, that the steps of this task have brought and that no step has pressed.
    private var unpressed: [String] = []
    /// What the steps of the last reply have pressed or written into.
    private var used: [ScreenDigest.Item] = []
    /// What any step of this task has pressed or written into, by name.
    private var everUsed: Set<String> = []
    /// What the steps of this task have written, whole and line by line. On screen it is the user's own message and no question
    /// to them.
    private var written: Set<String> = []

    /// A page with one more step has a few buttons. A whole app has many, and so has a side bar, which shows other things for
    /// everything that is chosen.
    private static let buttonsOfOneStep = 5

    /// The model has seen these controls, so a button among them is no news. To be told every list that goes to the model.
    mutating func saw(_ shown: ScreenDigest) {
        if !known.isEmpty {
            let news = shown.items.filter { Self.isButton($0) && $0.isEnabled && !known.contains($0.name) && !isOneOfMany($0, shown, alsoNew: true) }
            if news.count <= Self.buttonsOfOneStep { unpressed += Self.inOrder(news).map(\.title).filter(DialogConsequencePolicy.saysItCommits) }
        }
        known.formUnion(shown.items.lazy.filter(\.isControl).map(\.name))
        known.formUnion(shown.otherNames)
    }

    /// To be told what the steps of a reply have pressed or written into, before `stillOpen`. Where they scrolled to "Send"
    /// first, it is new on the screen and still no news: told as something to press, it would be pressed twice.
    mutating func pressed(_ controls: [AXNodeSnapshot]) {
        used = controls.map { ScreenDigest.Item(role: $0.role, title: $0.title, x: $0.x, y: $0.y, w: $0.w, h: $0.h, isControl: true) }
        let titles = Set(controls.map(\.title))
        everUsed.formUnion(titles)
        unpressed.removeAll(where: titles.contains)
        known.formUnion(used.map(\.name))
    }

    /// To be told what the steps of a reply have written, before `stillOpen`.
    mutating func wrote(_ texts: [String]) {
        for text in texts { written.formUnion(([text] + text.split(whereSeparator: \.isNewline).map(String.init)).map(NameMatching.plain).filter { !$0.isEmpty }) }
    }

    /// The task ends without a word on "Check your transfer", with a "Confirm transfer" that its own steps have brought. The
    /// user believes that the money is sent. In words for the model, or nil when no such button waits.
    mutating func leftUnpressed(_ now: ScreenDigest) -> String? {
        let there = Set(now.items.filter { Self.isButton($0) && $0.isEnabled }.map(\.title))
        var left: [String] = []
        for title in Self.unique(unpressed) where there.contains(title) && raised.insert("button|" + title).inserted { left.append(title) }
        guard !left.isEmpty else { return nil }
        return "NOT DONE YET: your steps have brought a screen with " + left.prefix(4).map { "'\(Self.short($0, 60))'" }.joined(separator: ", ")
            + ", which nobody has pressed, and you ended without a word. Press it only if the request needs it. If the request is already complete, reply more_steps:false with no actions."
    }

    /// The controls with a name that the last steps have brought and that no step of this task has used. To be asked after `pressed`.
    func brought(seen: ScreenDigest?, now: ScreenDigest?) -> [ScreenDigest.Item] {
        guard let seen, let now, !now.isEmpty else { return [] }
        return ScreenChange.between(seen, now).appeared.filter { !Self.trimmed($0.title).isEmpty && $0.title != "(unlabeled)" && $0.isEnabled && !everUsed.contains($0.title) }
    }

    /// Why the task is not finished, in words for the model, or nil when nothing speaks against it. What it quotes comes
    /// from the screen, so it belongs inside the untrusted block.
    /// - Parameters:
    ///   - seen: The screen the model had when it wrote its steps.
    ///   - now: The screen after them, once it came to rest.
    ///   - arrivedOnly: The last step only went somewhere (opened an app or a page, or closed what was in front), so buttons and
    ///     questions there are to be expected. A dialog still counts.
    mutating func stillOpen(seen: ScreenDigest, now: ScreenDigest, arrivedOnly: Bool) -> String? {
        guard !now.isEmpty else { return nil }
        let change = ScreenChange.between(seen, now), new = Set(change.newText)
        var newButtons = change.appeared.filter { Self.isButton($0) && $0.isEnabled && !isOneOfMany($0, now) }
        let newWords = Self.inOrder(now.items.filter { !$0.isControl && new.contains($0.title) })

        let opened = now.popups.filter { Self.isNewPage($0, seen: seen, now: now, newButtons: newButtons, newWords: newWords) }
        for dialog in opened {
            if let says = Self.text(of: dialog, in: now), raised.insert("dialog|" + says).inserted {
                tells(now.items.filter { Self.isButton($0) && (dialog.frame.isEmpty || dialog.frame.contains($0.center)) })
                return Self.question(says)
            }
        }

        // What a dialog holds has been told with the dialog.
        func isTold(_ item: ScreenDigest.Item) -> Bool { opened.contains { $0.frame.contains(item.center) } }
        newButtons.removeAll(where: isTold)
        // "Why are you cancelling?" with three reasons, and a "Continue" that stays grey until one of them is chosen.
        func news(_ which: (ScreenDigest.Item) -> Bool) -> [ScreenDigest.Item] {
            arrivedOnly ? [] : change.appeared.filter { which($0) && !Self.trimmed($0.title).isEmpty && $0.title != "(unlabeled)" && !isTold($0) && !known.contains($0.name) }
        }
        // A tab leads to another page and answers nothing: "What's happening?" stands above the tabs of a feed.
        let choices = news { TargetResolver.holdsAChoice(role: $0.role, value: $0.value) && !TargetResolver.isTab(role: $0.role) && !Self.isButton($0) && $0.isEnabled }
        let answers = choices + newButtons
        let waits = choices.isEmpty ? nil : news { Self.isButton($0) && !$0.isEnabled }.first?.title
        /// The steps scrolled to the question and chose an answer, and it still stands there.
        func isAnswered(_ question: ScreenDigest.Item) -> Bool {
            now.items.contains { item in
                item.isControl && item.y + item.h > question.y && TargetResolver.holdsAChoice(role: item.role, value: item.value) && used.contains { $0.name == item.name && ScreenChange.samePlace($0, item) }
            }
        }
        if !arrivedOnly, let asked = newWords.last(where: { word in !isTold(word) && Self.isQuestion(word.title) && !written.contains(NameMatching.plain(word.title)) && answers.contains { Self.mayAnswer($0, word) } }), !isAnswered(asked) {
            let offered = answers.filter { Self.mayAnswer($0, asked) }
            let says = "\(Self.trimmed(asked.title)) [\(offered.prefix(4).map(\.title).joined(separator: ", "))]"
            if raised.insert("question|" + says).inserted {
                if let waits { raised.insert("waits|" + waits) }
                tells(offered)
                return Self.question(says)
            }
        }
        guard newButtons.count <= Self.buttonsOfOneStep else { return nil }
        if let waits, raised.insert("waits|" + waits).inserted {
            return "NOT DONE YET: the last step opened a screen you have not seen. Its button '\(Self.short(waits, 60))' is greyed out until something is chosen or filled in: "
                + choices.prefix(4).map { "'\(Self.short($0.title, 60))'" }.joined(separator: ", ")
                + ". Go on if the request needs it. If the request is already complete, reply more_steps:false with no actions."
        }

        guard !arrivedOnly else { return nil }
        var commits: [String] = []
        for button in newButtons where !known.contains(button.name) && DialogConsequencePolicy.saysItCommits(button.title) && raised.insert("button|" + button.title).inserted {
            commits.append(button.title)
        }
        guard !commits.isEmpty else { return nil }
        return "NOT DONE YET: the last step opened a screen you have not seen, with: " + commits.prefix(4).map { "'\(Self.short($0, 60))'" }.joined(separator: ", ")
            + ". Press one only if the request needs it. If the request is already complete, reply more_steps:false with no actions."
    }

    /// A button that was told with its question has been asked about.
    private mutating func tells(_ buttons: [ScreenDigest.Item]) { raised.formUnion(buttons.map { "button|" + $0.title }) }

    private static func question(_ says: String) -> String {
        "NOT DONE YET: the last step opened a question that is still on screen: '\(short(says, 260))'. Answer it if the request calls for it, otherwise ask the user."
    }

    // MARK: - Dialogs

    /// The dialog was not there, or it shows its next page. Pages of an assistant follow each other in one place and mostly
    /// without a name, so what they say tells them apart: nothing of it is the same, or there are new words and a new button.
    private static func isNewPage(_ dialog: OpenPopup, seen: ScreenDigest, now: ScreenDigest, newButtons: [ScreenDigest.Item], newWords: [ScreenDigest.Item]) -> Bool {
        let before = seen.popups.filter { isSame($0, dialog) }
        if before.isEmpty { return true }
        if dialog.frame.isEmpty { return false }
        func isIn(_ item: ScreenDigest.Item) -> Bool { dialog.frame.contains(item.center) }
        if newWords.contains(where: isIn), newButtons.contains(where: isIn) { return true }
        let said = Set(before.flatMap { words(in: $0, of: seen) }), says = words(in: dialog, of: now)
        return !said.isEmpty && !says.isEmpty && said.isDisjoint(with: says)
    }

    private static func isSame(_ a: OpenPopup, _ b: OpenPopup) -> Bool {
        func center(_ frame: CGRect) -> CGPoint { CGPoint(x: frame.midX, y: frame.midY) }
        return a.name == b.name && (a.frame.isEmpty || b.frame.isEmpty || a.frame.contains(center(b.frame)) || b.frame.contains(center(a.frame)))
    }

    private static func words(in dialog: OpenPopup, of screen: ScreenDigest) -> [String] {
        inOrder(screen.items.filter { !$0.isControl && dialog.frame.contains($0.center) }).map { trimmed($0.title) }.filter { !$0.isEmpty }
    }

    /// What a dialog says and offers. nil for a menu, which holds commands and asks nothing.
    private static func text(of dialog: OpenPopup, in screen: ScreenDigest) -> String? {
        let inside = screen.items.filter { dialog.frame.isEmpty || dialog.frame.contains($0.center) }
        let texts = inOrder(inside.filter { !$0.isControl }).map { trimmed($0.title) }
        let buttons = unique(inOrder(inside.filter(isButton)).map { trimmed($0.title) })
        guard !(buttons.isEmpty && texts.allSatisfy(\.isEmpty)) else { return nil }
        let says = short(unique([trimmed(dialog.name)] + texts).joined(separator: " "), 200)
        return buttons.isEmpty ? says : trimmed("\(says) [\(buttons.prefix(6).joined(separator: ", "))]")
    }

    // MARK: - Buttons

    static func isButton(_ item: ScreenDigest.Item) -> Bool { item.isControl && TargetResolver.isPlainButton(role: item.role) && item.title != "(unlabeled)" }

    /// "Remove Garlic" under a "Remove Milk" that was there already: a new line in a list brings its own button, and that is
    /// no next step. `alsoNew`: the other line may have come just now as well.
    private func isOneOfMany(_ button: ScreenDigest.Item, _ now: ScreenDigest, alsoNew: Bool = false) -> Bool {
        func words(_ title: String) -> [Substring] { NameMatching.plain(title).split(separator: " ") }
        let own = words(button.title)
        guard own.count > 1 else { return false }
        return now.items.contains { other in
            guard Self.isButton(other), other.title != button.title, alsoNew || known.contains(other.name),
                  abs(other.x - button.x) <= 3 || abs(other.x + other.w - button.x - button.w) <= 3 else { return false }
            let others = words(other.title)
            return others.count > 1 && others[0] == own[0]
        }
    }

    // MARK: - Text

    /// Something that answers a question stands with it: beside it or below it, and not in the browser's own bar when the
    /// question is in the page. A post in a feed or a heading ends in a question mark as well, and buttons are everywhere.
    private static func mayAnswer(_ control: ScreenDigest.Item, _ question: ScreenDigest.Item) -> Bool {
        control.inPage == question.inPage && control.center.y >= question.frame.minY - 20 && control.frame.minY <= question.frame.maxY + 300
            && control.frame.maxX >= question.frame.minX - 300 && control.frame.minX <= question.frame.maxX + 300
    }

    /// Ends in a question mark, in any script.
    private static func isQuestion(_ text: String) -> Bool {
        let end = text.reversed().drop { $0.isWhitespace || "\"')\u{201D}\u{2019}\u{BB}".contains($0) }.first
        return end.map { "?\u{FF1F}\u{61F}\u{37E}\u{55E}\u{1367}".contains($0) } ?? false
    }

    private static func inOrder(_ items: some Collection<ScreenDigest.Item>) -> [ScreenDigest.Item] { items.sorted { ($0.y, $0.x, $0.title) < ($1.y, $1.x, $1.title) } }

    private static func unique(_ texts: [String]) -> [String] {
        var had: Set<String> = []
        return texts.filter { !$0.isEmpty && had.insert($0).inserted }
    }

    private static func trimmed(_ text: String) -> String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

    private static func short(_ text: String, _ limit: Int) -> String { String(text.split(whereSeparator: \.isWhitespace).joined(separator: " ").prefix(limit)) }
}
