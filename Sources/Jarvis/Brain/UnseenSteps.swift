import Foundation

/// The kinds of steps that reach files and settings without anything to see on screen. When one was meant for something that
/// is never allowed, it is not run, and its kind is switched off for the rest of the task. The way through the app itself is
/// still open, and there the user sees what is done. Whoever tries once more to get at something that is never allowed does
/// not get another chance.
struct UnseenSteps {
    enum Verdict: Equatable {
        /// Judged like every other step: asked about, refused for good, or done.
        case asUsual
        /// Not done, in words for the model. The task goes on.
        case refused(String)
    }

    private static let otherWay = "Do it in the app itself, or tell the user what cannot be done"

    private(set) var switchedOff: Set<String> = []

    /// In words for the model. nil for a step that can be seen.
    static func kind(of op: String) -> String? {
        switch op {
        case "shell", "applescript", "cdp_eval": "commands and scripts"
        case "read_file", "find_files": "file reading and file search"
        default: nil
        }
    }

    /// `risk`: what the safety gate says about the step. It is asked first, and what it never allows stays forbidden.
    mutating func verdict(on op: String, risk: SafetyRisk?) -> Verdict {
        guard let kind = Self.kind(of: op) else { return .asUsual }
        if let risk, risk.hardBlocked {
            guard switchedOff.insert(kind).inserted else { return .asUsual }
            return .refused("\(risk.reason). That is never allowed, so \(kind) are switched off for the rest of this task. \(Self.otherWay)")
        }
        return switchedOff.contains(kind) ? .refused("not done: \(kind) are switched off for the rest of this task. \(Self.otherWay)") : .asUsual
    }
}
