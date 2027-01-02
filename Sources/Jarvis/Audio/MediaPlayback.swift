import CoreAudio
import Foundation
import IOKit.pwr_mgt
import os

// The open mic while something plays. After a command the microphone stays open for follow-ups, and it hears a
// video, a call or music through the speakers as well as the user. Nothing in the audio says which is which, so while
// another app plays sound the microphone can hear, only speech that names Benson counts, plus a one-breath local
// command ("pause", "volume up"). `OpenMicMediaPolicy` decides, from plain values; `MediaPlaybackMonitor` knows what
// is playing; `WakeAndSTTManager` keeps everything else from leaving the voice loop.

// MARK: - Policy

/// A stretch of time (system uptime, seconds) in which another app played sound the microphone can hear.
public struct PlaybackInterval: Equatable, Sendable {
    public var start: Double
    /// Nil while it still plays.
    public var end: Double?
    /// The app, for the activity log.
    public var app: String?
    /// The app has the microphone too: what is said may be for the people in a call, also with headphones on.
    public var isCall = false
    /// What came through, when Benson hears what the Mac plays. Nil when it only knows that a stream is open.
    public var sound: Sound?

    public struct Sound: Equatable, Sendable {
        public var last: Double
        /// All of it together, without the silence in between.
        public var seconds: Double

        public init(last: Double, seconds: Double) {
            self.last = last
            self.seconds = seconds
        }
    }

    public init(start: Double, end: Double? = nil, app: String? = nil, sound: Sound? = nil) {
        self.start = start
        self.end = end
        self.app = app
        self.sound = sound
    }

    /// How long it has made sound for.
    func soundSeconds(now: Double) -> Double { sound?.seconds ?? (end ?? now) - start }

    /// An alert, a move in a game, one short word: nothing that talks on.
    func isShort(now: Double) -> Bool { soundSeconds(now: now) < OpenMicMediaPolicy.shortSoundSeconds }

    /// When it fell silent, or nil while it plays. A short sound is over as soon as it is quiet; something that talks
    /// may only be between two sentences.
    func silentSince(now: Double) -> Double? {
        if let end { return end }
        guard let sound, isShort(now: now), now - sound.last > OpenMicMediaPolicy.shortSoundQuietSeconds else { return nil }
        return sound.last
    }
}

public enum OpenMicMediaPolicy {
    /// Shorter sounds are alerts, not something that talks: they hold nothing back once they are over.
    public static let shortSoundSeconds = 1.5
    /// A short sound is over after this much quiet. More than two looks at what plays.
    public static let shortSoundQuietSeconds = 0.5
    /// Playback noticed this long after speech began was already on: a stream opens before its first word, and it
    /// is only looked for a few times a second.
    public static let onsetSlackSeconds = 0.5
    /// Speech that begins this soon after playback ended may still be its last word.
    public static let releaseTailSeconds = 0.25
    /// When playback starts while the user is talking, what they said counts if they finish within this long.
    public static let lateStartGraceSeconds = 0.6
    /// After Benson pressed pause, the app may keep its silent stream open (browsers do for ten seconds). Speech
    /// counts again once the microphone has heard nothing for this long.
    public static let ownPauseQuietSeconds = 1.2
    /// Speech without the wake word is only looked at as a local command up to this many words.
    public static let maxLocalCommandWords = 5

    public enum Verdict: Equatable, Sendable {
        /// The user's own speech, as far as playback is concerned.
        case open
        /// May be what the speakers play: it needs the wake word.
        case held
    }

    /// Whether speech that began at `speechStart` and is being judged at `now` may come from the speakers.
    public static func verdict(speechStart: Double, now: Double, playback: [PlaybackInterval]) -> Verdict {
        for interval in playback {
            let ended = interval.silentSince(now: now)
            let end = ended ?? now
            guard interval.start < now, end > speechStart - releaseTailSeconds else { continue }
            // Speech that began with a short sound may be that sound: one word in a video.
            if ended != nil, interval.isShort(now: now), interval.sound == nil || speechStart < interval.start { continue }
            if interval.start <= speechStart + onsetSlackSeconds { return .held }
            if end - interval.start > lateStartGraceSeconds { return .held }
        }
        return .open
    }

    /// Whether somebody who begins to speak now could be what the speakers play. What played while the last command was
    /// given, and has stopped since, does not matter for that.
    static func playsNow(_ playback: [PlaybackInterval], now: Double) -> Bool {
        verdict(speechStart: now, now: now, playback: playback) == .held
    }

    /// Playback as it stands after Benson itself pressed pause at `pausedAt`: over, once the microphone stayed
    /// quiet from then until this speech began. `onsets` are the times it heard speech begin since the pause.
    public static func afterOwnPause(
        _ playback: [PlaybackInterval],
        pausedAt: Double?,
        onsets: [Double],
        speechStart: Double
    ) -> [PlaybackInterval] {
        guard let pausedAt, speechStart - pausedAt >= ownPauseQuietSeconds else { return playback }
        // The word "pause" itself and the last sound in the room come within moments of the key press.
        let soundSince = onsets.contains { $0 > pausedAt + 0.4 && $0 < speechStart - 0.05 }
        guard !soundSince else { return playback }
        return playback.map { interval in
            guard !interval.isCall, interval.start <= pausedAt, (interval.end ?? .infinity) > pausedAt else { return interval }
            var over = interval
            over.end = pausedAt
            return over
        }
    }

    // MARK: The rest of a command

    /// What plays has to be this much quieter at the microphone than the command: it would have to get as much louder, all of a
    /// sudden, as somebody else is quieter than the user, to be taken for them.
    private static let playsFarBelowDb = SpeechLoudness.somebodyElseDb + SpeechLoudness.maybeDb

    /// Whether the rest of a command counts while this plays (`whereUserGoesOn`).
    static func playsFarBelow(played: Float, usual: Float) -> Bool {
        played > SpeechLoudness.nothing && usual - played >= playsFarBelowDb
    }

    /// A command is taken at a short pause, and the user may go on after it. While something plays, that counts without the
    /// name only when it cannot be what plays: that is much quieter at the microphone, and what is said now is as loud as the
    /// command.
    /// `after`: all that was heard since the command. `played`: how loud what plays was before it. `usual`: the command.
    /// Where in `after` the user went on. Nil while nobody has, or when it may be what plays.
    static func whereUserGoesOn(after: [Int16], played: Float, usual: Float, withinSeconds: Double) -> Int? {
        let powers = SpeechLoudness.framePowers(after), tenth = 5, softBeginning = 10
        let least = pow(10, Double(usual - SpeechLoudness.somebodyElseDb) / 10)
        guard playsFarBelow(played: played, usual: usual), powers.count >= tenth,
              let loud = (0...(powers.count - tenth)).first(where: { powers[$0..<($0 + tenth)].reduce(0, +) / Double(tenth) >= least }),
              Double(loud * SpeechLoudness.frame) / 16_000 <= withinSeconds else { return nil }
        let start = max(0, loud - softBeginning)
        // What plays may have become louder since.
        guard usual - SpeechLoudness.of(framePowers: Array(powers[..<start])) >= playsFarBelowDb else { return nil }
        let said = SpeechLoudness.of(framePowers: Array(powers[loud...]))
        return said > SpeechLoudness.nothing && SpeechLoudness.whoSpoke(said, usual: usual) == .user ? start * SpeechLoudness.frame : nil
    }

    // MARK: Local commands

    /// The commands that still work without the wake word: playback, sound, the view, and moving between tabs, each
    /// handled on this Mac by `JarvisOrchestrator.tryLocalFastPath`. Commands that type, paste, submit, save, close or
    /// open something are left out: a video can say "enter" or "close tab" too.
    public static let localCommands: Set<String> = [
        "pause", "play", "resume", "unpause", "pause video", "resume video", "play video", "unpause video",
        "pause the video", "play the video", "pause music", "resume music", "play music", "pause playback",
        "resume playback",
        "next track", "next song", "skip track", "skip song", "previous track", "previous song", "last track", "last song",
        "skip forward", "skip ahead", "skip 10 seconds", "forward 10 seconds",
        "rewind", "rewind 10 seconds", "skip back", "go back 10 seconds", "back 10 seconds",
        "full screen", "fullscreen", "go full screen", "make it full screen", "enter full screen", "exit full screen",
        "leave full screen",
        "captions", "captions on", "captions off", "toggle captions", "subtitles on", "subtitles off", "toggle subtitles",
        "volume up", "turn it up", "louder", "increase volume", "volume down", "turn it down", "quieter", "decrease volume",
        "mute", "mute audio", "mute sound", "unmute", "unmute audio",
        "brightness up", "brighter", "increase brightness", "brightness down", "dimmer", "decrease brightness",
        "scroll down", "scroll up", "page down", "page up", "zoom in", "zoom out", "reset zoom",
        "next tab", "previous tab"
    ]

    /// Said about something that plays, these stop it: the play/pause key.
    static let stopPlaying: Set<String> = ["stop", "stop it", "stop the video", "stop video", "stop the music", "stop music", "stop playing"]

    /// The local command `text` is, whole, or nil. Politeness around it is ignored; any other word is not.
    public static func localCommand(in text: String) -> String? {
        var words = text.lowercased()
            .replacingOccurrences(of: "’", with: "'")
            .split(whereSeparator: { !($0.isLetter || $0.isNumber || $0 == "'") })
            .map { $0 == "ten" ? "10" : String($0) }
        if words.first == "please" { words.removeFirst() }
        if words.count > 2, ["can", "could"].contains(words[0]), words[1] == "you" { words.removeFirst(2) }
        if let last = words.last, words.count > 1, ["please", "now"].contains(last) { words.removeLast() }
        guard !words.isEmpty, words.count <= maxLocalCommandWords else { return nil }
        let phrase = words.joined(separator: " ")
        if stopPlaying.contains(phrase) { return "pause" }
        return localCommands.contains(phrase) ? phrase : nil
    }
}

/// What was playing, newest last. Only the last minute matters.
struct PlaybackHistory: Sendable {
    private(set) var intervals: [PlaybackInterval] = []
    private var lastSampleAt: Double?

    var isPlaying: Bool { intervals.last.map { $0.end == nil } ?? false }

    /// Records one look at the speakers. `isLoud`: whether sound came through, nil when Benson cannot hear it. True when
    /// playing started or stopped.
    mutating func record(playing: Bool, app: String?, isLoud: Bool? = nil, isCall: Bool = false, now: Double) -> Bool {
        defer { lastSampleAt = now }
        let changed = playing != isPlaying
        if playing {
            if changed, !continues(now: now) {
                // It began after the last look. On the first look it may have been on for hours.
                intervals.append(PlaybackInterval(start: lastSampleAt ?? 0, app: app))
            }
            intervals[intervals.count - 1].end = nil
            intervals[intervals.count - 1].isCall = isCall
            if isCall { intervals[intervals.count - 1].app = app }
            hear(isLoud, isNew: changed, now: now)
        } else if changed {
            intervals[intervals.count - 1].end = intervals[intervals.count - 1].sound?.last ?? now
        }
        if (intervals.first?.end ?? now) < now - 60 { intervals.removeAll { ($0.end ?? now) < now - 60 } }
        return changed
    }

    /// Whether this goes on with what played before: a gap between two sounds of the same thing (an ad, the next
    /// video). Two short sounds are not one long one, however close together.
    private func continues(now: Double) -> Bool {
        guard let last = intervals.last, let end = last.end else { return false }
        guard last.sound != nil else { return now - end < 1 }
        return !last.isShort(now: now) && now - end < 1 + AudioOutputProbe.quietSeconds
    }

    private mutating func hear(_ isLoud: Bool?, isNew: Bool, now: Double) {
        guard let isLoud else {
            intervals[intervals.count - 1].sound = nil
            return
        }
        if isLoud, !isNew, let over = intervals[intervals.count - 1].silentSince(now: now) {
            // A short sound was over already: this is the next one.
            intervals[intervals.count - 1].end = over
            intervals.append(PlaybackInterval(start: lastSampleAt ?? now, app: intervals[intervals.count - 1].app, sound: .init(last: now, seconds: 0)))
        }
        let at = intervals.count - 1
        // Benson began to hear it only now.
        var sound = intervals[at].sound ?? .init(last: now, seconds: isNew ? 0 : now - intervals[at].start)
        if isLoud {
            sound.last = now
            sound.seconds += min(now - (lastSampleAt ?? now), AudioOutputProbe.listenSeconds)
        }
        intervals[at].sound = sound
    }
}

// MARK: - What is playing

/// Watches whether another app plays sound this Mac's microphone can hear, with no permission prompt, while the open
/// mic needs to know. It asks Core Audio which processes run output (macOS 14.2 and later), so Benson's own replies,
/// chimes and echo canceller do not count, and which device they play to, so headphones do not count either. That says
/// a stream is open, not that it is loud. When echo cancellation is on, Benson already hears what the Mac plays, and a
/// silent stream does not count.
public final class MediaPlaybackMonitor: @unchecked Sendable {
    public static let shared = MediaPlaybackMonitor()

    public struct Sample: Equatable, Sendable {
        public var playing: Bool
        public var app: String?
        /// Whether sound comes through right now. Nil when Benson cannot hear what the Mac plays.
        public var isLoud: Bool?
        public var isCall = false

        public init(playing: Bool, app: String? = nil, isLoud: Bool? = nil, isCall: Bool = false) {
            self.playing = playing
            self.app = app
            self.isLoud = isLoud
            self.isCall = isCall
        }
    }

    /// Looking takes about 1 ms.
    static let intervalSeconds = 0.2

    private let queue = DispatchQueue(label: "com.kenveroworks.benson.mediaplayback", qos: .utility)
    private let history = OSAllocatedUnfairLock(initialState: PlaybackHistory())
    /// In a struct, never bare in the lock: Swift wraps a bare closure once more each time the lock hands it out, and
    /// after some 5,000 looks calling it ran out of stack.
    private struct Hooks: Sendable {
        var look: @Sendable () -> Sample
        var changed: (@Sendable (Bool) -> Void)?
    }
    private let hooks: OSAllocatedUnfairLock<Hooks>
    /// Touched on `queue` only.
    private var timer: DispatchSourceTimer?

    init(look: @escaping @Sendable () -> Sample = { AudioOutputProbe.shared.sample() }) {
        hooks = OSAllocatedUnfairLock(initialState: Hooks(look: look))
    }

    /// Replaces the look at Core Audio (tests).
    func setProbe(_ probe: @escaping @Sendable () -> Sample) {
        hooks.withLock { $0.look = probe }
    }

    /// Called off the main actor when playing starts or stops, and with false when watching ends.
    func onChange(_ handler: @escaping @Sendable (Bool) -> Void) {
        hooks.withLock { $0.changed = handler }
    }

    /// Watches while the open mic is on; nothing runs otherwise.
    public func setActive(_ active: Bool) {
        queue.async { [weak self] in
            guard let self, active != (self.timer != nil) else { return }
            if active {
                let timer = DispatchSource.makeTimerSource(queue: self.queue)
                timer.schedule(deadline: .now(), repeating: Self.intervalSeconds, leeway: .milliseconds(40))
                timer.setEventHandler { [weak self] in self?.tick() }
                self.timer = timer
                timer.resume()
            } else {
                self.timer?.cancel()
                self.timer = nil
                let wasPlaying = self.history.withLock { h -> Bool in
                    let playing = h.isPlaying
                    h = PlaybackHistory()
                    return playing
                }
                if wasPlaying, !self.areNotesTaken { self.hooks.withLock { $0.changed }?(false) }
            }
        }
    }

    func tick(now: Double = ProcessInfo.processInfo.systemUptime) {
        let sample = hooks.withLock { $0.look }()
        let didChange = history.withLock { $0.record(playing: sample.playing, app: sample.app, isLoud: sample.isLoud, isCall: sample.isCall, now: now) }
        if didChange, !areNotesTaken { hooks.withLock { $0.changed }?(sample.playing) }
    }

    /// While Benson takes notes only its name counts, as in a call. What was said during them is judged so afterwards too.
    private let notes = OSAllocatedUnfairLock<PlaybackInterval?>(initialState: nil)
    private var areNotesTaken: Bool { notes.withLock { $0.map { $0.end == nil } ?? false } }

    func notesAreTaken(_ areTaken: Bool, now: Double = ProcessInfo.processInfo.systemUptime) {
        guard areTaken != areNotesTaken else { return }
        notes.withLock { notes in
            if areTaken {
                notes = PlaybackInterval(start: now)
                notes?.isCall = true
            } else {
                notes?.end = now
            }
        }
        if !history.withLock({ $0.isPlaying }) { hooks.withLock { $0 }.changed?(areTaken) }
    }

    public var isPlaying: Bool { areNotesTaken || history.withLock { $0.isPlaying } }
    /// The user is in a call: then only the name counts, not even "pause" or "next tab" without it.
    var isInCall: Bool { areNotesTaken || history.withLock { $0.isPlaying && $0.intervals.last?.isCall == true } }

    public func playback() -> [PlaybackInterval] {
        let played = history.withLock { $0.intervals }
        guard let notes = notes.withLock({ $0 }), (notes.end ?? .infinity) > ProcessInfo.processInfo.systemUptime - 60 else { return played }
        return notes.end == nil ? played + [notes] : [notes] + played
    }
}

// MARK: - Core Audio

/// Whether silence in what the Mac plays means silence. Without its permission the tap delivers silence too, so it
/// must have carried sound once, in this run or an earlier one: a paused or muted video right after launch is then
/// known to be silent, for as long as it stays open.
struct TapTrust: Equatable, Sendable {
    private(set) var isProven: Bool
    private var missingSince: Double?
    private var lastLook = -1.0

    /// The permission may have been taken away since. Sound that is known to play and does not come through for this
    /// long says so, for as long as it plays. An open stream alone says nothing: many pages keep one, in silence.
    static let doubtSeconds = 5.0

    init(isProven: Bool) { self.isProven = isProven }

    /// `carriedSound`: since the tap started. `soundIsKnownToPlay` is only asked when that matters. Called while
    /// another app has a stream open.
    mutating func look(carriedSound: Bool, soundIsKnownToPlay: () -> Bool, now: Double) -> Bool {
        defer { lastLook = now }
        if carriedSound {
            isProven = true
            missingSince = nil
            return true
        }
        // Looks stop while nothing plays or the open mic is off.
        if now - lastLook > 2 { missingSince = nil }
        guard isProven, soundIsKnownToPlay() else {
            missingSince = nil
            return isProven
        }
        let since = missingSince ?? now
        missingSince = since
        return now - since < Self.doubtSeconds
    }
}

/// One look at who plays sound, and where to.
final class AudioOutputProbe: @unchecked Sendable {
    static let shared = AudioOutputProbe()

    /// A process with an output stream running.
    struct RunningOutput: Equatable, Sendable {
        var pid: Int32
        var bundleID: String
        /// Devices it plays to; empty when Core Audio does not say (then the default output counts).
        var devices: [UInt32]
        /// It has a microphone open too.
        var isListening = false
    }

    /// What decides whether the microphone hears a device.
    struct Device: Equatable, Sendable {
        var name: String
        var transport: UInt32
        /// Something is plugged into the headphone jack.
        var isHeadphoneJack = false
        var volume: Float?
        var muted = false
    }

    /// Alert sounds and the Mac's own voice (which reads Benson's replies) are not something to talk over.
    static let ignoredBundleIDs: Set<String> = [
        "systemsoundserverd", "com.apple.PowerChime", "com.apple.loginwindow", "com.apple.notificationcenterui",
        "com.apple.usernotificationsd"
    ]

    static func isIgnored(bundleID: String, pid: Int32, ownPID: Int32) -> Bool {
        pid == ownPID
            || ignoredBundleIDs.contains(bundleID)
            || bundleID.hasPrefix("com.kenveroworks.benson")
            || bundleID.hasPrefix("com.apple.speech.")
    }

    /// Whether a microphone in the room hears what this device plays: not headphones, not muted, not nearly silent.
    /// Bluetooth is taken for headphones unless its name says it is a speaker; a virtual device passes sound on to
    /// another app, which is looked at itself.
    static func isHeardInTheRoom(_ device: Device) -> Bool {
        if device.muted { return false }
        if let volume = device.volume, volume < 0.06 { return false }
        if device.isHeadphoneJack { return false }
        let name = device.name.lowercased()
        if ["airpods", "headphone", "headset", "earpods", "earbuds", "beats"].contains(where: name.contains),
           !name.contains("beats pill") {
            return false
        }
        switch device.transport {
        case kAudioDeviceTransportTypeBluetooth, kAudioDeviceTransportTypeBluetoothLE:
            let speakers = ["speaker", "soundlink", "soundbar", "boombox", "boom", "homepod", "sonos", "jbl flip", "jbl charge",
                            "jbl go", "jbl xtreme", "beats pill", "echo", "stanmore", "acton", "emberton"]
            return speakers.contains(where: name.contains)
        case kAudioDeviceTransportTypeVirtual:
            return false
        default:
            return true
        }
    }

    private let state = OSAllocatedUnfairLock(initialState: State())
    private struct State: Sendable {
        var loudness = Loudness()
        var browserPlaysSound = false
        var askedBrowserAt = -1.0
        var trust = TapTrust(isProven: UserDefaults.standard.bool(forKey: AudioOutputProbe.tapProvenKey))
    }

    private static let tapProvenKey = "jarvis.systemAudioHeard"

    /// How long a quiet moment between two sentences may last before a stream Benson can hear counts as silent.
    static let quietSeconds = 1.0
    /// How much of what the Mac just played one look listens to, at 16 kHz.
    static let listenSeconds = 0.25

    func sample() -> MediaPlaybackMonitor.Sample {
        let now = ProcessInfo.processInfo.systemUptime
        // Quiet moments belong to a call, so nobody listens for sound here.
        var outputs: [RunningOutput]?
        if #available(macOS 14.2, *) { outputs = Self.runningOutputs() }
        if let outputs, let call = Self.call(in: outputs, ownPID: ProcessInfo.processInfo.processIdentifier) {
            return .init(playing: true, app: call.isEmpty ? nil : call, isCall: true)
        }
        guard let app = Self.audibleApp(outputs) else { return .init(playing: false) }
        // With echo cancellation on, what the Mac plays is already here: an open but silent stream does not count.
        let loopback = SystemAudioLoopback.shared
        if loopback.isRunning, trusts(loopback, now: now) {
            let loud = Self.isLoudBesidesBenson(loopback, now: now)
            let heard = state.withLock { s in s.loudness.look(loud: loud, now: now) }
            guard heard else { return .init(playing: false) }
            return .init(playing: true, app: app.isEmpty ? nil : app, isLoud: loud ?? false)
        }
        return .init(playing: true, app: app.isEmpty ? nil : app)
    }

    /// How long ago something was last loud. While nobody can say, that does not change.
    struct Loudness: Equatable, Sendable {
        private var lastLoudAt = -1.0
        private var lastLook = -1.0

        /// `loud`: nil when nobody can say. Whether it still counts as playing.
        mutating func look(loud: Bool?, now: Double) -> Bool {
            if loud == true { lastLoudAt = now } else if loud == nil, lastLook >= 0 { lastLoudAt += now - lastLook }
            lastLook = now
            return now - lastLoudAt <= AudioOutputProbe.quietSeconds
        }
    }

    /// Whether something other than Benson makes a sound right now. Nil: Benson makes one it has no samples of.
    private static func isLoudBesidesBenson(_ loopback: SystemAudioLoopback, now: Double) -> Bool? {
        guard !OthersSound.isUnknown(at: now) else { return nil }
        let count = Int(listenSeconds * 16_000), late = Int(ownSoundDelay * 16_000)
        guard OthersSound.hasBensonSpoken(since: now - listenSeconds - ownSoundDelay) else { return loopback.readRecent(count: count).rms >= leastLevel }
        // Benson speaks too. Its own samples come in blocks, after they were played: this looks as far back as they are known.
        let mix = Array(loopback.readRecent(count: count + late).samples.dropLast(late))
        guard mix.count == count else { return nil }
        let own = TalkOverMonitor.shared.playedSamples(from: ReplyReference.position(now) - Int64(count + late + OthersSound.reach),
                                                       count: count + 2 * OthersSound.reach)
        return OthersSound.level(in: mix, own: own) >= leastLevel
    }

    private static let leastLevel: Float = 0.002
    /// By then Benson's own samples are here: a block is a tenth of a second.
    private static let ownSoundDelay = 0.2

    private func trusts(_ loopback: SystemAudioLoopback, now: Double) -> Bool {
        let carriedSound = loopback.hasCarriedSound
        let (isNews, trusted) = state.withLock { s -> (Bool, Bool) in
            let before = s.trust.isProven
            if !carriedSound, before, now - s.askedBrowserAt >= 1 {
                s.browserPlaysSound = Self.browserSaysItPlaysSound()
                s.askedBrowserAt = now
            }
            let playsSound = s.browserPlaysSound
            let trusted = s.trust.look(carriedSound: carriedSound, soundIsKnownToPlay: { playsSound }, now: now)
            return (s.trust.isProven != before, trusted)
        }
        if isNews { UserDefaults.standard.set(true, forKey: Self.tapProvenKey) }
        return trusted
    }

    /// Chrome, Brave, Edge and the like keep the Mac awake while a page makes a sound that can be heard, not while it
    /// holds a silent stream open.
    private static func browserSaysItPlaysSound() -> Bool {
        var byProcess: Unmanaged<CFDictionary>?
        guard IOPMCopyAssertionsByProcess(&byProcess) == kIOReturnSuccess,
              let processes = byProcess?.takeRetainedValue() as? [NSNumber: [[String: Any]]] else { return false }
        return processes.values.joined().contains { $0[kIOPMAssertionNameKey] as? String == "Playing audio" }
    }

    /// Whether another app plays something that "mute" could be about, also into headphones.
    static func isSomethingPlaying() -> Bool {
        guard #available(macOS 14.2, *) else { return MediaPlaybackMonitor.shared.isPlaying }
        return isSomethingPlaying(runningOutputs(), ownPID: ProcessInfo.processInfo.processIdentifier)
    }

    /// Whether there is a call at this moment. Before macOS 14.2 nobody can say.
    static func isInCall() -> Bool {
        guard #available(macOS 14.2, *) else { return false }
        return call(in: runningOutputs(), ownPID: ProcessInfo.processInfo.processIdentifier) != nil
    }

    /// An app that listens as well is in a call, and there "mute" means Benson, which hears the call.
    static func isSomethingPlaying(_ outputs: [RunningOutput], ownPID: Int32) -> Bool {
        outputs.contains { !$0.isListening && !isIgnored(bundleID: $0.bundleID, pid: $0.pid, ownPID: ownPID) }
    }

    /// The app with a call: it plays sound and has the microphone open. An app that only listens is no call, such as
    /// one that records the screen while the user shows what Benson does.
    static func call(in outputs: [RunningOutput], ownPID: Int32) -> String? {
        outputs.first { $0.isListening && !isIgnored(bundleID: $0.bundleID, pid: $0.pid, ownPID: ownPID) }?.bundleID
    }

    /// The app playing sound into the room (an empty name when unknown), or nil. `outputs`: nil where macOS does not say.
    private static func audibleApp(_ outputs: [RunningOutput]?) -> String? {
        let fallbackDevice = objectProperty(systemObject, kAudioHardwarePropertyDefaultOutputDevice)
        guard let outputs else {
            // Only the device can be asked here. It cannot tell Benson's own sound from others', so while Benson
            // itself runs the device nothing is assumed.
            guard let device = fallbackDevice,
                  uint32(device, kAudioDevicePropertyDeviceIsRunningSomewhere) == 1,
                  uint32(device, kAudioDevicePropertyDeviceIsRunning) != 1,
                  isHeardInTheRoom(describe(device)) else { return nil }
            return ""
        }
        let own = ProcessInfo.processInfo.processIdentifier
        for process in outputs where !isIgnored(bundleID: process.bundleID, pid: process.pid, ownPID: own) {
            let devices = process.devices.isEmpty ? [fallbackDevice].compactMap { $0 } : process.devices
            if devices.contains(where: { isHeardInTheRoom(describe($0)) }) { return process.bundleID }
        }
        return nil
    }

    @available(macOS 14.2, *)
    private static func runningOutputs() -> [RunningOutput] {
        objectList(systemObject, kAudioHardwarePropertyProcessObjectList).compactMap { object in
            guard uint32(object, kAudioProcessPropertyIsRunningOutput) == 1 else { return nil }
            return RunningOutput(
                pid: Int32(bitPattern: uint32(object, kAudioProcessPropertyPID) ?? 0),
                bundleID: string(object, kAudioProcessPropertyBundleID) ?? "",
                devices: objectList(object, kAudioProcessPropertyDevices, scope: kAudioObjectPropertyScopeOutput),
                isListening: uint32(object, kAudioProcessPropertyIsRunningInput) == 1
            )
        }
    }

    /// The sound is off or turned all the way down, so nobody hears a spoken reply.
    static func isMacSilent() -> Bool {
        guard let output = objectProperty(systemObject, kAudioHardwarePropertyDefaultOutputDevice) else { return true }
        let device = describe(output)
        return device.muted || device.volume.map { $0 < 0.01 } ?? false
    }

    private static func describe(_ device: AudioObjectID) -> Device {
        Device(
            name: string(device, kAudioObjectPropertyName) ?? "",
            transport: uint32(device, kAudioDevicePropertyTransportType) ?? 0,
            // 'hdpn'
            isHeadphoneJack: uint32(device, kAudioDevicePropertyDataSource, scope: kAudioObjectPropertyScopeOutput) == 0x6864_706E,
            // 'vmvc': the volume the slider shows.
            volume: float32(device, 0x766D_7663, scope: kAudioObjectPropertyScopeOutput),
            muted: uint32(device, kAudioDevicePropertyMute, scope: kAudioObjectPropertyScopeOutput) == 1
        )
    }

    // MARK: Properties

    private static let systemObject = AudioObjectID(kAudioObjectSystemObject)

    private static func address(_ selector: AudioObjectPropertySelector, _ scope: AudioObjectPropertyScope) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
    }

    private static func uint32(
        _ object: AudioObjectID,
        _ selector: AudioObjectPropertySelector,
        scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal
    ) -> UInt32? {
        var addr = address(selector, scope)
        var value: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        guard AudioObjectHasProperty(object, &addr),
              AudioObjectGetPropertyData(object, &addr, 0, nil, &size, &value) == noErr else { return nil }
        return value
    }

    private static func float32(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector, scope: AudioObjectPropertyScope) -> Float? {
        var addr = address(selector, scope)
        var value: Float32 = 0
        var size = UInt32(MemoryLayout<Float32>.size)
        guard AudioObjectHasProperty(object, &addr),
              AudioObjectGetPropertyData(object, &addr, 0, nil, &size, &value) == noErr else { return nil }
        return value
    }

    private static func objectProperty(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) -> AudioObjectID? {
        uint32(object, selector).flatMap { $0 == kAudioObjectUnknown ? nil : $0 }
    }

    private static func string(_ object: AudioObjectID, _ selector: AudioObjectPropertySelector) -> String? {
        var addr = address(selector, kAudioObjectPropertyScopeGlobal)
        var ref: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        guard AudioObjectHasProperty(object, &addr),
              withUnsafeMutablePointer(to: &ref, { AudioObjectGetPropertyData(object, &addr, 0, nil, &size, $0) }) == noErr else {
            return nil
        }
        return ref?.takeRetainedValue() as String?
    }

    private static func objectList(
        _ object: AudioObjectID,
        _ selector: AudioObjectPropertySelector,
        scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal
    ) -> [AudioObjectID] {
        var addr = address(selector, scope)
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(object, &addr, 0, nil, &size) == noErr, size > 0 else { return [] }
        var ids = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard AudioObjectGetPropertyData(object, &addr, 0, nil, &size, &ids) == noErr else { return [] }
        return ids
    }
}
