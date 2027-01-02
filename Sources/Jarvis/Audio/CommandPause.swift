import Foundation

// What happens in the pause that may end a command: when it counts as one, when what began in it is over, and what the
// pass that hears the whole command has heard.

/// What a command is told about a pause: how long it is by now, and once that the speech goes on.
struct PauseReport {
    /// Quiet after which a pause begins. Sound arrives in buffers, so 100 ms of quiet is now and then measured a little short.
    static let beginsSeconds = 0.09

    private var isReported = false
    private var lastResumedAt: CFAbsoluteTime = 0

    /// The pause so far in ms, once it is one.
    mutating func quiet(for seconds: Double) -> Int? {
        guard seconds >= Self.beginsSeconds else { return nil }
        isReported = true
        return Int((seconds * 1_000).rounded())
    }

    /// True when the command has to know that the speech goes on. What began in a pause it was told about (the final pass,
    /// the first look) is over then, however short that pause was.
    mutating func speech(after gap: Double, inCommand: Bool, now: CFAbsoluteTime) -> Bool {
        guard inCommand else {
            isReported = false
            return false
        }
        guard isReported || (gap >= 0.16 && now - lastResumedAt >= 0.15) else { return false }
        isReported = false
        lastResumedAt = now
        return true
    }
}

/// How much of a command a pass has heard.
struct FinalPassCover: Equatable, Sendable {
    var sessionGen: Int
    /// Ring cursor where the command's window starts.
    var windowStart: Int64
    var windowSamples: Int
    /// The last speech the voice detector had heard by then.
    var lastSpeechCursor: Int64
    /// Ring cursor where what it heard ends.
    var end: Int64 = .max

    /// Whether the soft end of the last word ("sheets") came after it began, which it has not heard then.
    func misses(softEnd: Int64) -> Bool { softEnd - 800 > end }

    /// Whether only quiet has followed. A word the voice detector heard since then would be missing.
    func isWhole(sessionGen: Int, windowStart: Int64, lastSpeechCursor: Int64) -> Bool {
        self.sessionGen == sessionGen && self.windowStart == windowStart && lastSpeechCursor <= self.lastSpeechCursor + 800
    }

    /// The same for a commit of this command.
    func includes(_ commit: FinalPassCover) -> Bool {
        isWhole(sessionGen: commit.sessionGen, windowStart: commit.windowStart, lastSpeechCursor: commit.lastSpeechCursor)
            && commit.windowSamples - windowSamples <= 48_000
    }

    /// What was said behind a command, from a pass that heard the command again too: all but as many words as that one had.
    /// Nil when it heard no more than the command.
    static func words(in heard: String, behind command: String) -> String? {
        let words = heard.split(whereSeparator: \.isWhitespace)
        let before = command.split(whereSeparator: \.isWhitespace).count
        return words.count > before ? words.dropFirst(before).joined(separator: " ") : nil
    }
}
