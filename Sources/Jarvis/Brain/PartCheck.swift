import Foundation

/// The model ends a task together with its last steps, and at times a part of the request is still missing then: "pick the
/// cheapest flight and continue" ends with the flight picked. The user would hear "Done" and see it go on a few seconds later.
/// So it is asked once more in words only, with nothing but the request and the steps, while the last steps still run. "Done"
/// waits for that answer, which hardly takes longer than the steps.
///
/// Two are asked at the same time, and the first clear answer counts: Jev, a small model that says how likely it is in a third of
/// a second, and the model in use. Jev alone took more than one in four complete long texts for unfinished, though never with
/// certainty, and the other one needs twice as long and at times doesn't answer.
///
/// Where a part is missing, or a button has come that the request names and nobody has pressed, both are asked again with what
/// the last steps have brought on screen, and that answer counts. Of 551 recorded tasks that were not used to write this, 46 had
/// left out a part, and 45 or 46 of them were found. Of the 505 that were right, about one in seventeen was looked at once more for
/// nothing. The same as `PartCheck.cs`.
enum PartCheck {
    /// The model in use thinks a little first.
    static let tokens = 400
    static let effort = "low"
    /// Whether the model in use is asked beside Jev: only one that answers in well under a second, or "Done" would come too late.
    /// Claude Haiku 5.5 took twice as long in the same test, found 12 of the 16 parts that were missing, and half of the time
    /// called a part missing that the user was only told about.
    static func isFor(_ modelID: String) -> Bool {
        let id = modelID.trimmingCharacters(in: .whitespaces).lowercased()
        return OpenRouterCatalog.quickPicks.contains { $0.prefersFastestProvider && $0.id == id }
    }

    /// "Done" does not wait longer than this for an answer.
    static let waitsSeconds = 1.5
    private static let longest = 160, longestName = 50, longestNews = 700, longestText = 600
    /// More new buttons than this are another page, and one of them has the name by chance.
    private static let buttonsOfOneStep = 8

    private static let start = "An assistant was asked to do something on the user's computer. You see the request"
    private static let end = "Count what the steps show as done; a step may do a thing under another name.\nAnswer with one word: \"missing\" when a part of the request was clearly never done, otherwise \"complete\"."

    /// Asked when the last answer has come.
    static let instructions = start + " and every step it has taken, in order, and nothing of the screen. It now says that it is finished.\n"
        + "Is there a part of the request that no step has carried out, or a step that only opened the place where the work is to be done? " + end

    /// Asked after the last step, where there is doubt.
    static let againInstructions = start + ", every step it has taken, in order, and which controls its last steps have brought on screen. It now says that it is finished.\n"
        + "Is there a part of the request that no step has carried out, a step that only opened the place where the work is to be done, or a button that still has to be pressed for the request? " + end

    private static let judge = "An assistant was asked to do something on the user's computer. The state holds the request and every step the assistant has taken, in order, and nothing of the screen. The assistant now says that it is finished. Determine whether a part of the request was clearly never done: no step has carried it out, or a step has only opened the place where the work is to be done. What the steps show counts as done, and a step may do a thing under another name. It is false when every part of the request was carried out by some step."
        + " The state also holds what the user is told with the last steps, if anything: a request to be told, shown or reminded of something is carried out by telling it, but a claim there that a step was done is not a step."
        + " A text the assistant wrote may use its own words: it is carried out when it says what was asked, in any words or language, and it need not repeat the request."

    /// What Jev is asked when the last answer has come.
    static let question = judge

    /// What Jev is asked after the last step, where there is doubt.
    static let againQuestion = judge
        + " The state also lists the controls that the last steps have brought on screen: a button among them that still has to be pressed for the request means that a part was never done."

    /// What Jev's likelihood comes to. Between the two it is no answer: complete long texts stayed below 0.9, and where a part
    /// of one was really left out it said 0.96 or more.
    static func isMissing(_ likelihood: Double?) -> Bool? {
        guard let likelihood, likelihood < 0.3 || likelihood >= 0.9 else { return nil }
        return likelihood >= 0.9
    }

    /// The first answer that says something. Nil when none does. The others go on, so that their cost is counted.
    static func firstClear(_ asked: [Task<Bool?, Never>]) async -> Bool? {
        let (answers, came) = AsyncStream<Bool?>.makeStream()
        Task {
            await withTaskGroup(of: Void.self) { group in
                for one in asked { group.addTask { came.yield(await one.value) } }
            }
            came.finish()
        }
        for await answer in answers {
            if let answer { return answer }
        }
        return nil
    }

    /// What the model is told when a part is missing.
    static let note =
        "NOT DONE YET: going by your steps, a part of the request may be missing. Compare the request with the screen. If something it asks for is still missing, do only that and leave everything else as it is. If nothing is missing, reply more_steps:false with no actions. Take no step only to check or to improve: the result is looked at once more after this anyway."

    /// - Parameters:
    ///   - before: The steps of the replies before.
    ///   - last: Those of the last reply, which may still run.
    ///   - name: What the control with that number is called. A number means nothing to somebody who has not seen the list.
    ///   - says: What the user is told with them.
    static func words(request: String, before: [StepOutcome], last: [ActionStep], name: (Int) -> String?, says: String? = nil) -> String {
        let stillRunning = last.map { step -> String in
            let title = short(step.id.flatMap { name($0) }, longest)
            return inWords(step) + (title.isEmpty ? "" : " '\(title)'") + " -> OK"
        }
        return written(request, before.map(told) + stillRunning, says)
    }

    /// `news`: what the last steps have brought, see `DoneGate.brought`.
    static func wordsAfter(request: String, steps: [StepOutcome], news: [ScreenDigest.Item], says: String? = nil) -> String {
        var had: Set<String> = []
        let names = news.map { "\(TargetResolver.normalizedRole($0.role)) '\(short($0.title, longestName))'" }.filter { had.insert($0).inserted }.joined(separator: ", ")
        return "\(written(request, steps.map(told), says))\n\nNEW ON SCREEN SINCE THE LAST STEPS: \(names.isEmpty ? "no new controls" : short(names, longestNews))"
    }

    /// A button or link has come that is called what the user said: "... and continue".
    static func isNamed(_ request: String, _ news: [ScreenDigest.Item]) -> Bool {
        let buttons = news.filter { DoneGate.isButton($0) || TargetResolver.normalizedRole($0.role).contains("link") }
        guard !buttons.isEmpty, buttons.count <= buttonsOfOneStep else { return false }
        let said = Set(parts(request))
        func isUnspaced(_ word: String) -> Bool { word.contains(where: OnScreenLabelSearch.isUnspacedScript) }
        // Where nothing stands between two words, the name is looked for inside the sentence.
        func isSaid(_ word: String) -> Bool { isUnspaced(word) ? said.contains { $0.contains(word) } : said.contains(word) }
        return buttons.contains { button in
            let words = parts(button.title).filter { $0.count > 2 || isUnspaced($0) }
            return !words.isEmpty && words.allSatisfy(isSaid)
        }
    }

    /// Only a clear "missing" is one.
    static func isMissing(_ answer: String) -> Bool {
        let answer = answer.lowercased()
        return answer.contains("missing") && !answer.contains("complete")
    }

    // MARK: - In words

    private static func written(_ request: String, _ steps: [String], _ says: String?) -> String {
        let said = short(says, longestNews)
        return "THE REQUEST: \(request)\n\nTHE STEPS:" + steps.enumerated().map { "\n\($0.offset + 1). \($0.element)" }.joined()
            + (said.isEmpty ? "" : "\n\nWITH THE LAST STEPS IT TELLS THE USER (telling counts as done, claims about steps do not): \(said)")
    }

    private static func told(_ step: StepOutcome) -> String { "\(inWords(step.step)) -> \(step.ok ? "OK" : "FAILED"): \(short(step.detail, longest))" }

    /// "press Save", "type_text Hello Anna", "click 412,220". The same as on Windows and Linux, because the questions were
    /// tried with these words. What was written is told whole, with its line breaks: "one on each line" can't be judged
    /// otherwise, nor whether the end is there.
    static func inWords(_ step: ActionStep) -> String {
        var parts = [step.op]
        if let id = step.id { parts.append("#\(id)") }
        let keys = step.keys.flatMap { $0.isEmpty ? nil : $0.joined(separator: "+") }
        let told = [step.label, step.target].map { oneLine($0) } + [withLines(step.text)]
            + [step.url, step.query, step.path, step.destination, step.layout, step.command, step.key, keys].map { oneLine($0) }
        for words in told where !words.isEmpty && !parts.contains(words) { parts.append(words) }
        if let x = step.x, let y = step.y { parts.append("\(number(x)),\(number(y))") }
        if step.op == "zoom", let w = step.width, let h = step.height { parts.append("\(number(w))x\(number(h))") }
        if step.op == "scroll" { parts.append("\(step.dy ?? -6) lines") }
        return parts.joined(separator: " ")
    }

    private static func withLines(_ text: String?) -> String {
        let whole = PrivacyRedactor.redactText((text ?? "").trimmingCharacters(in: .whitespacesAndNewlines))
        let flat = whole.split(omittingEmptySubsequences: false, whereSeparator: \.isNewline).map { oneLine(String($0), longestText) }.joined(separator: "\\n")
        return flat.count <= longestText ? flat : String(flat.prefix(longestText)) + "\u{2026}"
    }

    private static func oneLine(_ text: String?, _ most: Int = 60) -> String {
        guard let text, text.contains(where: { !$0.isWhitespace }) else { return "" }
        let flat = PrivacyRedactor.redactText(text).split { $0.isWhitespace || $0 == "<" || $0 == ">" }.map { String($0) }.joined(separator: " ")
        return flat.count <= most ? flat : String(flat.prefix(most)) + "\u{2026}"
    }

    private static func number(_ value: Double) -> String {
        let rounded = (value * 1_000).rounded() / 1_000
        return rounded == rounded.rounded() && abs(rounded) < 1e9 ? String(Int(rounded)) : String(rounded)
    }

    private static func parts(_ text: String) -> [String] {
        text.precomposedStringWithCanonicalMapping.lowercased().split { !$0.isLetter && !$0.isNumber }.map { String($0) }
    }

    private static func short(_ text: String?, _ most: Int) -> String {
        String((text ?? "").split(whereSeparator: \.isWhitespace).joined(separator: " ").prefix(most))
    }
}
