import Foundation

/// Whether the user asked to be taken through something on the screen.
enum GuideRequest {
    /// They want to be led. Whether it is something on this Mac is for the model to see. "Write a recipe step by step" is not it.
    static func wantsToBeLed(_ said: String) -> Bool { has(said, ["guide me", "walk me through", "take me through", "lead me through", "show me step by step"]) }

    /// Rules out only a guide that nobody asked for.
    static func mayGuide(_ said: String) -> Bool { wantsToBeLed(said) || has(said, ["guide ", "step by step", "step-by-step", "show me how", "teach me", "where is ", "point out"]) }

    static func note(for said: String) -> String? { wantsToBeLed(said) ? note : nil }

    private static let note = "GUIDE: if the user wants to be led through something on this Mac, get to the right window yourself, then show the way there with `guide_steps` instead of writing the steps down."

    private static func has(_ said: String, _ cues: [String]) -> Bool {
        let low = said.lowercased()
        return cues.contains { low.contains($0) }
    }
}
