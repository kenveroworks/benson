import Foundation

/// A script that would need the user's yes is turned down when one of Benson's own steps does the same. Nobody should
/// have to judge a script to have a window moved.
///
/// What the script does decides, never what the user said. A script for anything else is turned down once in a task, so
/// that the model looks for a step first, and only then does the user get to see a question about it.
public enum DirectStepFirst {
    static let ways = "Windows and full screen: `arrange_window` (left, right or maximize; it also leaves full screen). Keys: `key` or `hotkey`. "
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

    /// What the model hears instead of the user being asked, or nil when the user may be asked.
    static func refusal(for step: ActionStep, refusedBefore: Bool) -> String? {
        guard isScript(step) else { return nil }
        if worksTheScreen(step.script ?? step.command ?? "") {
            return "not run, and the user was not asked: Benson's own steps do this. \(ways)"
        }
        guard !refusedBefore else { return nil }
        return "not run yet, and the user was not asked: use Benson's own steps if they can do it. \(ways). Send the script again only if none of them can"
    }
}
