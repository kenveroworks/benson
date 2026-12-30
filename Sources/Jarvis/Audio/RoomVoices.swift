import Foundation

/// Whose voice was heard when, for Voice ID in a room where others talk too. The last second is looked at twice a second.
/// From that: which stretch of a command is the user's, that they have stopped although the talking goes on, and whether the
/// words that come in during a task are theirs at all.
///
/// Measured on 24 sentences with other people talking right before and after them: the user's stretch is found to about
/// 0.3 s, and that they stopped is known about 1.3 s later. People talking at the very same time are not told apart.
struct RoomVoices {
    struct Look: Equatable, Sendable {
        var start: Int64
        var end: Int64
        var score: Float
        /// Seconds of speech in it.
        var speech = 1.0
    }

    enum Voice: Equatable, Sendable { case user, someoneElse }

    static let window: Int64 = 16_000
    static let every = 0.5
    /// A look with less speech in it than this says nothing about anybody.
    static let leastSpeech = 0.4
    static let isUser: Float = 0.40
    static let isSomeoneElse: Float = 0.25
    /// Looks in a row that are someone else before the user has stopped: one can be a cough or a laugh.
    static let toBeSure = 2
    private static let margin: Int64 = 1_600
    private static let kept = 120

    private(set) var looks: [Look] = []

    mutating func add(_ look: Look) {
        looks.append(look)
        if looks.count > Self.kept { looks.removeFirst(looks.count - Self.kept) }
    }

    mutating func forget() { looks.removeAll() }

    private static func voice(_ look: Look) -> Voice? {
        look.score >= isUser ? .user : look.score < isSomeoneElse ? .someoneElse : nil
    }

    private func looks(since start: Int64) -> ArraySlice<Look> {
        looks[(looks.firstIndex { $0.end > start + Self.window / 2 } ?? looks.endIndex)...]
    }

    /// Who was heard last, if that was within a second of `now`.
    func talking(at now: Int64) -> Voice? {
        guard let last = looks.last, now - last.end <= Self.window else { return nil }
        return Self.voice(last)
    }

    /// The same, past a look or two that could be either.
    func talkedLast(at now: Int64) -> Voice? {
        looks.reversed().prefix { now - $0.end <= 3 * Self.window }.lazy.compactMap(Self.voice).first
    }

    func heardSomeoneElse(since start: Int64, until end: Int64 = .max) -> Bool {
        looks(since: start).contains { Self.voice($0) == .someoneElse && $0.start < end - Self.window / 2 }
    }

    /// Someone else was talking since `start`, and it was more than a word: the user's own "allow" can score below
    /// `isSomeoneElse`. Of 2,000 looks at the user's own voice with 0.7 s of speech in them, none did.
    func heardSomeoneElseTalking(since start: Int64) -> Bool {
        looks(since: start).contains { Self.voice($0) == .someoneElse && $0.speech >= VoiceCheck.enoughSeconds }
    }

    /// The user said something since `start`, and what goes on now is only other people.
    func userHasStopped(since start: Int64) -> Bool {
        let all = looks(since: start)
        guard all.contains(where: { Self.voice($0) == .user }) else { return false }
        return all.suffix(Self.toBeSure).filter { Self.voice($0) == .someoneElse }.count == Self.toBeSure
    }

    /// The user's own stretch between `start` and `end`. Nil when nobody else was heard in it, or the user was not.
    func usersPart(from start: Int64, to end: Int64) -> Range<Int64>? {
        let all = Array(looks(since: start)), hits = all.indices.filter { Self.voice(all[$0]) == .user }
        guard let first = hits.first, let last = hits.last else { return nil }
        let isElseBefore = all[..<first].contains { Self.voice($0) == .someoneElse }
        let isElseAfter = all[(last + 1)...].contains { Self.voice($0) == .someoneElse }
        guard isElseBefore || isElseAfter else { return nil }
        // A look that is only partly the user's scores lower by about as much.
        let usual = hits.map { all[$0].score }.sorted()[hits.count / 2]
        func share(_ look: Look) -> Int64 { Int64(Float(Self.window) * min(1, max(0, look.score / usual))) }
        var from = start, to = end
        if isElseBefore { from = all[first].end - share(all[first]) - Self.margin }
        if isElseAfter {
            to = all[last].start + share(all[last])
            if last + 1 < all.count, all[last + 1].start < all[last].end { to = max(to, all[last + 1].start + share(all[last + 1])) }
            to += Self.margin
        }
        from = max(start, from); to = min(end, to)
        return to - from >= Self.window / 4 ? from..<to : nil
    }

    /// Which stretches of the recording a command is heard from again when the user goes on with it: its own (`command`), and
    /// what they said next. Never what lies between the two once somebody else was heard there.
    static func heardAgain(_ command: [Range<Int64>], and next: Range<Int64>, isElseBetween: Bool) -> [Range<Int64>] {
        guard let last = command.last, !isElseBetween || next.lowerBound <= last.upperBound else { return command + [next] }
        return command.dropLast() + [last.lowerBound..<max(last.upperBound, next.upperBound)]
    }

    private static let edge: Int64 = 6_400
    private static let quiet = 5

    /// Looks a second long find where the voices change to about 0.3 s, which can be in the middle of a word. There is mostly
    /// a short pause, so each edge moves to the quietest tenth of a second within 0.4 s of it. In 612 rooms put together
    /// from people reading, exactly the user's words were left in 437 instead of 379; with a third voice going on behind
    /// them all the time, in 106 instead of 101 of 256.
    static func toPauses(_ part: Range<Int64>, in command: Range<Int64>, audio: (Range<Int64>) -> [Int16]) -> Range<Int64> {
        func moved(_ at: Int64) -> Int64 {
            let frame = SpeechLoudness.frame, around = (at - edge)..<(at + edge), samples = audio(around)
            guard samples.count == around.count else { return at }
            let levels: [Int] = stride(from: 0, to: samples.count, by: frame).map { i in
                let power: Double = samples[i..<(i + frame)].reduce(0.0) { $0 + Double($1) * Double($1) }
                return Int((power / Double(frame)).squareRoot() / 3)
            }
            var best = (level: Int.max, away: Int64.max, at: at)
            for i in 0...(levels.count - quiet) {
                let spot = around.lowerBound + Int64((2 * i + quiet) * frame / 2), away = abs(spot - at)
                let level = levels[i..<(i + quiet)].max() ?? 0
                if (level, away) < (best.level, best.away) { best = (level, away, spot) }
            }
            return best.at
        }
        let from = part.lowerBound > command.lowerBound ? max(command.lowerBound, moved(part.lowerBound)) : part.lowerBound
        let to = part.upperBound < command.upperBound ? min(command.upperBound, moved(part.upperBound)) : part.upperBound
        return to - from >= window / 4 ? from..<to : part
    }
}
