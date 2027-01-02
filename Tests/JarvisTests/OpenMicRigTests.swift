@preconcurrency import AVFoundation
import Combine
import CoreAudio
import Foundation
import os
import XCTest
@testable import JarvisCore

/// The real voice loop (`WakeAndSTTManager`, Earlybird, Smart Turn, the voice pack), fed recorded audio at the pace of
/// the clock instead of a microphone, with a log of everything that leaves it: commands, early drafts, screenshot
/// warm-ups, page pre-opens, cloud transcription requests, and the live words in the bar. Nothing is played, no
/// microphone is opened, no bar appears and no request leaves the Mac (the cloud client gets a stub that refuses).
///
/// Speech groups (the speech tests, "The open mic while something plays"):
/// - video:      speech from the speakers only, the mic open after a command
/// - late:       the owner's command, and a video that starts talking right after it
/// - reopen:     nothing plays, then a long video starts talking into the open mic: playback is noticed up to a second
///               late, or someone's "okay" had already opened a capture
/// - followup:   the owner's follow-ups, nothing playing
/// - headphones: the same, while something plays into headphones
/// - held:       the same without the wake word, while something plays through the speakers
/// - wakemusic:  "Benson, ..." over quiet music
/// - wakevideo:  "Benson, ..." over a talking video
/// - local:      one-breath local commands ("pause", "volume up") over quiet music
/// - wake:       "Benson, ..." while dormant, nothing playing (live words and timing)
/// - name:       sentences said to Benson and about Benson, asleep and awake: what the name check is given
/// - scroll:     "scroll down" said once, several times, and with another command after it: when the page starts to
///               move, and how often it moves in all
/// - quiet:      a silent room, on standby and with the mic open: what staying on costs
/// - room:       the owner's command, with other people in the room talking right before and right after it
/// - roomtask:   other people talking while a task runs
/// - roomnote:   the same, and the owner adds something to the task in between
///               (all three with BENSON_RIG_VOICE_ID=1 for Voice ID, set up with three sentences of that voice)
/// - mute:       a command, muted 50 to 800 ms after its last word, and then other people talking
/// - long:       a long request by name, with pauses for breath in it: whether it is heard as one, and all of it
/// - people:     real people who talk on for a while behind the name: when Benson takes them for done
/// - longmusic, longvideo: the long requests while something plays
/// - talkson:    "Benson, ..." over a talking video that goes on when the command is over
///
/// BENSON_RIG_GAIN_DB turns the microphone down (-6) or up. BENSON_RIG_FAR_DB is how much quieter than the voice the video
/// is in the last two (18).
///
///     BENSON_EVAL_DIR=TestData/stt-eval BENSON_RIG_OUT=<file.jsonl> BENSON_RIG_GROUPS=video,late,...
///     BENSON_RIG_LIMIT=<per group> BENSON_RIG_ONLY=<parts of clip names>
///
/// Run with CFFIXED_USER_HOME pointing at a scratch folder whose FluidAudio models link to TestData/models
/// (`scripts/stt_eval/run_eval.sh openmic`), outside any sandbox (the Neural Engine and `say` are system services).
@MainActor
final class OpenMicRigTests: XCTestCase {

    private var env: [String: String] { ProcessInfo.processInfo.environment }

    struct Heard: Encodable {
        var at: Double
        var text: String
        var openMic: Bool
        /// The sentence with Benson's name in it, as the name check gets it.
        var sentence: String?
        /// How long it had really been quiet by then, in ms.
        var quietMs: Int?
    }
    struct Caption: Encodable {
        var at: Double
        var confirmed: String
        var uncertain: String
    }
    struct TrialRecord: Encodable {
        var group: String
        var clip: String
        var ref: String
        var speechStart: Double
        var speechEnd: Double
        var commands: [Heard] = []
        var steering: [Heard] = []
        var drafts: [Heard] = []
        var warmups: [Heard] = []
        var preopens = 0
        var cloudCalls = 0
        var captions: [Caption] = []
        /// Scrolls that ran while the words were still coming in, and what the small engine heard.
        var scrolls: [Heard] = []
        var live: [Heard] = []
        /// How often the page should move in all, for the scroll group.
        var expectedScrolls: Int?
        /// How long the running task stood still for what was said, in ms.
        var heldMs: Int?
        /// When the microphone was closed for good after it was muted.
        var closedAt: Double?
        var cpuMs = 0
        var seconds = 0.0
        /// What Benson was doing, whenever that changed ("+" while it holds still for the voice).
        var phases: [Heard] = []
        /// With a stand-in for the model: every start of the work with its words, and when a step ran.
        var starts: [Heard] = []
        var acts: [Double] = []
        var log: [String] = []
    }

    struct Trial {
        var group: String
        var clip: String
        var ref: String
        var audio: [Float]
        var rate: Double
        var awake: Bool
        var speechStart: Double
        var speechEnd: Double
        /// When something starts playing, in seconds of this trial (nil: never; 0: before it).
        var mediaFrom: Double?
        var headphones = false
        var cloud = false
        var expectedScrolls: Int?
        /// A command is being carried out meanwhile.
        var hasTask = false
        /// When the microphone is muted, in seconds of this trial.
        var muteAt: Double?
    }

    // MARK: - Building the audio

    private static let lead = 0.9
    private static let trail = 2.6

    private func trial(group: String, clip: String, ref: String, near: [Float], rate: Double, awake: Bool,
                       far: [Float] = [], farAt: Double = 0, farGain: Float = 0.35, mediaFrom: Double?,
                       headphones: Bool = false, cloud: Bool = false) -> Trial {
        let lead = Int(Self.lead * rate)
        let nearBounds = near.isEmpty ? (0, 0) : AppCapture.speechBounds(near, rate: rate)
        let farStart = Int(farAt * rate)
        let total = max(lead + near.count, farStart + far.count) + Int(Self.trail * rate)
        var mic = AppCapture.roomTone(count: total, rate: rate, seed: 3)
        for i in 0..<near.count { mic[lead + i] += near[i] }
        // The speakers as the microphone hears them: quieter, with one reflection.
        let echo = Int(0.045 * rate)
        for i in 0..<far.count {
            if farStart + i < total { mic[farStart + i] += far[i] * farGain }
            if farStart + i + echo < total { mic[farStart + i + echo] += far[i] * farGain * 0.4 }
        }
        if let db = env["BENSON_RIG_GAIN_DB"].flatMap({ Float($0) }) { mic = mic.map { $0 * pow(10, db / 20) } }
        let bounds = near.isEmpty
            ? { () -> (Double, Double) in
                let b = AppCapture.speechBounds(far, rate: rate)
                return (farAt + Double(b.0) / rate, farAt + Double(b.1) / rate)
            }()
            : (Self.lead + Double(nearBounds.0) / rate, Self.lead + Double(nearBounds.1) / rate)
        return Trial(group: group, clip: clip, ref: ref, audio: mic, rate: rate, awake: awake,
                     speechStart: bounds.0, speechEnd: bounds.1, mediaFrom: mediaFrom, headphones: headphones, cloud: cloud)
    }

    /// A quiet pad of three slow chords: sound with no words in it.
    private static func music(seconds: Double, rate: Double, level: Float = 0.02) -> [Float] {
        let chords: [[Double]] = [[220, 277.2, 329.6], [196, 246.9, 293.7], [174.6, 220, 261.6]]
        return (0..<Int(seconds * rate)).map { i in
            let t = Double(i) / rate
            let chord = chords[Int(t / 2) % chords.count]
            let swell = 0.7 + 0.3 * sin(2 * .pi * 0.5 * t)
            return Float(chord.map { sin(2 * .pi * $0 * t) }.reduce(0, +) / 3 * swell) * level
        }
    }

    private static let localPhrases = [
        "pause", "play", "mute", "unmute", "volume up", "volume down", "full screen", "exit full screen",
        "next track", "pause the video", "skip forward", "captions on", "stop", "scroll down"
    ]

    /// What is said, with "|" for a short pause, how often the page should move, and what else is left to do.
    private static let scrollPhrases: [(said: String, moves: Int)] = [
        ("scroll down", 1), ("scroll up", 1), ("page down", 1), ("scroll down please", 1),
        ("scroll down|scroll down", 2), ("scroll down|scroll down|scroll down", 3), ("scroll up|scroll up|scroll up", 3),
        ("scroll down|scroll down|go to sleep", 2), ("scroll down and open Slack", 1),
        ("scroll down|scroll down|open the second link", 2), ("scroll down to the comments section", 1)
    ]

    /// What people dictate when they have more to say. The pauses are in ms, as `say` takes them.
    private static let longRequests = [
        "Benson, write to Anna that the meeting moved to Thursday at three, [[slnc 450]] because the room was taken on Wednesday, [[slnc 600]] and that she should bring the printed plans, [[slnc 300]] the ones with the new kitchen on the second page, [[slnc 550]] and ask her whether the electrician has said anything about the wiring in the hall.",
        "Benson, open my notes and write down that the garden needs new soil before spring, [[slnc 500]] that the fence at the back has two loose boards, [[slnc 400]] um, and that we should ask the neighbour whether they want to share the cost of a new one, [[slnc 650]] because the last time we talked about it they said that they would think it over, and then add a line at the end that says call the shop on Monday.",
        "Benson, tell the agent in my terminal that the search on the map is still too slow, [[slnc 500]] it takes about four seconds before anything shows up, [[slnc 350]] and when I type the name of a street with two words it only finds the first one, [[slnc 600]] so please look at how the words are split, [[slnc 400]] and also check whether the results are sorted by distance, [[slnc 500]] because yesterday the closest one was at the very bottom of the list, [[slnc 450]] and when you are done with that, write a short summary of what you changed and why, [[slnc 350]] so that I can read it in the morning before the others get to the office.",
        "Benson, write a message to the group and say that I looked at the three houses today, [[slnc 500]] the first one is too close to the road, [[slnc 400]] you can hear the trucks in every room, [[slnc 550]] the second one has a lovely garden but the roof has to be done again, [[slnc 450]] and the agent could not tell me what that costs, [[slnc 600]] and the third one is the one I like best, [[slnc 350]] it has a big kitchen, two bathrooms and a room that we could use as an office, [[slnc 500]] the only thing is that it is twenty minutes further away from the school, [[slnc 450]] so let me know what you all think, [[slnc 400]] and whether anybody has time on Saturday to come along and see it, [[slnc 500]] because the agent said that two other families are interested as well, [[slnc 350]] and I would rather not wait until the end of the month with this."
    ]

    /// Said to Benson, then said about it to someone else.
    private static let nameSentences = [
        "Benson, open my calendar for tomorrow", "Benson, can you find a flight to Lisbon", "okay Benson, write this down for me",
        "Hey Benson, what does this page say", "I'm tired of this song, Benson, play something else",
        "wait, that's the wrong one. Benson, go back to the last page",
        "Benson is really good at finding cheap flights", "Benson basically clicks things for you",
        "yeah so Benson can read whatever is on the screen", "I showed my sister Benson last night and she loved it",
        "honestly Benson saved me an hour this morning", "no, Benson's the one that runs on your own computer"
    ]

    private func scrollTrial(_ phrase: (said: String, moves: Int), voice: String, scratch: URL) -> Trial? {
        let gap = [Float](repeating: 0, count: Int(0.16 * 48_000))
        var near: [Float] = []
        for part in phrase.said.split(separator: "|") {
            guard let said = VoicePipelineDiagnosisTests.say48k(String(part), voice: voice, scratch: scratch) else { return nil }
            let bounds = AppCapture.speechBounds(said, rate: 48_000)
            near += (near.isEmpty ? [] : gap) + said[max(0, bounds.0 - 480)..<min(said.count, bounds.1 + 960)]
        }
        var made = trial(group: "scroll", clip: "say:\(voice):\(phrase.said)", ref: phrase.said.replacingOccurrences(of: "|", with: ", "),
                         near: near, rate: 48_000, awake: true, mediaFrom: nil)
        made.expectedScrolls = phrase.moves
        return made
    }

    private func buildTrials(dir: URL, groups: Set<String>, limit: Int, scratch: URL) throws -> [Trial] {
        let manifest = try JSONDecoder().decode(EvalManifest.self, from: Data(contentsOf: dir.appendingPathComponent("manifest.json")))
        let core = manifest.clips.filter { $0.lang == "en" && $0.core == true }
        func audio(_ clip: EvalClip, wake: Bool = false) -> VoicePipelineDiagnosisTests.NativeAudio? {
            VoicePipelineDiagnosisTests.nativeAudio(for: clip, wake: wake, dir: dir, scratch: scratch)
        }
        func at48k(_ a: VoicePipelineDiagnosisTests.NativeAudio) -> [Float] {
            a.rate == 48_000 ? a.samples : AppCapture.resample(a.samples, from: a.rate, to: 48_000)
        }
        let owner = core.filter { $0.source == "owner" }
        let ownerWake = owner.filter { $0.ref.lowercased().hasPrefix("benson") }
        let ownerFollowUps = owner.filter { !$0.ref.lowercased().hasPrefix("benson") }
        // Two clips per accent, then sentences that sound like commands (a tutorial), six voices in turn.
        var perGroup: [String: Int] = [:]
        let conversation = core.filter { clip in
            guard clip.source == "edacc" else { return false }
            perGroup[clip.group, default: 0] += 1
            return perGroup[clip.group]! <= 2
        }
        let voices = core.filter { $0.source == "voices" }
        let tutorialIDs = ["c01", "c02", "c03", "c04", "c05", "c06", "c07", "c08", "t01", "t02", "t03", "t05",
                           "t06", "t07", "m03", "m05", "m07", "x04", "x05", "x06"]
        let speakers = ["Samantha", "Daniel", "Karen", "Moira", "Tessa", "Rishi"]
        func voiceClip(_ sentence: String, _ i: Int) -> EvalClip? {
            let name = speakers[i % speakers.count]
            return voices.first { $0.id.hasSuffix(":" + sentence) && ($0.speaker ?? "").hasPrefix(name) }
                ?? voices.first { $0.id.hasSuffix(":" + sentence) }
        }
        let tutorial = tutorialIDs.enumerated().compactMap { voiceClip($1, $0) }

        var trials: [Trial] = []
        func add(_ group: String, _ make: () -> [Trial]) {
            guard groups.contains(group) else { return }
            trials += make().prefix(limit)
        }

        add("video") {
            (conversation + tutorial).compactMap { clip in
                guard let a = audio(clip) else { return nil }
                return trial(group: "video", clip: clip.id, ref: clip.ref, near: [], rate: 48_000, awake: true,
                             far: at48k(a), farAt: Self.lead, mediaFrom: 0, cloud: true)
            }
        }
        add("late") {
            ownerFollowUps.prefix(12).enumerated().compactMap { i, clip in
                guard let a = audio(clip), i < conversation.count, let v = audio(conversation[i]) else { return nil }
                let near = at48k(a)
                let end = Self.lead + Double(AppCapture.speechBounds(near, rate: 48_000).1) / 48_000
                return trial(group: "late", clip: clip.id, ref: clip.ref, near: near, rate: 48_000, awake: true,
                             far: at48k(v), farAt: end + 0.75, mediaFrom: end + 0.5)
            }
        }
        add("reopen") {
            let okay = VoicePipelineDiagnosisTests.say48k("okay so", voice: "Tessa", scratch: scratch) ?? []
            return (0..<12).compactMap { i in
                // Three clips in a row, with no pause long enough to end a command.
                let clips = (0..<3).map { conversation[(i * 3 + $0) % conversation.count] }
                let far = clips.flatMap { clip in audio(clip).map { at48k($0) } ?? [] }
                guard far.count > 48_000 * 8 else { return nil }
                let opened = i >= 8
                let farAt = Self.lead + (opened ? 1.0 : 0)
                return trial(group: "reopen", clip: clips.map(\.id).joined(separator: "+"), ref: clips.map(\.ref).joined(separator: " "),
                             near: opened ? okay : [], rate: 48_000, awake: true, far: far, farAt: farAt,
                             mediaFrom: farAt + [-0.1, 0.4, 0.8, 1.2][i % 4])
            }
        }
        add("followup") {
            ownerFollowUps.compactMap { clip in
                audio(clip).map { trial(group: "followup", clip: clip.id, ref: clip.ref, near: $0.samples, rate: $0.rate,
                                        awake: true, mediaFrom: nil) }
            }
        }
        add("headphones") {
            ownerFollowUps.compactMap { clip in
                audio(clip).map { trial(group: "headphones", clip: clip.id, ref: clip.ref, near: $0.samples, rate: $0.rate,
                                        awake: true, mediaFrom: 0, headphones: true) }
            }
        }
        add("held") {
            ownerFollowUps.compactMap { clip in
                audio(clip).map { trial(group: "held", clip: clip.id, ref: clip.ref, near: at48k($0), rate: 48_000, awake: true,
                                        far: Self.music(seconds: 12, rate: 48_000), farAt: 0, farGain: 1, mediaFrom: 0) }
            }
        }
        let wakeClips = ownerWake + ["o03", "o06", "o10", "o13", "o19", "o26"].enumerated().compactMap { voiceClip($1, $0) }
        add("wakemusic") {
            wakeClips.compactMap { clip in
                guard let a = audio(clip, wake: clip.source == "voices") else { return nil }
                return trial(group: "wakemusic", clip: clip.id, ref: clip.ref, near: at48k(a), rate: 48_000, awake: true,
                             far: Self.music(seconds: 14, rate: 48_000), farAt: 0, farGain: 1, mediaFrom: 0)
            }
        }
        add("wakevideo") {
            wakeClips.enumerated().compactMap { i, clip in
                guard let a = audio(clip, wake: clip.source == "voices"), let v = audio(conversation[(i * 3) % conversation.count]) else { return nil }
                return trial(group: "wakevideo", clip: clip.id, ref: clip.ref, near: at48k(a), rate: 48_000, awake: true,
                             far: at48k(v), farAt: 0.1, farGain: 0.12, mediaFrom: 0)
            }
        }
        add("local") {
            Self.localPhrases.flatMap { phrase in
                ["Samantha", "Daniel", "Tessa"].compactMap { voice in
                    guard let s = VoicePipelineDiagnosisTests.say48k(phrase, voice: voice, scratch: scratch) else { return nil }
                    return trial(group: "local", clip: "say:\(voice):\(phrase)", ref: phrase, near: s, rate: 48_000, awake: true,
                                 far: Self.music(seconds: 7, rate: 48_000), farAt: 0, farGain: 1, mediaFrom: 0)
                }
            }
        }
        add("scroll") {
            Self.scrollPhrases.flatMap { phrase in
                ["Samantha", "Daniel", "Tessa", "Moira", "Rishi"].compactMap { scrollTrial(phrase, voice: $0, scratch: scratch) }
            }
        }
        add("name") {
            Self.nameSentences.enumerated().flatMap { i, sentence in
                [false, true].compactMap { awake in
                    let voice = speakers[(i + (awake ? 3 : 0)) % speakers.count]
                    guard let s = VoicePipelineDiagnosisTests.say48k(sentence, voice: voice, scratch: scratch) else { return nil }
                    return trial(group: "name", clip: "say:\(voice):\(awake ? "awake" : "asleep")", ref: sentence, near: s, rate: 48_000,
                                 awake: awake, mediaFrom: nil)
                }
            }
        }
        add("quiet") {
            (0..<6).map { (i: Int) -> Trial in
                let on = i % 2 == 1
                let room: [Float] = AppCapture.roomTone(count: 48_000 * 9, rate: 48_000, seed: UInt64(i + 3))
                return Trial(group: "quiet", clip: on ? "on" : "standby", ref: "", audio: room, rate: 48_000, awake: on,
                             speechStart: 0, speechEnd: 0)
            }
        }
        // Four seconds of one conversation, the owner, four seconds of another, with no pause between them.
        func room(_ group: String, _ i: Int, _ clip: EvalClip?) -> Trial? {
            func others(_ i: Int, like level: Float) -> [Float] {
                let clips = (0..<4).compactMap { audio(conversation[(i * 5 + $0) % conversation.count]).map(at48k) }
                let x = Array(clips.flatMap { $0[AppCapture.speechBounds($0, rate: 48_000).0..<AppCapture.speechBounds($0, rate: 48_000).1] }.prefix(48_000 * 4))
                let gain = level * [0.5, 0.8, 1][i % 3] / max(Self.level(x), 1e-6)
                return x.map { max(-1, min(1, $0 * gain)) }
            }
            var said: [Float] = []
            if let clip {
                guard let a = audio(clip).map(at48k) else { return nil }
                let bounds = AppCapture.speechBounds(a, rate: 48_000)
                said = Array(a[bounds.0..<bounds.1])
            }
            let level = said.isEmpty ? 0.05 : Self.level(said), before = others(i * 2, like: level)
            var made = trial(group: group, clip: clip?.id ?? "others \(i)", ref: clip?.ref ?? "", near: before + said + others(i * 2 + 1, like: level),
                             rate: 48_000, awake: true, mediaFrom: nil)
            made.speechStart = Self.lead + Double(before.count) / 48_000
            made.speechEnd = made.speechStart + Double(said.count) / 48_000
            made.hasTask = group != "room"
            return made
        }
        let roomClips = ownerFollowUps.filter { $0.ref.split(separator: " ").count >= 5 && !Self.voiceIDClips.contains($0.id) }
        add("room") { roomClips.enumerated().compactMap { room("room", $0, $1) } }
        add("roomtask") { (0..<6).compactMap { room("roomtask", $0 + 20, nil) } }
        add("roomnote") { roomClips.enumerated().compactMap { room("roomnote", $0 + 7, $1) } }
        add("mute") {
            roomClips.enumerated().compactMap { i, clip in
                guard let a = audio(clip).map(at48k), let other = audio(conversation[i % conversation.count]).map(at48k) else { return nil }
                let bounds = AppCapture.speechBounds(a, rate: 48_000), said = Array(a[bounds.0..<bounds.1]), wait = [0.05, 0.3, 0.8][i % 3]
                var made = trial(group: "mute", clip: clip.id, ref: clip.ref, near: said + [Float](repeating: 0, count: Int((wait + 0.05) * 48_000)) + other,
                                 rate: 48_000, awake: true, mediaFrom: nil)
                made.speechStart = Self.lead
                made.speechEnd = Self.lead + Double(said.count) / 48_000
                made.muteAt = made.speechEnd + wait
                return made
            }
        }
        add("long") {
            Self.longRequests.enumerated().compactMap { i, text in
                let voice = speakers[i % speakers.count]
                guard let said = VoicePipelineDiagnosisTests.say48k(text, voice: voice, scratch: scratch) else { return nil }
                let ref = text.replacingOccurrences(of: #" ?\[\[slnc \d+\]\]"#, with: "", options: .regularExpression)
                return trial(group: "long", clip: "say:\(voice):\(i)", ref: ref, near: said, rate: 48_000, awake: true, mediaFrom: nil)
            }
        }
        // The same while music or a video plays: what follows a pause has no name in front of it.
        let below = env["BENSON_RIG_FAR_DB"].flatMap { Float($0) } ?? 18
        func loudness(_ audio: [Float]) -> Float {
            SpeechLoudness.of(stride(from: 0, to: audio.count, by: 3).map { Int16(max(-1, min(1, audio[$0])) * 32_767) })
        }
        func talk(from first: Int, seconds: Double) -> [Float] {
            var played: [Float] = []
            for i in 0..<conversation.count where Double(played.count) < seconds * 48_000 {
                played += audio(conversation[(first + i) % conversation.count]).map(at48k) ?? []
            }
            return Array(played.prefix(Int(seconds * 48_000)))
        }
        let playsBefore = [Float](repeating: 0, count: 3 * 48_000)
        for isVideo in [false, true] {
            add(isVideo ? "longvideo" : "longmusic") {
                Self.longRequests.enumerated().compactMap { i, text in
                    let voice = speakers[i % speakers.count], group = isVideo ? "longvideo" : "longmusic"
                    guard let said = VoicePipelineDiagnosisTests.say48k(text, voice: voice, scratch: scratch) else { return nil }
                    let ref = text.replacingOccurrences(of: #" ?\[\[slnc \d+\]\]"#, with: "", options: .regularExpression)
                    let near = playsBefore + said, seconds = Self.lead + Double(near.count) / 48_000 + Self.trail
                    let far = isVideo ? talk(from: i * 5, seconds: seconds) : Self.music(seconds: seconds, rate: 48_000)
                    return trial(group: group, clip: "say:\(voice):\(i)", ref: ref, near: near, rate: 48_000, awake: true,
                                 far: far, farAt: 0, farGain: isVideo ? pow(10, (loudness(said) - below - loudness(far)) / 20) : 1, mediaFrom: 0)
                }
            }
        }
        // The user is done, and the video talks on: none of it may join the command.
        add("talkson") {
            wakeClips.enumerated().compactMap { i, clip in
                guard let a = audio(clip, wake: clip.source == "voices").map(at48k) else { return nil }
                let said = a[..<AppCapture.speechBounds(a, rate: 48_000).1], near = playsBefore + said
                let far = talk(from: i * 3, seconds: Self.lead + Double(near.count) / 48_000 + 5)
                return trial(group: "talkson", clip: clip.id, ref: clip.ref, near: near, rate: 48_000, awake: true,
                             far: far, farAt: 0, farGain: pow(10, (loudness(Array(said)) - below - loudness(far)) / 20), mediaFrom: 0)
            }
        }
        add("people") {
            core.filter { $0.source == "edacc" && $0.ref.split(separator: " ").count >= 16 }.enumerated().compactMap { i, clip in
                guard let a = audio(clip).map(at48k), let name = VoicePipelineDiagnosisTests.say48k("Benson", voice: speakers[i % speakers.count], scratch: scratch) else { return nil }
                let said = AppCapture.speechBounds(a, rate: 48_000), called = AppCapture.speechBounds(name, rate: 48_000)
                let gain = Self.level(Array(a[said.0..<said.1])) / max(Self.level(Array(name[called.0..<called.1])), 1e-6)
                let near = name[called.0..<called.1].map { max(-1, min(1, $0 * gain)) } + [Float](repeating: 0, count: 9_600) + a[said.0..<said.1]
                return trial(group: "people", clip: clip.id, ref: clip.ref, near: near, rate: 48_000, awake: true, mediaFrom: nil)
            }
        }
        add("wake") {
            let more = (1...32).filter { ![2, 30].contains($0) }.map { String(format: "o%02d", $0) }
                .enumerated().compactMap { voiceClip($1, $0) }
            return (ownerWake + more).compactMap { clip in
                audio(clip, wake: clip.source == "voices").map {
                    trial(group: "wake", clip: clip.id, ref: clip.ref, near: $0.samples, rate: $0.rate, awake: false, mediaFrom: nil)
                }
            }
        }
        return trials
    }

    /// How long nobody had said anything by then, whatever Benson made of it.
    private static func quietMs(before end: Double, in trial: Trial) -> Int {
        let frame = Int(trial.rate * 0.02), speech = trial.audio[Int(trial.speechStart * trial.rate)..<min(trial.audio.count, Int(trial.speechEnd * trial.rate))]
        let least = level(Array(speech)) * 0.04
        var at = min(trial.audio.count, Int(end * trial.rate)), quiet = 0
        while at >= frame, level(Array(trial.audio[(at - frame)..<at])) < least { (at, quiet) = (at - frame, quiet + 20) }
        return quiet
    }

    private static func level(_ x: [Float]) -> Float {
        (x.reduce(0) { $0 + $1 * $1 } / Float(max(1, x.count))).squareRoot()
    }

    /// The clips that Voice ID is set up with.
    private static var voiceIDClips: Set<String> = []

    private func setUpVoiceID(dir: URL, scratch: URL) async throws {
        let manifest = try JSONDecoder().decode(EvalManifest.self, from: Data(contentsOf: dir.appendingPathComponent("manifest.json")))
        let clips = manifest.clips.filter { $0.source == "owner" && $0.ref.lowercased().hasPrefix("benson") && $0.ref.split(separator: " ").count >= 7 }.prefix(3)
        Self.voiceIDClips = Set(clips.map(\.id))
        let recordings = clips.compactMap { clip in
            VoicePipelineDiagnosisTests.nativeAudio(for: clip, wake: false, dir: dir, scratch: scratch)
                .map { EvalAudio.toPCM16(AppCapture.resample($0.samples, from: $0.rate, to: 16_000)) }
        }
        let voiceID = SpeakerVerifierController.shared
        voiceID.setEnabled(true)
        let isSaved = await voiceID.enroll(samplesPCM16k: recordings, deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID())
        XCTAssertTrue(isSaved && voiceID.isReadyForVerification, "Link speaker-diarization into the scratch home")
    }

    // MARK: - Running

    func testOpenMicRig() async throws {
        guard let dirPath = env["BENSON_EVAL_DIR"], !dirPath.isEmpty, let outPath = env["BENSON_RIG_OUT"], !outPath.isEmpty else {
            throw XCTSkip("Set BENSON_EVAL_DIR and BENSON_RIG_OUT (see the speech tests)")
        }
        guard env["CFFIXED_USER_HOME"]?.isEmpty == false else {
            throw XCTSkip("Set CFFIXED_USER_HOME to a scratch folder, so the rig never touches the real settings")
        }
        setvbuf(stdout, nil, _IOLBF, 0)
        let state = AppState.shared
        state.enableChimes = false
        state.isWakeListeningEnabled = true
        // Other tests change it, and it stays saved for the next run.
        state.wakeWord = env["BENSON_RIG_WAKE"] ?? "benson"
        state.hasJevKey = false
        state.parakeetModelChoice = .englishV2
        StatusPillController.shared.isDisplayEnabled = false
        ParakeetLocalSTT.setActiveChoice(.englishV2)
        ParakeetLocalSTT.shared.refreshInstallState()
        try XCTSkipUnless(ParakeetLocalSTT.isModelDownloaded(.englishV2), "Link TestData/models into the scratch home")
        SmartTurnController.shared.setEnabled(true)
        SileroVADController.shared.setEnabled(true)

        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [RefusingProtocol.self]
        CommandTranscriber.client = CloudTranscriptionClient(session: URLSession(configuration: config))
        CommandTranscriber.loadKey = { _ in "rig" }
        CommandTranscriber.isSecureFieldFocused = { false }

        let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("benson-rig-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: scratch, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: scratch) }
        let groups = Set((env["BENSON_RIG_GROUPS"] ?? "video,late,reopen,followup,headphones,held,wakemusic,wakevideo,local,wake")
            .split(separator: ",").map(String.init))
        let limit = env["BENSON_RIG_LIMIT"].flatMap { Int($0) } ?? .max
        if env["BENSON_RIG_VOICE_ID"] == "1" { try await setUpVoiceID(dir: URL(fileURLWithPath: dirPath, isDirectory: true), scratch: scratch) }
        let only = env["BENSON_RIG_ONLY"]?.split(separator: ",").map(String.init) ?? []
        let trials = try buildTrials(dir: URL(fileURLWithPath: dirPath, isDirectory: true), groups: groups, limit: limit, scratch: scratch)
            .filter { trial in only.isEmpty || only.contains { trial.clip.contains($0) } }

        let manager = WakeAndSTTManager.shared
        let started = await manager.startWithoutMicrophone()
        try XCTSkipUnless(started, "Earlybird did not start")
        ParakeetLocalSTT.shared.warmLoadIfInstalled()
        _ = await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: [Int16](repeating: 0, count: 16_000))
        let sink = manager.makeFileAudioSink()

        try FileManager.default.createDirectory(at: URL(fileURLWithPath: outPath).deletingLastPathComponent(), withIntermediateDirectories: true)
        let writer = try JSONLWriter(path: outPath)
        print("rig: \(trials.count) trials, smart turn \(SmartTurnController.shared.isReadyForInference), silero \(SileroVADController.shared.isReadyForAudioTap)")
        let standstill = Standstill(outPath)
        defer { standstill.end() }
        for (i, trial) in trials.enumerated() {
            let record = await run(trial, manager: manager, sink: sink)
            writer.write(record)
            if i % 10 == 0 { print("rig: \(i)/\(trials.count) \(trial.group)") }
        }
        writer.close()
        print("rig: wrote \(outPath)")
    }

    private func run(_ trial: Trial, manager: WakeAndSTTManager, sink: @escaping @Sendable (AVAudioPCMBuffer) -> Void) async -> TrialRecord {
        let state = AppState.shared
        MediaRig.set(playing: false, headphones: false)
        manager.resetBetweenFiles()
        state.phase = .sleeping
        state.dismissReply()
        state.transcriptionMode = trial.cloud ? .hybrid : .local
        state.hasOpenRouterKey = trial.cloud
        state.isSessionAwake = trial.awake
        LiveCaptionState.shared.clear()
        ShortAnswerWindow.close()
        // The quiet second before the trial: the reset settles and playback is noticed, as it would be in the app.
        MediaRig.set(playing: trial.mediaFrom == 0, headphones: trial.headphones)
        try? await Task.sleep(nanoseconds: 700_000_000)

        var record = TrialRecord(group: trial.group, clip: trial.clip, ref: trial.ref,
                                 speechStart: trial.speechStart, speechEnd: trial.speechEnd)
        let marker = "rig \(UUID().uuidString)"
        state.appendLog(marker)
        RefusingProtocol.calls.withLock { $0 = 0 }
        let begun = ContinuousClock.now
        func now() -> Double { Double(CommandTranscriber.milliseconds(since: begun)) / 1000 }
        let answersAfter = env["BENSON_RIG_ANSWERS"].flatMap { Double($0) }
        if let answersAfter {
            // The model answers after this long, and its first step cannot be taken back.
            JarvisOrchestrator.shared.carriesOutInTests = { text, id in
                record.starts.append(Heard(at: now(), text: text, openMic: true))
                state.phase = .thinking
                try? await Task.sleep(for: .seconds(answersAfter))
                await JarvisOrchestrator.shared.waitWhileVoiceHold(taskID: id)
                guard !Task.isCancelled else { return }
                JarvisOrchestrator.shared.noteActing(op: "open_app", taskID: id)
                record.acts.append(now())
                state.phase = .acting
                try? await Task.sleep(for: .seconds(4))
                if !Task.isCancelled { state.phase = .sleeping }
            }
        }
        manager.onCommandReady = { text, openMic in
            if answersAfter != nil { JarvisOrchestrator.shared.handleUserCommand(text, fromOpenSession: openMic) }
            record.commands.append(Heard(at: now(), text: text, openMic: openMic,
                                         sentence: manager.consumeLatestAddress()?.sentence(command: text),
                                         quietMs: Self.quietMs(before: now() - 0.1, in: trial)))
        }
        manager.onSteeringNote = { note, openMic, _ in record.steering.append(Heard(at: now(), text: note, openMic: openMic)) }
        manager.onSpeculativeDraftReady = { text, openMic in
            record.drafts.append(Heard(at: now(), text: text, openMic: openMic,
                                       sentence: manager.currentAddress?.sentence(command: text)))
        }
        manager.onPerceptionWarmup = { record.warmups.append(Heard(at: now(), text: $0, openMic: false)) }
        manager.onSpeculativeTarget = { _ in record.preopens += 1 }
        manager.onLiveScroll = { record.scrolls.append(Heard(at: now(), text: "\($0.direction) \($0.magnitude)", openMic: true)) }
        record.expectedScrolls = trial.expectedScrolls
        let liveWords = Task { @MainActor in
            var last = state.lastHeardPreview
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 20_000_000)
                let heard = state.lastHeardPreview
                if heard != last { record.live.append(Heard(at: now(), text: heard, openMic: true)); last = heard }
            }
        }
        let phases = Task { @MainActor in
            var last = ""
            while !Task.isCancelled {
                let phase = "\(state.phase)" + (state.isHoldingForVoice ? "+" : "")
                if phase != last { record.phases.append(Heard(at: now(), text: phase, openMic: true)); last = phase }
                try? await Task.sleep(nanoseconds: 20_000_000)
            }
        }
        var held = 0
        let holds = Task { @MainActor in
            while !Task.isCancelled {
                let from = now()
                try? await Task.sleep(nanoseconds: 20_000_000)
                if state.isHoldingForVoice { held += Int((now() - from) * 1000) }
            }
        }
        let work = trial.hasTask ? Task<Void, Never> { try? await Task.sleep(for: .seconds(120)) } : nil
        if let work {
            JarvisOrchestrator.shared.setRunningTaskInTests(work)
            state.phase = .acting
        }
        let caption = LiveCaptionState.shared
        let watcher = caption.$confirmedText.combineLatest(caption.$uncertainText)
            .removeDuplicates { $0 == $1 }
            .sink { record.captions.append(Caption(at: now(), confirmed: $0, uncertain: $1)) }

        let muting = trial.muteAt.map { at in
            Task { @MainActor in
                try? await Task.sleep(for: .seconds(at - now()))
                state.isMuted = true
                manager.stopListeningAfterCommand()
                while manager.isRunning, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(10)) }
                record.closedAt = now()
            }
        }
        let cpu0 = MemoryProbe.cpuMs()
        let feeder = Self.feed(trial.audio, rate: trial.rate, to: sink)
        if let from = trial.mediaFrom, from > 0 {
            try? await Task.sleep(nanoseconds: UInt64(from * 1_000_000_000))
            MediaRig.set(playing: true, headphones: trial.headphones)
        }
        await feeder.value
        try? await Task.sleep(nanoseconds: 350_000_000)
        record.cpuMs = MemoryProbe.cpuMs() - cpu0
        record.seconds = now()
        watcher.cancel()
        liveWords.cancel()
        phases.cancel()
        holds.cancel()
        if answersAfter != nil {
            JarvisOrchestrator.shared.carriesOutInTests = { _, _ in }
            JarvisOrchestrator.shared.handleUserCommand("over")
            JarvisOrchestrator.shared.carriesOutInTests = nil
        }
        if let work {
            record.heldMs = held
            JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
            JarvisOrchestrator.shared.setRunningTaskInTests(nil)
            work.cancel()
        }
        if let muting {
            muting.cancel()
            await muting.value
            state.isMuted = false
            _ = await manager.startWithoutMicrophone()
        }
        record.cloudCalls = RefusingProtocol.calls.withLock { $0 }
        if let start = state.recentLog.lastIndex(where: { $0.contains(marker) }) {
            record.log = Array(state.recentLog[(start + 1)...])
        }
        return record
    }

    /// Writes down what everything hangs on when the main thread, or a task off it, does not answer for half a second.
    private final class Standstill: @unchecked Sendable {
        private let lock = NSLock()
        private var isOver = false
        private var answeredAt = CFAbsoluteTimeGetCurrent()
        private var taskAnsweredAt = CFAbsoluteTimeGetCurrent()
        private var lastAnswer: CFAbsoluteTime { lock.withLock { min(answeredAt, taskAnsweredAt) } }

        init(_ outPath: String) {
            Thread.detachNewThread { [self] in
                var count = 0
                while !lock.withLock({ isOver }) {
                    let asked = CFAbsoluteTimeGetCurrent()
                    DispatchQueue.main.async { [self] in lock.withLock { answeredAt = CFAbsoluteTimeGetCurrent() } }
                    Task.detached(priority: .userInitiated) { [self] in lock.withLock { taskAnsweredAt = CFAbsoluteTimeGetCurrent() } }
                    Thread.sleep(forTimeInterval: 0.5)
                    guard lastAnswer < asked, count < 12 else { continue }
                    let isMain = lock.withLock { answeredAt } < asked
                    count += 1
                    let sample = Process()
                    sample.executableURL = URL(fileURLWithPath: "/usr/bin/sample")
                    sample.arguments = ["\(getpid())", "1", "-mayDie", "-file", "\(outPath).still\(count).txt"]
                    sample.standardOutput = FileHandle.nullDevice
                    sample.standardError = FileHandle.nullDevice
                    try? sample.run()
                    sample.waitUntilExit()
                    while lastAnswer < asked, !lock.withLock({ isOver }) { Thread.sleep(forTimeInterval: 0.02) }
                    print(String(format: "rig: %@ stood still for %.1f s (%d)", isMain ? "the main thread" : "every task", CFAbsoluteTimeGetCurrent() - asked, count))
                }
            }
        }

        func end() { lock.withLock { isOver = true } }
    }

    /// 1,024-frame buffers at the pace a microphone delivers them, off the main actor.
    private nonisolated static func feed(_ samples: [Float], rate: Double, to sink: @escaping @Sendable (AVAudioPCMBuffer) -> Void) -> Task<Void, Never> {
        Task.detached(priority: .userInitiated) {
            let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: 1, interleaved: false)!
            let start = ContinuousClock.now
            var offset = 0
            while offset < samples.count {
                let n = min(1_024, samples.count - offset)
                let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(n))!
                buffer.frameLength = AVAudioFrameCount(n)
                samples.withUnsafeBufferPointer { src in
                    buffer.floatChannelData![0].update(from: src.baseAddress!.advanced(by: offset), count: n)
                }
                offset += n
                try? await Task.sleep(until: start + .seconds(Double(offset) / rate), clock: .continuous)
                sink(buffer)
            }
        }
    }
}

/// What the loop is told about playback: another app's stream, to the speakers or to headphones, judged by the same
/// rule as a real device.
@MainActor
enum MediaRig {
    static func set(playing: Bool, headphones: Bool) {
        let device = headphones
            ? AudioOutputProbe.Device(name: "AirPods Pro", transport: kAudioDeviceTransportTypeBluetooth)
            : AudioOutputProbe.Device(name: "MacBook Pro Speakers", transport: kAudioDeviceTransportTypeBuiltIn, volume: 0.5)
        let heard = playing && AudioOutputProbe.isHeardInTheRoom(device)
        MediaPlaybackMonitor.shared.setProbe { .init(playing: heard, app: heard ? "com.example.browser" : nil) }
    }
}

/// Refuses every request without touching the network, and counts them.
final class RefusingProtocol: URLProtocol, @unchecked Sendable {
    static let calls = OSAllocatedUnfairLock(initialState: 0)

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func startLoading() {
        Self.calls.withLock { $0 += 1 }
        client?.urlProtocol(self, didFailWithError: URLError(.notConnectedToInternet))
    }
    override func stopLoading() {}
}
