import Foundation

/// Whether speech without Benson's name is the user's, by how loud it is compared with their own commands. Somebody else in
/// the room is further from the microphone: at two or three times the distance they are 6 to 10 dB quieter. A person's own
/// words after a pause are 8 dB quieter in 3 of 100 cases (757 pauses of real people, in 13 languages).
public enum SpeechLoudness {
    static let somebodyElseDb: Float = 8
    /// From here on it may be somebody else, and what was said has to tell.
    static let maybeDb: Float = 3
    /// One word can be soft. This much speech has to be heard before it is judged while it goes on.
    static let judgeAfterSeconds = 1.0
    /// What goes on after a command is told a little later: the first words after a pause can be soft. Over one second a person
    /// is 8 dB quieter than before in 4 of 100 cases, over one and a half in less than 3 (252 pauses of real people).
    static let tellRestAfterSeconds = 1.5
    /// What may be somebody else, by the voice too, is not listened to for longer. Without a voice to compare with it is heard to
    /// its end: people are 3 to 8 dB quieter over 4 seconds in 29 of 100 cases (104 longer stretches of the same people).
    static let maybeSeconds = 4.0
    /// Sound this far below the command so far is a pause in it, also when somebody else talks in it. A person's own soft
    /// syllables are that quiet too, but not for as long as a pause.
    static let pauseDb: Float = 14

    static let nothing: Float = -120
    static let frame = 320

    /// How loud the speech in 16 kHz audio is, in dB below full scale: the louder half of its 20 ms frames, without the
    /// silence around them. A single click does not count.
    public static func of(_ samples: [Int16]) -> Float {
        samples.count / frame >= 8 ? of(framePowers: framePowers(samples)) : nothing
    }

    /// The power of each 20 ms frame, 1 being full scale.
    static func framePowers(_ samples: [Int16]) -> [Double] {
        samples.withUnsafeBufferPointer { all in
            (0..<(samples.count / frame)).map { i in
                var sum = 0.0
                for s in all[(i * frame)..<((i + 1) * frame)] { sum += Double(s) * Double(s) }
                return sum / Double(frame) / (32_768 * 32_768)
            }
        }
    }

    static func of(framePowers: [Double]) -> Float {
        let n = framePowers.count
        guard n >= 8 else { return nothing }
        let powers = framePowers.sorted()
        // The few loudest frames may be a click, and 25 dB below the loud parts there is no speech any more.
        func withoutTheLoudest(_ count: Int) -> Int { count > 20 ? Int(Double(count) * 0.95) : count - 2 }
        let top = powers[withoutTheLoudest(n)]
        guard top > 1e-11, let first = powers.firstIndex(where: { $0 > top * 0.00316 }), n - first >= 2 else { return nothing }
        let last = first + withoutTheLoudest(n - first)
        let louder = powers[(first + (last + 1 - first) / 2)...last]
        return Float(10 * log10(louder.reduce(0, +) / Double(louder.count) + 1e-12))
    }

    public enum Speaker: Equatable, Sendable { case user, maybe, somebodyElse }

    /// `usual`: how loud the user's commands are. Without one to compare with, it is the user.
    public static func whoSpoke(_ heard: Float, usual: Float?) -> Speaker {
        guard let usual, usual > nothing + 20, heard > nothing else { return .user }
        let quieter = usual - heard
        return quieter > somebodyElseDb ? .somebodyElse : quieter > maybeDb ? .maybe : .user
    }

    /// Whether speech in the open mic is left out. With the name it is said to Benson, whoever says it. "Stop" and "go to
    /// sleep" always count. `noticed`: while it went on it was already taken for somebody else.
    public static func isLeftOut(_ who: Speaker, noticed: Bool, hasName: Bool, stops: Bool) -> Bool {
        !hasName && !stops && (who == .somebodyElse || (noticed && who == .maybe))
    }
}

/// Speech that was left out, because it was somebody else's as far as one can tell.
struct OthersHeard: Equatable {
    let loudness: Float
    /// When it ended (uptime).
    let until: Double
    /// Somebody else who was heard this short a time ago is still there.
    static let aroundSeconds = 30.0

    /// Whether speech that began then is still theirs: what anybody says this soon after their last words goes with them, as
    /// the caller's own does (`WakeAndSTTManager.restSeconds`), unless a louder voice says it. Often it is too short to know
    /// the voice by.
    func goOn(_ loudness: Float, from began: Double, louderBy most: Float = SpeechLoudness.maybeDb) -> Bool {
        loudness - self.loudness <= most && began - until <= WakeAndSTTManager.restSeconds
    }
}

/// The loudness of the last 15 seconds in 20 ms frames, and in which of them somebody spoke: who is in front of the
/// microphone, and since when.
struct LoudnessTrack {
    private static let kept: Int64 = 750
    /// A voice is known by this much of it.
    private static let newFrames: Int64 = 13
    private static let pauseFrames = 10
    /// Talk that a louder voice begins after: at least this much of it, in the last few seconds.
    private static let talkFrames = 40, lookBackFrames: Int64 = 250

    private var power = [Double](repeating: 0, count: Int(kept))
    private var speech = [Bool](repeating: false, count: Int(kept))
    private var frame: Int64 = -1
    private var sum = 0.0
    private var samples = 0
    private var spoken = false

    /// `end`: the cursor behind these samples.
    mutating func append(_ audio: UnsafeBufferPointer<Int16>, end: Int64, isSpeech: Bool) {
        var at = end - Int64(audio.count)
        for s in audio {
            let now = at / Int64(SpeechLoudness.frame)
            at += 1
            if now != frame { close(next: now) }
            sum += Double(s) * Double(s)
            samples += 1
            spoken = spoken || isSpeech
        }
    }

    private mutating func close(next: Int64) {
        if frame >= 0 {
            power[Int(frame % Self.kept)] = samples == 0 ? 0 : sum / Double(samples) / (32_768 * 32_768)
            speech[Int(frame % Self.kept)] = spoken
            // After a jump of the cursor, what lies between was never heard.
            var f = frame + 1
            while f < next, f - frame <= Self.kept {
                power[Int(f % Self.kept)] = 0
                speech[Int(f % Self.kept)] = false
                f += 1
            }
        }
        (frame, sum, samples, spoken) = (next, 0, 0, false)
    }

    private func frames(from: Int64, to: Int64, speechOnly: Bool) -> [Double] {
        let first = max(0, frame - Self.kept + 1, from / Int64(SpeechLoudness.frame))
        let last = min(frame, to / Int64(SpeechLoudness.frame))
        guard first < last else { return [] }
        return (first..<last).compactMap { f in
            let i = Int(f % Self.kept)
            return !speechOnly || speech[i] ? power[i] : nil
        }
    }

    func loudness(from: Int64, to: Int64) -> Float { SpeechLoudness.of(framePowers: frames(from: from, to: to, speechOnly: false)) }

    /// Whether what was heard last, after a pause, is a voice much quieter than the one before it: somebody else.
    func endsWithSomebodyElse(from: Int64, to: Int64) -> Bool {
        let heard = frames(from: from, to: to, speechOnly: false)
        let level = SpeechLoudness.of(framePowers: heard)
        guard level > SpeechLoudness.nothing else { return false }
        let pause = pow(10, Double(level - SpeechLoudness.pauseDb) / 10)
        guard let end = heard.lastIndex(where: { $0 >= pause }) else { return false }
        var start = end, quiet = 0
        for i in stride(from: end, through: 0, by: -1) {
            if heard[i] >= pause { (start, quiet) = (i, 0) } else { quiet += 1 }
            if quiet == Self.pauseFrames { break }
        }
        let before = SpeechLoudness.of(framePowers: Array(heard[..<start])), newest = SpeechLoudness.of(framePowers: Array(heard[start...end]))
        return newest > SpeechLoudness.nothing && before - newest > SpeechLoudness.somebodyElseDb
    }

    /// Where a voice began that is much louder than the talk before it, if one just did: the others were further away, and
    /// this is the user. Nil while the same voice goes on, and after silence.
    func louderVoice(now: Int64, earliest: Int64) -> Int64? {
        let size = Int64(SpeechLoudness.frame)
        let began = now - Self.newFrames * size
        let talk = frames(from: max(earliest, began - Self.lookBackFrames * size), to: began, speechOnly: true)
        guard talk.count >= Self.talkFrames else { return nil }
        return loudness(from: began, to: now) - SpeechLoudness.of(framePowers: talk) > SpeechLoudness.somebodyElseDb ? began : nil
    }
}

/// Somebody further away talks on while the user has stopped: a pause in their command, whoever makes sound in it.
struct FrontVoice {
    private var lastInFront: CFAbsoluteTime = 0
    /// The end of a word can be as quiet as a pause, for no longer than this.
    static let softEndSeconds = 0.3

    /// Whether what is heard as speech now may still be the end of the user's last word.
    func maySoftlyEnd(now: CFAbsoluteTime) -> Bool { now - lastInFront <= Self.softEndSeconds }

    /// `pauseBelow`: in a command, sound below this level is a pause. 0: not known yet, or no command.
    /// When the user's last sound was, if what is heard as speech now is somebody else.
    mutating func isSomebodyElse(rms: Float, isSpeech: Bool, pauseBelow: Float, now: CFAbsoluteTime) -> CFAbsoluteTime? {
        if pauseBelow <= 0 || rms >= pauseBelow { lastInFront = now }
        return isSpeech && now - lastInFront >= WakeAndSTTManager.quietEndsSpeechSeconds ? lastInFront : nil
    }
}
