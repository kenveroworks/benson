import Foundation

/// Limits for local waiting (`wait_for`, and the optional `expect` on any step).
public enum WaitPolicy {
    public static let defaultWaitForTimeoutMs = 3000
    public static let defaultExpectTimeoutMs = 2500
    public static let minTimeoutMs = 200
    public static let maxTimeoutMs = 15000
    public static let pollIntervalMs = 200
    /// Smart waiting: shortest pause between two looks, even when the screen keeps changing.
    public static let minSmartPollMs = 40

    /// One `pause` is at most this long. It is only for a wait the user asked for.
    static let maxPauseSeconds = 60
    /// A pause that the model adds by itself and that is shorter than this is of no use: every step waits for its own control.
    static let shortPauseSeconds = 3

    /// A step that does nothing but let time pass.
    static func onlyWaits(_ op: String) -> Bool { op == "pause" || op == "wait_ms" }

    static func clampedPauseSeconds(_ requested: Int?) -> Int { min(max(requested ?? 1, 1), maxPauseSeconds) }

    /// Whether a pause is one the user wants, which the model shows by the words that the user said about it. One word says
    /// little: in "save it" the model may pause to "save".
    static func isPauseWanted(inTheUsersWords words: String?, command: String) -> Bool {
        func parts(_ text: String) -> [String] { text.lowercased().split { !$0.isLetter && !$0.isNumber }.map(String.init) }
        let given = parts(words ?? ""), said = parts(command)
        guard OnScreenLabelSearch.wordCount(given.joined(separator: " ")) >= 2 else { return false }
        // Without spaces there are no words to compare, so it has to stand there as it is.
        if given.joined().contains(where: OnScreenLabelSearch.isUnspacedScript) { return said.joined().contains(given.joined()) }
        return given.filter(said.contains).count * 3 >= given.count * 2
    }

    public static func clampedTimeout(_ requested: Int?, defaultMs: Int) -> Int {
        min(max(requested ?? defaultMs, minTimeoutMs), maxTimeoutMs)
    }
}
