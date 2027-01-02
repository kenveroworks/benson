import XCTest

@testable import JarvisCore

/// "Next tab" on its own, when the voice pack has just heard nothing in it.
@MainActor
final class ShortSayingTests: XCTestCase {
    /// A second of a quiet room, something loud, and the moment after it.
    private func window(loud seconds: Double) -> [Int16] {
        func tone(_ seconds: Double, _ height: Double) -> [Int16] { (0..<Int(seconds * 16_000)).map { Int16(height * sin(Double($0) * 0.3)) } }
        return tone(1, 4) + tone(seconds, 600) + tone(0.15, 4)
    }

    private func heard(_ text: String) -> LocalTranscription {
        LocalTranscription(text: text, words: [], minTokenConfidence: 0.9, latencyMs: 50, engine: "Test")
    }

    private func silence(_ window: [Int16]) -> LocalCommandPass {
        LocalCommandPass(status: .silence, text: "", minConfidence: nil, latencyMs: 60, engine: "Test", audio: window, wakeCutSamples: nil, windowSamples: window.count)
    }

    /// What comes of it when the voice pack answers like this, and what it was given.
    private func tryAgain(_ window: [Int16], live: [String], _ answers: [String], after pass: LocalCommandPass? = nil,
                          viaWakeWord: Bool = false) async -> (pass: LocalCommandPass, clips: [[Int16]]) {
        var clips: [[Int16]] = []
        let pass = await CommandTranscriber.onceMore(pass ?? silence(window), window: window, live: live, wakeWord: "benson", viaWakeWord: viaWakeWord) { clip in
            clips.append(clip)
            return clips.count <= answers.count ? self.heard(answers[clips.count - 1]) : nil
        }
        return (pass, clips)
    }

    func testWordsThatWereOnTheBarCountWhenTheyAreHeardAgain() async throws {
        let (pass, clips) = await tryAgain(window(loud: 0.6), live: ["Next tab", "necks tab"], ["Next tab."])
        XCTAssertEqual(pass.status, .text)
        XCTAssertEqual(pass.text, "Next tab.")
        XCTAssertEqual(pass.latencyMs, 110)
        XCTAssertEqual(pass.engine, "Test, second try")
        XCTAssertEqual(clips.count, 1)
        let clip = try XCTUnwrap(clips.first)
        XCTAssertTrue(clip.prefix(8_000).allSatisfy { $0 == 0 } && clip.suffix(8_000).allSatisfy { $0 == 0 })
        XCTAssertLessThan(clip.count, 8_000 * 2 + 17_000, "with only a little of the room")
        XCTAssertGreaterThan(try XCTUnwrap(clip.max()), 2_000, "and louder")
    }

    func testWhatBothEnginesHeardLiveNeedsNoSecondTry() async {
        let (pass, clips) = await tryAgain(window(loud: 0.6), live: ["Next tab", "next tab."], ["Text up."])
        XCTAssertEqual(pass.text, "Next tab")
        XCTAssertEqual(pass.status, .text)
        XCTAssertEqual(pass.engine, "Test, as heard live")
        XCTAssertTrue(clips.isEmpty)
        let (one, heardOnce) = await tryAgain(window(loud: 0.6), live: ["", "next tab"], ["Text up.", "Ducks."])
        XCTAssertEqual(one.status, .silence, "one engine alone can be wrong")
        XCTAssertEqual(heardOnce.count, 2)
    }

    func testTheSecondWayIsAllOfItBehindSilence() async throws {
        let window = window(loud: 0.4)
        let (pass, clips) = await tryAgain(window, live: ["", "Mute"], ["Meet.", "Mute."])
        XCTAssertEqual(pass.text, "Mute.")
        XCTAssertEqual(pass.latencyMs, 160)
        XCTAssertEqual(clips.count, 2)
        XCTAssertEqual(clips.last?.dropFirst(8_000).elementsEqual(window), true)
    }

    /// "Benson, so" with only the name to be made out: Benson was called and listens on, until there are words behind the name.
    func testACallIsStillACallUntilThereAreWordsBehindIt() async {
        var call = silence(window(loud: 0.4))
        call.isNameAlone = true
        for answers in [["Oops.", "Uh."], ["", ""]] {
            let still = await tryAgain(window(loud: 0.4), live: ["So"], answers, after: call, viaWakeWord: true).pass
            XCTAssertTrue(still.isNameAlone)
        }
        let more = await tryAgain(window(loud: 0.4), live: ["So"], ["So."], after: call, viaWakeWord: true).pass
        XCTAssertFalse(more.isNameAlone)
        let hesitating = await tryAgain(window(loud: 0.4), live: ["Um"], ["Um."], after: call, viaWakeWord: true).pass
        XCTAssertTrue(hesitating.isNameAlone)
        XCTAssertTrue(["", " ", "Um,", "uh, hmm"].allSatisfy(CommandTranscriber.isOnlyHesitation))
        XCTAssertFalse(["So", "Um, yes", "Okay."].contains(where: CommandTranscriber.isOnlyHesitation))
    }

    func testSomethingElseIsStillNothing() async {
        let (other, clips) = await tryAgain(window(loud: 0.4), live: ["Yes"], ["Oops.", "Uh."])
        XCTAssertEqual(other, silence(window(loud: 0.4)))
        XCTAssertEqual(clips.count, 2)
        let (nothing, _) = await tryAgain(window(loud: 0.4), live: ["Yes"], ["", ""])
        XCTAssertEqual(nothing.status, .silence)
    }

    func testWhereNothingWasHeardLiveNobodyListensAgain() async {
        for live in [[], ["", " "], ["...", "Benson."]] {
            let (pass, clips) = await tryAgain(window(loud: 0.4), live: live, ["Yes.", "Yes."], viaWakeWord: true)
            XCTAssertEqual(pass.status, .silence, "\(live)")
            XCTAssertTrue(clips.isEmpty, "\(live)")
        }
        let (empty, clips) = await tryAgain([Int16](repeating: 0, count: 20_000), live: ["Yes"], ["Yes."])
        XCTAssertEqual(empty.status, .silence)
        XCTAssertTrue(clips.isEmpty)
    }

    func testAPassWithWordsStaysAsItIs() async {
        var pass = silence(window(loud: 0.4))
        (pass.status, pass.text) = (.text, "Open my mail.")
        let (same, clips) = await tryAgain(window(loud: 0.4), live: ["Open my nail"], ["Open my nail."], after: pass)
        XCTAssertEqual(same, pass)
        XCTAssertTrue(clips.isEmpty)
    }

    func testTheNameIsNotPartOfTheWords() async {
        let (called, _) = await tryAgain(window(loud: 0.8), live: ["Next tab"], ["Benson, next tab."], viaWakeWord: true)
        XCTAssertEqual(called.status, .text)
        XCTAssertFalse(called.text.lowercased().contains("benson"))
        XCTAssertNil(called.address)
        let (named, _) = await tryAgain(window(loud: 0.8), live: ["Next tab"], ["Benson, next tab."])
        XCTAssertNotNil(named.address, "said to Benson by name, with the microphone open")
    }
}
