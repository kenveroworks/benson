import Foundation

/// A script that would need the user's yes is turned down when one of Benson's own steps does the same. Nobody should
/// have to judge a script to have a window moved.
///
/// What the script does decides, never what the user said. A script for anything else is turned down once in a task, so
/// that the model looks for a step first, and only then does the user get to see a question about it.
public enum DirectStepFirst {
    static let ways = "Windows and full screen: `arrange_window` (a half, a corner or maximize; it also leaves full screen). Keys: `key` or `hotkey`. "
        + "Buttons, fields and menus: `press`, `click`, `type_text`, `ax_menu`. Apps and pages: `open_app`, `open_url`"

    /// Whether the step is a script, also one that a terminal command carries.
    static func isScript(_ step: ActionStep) -> Bool {
        step.op == "applescript" || (step.op == "shell" && (step.command ?? "").lowercased().contains("osascript"))
    }

    /// The script only works the screen: windows, keys, clicks, menus, or a line typed into a terminal.
    static func worksTheScreen(_ script: String) -> Bool {
        let low = script.lowercased()
        // What reaches past the screen stays a question of its own.
        guard !low.contains("do shell script"), !low.contains("javascript") else { return false }
        if low.contains("do script") { return true }
        if low.contains("system events") {
            return ["keystroke", "key code", "click", "perform action", "axfullscreen", "window", "menu", "frontmost"].contains { low.contains($0) }
        }
        return ["bounds of", "set bounds", "miniaturized", "zoomed", "fullscreen", "full screen"].contains { low.contains($0) }
    }

    /// Why this step cannot run at all, so that nobody is asked about it.
    static func cannotRun(_ step: ActionStep, commandsAreOn: Bool, browserScriptsAreOn: Bool) -> String? {
        func isEmpty(_ text: String?) -> Bool { (text ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        switch step.op {
        case "cdp_eval":
            if !browserScriptsAreOn {
                return "not run: browser scripts are switched off in Settings. Read the page with `read_text` and work it with `press`, `click`, `type_text` and `scroll`"
            }
            return isEmpty(step.script) ? "not run: `script` is missing" : nil
        case "shell", "applescript":
            if !commandsAreOn { return "not run: commands and scripts are switched off in Settings. \(ways)" }
            return isEmpty(step.op == "shell" ? step.command : step.script) ? "not run: `\(step.op == "shell" ? "command" : "script")` is missing" : nil
        default: return nil
        }
    }

    /// A command that only copies or reads what was copied. Benson has steps for that, and they need no question.
    static func usesClipboard(_ step: ActionStep) -> Bool {
        step.op == "shell" && CommandFacts.parts(step.command ?? "").contains { ["pbcopy", "pbpaste"].contains(($0.words.first ?? "").components(separatedBy: "/").last ?? "") }
    }

    /// The user is asked in words about what a script does for them, so it has to say that.
    static func saysNothing(_ step: ActionStep) -> Bool {
        ["shell", "applescript", "cdp_eval"].contains(step.op) && PlainWords.purpose(of: step.label) == nil
    }

    static let sayWhatItDoes = "say in `label` what it does for the user, in their language and without technical words: they read that before they allow it"

    /// What the model hears instead of the user being asked, or nil when the user may be asked.
    static func refusal(for step: ActionStep, refusedBefore: Bool) -> String? {
        if usesClipboard(step) {
            return "not run, and the user was not asked: `copy_text` copies a passage by its first and last words, `clipboard_set` puts text on the clipboard, `clipboard_get` reads it"
        }
        guard isScript(step) else {
            return !refusedBefore && saysNothing(step) ? "not run yet, and the user was not asked: \(sayWhatItDoes). Then send it again" : nil
        }
        if worksTheScreen(step.script ?? step.command ?? "") {
            return "not run, and the user was not asked: Benson's own steps do this. \(ways)"
        }
        guard !refusedBefore else { return nil }
        return "not run yet, and the user was not asked: use Benson's own steps if they can do it. \(ways). Send the script again only if none of them can, and \(sayWhatItDoes)"
    }
}
