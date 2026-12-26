import Foundation

/// What to do when one step after the other fails. A person who watches wants to hear after the second try what is in the
/// way, not to see Benson try everything it can think of.
enum StuckPolicy {
    /// Failed turns in a row after which the model is told to say what is in the way.
    static let sayAfter = 2
    /// Failed turns in a row after which the task ends.
    static let endAfter = 5

    static func note(failedInARow: Int) -> String? {
        guard failedInARow >= sayAfter else { return nil }
        return "The last \(failedInARow) tries failed. Go on only if a clearly different direct step will do it. If not, stop: no actions, `more_steps: false`, and one short sentence in `say` about what is in the way."
    }

    static func shouldEnd(failedInARow: Int) -> Bool { failedInARow >= endAfter }
}
