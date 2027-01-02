import Foundation

/// A spoken command goes to the model at the first short pause, so it may be half a sentence: "open the file I got from".
/// The model is told so and can answer with the step `keep_listening`. Then nothing is done or shown, and what the
/// person says next completes the command. If nothing comes, the model is asked once more about what there is.
/// A step and not a field of the answer, because steps are taken as they arrive, and models write fields after them.
public enum SpokenPause {
    public static let op = "keep_listening"

    /// So long after the last word the person is taken to have finished. Of real people's pauses that are longer than
    /// the answer takes, two in three are over by then.
    public static let limitSeconds = 2.5

    /// Goes with the first request of a spoken command. A finished command that is held back costs more than half a sentence
    /// that is not, because what follows is joined to it anyway. So it asks for the step only when the words clearly break off.
    public static let mayGoOnNote =
        "(Sent at a short pause: the user may still be in the middle of the sentence. Only when the words clearly break off and "
        + "more must come (\"open the file I got from\") is the one step `keep_listening`: Benson then asks again with the whole "
        + "sentence. Act on anything that can be done or answered as it stands, also when it is short or ends in a small word "
        + "(\"log me in\", \"what is this for\").)"

    /// Goes with the second request, when nothing more was said.
    public static let saidAllNote =
        "(The user has stopped speaking: this is all they said. Do it, or ask for the part that is missing.)"

    /// What was heard right after the command, when it was not clear that the user said it.
    public static func heardAfterNote(_ words: String) -> String {
        let said = words.replacingOccurrences(of: "\"", with: "'").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        return "(Right after it, the microphone heard: \"\(said.prefix(2_000))\". If that goes on with the command, it belongs to it. If not, "
            + "somebody else in the room said it: then leave it out completely, and do not use, type or answer it.)"
    }

    /// What a request says about the pause it was sent at. Nil for a command that was typed: it is whole.
    /// `saidAll`: the model took the words for half a sentence before, and this is the second request.
    public static func note(isSpoken: Bool, saidAll: Bool, heardAfter: String?) -> String? {
        let after = heardAfter.map(heardAfterNote)
        if saidAll { return after.map { "\($0) \(saidAllNote)" } ?? saidAllNote }
        return after ?? (isSpoken ? mayGoOnNote : nil)
    }

    public static func asksToKeepListening(_ plan: ModelPlanResponse) -> Bool {
        plan.actions.contains { $0.op == op }
    }

    /// The model takes the words for half a sentence and nothing of its answer has run, so it is asked once more about what
    /// there is. That goes for a typed command too, which has nothing to wait for.
    public static func asksAgain(_ plan: ModelPlanResponse, turn: Int, saidAll: Bool, stepsTaken: Int) -> Bool {
        turn == 1 && !saidAll && stepsTaken == 0 && asksToKeepListening(plan)
    }

    /// The answer to the second request, which has nothing left to wait for.
    public static func withoutWaiting(_ plan: ModelPlanResponse) -> ModelPlanResponse {
        guard asksToKeepListening(plan) else { return plan }
        return ModelPlanResponse(
            say: plan.say,
            annotate: plan.annotate,
            actions: plan.actions.filter { $0.op != op },
            done: plan.done,
            need_screenshot: plan.need_screenshot,
            ignore: plan.ignore,
            sleep_listening: plan.sleep_listening,
            outline: plan.outline,
            tells_how: plan.tells_how,
            expect: plan.expect
        )
    }
}
