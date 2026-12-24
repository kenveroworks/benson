import Foundation

/// The user scrolled while Benson was working. The work goes on; only a step aimed at a place in a picture taken before
/// that is not carried out, as something else is there now.
enum MovedPage {
    /// Steps that go to a point or a numbered element of the picture they were planned on. Opening, typing, keys and
    /// pressing by name find their target when they run.
    private static let aimed: Set<String> = ["click", "double_click", "right_click", "hover", "drag", "ax_press", "zoom"]

    static func aimsAtPicture(_ step: ActionStep) -> Bool {
        aimed.contains(step.op) && (step.id != nil || (step.x != nil && step.y != nil))
    }

    private static let marker = "the user scrolled after this picture was taken"

    static func skipped(_ step: ActionStep) -> String {
        "ERR \(step.op): not done, \(marker). Aim again from the new screenshot."
    }

    static func wasSkipped(in results: [String]) -> Bool { results.contains { $0.contains(marker) } }

    static let note = "NOTE: The user had the page scrolled while you worked. Carry on from what is on screen now, and do not scroll back."
}
