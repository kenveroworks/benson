import Foundation

/// How long Benson keeps listening after it was last used, before it waits for its name again.
///
/// Only what is said to Benson counts as use. Talk with someone else never keeps it listening, and once that is
/// clearly a conversation Benson stops listening sooner. Times are seconds on any clock that only moves forward.
public struct OpenMicWindow: Equatable, Sendable {

    /// What Settings offers, in minutes.
    public static let choices = [1, 2, 5, 10, 15, 30, 60]
    public static let defaultMinutes = 5

    /// This many sentences in a row for someone else make a conversation, once Benson has been left alone for
    /// `conversationSeconds`.
    static let conversationSentences = 3
    static let conversationSeconds = 60.0

    public enum Ending: Equatable, Sendable {
        case silence
        case conversation
    }

    private var lastUse: Double
    private var sideTalk = 0
    /// How things stood before the last use, for words that turn out not to have been for Benson.
    private var beforeUse: Before?

    private struct Before: Equatable, Sendable {
        var lastUse: Double
        var sideTalk: Int
    }

    public init(startedAt now: Double) {
        lastUse = now
    }

    /// The choice closest to a saved number.
    public static func choice(closestTo minutes: Int) -> Int {
        choices.min { abs($0 - minutes) < abs($1 - minutes) } ?? defaultMinutes
    }

    public static func label(minutes: Int) -> String {
        switch minutes {
        case 1: "1 minute"
        case 60: "1 hour"
        default: "\(minutes) minutes"
        }
    }

    /// Something was said to Benson, or a key or button started it.
    public mutating func used(at now: Double) {
        beforeUse = Before(lastUse: lastUse, sideTalk: sideTalk)
        lastUse = now
        sideTalk = 0
    }

    /// Benson is still busy with that: working, asking, answering, or hearing the rest of it.
    public mutating func stillInUse(at now: Double) {
        lastUse = max(lastUse, now)
    }

    /// A sentence for someone else.
    public mutating func heardSideTalk() {
        sideTalk += 1
    }

    /// The last use was no use: those words were for someone else.
    public mutating func takeBackUse() {
        if let beforeUse {
            lastUse = beforeUse.lastUse
            sideTalk = beforeUse.sideTalk
        }
        beforeUse = nil
        heardSideTalk()
    }

    /// Why Benson should stop listening now, or nil to go on.
    public func ending(at now: Double, minutes: Int) -> Ending? {
        let unused = now - lastUse
        if unused >= Double(minutes) * 60 { return .silence }
        if sideTalk >= Self.conversationSentences, unused >= Self.conversationSeconds { return .conversation }
        return nil
    }
}
