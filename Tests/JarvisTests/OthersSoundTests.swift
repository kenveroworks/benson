import Foundation
import XCTest
@testable import JarvisCore

/// Benson's own voice is no sound of another app: it can be talked over while a page keeps a silent stream open.
final class OthersSoundTests: XCTestCase {
    private static let count = 4_000

    private static func speech(_ name: String, rms: Float) -> [Float] {
        var speaker = MadeUpSpeaker(name)
        let talk = speaker.talk(seconds: 3)
        // A stretch in which it speaks.
        let at = stride(from: 0, to: talk.count - 12_000, by: 800).max { level(talk[$0..<$0 + 12_000]) < level(talk[$1..<$1 + 12_000]) } ?? 0
        let part = talk[at..<at + 12_000], gain = rms / max(1e-6, level(part))
        return part.map { $0 * gain }
    }

    private static func level(_ x: ArraySlice<Float>) -> Float { (x.reduce(0) { $0 + $1 * $1 } / Float(max(1, x.count))).squareRoot() }

    /// What the tap hears of `own`: at another volume, `late` samples later (also between two samples), through a
    /// converter that is a little dull.
    private static func tap(_ own: [Float], late: Double, gain: Float) -> [Float] {
        let from = OthersSound.reach, whole = Int(late.rounded(.down)), part = Float(late - late.rounded(.down))
        return (0..<count).map { i in
            let at = from + i - whole
            let x = own[at] * (1 - part) + own[at - 1] * part, before = own[at - 1] * (1 - part) + own[at - 2] * part
            return gain * (0.9 * x + 0.1 * before)
        }
    }

    private static func ownVoice() -> [Float] { Array(speech("benson", rms: 0.08).prefix(count + 2 * OthersSound.reach)) }

    func testBensonAloneIsSilence() {
        let own = Self.ownVoice()
        for (late, gain) in [(0.0, 1), (12.4, 0.6), (-240.0, 0.9), (1_811.7, 1.3), (-1_500.2, -0.5)] as [(Double, Float)] {
            XCTAssertEqual(OthersSound.level(in: Self.tap(own, late: late, gain: gain), own: own), 0, "\(late) samples late")
        }
    }

    func testAVideoUnderBensonsVoiceIsHeard() {
        let own = Self.ownVoice(), mine = Self.tap(own, late: 305.5, gain: 0.9)
        for quiet in [0.06, 0.03, 0.015] as [Float] {
            let video = Array(Self.speech("video", rms: quiet).prefix(Self.count)), alone = Self.level(video[...])
            let heard = OthersSound.level(in: zip(mine, video).map { $0 + $1 }, own: own)
            XCTAssertEqual(heard, alone, accuracy: alone * 0.2, "a video at \(quiet)")
        }
    }

    func testWithoutBensonItIsAllTheOthers() {
        let video = Array(Self.speech("video", rms: 0.05).prefix(Self.count)), alone = Self.level(video[...])
        XCTAssertEqual(OthersSound.level(in: video, own: [Float](repeating: 0, count: Self.count + 2 * OthersSound.reach)), alone, accuracy: 1e-4)
        XCTAssertGreaterThan(OthersSound.level(in: video, own: Self.ownVoice()), alone * 0.8, "Benson's voice is not in it")
        XCTAssertEqual(OthersSound.level(in: [Float](repeating: 0, count: Self.count), own: Self.ownVoice()), 0)
    }

    /// While nobody can say what else plays, it stays as it was.
    func testWhatNobodyCanSayChangesNothing() {
        var silent = AudioOutputProbe.Loudness()
        XCTAssertFalse(silent.look(loud: false, now: 100))
        for i in 1...50 { XCTAssertFalse(silent.look(loud: nil, now: 100 + Double(i) / 5), "a silent page stays silent") }
        XCTAssertTrue(silent.look(loud: true, now: 111))

        var film = AudioOutputProbe.Loudness()
        XCTAssertTrue(film.look(loud: true, now: 100))
        for i in 1...50 { XCTAssertTrue(film.look(loud: nil, now: 100 + Double(i) / 5), "a film goes on") }
        XCTAssertTrue(film.look(loud: false, now: 110.4))
        XCTAssertFalse(film.look(loud: false, now: 112), "and ends")
    }

    func testBensonSaysWhenItMakesASound() {
        var own = OthersSound.Own()
        XCTAssertFalse(own.hasSpoken(since: 0))
        XCTAssertFalse(own.isUnknown(at: 0))
        own.speaks(true, hasSamples: true, now: 100)
        XCTAssertTrue(own.hasSpoken(since: 105))
        XCTAssertFalse(own.isUnknown(at: 105), "it knows its own voice")
        own.speaks(false, hasSamples: true, now: 110)
        XCTAssertTrue(own.hasSpoken(since: 109.8), "the last of it")
        XCTAssertFalse(own.hasSpoken(since: 110.2))

        // The Mac's own voice, straight to the speakers, and a chime.
        own.speaks(true, hasSamples: false, now: 120)
        XCTAssertTrue(own.isUnknown(at: 130))
        own.speaks(false, hasSamples: false, now: 130)
        XCTAssertTrue(own.isUnknown(at: 130.2))
        XCTAssertFalse(own.isUnknown(at: 131))
        own.chimes(until: 140)
        XCTAssertTrue(own.isUnknown(at: 140.1))
        XCTAssertFalse(own.isUnknown(at: 141))
    }

    /// "Pause the video and tell me who that is": once it is paused, Benson can be talked over without its name.
    func testWhatHasStoppedSinceTheCommandNeedsNoName() {
        let film = [PlaybackInterval(start: 90, end: 107)]
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: 105, now: 112, playback: film), .held, "the command was said over it")
        XCTAssertFalse(OpenMicMediaPolicy.playsNow(film, now: 112))
        XCTAssertTrue(OpenMicMediaPolicy.playsNow(film, now: 107.1), "its last word may still be in the room")
        XCTAssertTrue(OpenMicMediaPolicy.playsNow([PlaybackInterval(start: 90)], now: 112))
        XCTAssertFalse(OpenMicMediaPolicy.playsNow([], now: 112))
    }

    /// The same with everything between the voice and the look at it: its samples come in blocks of a tenth of a second,
    /// after they were played, and the tap hears them a little earlier or later.
    func testAWholeReplyIsNoVideo() {
        let voice = Self.speech("benson", rms: 0.08) + Self.speech("benson", rms: 0.03) + Self.speech("benson again", rms: 0.08)
        let video = Self.speech("video", rms: 0.03), begins = 16_000
        func look(at now: Int, tapIsLate late: Int, withVideo: Bool) -> Float {
            // What has been played by now, and what Benson has been told of it.
            func played(_ i: Int) -> Float { voice.indices.contains(i - begins) ? voice[i - begins] : 0 }
            let known = (now / 1_600) * 1_600
            let count = 4_000, back = 3_200
            let mix = (now - count - back..<now - back).map { i in 0.9 * played(i - late) + (withVideo ? video[i % video.count] : 0) }
            let own = (now - count - back - OthersSound.reach..<now - back + OthersSound.reach).map { $0 < known ? played($0) : 0 }
            return OthersSound.level(in: mix, own: own)
        }
        for late in [-320, 0, 640] {
            for now in stride(from: 8_000, to: begins + voice.count + 12_000, by: 3_200 + 77) {
                XCTAssertLessThan(look(at: now, tapIsLate: late, withVideo: false), 0.002, "\(Double(now - begins) / 16_000) s, \(late) late")
            }
        }
        let heard = stride(from: begins, to: begins + voice.count, by: 3_277).map { look(at: $0, tapIsLate: 160, withVideo: true) }
        XCTAssertGreaterThan(heard.filter { $0 >= 0.002 }.count, heard.count * 8 / 10, "a video under all of it")
    }
}
