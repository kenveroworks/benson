import Foundation

/// A quick reply likes to explain how something is done when Benson could just do it. The model says itself that it is about to
/// (`tells_how`). Before the user hears that, it is thought about once. When somebody wants to learn it, or when it cannot be
/// undone, it stays with the words, and those are ready by then.
enum HowTo {
    /// The words themselves are left out: they can come from a page, and this is Benson speaking.
    static let note =
        "BENSON: You were about to tell the user how this is done instead of doing it. Do it yourself now. "
            + "Only when they said that they want to learn it or do it themselves, or when it cannot be undone, costs money or reaches other people, "
            + "open and change nothing: reply with no actions and an empty `say`, and they hear the words you had ready."

    /// Nothing but words that tell how it is done.
    static func isAll(_ plan: ModelPlanResponse) -> Bool {
        plan.tells_how && plan.actions.isEmpty && !plan.ignore && !plan.sleep_listening && !plan.need_screenshot
            && plan.annotate?.isEmpty != false && !isBlank(plan.say)
    }

    /// It was thought about, and telling is what the user wanted.
    static func keepsToWords(_ plan: ModelPlanResponse) -> Bool { plan.actions.isEmpty && !plan.ignore && !plan.sleep_listening && isBlank(plan.say) }

    private static func isBlank(_ words: String?) -> Bool { (words ?? "").allSatisfy(\.isWhitespace) }
}
