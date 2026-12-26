import Foundation

/// Whether a reply is asked for once more before anything of it was used: it could not be read, a filter took it for something
/// else, it was too long, or it only explains what Benson could do itself. One per task.
struct SecondAsk {
    enum Verdict: Equatable {
        /// Ask again, with Benson's own words about it.
        case again(note: String?)
        /// The words from before are still good.
        case useWhatWasTold
        case giveUp
    }

    private var wasUnusable = false, cutOffs = 0
    private var toldHow: ModelPlanResponse?
    private var thoughtAboutTelling = false
    /// A reply of this task was too long, so the ones after it may be longer.
    private(set) var needsRoom = false

    /// Words that only tell how something is done are not shown while they arrive.
    func holdsHowTo(at effort: ReasoningEffortLevel) -> Bool { !thoughtAboutTelling && TurnReasoningPolicy.isQuick(effort) }

    static func isTooLong(_ error: Error) -> Bool { LLMErrorClassifier.kind(of: error) == .truncated }

    /// The reply broke off. `taken`: how many of its steps were taken, which count in any case.
    mutating func brokeOff(_ error: Error, taken: Int) -> Verdict {
        if Self.isTooLong(error) {
            needsRoom = true
            // Twice in a row, and it will not get any shorter.
            if taken == 0, cutOffs == 0 {
                cutOffs += 1
                return .again(note: TurnReasoningPolicy.cutOffNote)
            }
        } else if taken == 0, !wasUnusable, LLMErrorClassifier.isWorthAskingAgain(error) {
            wasUnusable = true
            return .again(note: nil)
        }
        return toldHow == nil ? .giveUp : .useWhatWasTold
    }

    /// The plan to go by, or nil when the reply has to be thought about first.
    mutating func plan(of reply: ModelPlanResponse?, effort: ReasoningEffortLevel, taken: Int) -> ModelPlanResponse? {
        defer { cutOffs = 0 }
        guard let reply else { return toldHow }
        if taken == 0, holdsHowTo(at: effort), HowTo.isAll(reply) {
            thoughtAboutTelling = true
            toldHow = reply
            return nil
        }
        defer { toldHow = nil }
        // It was thought about, and telling is what the user wanted.
        return taken == 0 && HowTo.keepsToWords(reply) ? toldHow ?? reply : reply
    }
}
