import Foundation

/// What happens after the user says no to a step. The no is about that step: it is left out and the task goes on. A second
/// no, or "stop", ends the task.
public enum DeclinedStep {
    static let goOnNote = "The user said no to that step. It was not done. Leave it out, do not reach the same result another way, and go on with the rest of the task. If nothing is left without it, reply with `more_steps: false` and say in one short sentence what was not done."

    /// Instead of yes or no, the user said what they want.
    static let somethingElseNote = "NOT DONE: Benson asked the user about that step, and LIVE USER STEERING is what they said instead of yes. Do what they say now. Take that step again only if it still belongs to what they want: Benson then asks again."

    /// `skipped`: steps of the same plan that had not run yet when the user said no.
    static func endsTask(planIsDone: Bool, skipped: Int, noes: Int) -> Bool {
        noes > 1 || (planIsDone && skipped == 0)
    }

    static func reply(isMessage: Bool) -> String {
        isMessage ? "Okay, I didn’t send it." : "Okay, I didn’t do it."
    }
}

/// What the model hears after it pressed Cmd+C or Cmd+X.
enum CopyResult {
    static let nothing = "nothing was copied. Select the text first, then copy"

    /// `text` is nil for a picture, a file or something a password manager put there.
    static func words(for text: String?) -> String {
        guard let text = text?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty else { return "copied something that is not text" }
        let line = PrivacyRedactor.redactText(text).split(whereSeparator: \.isWhitespace).joined(separator: " ")
        guard line.count > 90 else { return "copied \(text.count) characters: “\(line)”" }
        return "copied \(text.count) characters, from “\(line.prefix(40))…” to “…\(line.suffix(40))”"
    }
}
