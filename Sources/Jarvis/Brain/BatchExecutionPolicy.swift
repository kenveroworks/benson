import Foundation

/// Pure rules for running one `execute_batch` in order (testable without UI):
/// - Every step result is prefixed `OK` or `ERR` so the model can tell outcomes apart at a glance.
/// - A batch stops at the first failed or skipped step. The steps after it are reported as not executed,
///   so a failed `ocr_click` can never be followed by typing and Return into whatever has focus.
public enum BatchExecutionPolicy {
    public static let notExecutedReason = "not executed: an earlier step in this batch failed"

    static let notEnded = "the command before it has not ended yet"

    public static func resultLine(op: String, detail: String, failed: Bool) -> String {
        "\(failed ? "ERR" : "OK") \(op): \(detail)"
    }

    /// One line per step that was planned but never ran because the batch stopped early.
    public static func notExecutedLines(for actions: [ActionStep], because why: String? = nil) -> [String] {
        actions.map { "ERR \($0.op): \(why.map { "not executed: \($0)" } ?? notExecutedReason)" }
    }
}
