import ApplicationServices
import CoreGraphics
import Foundation

public enum PressOutcome: Sendable, Equatable {
    /// The app said it did it, or something changed that shows it did.
    case pressed
    /// It is certain that nothing was pressed, so another way of pressing is safe.
    case notPressed
    /// The app did not say, and nothing shows it either way. Pressing again could do it twice.
    case uncertain
}

public struct PressResult: Sendable {
    public let outcome: PressOutcome
    public let point: CGPoint?
    public let detail: String
    /// What lies over the control where it was clicked.
    let over: String?

    public init(_ outcome: PressOutcome, point: CGPoint? = nil, detail: String, over: String? = nil) {
        self.over = over
        self.outcome = outcome
        self.point = point
        self.detail = detail
    }

    public var ok: Bool { outcome == .pressed }
    public var isUncertain: Bool { outcome == .uncertain }

    static func uncertain(_ what: String, point: CGPoint? = nil) -> PressResult {
        PressResult(.uncertain, point: point, detail: "\(what): \(PressCheck.uncertainNote)")
    }
}

/// What can be read about a control and its app around a press. Only facts read both before and after count, so
/// an app too busy to answer is never mistaken for a change.
public struct PressFacts: Sendable, Equatable {
    public private(set) var values: [String: String] = [:]

    public init(_ values: [String: String] = [:]) { self.values = values }

    public subscript(name: String) -> String? {
        get { values[name] }
        set { values[name] = newValue }
    }

    /// The name of something that changed since `before`, or nil.
    public func change(since before: PressFacts) -> String? {
        values.keys.sorted().first { key in before.values[key].map { $0 != values[key] } ?? false }
    }
}

/// Decides what an app's answer to a press means. An error is often only a late answer: a button that opens a
/// modal dialog does not return until the dialog closes, long after the wait for it has ended. So a second press
/// needs certainty that the first one did nothing, not just the lack of a "yes".
public enum PressCheck {
    /// How long an app gets to answer a press. Reads elsewhere use much shorter limits, which a press would
    /// often outlast.
    static let answerTimeout: Float = 1.0
    /// How long to look for a sign of the press once the app has not confirmed it.
    static let evidenceWaitMs = 1_200
    static let pollMs = 60
    /// An app that has not answered by now is probably busy with what the press opened.
    static let lateAnswerMs = 120

    /// Fixed words, so that a result can be recognised on its way to the model, the skill player and the ledger.
    public static let uncertainMark = "it is not known whether this worked"
    public static let uncertainNote = uncertainMark
        + ". It was not confirmed and nothing shows it yet. It may have worked, so it was not done a second time. "
        + "Look at the screen first, and do it again only if that shows it did not work."

    public static func isUncertain(_ detail: String) -> Bool { detail.contains(uncertainMark) }

    /// Not known to have worked, or not pressed at all because another app was at that place.
    static func didNotWork(_ detail: String) -> Bool { isUncertain(detail) || PressTargetPolicy.isRefusal(detail) }

    /// Whether an error proves that nothing was pressed: the control is gone, or it takes no such action.
    /// `offersPress` is whether the control listed the press among its actions, nil when it did not answer.
    static func provesNothingHappened(_ error: AXError, offersPress: Bool?) -> Bool {
        switch error {
        case .actionUnsupported, .invalidUIElement, .illegalArgument, .apiDisabled, .notImplemented:
            return true
        case .success, .cannotComplete:
            return false
        default:
            // Some apps answer with an unrelated error after acting. Not when the control has no press at all.
            return offersPress == false
        }
    }

    /// Presses once and says what came of it. `perform` is called exactly once, on a thread of its own: some apps answer
    /// only when the dialog that the press opened is closed again. So the facts are looked at while the answer is late as
    /// well, and a change there counts as pressed (rule 1.10). `error` is nil when the app had not answered by then.
    static func attempt(
        offersPress: Bool?,
        facts: @escaping () -> PressFacts,
        perform: @escaping () -> AXError,
        sleep: (Int) -> Void = { usleep(UInt32($0) * 1_000) }
    ) -> (outcome: PressOutcome, change: String?, error: AXError?) {
        let before = facts()
        let answering = OnItsOwn(perform)
        var late = answering.result(withinMs: lateAnswerMs), looking: OnItsOwn<PressFacts>?
        while late == nil {
            // An app that is busy does not tell the facts either, so nobody waits for them.
            if let now = looking?.result(withinMs: 0) {
                if let change = now.change(since: before) { return (.pressed, change, nil) }
                looking = nil
                late = answering.result(withinMs: pollMs)
            } else {
                looking = looking ?? OnItsOwn(facts)
                late = answering.result(withinMs: 10)
            }
        }
        let answer = late ?? .cannotComplete
        if answer == .success { return (.pressed, nil, answer) }
        if provesNothingHappened(answer, offersPress: offersPress) { return (.notPressed, nil, answer) }
        var waited = 0
        while true {
            if let change = facts().change(since: before) { return (.pressed, change, answer) }
            guard waited < evidenceWaitMs else { return (.uncertain, nil, answer) }
            sleep(pollMs)
            waited += pollMs
        }
    }

    /// Work on a thread of its own, so that nobody has to wait for its end.
    private final class OnItsOwn<Value>: @unchecked Sendable {
        private let work: () -> Value
        private let done = DispatchGroup()
        private var value: Value?

        init(_ work: @escaping () -> Value) {
            self.work = work
            done.enter()
            Thread.detachNewThread { [self] in
                value = self.work()
                done.leave()
            }
        }

        func result(withinMs ms: Int) -> Value? { done.wait(timeout: .now() + .milliseconds(ms)) == .success ? value : nil }
    }

    enum Step {
        case tried(PressOutcome, detail: String)
        /// Not a control: look at what contains it.
        case skip
        case stop(String)
    }

    /// Presses a control or the nearest one that contains it. Goes on to the container only when it is certain
    /// that the one inside was not pressed: a row often does the same as the button in it.
    static func pressNearest<Node>(_ node: Node, levels: Int = 4, press: (Node) -> Step, parent: (Node) -> Node?) -> PressResult {
        var current: Node? = node
        for _ in 0..<levels {
            guard let here = current else { break }
            switch press(here) {
            case .tried(.pressed, let detail): return PressResult(.pressed, detail: detail)
            case .tried(.uncertain, let detail): return .uncertain(detail)
            case .stop(let why): return PressResult(.notPressed, detail: why)
            case .tried(.notPressed, _), .skip: current = parent(here)
            }
        }
        return PressResult(.notPressed, detail: "Element does not support safe background AXPress")
    }

    /// The other way of pressing, only when the first is known to have done nothing.
    static func orElse(_ first: PressResult, _ other: () -> PressResult) -> PressResult {
        first.outcome == .notPressed ? other() : first
    }
}
