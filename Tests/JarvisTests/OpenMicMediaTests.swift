@preconcurrency import AVFoundation
import CoreAudio
import Foundation
import os
import XCTest
@testable import JarvisCore

/// The open mic while something plays (`OpenMicMediaPolicy`, `MediaPlaybackMonitor`), and the live words in the bar
/// (`LivePreviewText`, `LivePreviewPolicy`).
final class OpenMicMediaTests: XCTestCase {

    private func verdict(_ speechStart: Double, _ now: Double, _ playback: [PlaybackInterval]) -> OpenMicMediaPolicy.Verdict {
        OpenMicMediaPolicy.verdict(speechStart: speechStart, now: now, playback: playback)
    }

    // MARK: - Whose speech is it

    func testSpeechWhileSomethingPlaysNeedsTheWakeWord() {
        XCTAssertEqual(verdict(100, 101, []), .open)
        XCTAssertEqual(verdict(100, 101, [PlaybackInterval(start: 0)]), .held, "on before Benson looked")
        XCTAssertEqual(verdict(100, 101, [PlaybackInterval(start: 90)]), .held)
        XCTAssertEqual(verdict(100, 101, [PlaybackInterval(start: 40, end: 90)]), .open, "over long before")
        XCTAssertEqual(verdict(100, 110, [PlaybackInterval(start: 90, end: 108)]), .held, "it ended, but its words are in there")
        XCTAssertEqual(verdict(100, 101, [PlaybackInterval(start: 90, end: 99.9)]), .held, "its last word")
        XCTAssertEqual(verdict(100, 101, [PlaybackInterval(start: 90, end: 99.5)]), .open)
    }

    func testPlaybackThatStartsWhileTheUserTalks() {
        // Noticed a moment after its own first word.
        XCTAssertEqual(verdict(100, 100.6, [PlaybackInterval(start: 100.4)]), .held)
        // "Play the trailer", and the trailer starts on the last word.
        XCTAssertEqual(verdict(100, 102.5, [PlaybackInterval(start: 102)]), .open)
        // It goes on: the video is talking now.
        XCTAssertEqual(verdict(100, 103, [PlaybackInterval(start: 102)]), .held)
    }

    func testAnAlertSoundHoldsNothingBack() {
        XCTAssertEqual(verdict(100, 102, [PlaybackInterval(start: 100.1, end: 101)]), .open)
        XCTAssertEqual(verdict(100, 102, [PlaybackInterval(start: 99.8, end: 101.6)]), .held, "longer than an alert")
    }

    /// "Benson, write to Anna that ... [pause] and that ..." over a video: the rest of it needs no name. What the video says in
    /// the pause, or after the last word, is never taken for it. Windows and Linux have the same test (SpeechLoudnessTests).
    func testTheRestOfARequestNeedsNoNameOverAVideo() {
        func voice(_ seconds: Double, _ level: Double) -> [Int16] { SpeechLoudnessTests.speech(seconds, 6_000 * level) }
        let usual = SpeechLoudness.of(voice(2, 1)), video = SpeechLoudness.of(voice(4, 0.1))
        func goesOn(_ after: [Int16], played: Float = video, within: Double = 1.5) -> Double? {
            OpenMicMediaPolicy.whereUserGoesOn(after: after, played: played, usual: usual, withinSeconds: within).map { Double($0) / 16_000 }
        }
        XCTAssertEqual(try XCTUnwrap(goesOn(voice(0.6, 0.1) + voice(1, 1))), 0.4, accuracy: 0.05, "from a moment before the first word")
        XCTAssertNotNil(goesOn(voice(0.1, 0.1) + voice(1, 0.8)), "hardly a pause, and a little softer")
        XCTAssertNil(goesOn(voice(4, 0.1)), "only the video")
        XCTAssertNil(goesOn(voice(2, 0.1) + voice(1, 1)), "too late to be the same sentence")
        XCTAssertNotNil(goesOn(voice(2, 0.1) + voice(1, 1), within: .infinity), "but not when Benson waits for the rest")
        XCTAssertNil(goesOn(voice(0.6, 0.1) + voice(1, 0.5)), "softer than the command: that may be the video")
        XCTAssertNil(goesOn(voice(0.6, 0.4) + voice(1, 1)), "the video has become louder")
        XCTAssertNil(goesOn(voice(0.6, 0.1) + voice(1, 1), played: usual - 10), "a video this loud cannot be told from the user")
        XCTAssertNil(goesOn(voice(0.6, 0.1) + voice(1, 1), played: SpeechLoudness.nothing), "nobody knows how loud it is")
    }

    private func heard(_ start: Double, _ end: Double? = nil, last: Double, seconds: Double) -> PlaybackInterval {
        PlaybackInterval(start: start, end: end, sound: .init(last: last, seconds: seconds))
    }

    /// A move in an online game, a "message sent" sound: what the user says around it is theirs, also while the page
    /// keeps its stream open.
    func testAShortSoundOnAPageThatStaysOpenHoldsNothingBack() {
        XCTAssertEqual(verdict(100, 102, [heard(98, last: 98.3, seconds: 0.3)]), .open, "it was over before")
        XCTAssertEqual(verdict(100, 102, [heard(101, last: 101.3, seconds: 0.3)]), .open, "in the middle of a sentence")
        XCTAssertEqual(verdict(100, 102, [heard(98, 98.3, last: 98.3, seconds: 0.3)]), .open)
        XCTAssertEqual(verdict(100, 101.2, [heard(99.9, last: 100.6, seconds: 0.6)]), .held, "one word in a video")
        XCTAssertEqual(verdict(100, 101.2, [heard(99.9, 100.6, last: 100.6, seconds: 0.6)]), .held, "and after it")
        XCTAssertEqual(verdict(100, 100.6, [heard(99.9, last: 100.5, seconds: 0.6)]), .held, "it still sounds")
        XCTAssertEqual(verdict(100, 101, [heard(90, last: 100.3, seconds: 8)]), .held, "between two sentences of a video")
        XCTAssertEqual(verdict(100, 101, [heard(90, 99, last: 99, seconds: 7)]), .open, "the video is over")
    }

    /// Someone plays a game for minutes and talks to Benson all the while: no sound of it adds up to a video.
    func testMovesInAGameAreNeverOneLongSound() {
        for gap in [1.2, 1.4, 2, 3, 7.0] {
            var history = PlaybackHistory()
            var lastLoud = -1.0
            var now = 0.0
            for look in 1..<1_500 {
                now = Double(look) * 0.2
                let loud = now.truncatingRemainder(dividingBy: gap) < 0.3
                if loud { lastLoud = now }
                _ = history.record(playing: now - lastLoud <= AudioOutputProbe.quietSeconds, app: "game", isLoud: loud, now: now)
                XCTAssertTrue(history.intervals.allSatisfy { $0.isShort(now: now) }, "\(gap) s apart, at \(now)")
            }
            // A sentence said between two moves, or over one of them.
            let move = (now / gap).rounded(.down) * gap
            XCTAssertEqual(verdict(move - 0.5, move + 0.9, history.intervals), .open, "\(gap)")
            XCTAssertLessThan(history.intervals.count, 60, "only the last minute is kept")
        }
    }

    /// The same looks at a video that talks: one stretch, held from its first word to its last.
    func testAVideoIsHeldThroughItsPauses() {
        var history = PlaybackHistory()
        var lastLoud = -1.0
        for look in 1..<200 {
            let now = Double(look) * 0.2
            // Sentences of 3 seconds with 0.9 seconds between them, from 10 to 30.
            let loud = now >= 10 && now < 30 && (now - 10).truncatingRemainder(dividingBy: 3.9) < 3
            if loud { lastLoud = now }
            _ = history.record(playing: now - lastLoud <= AudioOutputProbe.quietSeconds, app: "video", isLoud: loud, now: now)
            if now > 10.3, now < 29 { XCTAssertEqual(verdict(now - 0.3, now, history.intervals), .held, "\(now)") }
        }
        XCTAssertEqual(history.intervals.count, 1)
        XCTAssertEqual(history.intervals.last?.end ?? 0, 29.8, accuracy: 0.21, "it ends with its last sound")
        XCTAssertEqual(verdict(32, 33, history.intervals), .open)
    }

    func testAfterBensonPressedPauseASilentStreamDoesNotCount() {
        let playing = [PlaybackInterval(start: 50)]
        func effective(_ speechStart: Double, onsets: [Double] = []) -> OpenMicMediaPolicy.Verdict {
            verdict(speechStart, speechStart + 1, OpenMicMediaPolicy.afterOwnPause(playing, pausedAt: 100, onsets: onsets, speechStart: speechStart))
        }
        XCTAssertEqual(effective(103, onsets: [103]), .open, "quiet since the pause")
        XCTAssertEqual(effective(100.8, onsets: [100.8]), .held, "too soon to tell")
        XCTAssertEqual(effective(103, onsets: [101.5, 103]), .held, "it went on talking")
        XCTAssertEqual(effective(103, onsets: [100.2, 103]), .open, "the end of the word pause")
        XCTAssertEqual(verdict(103, 104, OpenMicMediaPolicy.afterOwnPause(playing, pausedAt: nil, onsets: [], speechStart: 103)), .held)
        let later = OpenMicMediaPolicy.afterOwnPause([PlaybackInterval(start: 102)], pausedAt: 100, onsets: [], speechStart: 103)
        XCTAssertEqual(verdict(103, 104, later), .held, "something new started after the pause")
    }

    // MARK: - Local commands

    func testOnlyAWholeLocalCommandPasses() {
        for (said, command) in [
            ("Pause.", "pause"), ("Mute", "mute"), ("Volume up.", "volume up"), ("Full screen", "full screen"),
            ("full-screen", "full screen"), ("Pause the video, please.", "pause the video"), ("Please unmute", "unmute"),
            ("can you turn it down", "turn it down"), ("Skip ten seconds.", "skip 10 seconds"), ("Stop.", "pause"),
            ("Stop the music", "pause"), ("Scroll down", "scroll down")
        ] {
            XCTAssertEqual(OpenMicMediaPolicy.localCommand(in: said), command, said)
        }
        for said in [
            "", "so pause", "pause and think about it", "the volume up here", "stop doing that", "play it by ear",
            "click the second one", "open YouTube", "what is this",
            // A video can say these too, and they would act on the user's work.
            "enter", "close tab", "paste", "save", "undo", "new tab", "send"
        ] {
            XCTAssertNil(OpenMicMediaPolicy.localCommand(in: said), said)
        }
    }

    func testLocalCommandsAreShortEnoughToBeHeard() {
        for command in OpenMicMediaPolicy.localCommands {
            XCTAssertLessThanOrEqual(command.split(separator: " ").count, OpenMicMediaPolicy.maxLocalCommandWords, command)
            XCTAssertEqual(OpenMicMediaPolicy.localCommand(in: command), command)
        }
    }

    func testAVideoApprovesNothing() {
        XCTAssertFalse(WakeAndSTTManager.approvesWhileMediaPlays("so just go ahead and click it", wakeWord: "benson"))
        XCTAssertFalse(WakeAndSTTManager.approvesWhileMediaPlays("Go ahead.", wakeWord: "benson"))
        XCTAssertFalse(WakeAndSTTManager.approvesWhileMediaPlays("they had to confirm it twice", wakeWord: "benson"))
        XCTAssertTrue(WakeAndSTTManager.approvesWhileMediaPlays("Confirm.", wakeWord: "benson"))
        XCTAssertTrue(WakeAndSTTManager.approvesWhileMediaPlays("Benson, go ahead", wakeWord: "benson"))
    }

    func testTheWakeWordOverAVideoIsAsStrictAsAsleep() {
        func address(_ text: String) -> (startSeconds: Double, command: String)? {
            WakeWordAudioCut.directAddress(words: words(text), wakeWord: "benson")
        }
        let over = address("and that is the whole trick. Benson, pause the video")
        XCTAssertEqual(over?.command, "pause the video")
        XCTAssertEqual(over?.startSeconds ?? 0, 1.8, accuracy: 0.001)
        XCTAssertEqual(address("Benson, actually make that forty dollars")?.command, "actually make that forty dollars")
        XCTAssertEqual(address("But that was like a mess Benson, email Siobhan the slides")?.command, "email Siobhan the slides")
        XCTAssertNil(address("I met my friend Benson, who lives in Leeds"))
        XCTAssertNil(address("the new Benson Boone video is out"))
        XCTAssertNil(address("and that was it. Benson."), "the name alone")
        XCTAssertNil(address("so now we install the package"))
        XCTAssertNil(WakeAndSTTManager.openMicAddress(in: "play my discover Benson weekly", wakeWord: "benson", isHeldForMedia: true))
        XCTAssertEqual(WakeAndSTTManager.openMicAddress(in: "Benson pause", wakeWord: "benson", isHeldForMedia: true), "pause")
        XCTAssertNil(WakeAndSTTManager.openMicAddress(in: "see you Benson open mail", wakeWord: "benson", isHeldForMedia: false))
        XCTAssertEqual(WakeAndSTTManager.openMicAddress(in: "okay, Benson, open mail", wakeWord: "benson", isHeldForMedia: false), "open mail")
        XCTAssertEqual(WakeAndSTTManager.openMicAddress(in: "Benson", wakeWord: "benson", isHeldForMedia: false), "")
    }

    /// A muted or paused video keeps its stream open. Benson knows it is silent once sound has come through before,
    /// in an earlier run too.
    func testASilentVideoIsKnownToBeSilentRightAfterLaunch() {
        var knownFromBefore = TapTrust(isProven: true)
        XCTAssertTrue(knownFromBefore.look(carriedSound: false, soundIsKnownToPlay: { false }, now: 100))
        XCTAssertTrue(knownFromBefore.look(carriedSound: false, soundIsKnownToPlay: { false }, now: 101))
        var never = TapTrust(isProven: false)
        XCTAssertFalse(never.look(carriedSound: false, soundIsKnownToPlay: { false }, now: 100), "silence may be a missing permission")
        XCTAssertTrue(never.look(carriedSound: true, soundIsKnownToPlay: { false }, now: 101))
        XCTAssertTrue(never.look(carriedSound: false, soundIsKnownToPlay: { false }, now: 102))
    }

    /// Pages such as X and chess.com hold a silent stream open for hours. Benson used to need its name after a minute.
    func testAPageThatStaysSilentIsNeverDoubted() {
        var trust = TapTrust(isProven: true)
        for second in 0..<7_200 {
            XCTAssertTrue(trust.look(carriedSound: false, soundIsKnownToPlay: { false }, now: Double(second)))
        }
    }

    /// The permission can be taken away: a video that is known to sound, and is not heard, is doubted while it plays.
    func testSoundThatDoesNotComeThroughRaisesTheDoubt() {
        var trust = TapTrust(isProven: true)
        for second in 0..<5 { XCTAssertTrue(trust.look(carriedSound: false, soundIsKnownToPlay: { true }, now: Double(second))) }
        XCTAssertFalse(trust.look(carriedSound: false, soundIsKnownToPlay: { true }, now: 5))
        XCTAssertFalse(trust.look(carriedSound: false, soundIsKnownToPlay: { true }, now: 6))
        XCTAssertTrue(trust.look(carriedSound: false, soundIsKnownToPlay: { false }, now: 7), "a silent page after it is not")
        // Short videos, one after the other, are not one long one.
        for video in 0..<20 {
            for second in 0..<4 {
                XCTAssertTrue(trust.look(carriedSound: false, soundIsKnownToPlay: { true }, now: Double(100 + video * 10 + second)))
            }
        }
    }

    /// Benson's own name in the middle of a command used to throw away everything before it.
    func testTheNameInsideACommandDropsNothing() {
        let cases = [
            ("Can you please open WhatsApp and send Sam a message saying that um Benson's working again, but the update comes tomorrow", "Can you please open WhatsApp and send Sam a message saying that um Benson's working again, but the update comes tomorrow"),
            ("Send Maria a note that says, um, Benson works on Windows too", "Send Maria a note that says, um, Benson works on Windows too"),
            ("Okay, write to Tom that uh. Benson\u{2019}s new version is out", "Okay, write to Tom that uh. Benson\u{2019}s new version is out"),
            ("I was telling her about it yesterday. Benson, open Safari", "open Safari"),
            ("yeah it was fun, Benson, open the calendar", "open the calendar"),
            ("Open the door for me. Benson, what's the weather", "what's the weather"),
            ("Open Chrome, no, Benson, open Safari", "open Safari")
        ]
        for (heard, command) in cases {
            XCTAssertEqual(TranscriptHelpers.cleanRefinedTranscript(heard, wakeWord: "Benson", capturedViaWakeWord: true), command)
            // While Benson listens, what came before the name was heard too, and stays.
            XCTAssertEqual(TranscriptHelpers.cleanRefinedTranscript(heard, wakeWord: "Benson", capturedViaWakeWord: false), heard)
            XCTAssertEqual(
                WakeAndSTTManager.addressingWakeRange(in: heard, wakeWord: "Benson") == nil, heard == command, heard
            )
        }
    }

    @MainActor
    func testThePassWithTheNameStandsWhenTheOneWithoutItLosesTheWords() {
        let long = "Write a message to the group and say that I looked at the three houses today. The first one is too close to the road. You can hear the trucks in every room, and the second one"
        let rest = "Is too close to the road. You can hear the trucks in every room, and the second one has a garden."
        XCTAssertEqual(CommandTranscriber.withBeginning(rest, of: long), "Write a message to the group and say that I looked at the three houses today. The first one " + rest)
        XCTAssertEqual(CommandTranscriber.withBeginning("Uh, " + rest, of: long), "Write a message to the group and say that I looked at the three houses today. The first one " + rest)
        for whole in [long + " has a garden.", "Right a message to the group and say that I looked at the houses.", "Something else that nobody has said before in this room."] {
            XCTAssertEqual(CommandTranscriber.withBeginning(whole, of: long), whole)
        }
        XCTAssertEqual(CommandTranscriber.withBeginning("Open the door to the garden and wait there.", of: "open the door no open the door to the garden"),
                       "Open the door to the garden and wait there.", "short speech is heard in one piece")
        XCTAssertTrue(CommandTranscriber.losesWords("working again, but it comes tomorrow", comparedWith: "open WhatsApp and send Sam a message saying that working again but it comes tomorrow"))
        XCTAssertTrue(CommandTranscriber.losesWords("", comparedWith: "send a message to Priya"))
        XCTAssertTrue(CommandTranscriber.losesWords("Yeah.", comparedWith: "turn the volume up to 80%"))
        XCTAssertFalse(CommandTranscriber.losesWords("switch to Slack", comparedWith: "switched to Slack"))
        XCTAssertFalse(CommandTranscriber.losesWords("Go to YouTube", comparedWith: "go to you tube"))
        XCTAssertFalse(CommandTranscriber.losesWords("", comparedWith: ""))
        XCTAssertTrue(CommandTranscriber.losesWords("Is this?", comparedWith: "what is this"))
        XCTAssertTrue(CommandTranscriber.losesWords("You summarize this page.", comparedWith: "can you summarize this page"))
        XCTAssertFalse(CommandTranscriber.losesWords("Can you humorize this page?", comparedWith: "can you sumerize this page"))
        XCTAssertFalse(CommandTranscriber.losesWords("Copy the link and paste it", comparedWith: "copied the link and pasted"))
    }

    /// Hiding a reply that is not being spoken must not touch the microphone: the audio before it holds the wake word.
    @MainActor
    func testHidingAReplyKeepsWhatTheMicrophoneHeard() async {
        XCTAssertFalse(WakeAndSTTManager.shared.isOutputSpeechMuted)
        let before = WakeAndSTTManager.shared.earliestUsableAudioCursor
        AppState.shared.dismissReply()
        XCTAssertEqual(WakeAndSTTManager.shared.earliestUsableAudioCursor, before)
        let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 48_000, channels: 1, interleaved: false)!
        let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 4_800)!
        buffer.frameLength = 4_800
        WakeAndSTTManager.shared.makeFileAudioSink()(buffer)
        AppState.shared.dismissReply()
        XCTAssertEqual(WakeAndSTTManager.shared.earliestUsableAudioCursor, before, "0.1 s later the floor has not moved")
        WakeAndSTTManager.shared.setOutputSpeechMuted(true)
        XCTAssertTrue(WakeAndSTTManager.shared.isOutputSpeechMuted)
        WakeAndSTTManager.shared.setOutputSpeechMuted(false)
        XCTAssertGreaterThan(WakeAndSTTManager.shared.earliestUsableAudioCursor, before, "after a real reply it does")
    }

    // MARK: - What plays, and whether the microphone hears it

    func testHeadphonesAndSilenceAreNotHeardInTheRoom() {
        typealias Device = AudioOutputProbe.Device
        let builtIn = kAudioDeviceTransportTypeBuiltIn
        let bluetooth = kAudioDeviceTransportTypeBluetooth
        func heard(_ device: Device) -> Bool { AudioOutputProbe.isHeardInTheRoom(device) }
        XCTAssertTrue(heard(Device(name: "MacBook Pro Speakers", transport: builtIn, volume: 0.19)))
        XCTAssertFalse(heard(Device(name: "MacBook Pro Speakers", transport: builtIn, volume: 0.02)))
        XCTAssertFalse(heard(Device(name: "MacBook Pro Speakers", transport: builtIn, volume: 0.5, muted: true)))
        XCTAssertFalse(heard(Device(name: "External Headphones", transport: builtIn, isHeadphoneJack: true, volume: 0.5)))
        XCTAssertFalse(heard(Device(name: "AirPods Pro", transport: bluetooth, volume: 0.5)))
        XCTAssertFalse(heard(Device(name: "WH-1000XM5", transport: bluetooth, volume: 0.5)), "Bluetooth is headphones unless it says otherwise")
        XCTAssertTrue(heard(Device(name: "JBL Flip 6", transport: bluetooth, volume: 0.5)))
        XCTAssertTrue(heard(Device(name: "Kitchen Speaker", transport: bluetooth)))
        XCTAssertFalse(heard(Device(name: "USB Headset", transport: kAudioDeviceTransportTypeUSB)))
        XCTAssertTrue(heard(Device(name: "LG UltraFine", transport: kAudioDeviceTransportTypeDisplayPort)), "a display has no volume to read")
        XCTAssertFalse(heard(Device(name: "BlackHole 2ch", transport: kAudioDeviceTransportTypeVirtual)))
    }

    /// "Mute" alone is about Benson while nothing else plays.
    func testACallIsNothingThatPlays() {
        typealias Output = AudioOutputProbe.RunningOutput
        func plays(_ outputs: Output...) -> Bool { AudioOutputProbe.isSomethingPlaying(outputs, ownPID: 1) }
        let call = Output(pid: 7, bundleID: "com.brave.Browser.helper", devices: [], isListening: true)
        let film = Output(pid: 8, bundleID: "com.apple.TV", devices: [])
        XCTAssertFalse(plays())
        XCTAssertFalse(plays(call), "it listens too")
        XCTAssertTrue(plays(film))
        XCTAssertTrue(plays(call, film))
        XCTAssertFalse(plays(Output(pid: 1, bundleID: "", devices: [])), "Benson's own voice")
    }

    /// In a call the user talks to somebody else, also with headphones on, and there are pauses in it.
    func testInACallOnlyTheNameCounts() {
        typealias Output = AudioOutputProbe.RunningOutput
        func call(_ outputs: Output...) -> String? { AudioOutputProbe.call(in: outputs, ownPID: 1) }
        let film = Output(pid: 8, bundleID: "com.apple.TV", devices: [])
        XCTAssertEqual(call(film, Output(pid: 7, bundleID: "us.zoom.xos", devices: [], isListening: true)), "us.zoom.xos")
        XCTAssertNil(call(film), "a film is no call")
        XCTAssertNil(call(Output(pid: 1, bundleID: "", devices: [], isListening: true)), "Benson listens and speaks too")

        let app = "us.zoom.xos"
        let monitor = MediaPlaybackMonitor(look: { .init(playing: true, app: app, isCall: true) })
        for second in 0..<20 { monitor.tick(now: 100 + Double(second)) }
        XCTAssertTrue(monitor.isInCall)
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: 115, now: 116, playback: monitor.playback()), .held, "nobody has to be heard for it")
        let paused = OpenMicMediaPolicy.afterOwnPause(monitor.playback(), pausedAt: 110, onsets: [], speechStart: 115)
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: 115, now: 116, playback: paused), .held, "the pause key ends no call")
        monitor.setProbe { .init(playing: true, app: "com.apple.TV") }
        monitor.tick(now: 120)
        XCTAssertFalse(monitor.isInCall, "the call is over, and a film plays on")
        monitor.setProbe { .init(playing: false) }
        monitor.tick(now: 121)
        XCTAssertFalse(monitor.isInCall)
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: 125, now: 126, playback: monitor.playback()), .open)
    }

    func testBensonAndAlertSoundsDoNotCount() {
        func ignored(_ id: String, pid: Int32 = 7) -> Bool { AudioOutputProbe.isIgnored(bundleID: id, pid: pid, ownPID: 1) }
        XCTAssertTrue(ignored("", pid: 1))
        XCTAssertTrue(ignored("com.kenveroworks.benson"))
        XCTAssertTrue(ignored("systemsoundserverd"))
        XCTAssertTrue(ignored("com.apple.speech.speechsynthesisd"))
        for app in ["com.brave.Browser.helper", "com.apple.avconferenced", "us.zoom.xos", "com.spotify.client", ""] {
            XCTAssertFalse(ignored(app), app)
        }
    }

    /// Reads this Mac's own Core Audio objects (nothing is played, no permission is needed).
    func testLookingAtTheRealMacIsQuick() {
        _ = AudioOutputProbe.shared.sample()
        let began = ContinuousClock.now
        for _ in 0..<20 { _ = AudioOutputProbe.shared.sample() }
        let ms = Double(CommandTranscriber.milliseconds(since: began)) / 20
        print("one look: \(ms) ms, now: \(AudioOutputProbe.shared.sample())")
        XCTAssertLessThan(ms, 40, "five looks a second must cost next to nothing")
    }

    func testPlaybackHistory() {
        var history = PlaybackHistory()
        XCTAssertTrue(history.record(playing: true, app: "a", now: 10))
        XCTAssertEqual(history.intervals, [PlaybackInterval(start: 0, app: "a")], "it may have been on for hours")
        XCTAssertFalse(history.record(playing: true, app: "a", now: 10.2))
        XCTAssertTrue(history.record(playing: false, app: nil, now: 12))
        XCTAssertTrue(history.record(playing: true, app: "a", now: 12.6))
        XCTAssertEqual(history.intervals.count, 1, "a short gap is the same playback")
        XCTAssertTrue(history.record(playing: false, app: nil, now: 20))
        XCTAssertFalse(history.record(playing: false, app: nil, now: 29.8))
        XCTAssertTrue(history.record(playing: true, app: "b", now: 30))
        XCTAssertEqual(history.intervals.last, PlaybackInterval(start: 29.8, app: "b"), "it began after the last look")
        XCTAssertTrue(history.record(playing: false, app: nil, now: 100))
        XCTAssertEqual(history.intervals.count, 1, "only the last minute is kept")
    }

    /// Each look used to wrap the one before it, and Benson ran out of stack after some 5,000 of them.
    func testLookingForHoursTakesNoMoreStack() {
        let monitor = MediaPlaybackMonitor(look: { .init(playing: false) })
        let done = expectation(description: "looked")
        DispatchQueue(label: "looks", qos: .userInitiated).async {
            for i in 0..<30_000 { monitor.tick(now: Double(i) * 0.2) }
            done.fulfill()
        }
        wait(for: [done], timeout: 30)
        XCTAssertFalse(monitor.isPlaying)
    }

    func testTheMonitorReportsChangesAndForgetsWhenItStops() {
        let playing = OSAllocatedUnfairLock(initialState: true)
        let monitor = MediaPlaybackMonitor(look: { .init(playing: playing.withLock { $0 }, app: "x") })
        let started = expectation(description: "started")
        let stopped = expectation(description: "stopped")
        monitor.onChange { $0 ? started.fulfill() : stopped.fulfill() }
        XCTAssertFalse(monitor.isPlaying)
        monitor.setActive(true)
        wait(for: [started], timeout: 3)
        XCTAssertTrue(monitor.isPlaying)
        monitor.setActive(false)
        wait(for: [stopped], timeout: 3)
        XCTAssertTrue(monitor.playback().isEmpty)
    }

    func testASilentTapIsOnlyTrustedOnceItHasCarriedSound() {
        let loopback = SystemAudioLoopback()
        XCTAssertFalse(loopback.hasCarriedSound)
        loopback._testWriteSamples([Float](repeating: 0, count: 480))
        XCTAssertFalse(loopback.hasCarriedSound, "no permission sounds the same as silence")
        loopback._testWriteSamples([Float](repeating: 0.1, count: 480))
        loopback._testWriteSamples([Float](repeating: 0, count: 480))
        XCTAssertTrue(loopback.hasCarriedSound)
    }

    // MARK: - The words in the bar

    private func words(_ text: String, step: Double = 0.3, confidence: Float = 0.95) -> [RecognizedWord] {
        text.split(separator: " ").enumerated().map { i, w in
            RecognizedWord(text: String(w), start: Double(i) * step, end: Double(i + 1) * step, confidence: confidence)
        }
    }

    func testWordsTwoPassesAgreeOnAreShownPlainly() {
        var preview = LivePreviewText()
        XCTAssertEqual(preview.add(words("Go to"), windowSeconds: 1), .init(confirmed: "", uncertain: "Go to"))
        XCTAssertEqual(preview.add(words("Go to YouTube."), windowSeconds: 1.3), .init(confirmed: "Go to", uncertain: "YouTube"))
        // A changed word is unconfirmed again, with everything after it.
        XCTAssertEqual(preview.add(words("Go to you too and"), windowSeconds: 2), .init(confirmed: "Go to", uncertain: "you too and"))
        XCTAssertEqual(preview.add(words("go to YouTube, and search"), windowSeconds: 2), .init(confirmed: "go to", uncertain: "YouTube, and search"))
    }

    /// What Benson may act on while the user is still talking: all of it, not only what fits in the bar.
    func testTheWordsHeardSoFarLeaveOutWhatIsNotSure() {
        var preview = LivePreviewText()
        let long = "Open my terminal and move it to the right and then"
        _ = preview.add(words(long), windowSeconds: 4)
        XCTAssertEqual(preview.said, long)
        _ = preview.add(words(long + " op"), windowSeconds: 3.6)
        XCTAssertEqual(preview.said, long, "a word that is still being said")
        var doubted = words("Open Spotify and play")
        doubted[1] = RecognizedWord(text: "Spotty", start: 0.3, end: 0.6, confidence: 0.3)
        preview = LivePreviewText()
        _ = preview.add(doubted, windowSeconds: 2)
        XCTAssertEqual(preview.said, "Open")
    }

    func testAWordStillBeingSaidOrDoubtedIsNotShown() {
        var preview = LivePreviewText()
        XCTAssertEqual(preview.add(words("Open Sport"), windowSeconds: 0.62), .init(confirmed: "", uncertain: "Open"), "Spotify, half said")
        var doubted = words("Open Spotify and play")
        doubted[1] = RecognizedWord(text: "Spotty", start: 0.3, end: 0.6, confidence: 0.3)
        XCTAssertEqual(preview.add(doubted, windowSeconds: 2), .init(confirmed: "Open", uncertain: ""))
        XCTAssertEqual(preview.add([], windowSeconds: 2), .empty)
    }

    func testTheFinalPassIsShownWholeAndTheNextOneBuildsOnIt() {
        var preview = LivePreviewText()
        _ = preview.add(words("Search for"), windowSeconds: 1)
        XCTAssertEqual(preview.settle("Search for running shoes."), .init(confirmed: "Search for running shoes", uncertain: ""))
        XCTAssertEqual(preview.add(words("Search for running shoes under fifty"), windowSeconds: 3),
                       .init(confirmed: "Search for running shoes", uncertain: "under fifty"))
    }

    func testOnlyTheNewestWordsFitAndALongCommandIsHeardFromASettledWord() {
        var preview = LivePreviewText()
        let long = words((1...40).map { "w\($0)" }.joined(separator: " "))
        XCTAssertNil({ _ = preview.add(long, windowSeconds: 12.2); return preview.advance(windowSeconds: 12.2) }(), "nothing agreed yet")
        let shown = preview.add(long, windowSeconds: 12.2)
        XCTAssertEqual(shown, .init(confirmed: "w34 w35 w36 w37 w38 w39 w40", uncertain: ""))
        let cut = preview.advance(windowSeconds: 12.2)
        XCTAssertEqual(cut ?? 0, 8.1, accuracy: 0.001, "the last agreed word four seconds from the end")
        // The next pass starts there; the settled words still count.
        let rest = long[27...].map { RecognizedWord(text: $0.text, start: $0.start - 8.1, end: $0.end - 8.1, confidence: 0.95) }
        XCTAssertEqual(preview.add(Array(rest), windowSeconds: 4.1).confirmed, "w34 w35 w36 w37 w38 w39 w40")
        XCTAssertNil(preview.advance(windowSeconds: 4.1))
    }

    func testAPreviewPassIsNeverInTheWayOfTheFinalOne() {
        func start(_ since: Int = 1_000, shows: Bool = true, silence: Int = 20, speech: Int = 900, constrained: Bool = false) -> Bool {
            LivePreviewPolicy.shouldStart(msSinceLastStart: since, showsWords: shows, silenceMs: silence, speechMs: speech, isConstrained: constrained)
        }
        XCTAssertTrue(start())
        XCTAssertFalse(start(200), "one every 350 ms")
        XCTAssertTrue(start(200, shows: false), "closer together until something shows")
        XCTAssertFalse(start(silence: 100), "the speaker stopped: the final pass is next")
        XCTAssertFalse(start(speech: 200))
        XCTAssertFalse(start(constrained: true), "Low Power Mode shows no live words")
        // A pass takes about 50 ms: one started at the last moment is done before the final pass starts.
        XCTAssertLessThanOrEqual(LivePreviewPolicy.maxSilenceMs + 60, WakeAndSTTManager.finalPassStartSilenceMs)
    }
}
