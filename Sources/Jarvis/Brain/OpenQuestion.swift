import Foundation

/// When Benson last asked the user something. What they say next is the answer, and it still is with its second half joined
/// to it.
struct OpenQuestion {
    /// How long after its question the next words are the answer.
    static let answerWindowSeconds: TimeInterval = 45

    private(set) var askedAt: Date?
    private var words = ""
    /// The command that took the question, as its answer.
    private var taken: (by: UUID, askedAt: Date?, words: String)?

    mutating func ask(_ words: String = "", at now: Date) { (self.words, askedAt) = (words, now) }

    mutating func take(by task: UUID, at now: Date = Date()) {
        taken = (task, askedAt, isAnswered(at: now) ? words : "")
        askedAt = nil
    }

    /// What Benson had asked, when this command is the answer to it.
    func words(answeredBy task: UUID?) -> String { taken.flatMap { $0.by == task ? $0.words : nil } ?? "" }

    /// The command is about to start over with more words. It may not have taken the question yet.
    mutating func giveBack(from task: UUID) {
        guard let taken, taken.by == task else { return }
        (askedAt, words) = (taken.askedAt, taken.words)
    }

    mutating func close() { (askedAt, taken) = (nil, nil) }

    func isAnswered(at now: Date) -> Bool {
        askedAt.map { (0...Self.answerWindowSeconds).contains(now.timeIntervalSince($0)) } ?? false
    }
}
