import XCTest
@testable import JarvisCore

/// Before "Done", the steps are held against the request, in words only. Runs the examples that the Windows and Linux tests
/// run too: `Tests/Shared/part-check.json`.
final class PartCheckTests: XCTestCase {
    private struct Shared: Decodable {
        struct Named: Decodable { let request: String, button: String, `is`: Bool }
        struct Step: Decodable { let step: ActionStep, words: String }
        let instructions: String, again: String, question: String, againQuestion: String, note: String
        let named: [Named], steps: [Step]
    }

    private func shared() throws -> Shared {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared/part-check.json")
        return try JSONDecoder().decode(Shared.self, from: Data(contentsOf: file))
    }

    private func item(_ title: String, role: String = "AXButton", enabled: Bool = true, isControl: Bool = true) -> ScreenDigest.Item {
        ScreenDigest.Item(role: role, title: title, isEnabled: enabled, x: 100, y: 100, w: 80, h: 24, isControl: isControl)
    }

    private func screen(_ names: [String]) -> ScreenDigest {
        let nodes = names.enumerated().map { AXNodeSnapshot(id: $0.offset + 1, role: "AXButton", title: $0.element, value: nil, x: 100, y: 100 + $0.offset * 40, w: 80, h: 24, isEnabled: true) }
        return ScreenDigest(DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: 7, windowTitle: "Window", windowFrame: .zero, screenSize: .zero, elements: nodes, secureFieldRects: [], elapsedMs: 1, staticAnchors: [], popups: []
        ))
    }

    func testWindowsAndLinuxAskTheSame() throws {
        let shared = try shared()
        XCTAssertEqual(PartCheck.instructions, shared.instructions)
        XCTAssertEqual(PartCheck.againInstructions, shared.again)
        XCTAssertEqual(PartCheck.question, shared.question)
        XCTAssertEqual(PartCheck.againQuestion, shared.againQuestion)
        XCTAssertEqual(PartCheck.note, shared.note)
        for one in shared.steps { XCTAssertEqual(PartCheck.inWords(one.step), one.words) }
    }

    func testAButtonIsNamedWhenAllItsWordsWereSaid() throws {
        for one in try shared().named {
            XCTAssertEqual(PartCheck.isNamed(one.request, [item(one.button)]), one.is, "\(one.button): \(one.request)")
            XCTAssertEqual(PartCheck.isNamed(one.request, [item(one.button, role: "AXLink")]), one.is, "\(one.button): \(one.request)")
            XCTAssertFalse(PartCheck.isNamed(one.request, [item(one.button, role: "AXStaticText", isControl: false)]), "nobody can press that")
        }
    }

    func testAWholeNewPageIsNoSingleButton() {
        XCTAssertFalse(PartCheck.isNamed("open the news and continue", [item("Continue")] + (1...8).map { item("Story \($0)", role: "AXLink") }))
    }

    func testOnlyAClearMissingIsOne() {
        for (answer, isMissing) in [("missing", true), (" Missing.\n", true), ("complete", false), ("Nothing is missing, it is complete", false), ("", false)] {
            XCTAssertEqual(PartCheck.isMissing(answer), isMissing, answer)
        }
    }

    func testInBetweenJevSaysNothing() {
        for (likelihood, isMissing) in [(0.0, false), (0.29, false), (0.3, nil), (0.89, nil), (0.9, true), (1.0, true), (nil, nil)] as [(Double?, Bool?)] {
            XCTAssertEqual(PartCheck.isMissing(likelihood), isMissing, "\(String(describing: likelihood))")
        }
    }

    func testTheFirstClearAnswerCounts() async {
        func after(_ ms: UInt64, _ answer: Bool?) -> Task<Bool?, Never> {
            Task {
                try? await Task.sleep(nanoseconds: ms * 1_000_000)
                return answer
            }
        }
        let late = await PartCheck.firstClear([after(0, nil), after(60, true)])
        XCTAssertEqual(late, true, "no answer is none")
        let slow = after(20_000, true), early = await PartCheck.firstClear([slow, after(0, false)])
        XCTAssertEqual(early, false)
        slow.cancel()
        let none = await PartCheck.firstClear([after(0, nil), after(20, nil)])
        XCTAssertNil(none)
    }

    func testOnlyAPlaceThatStoresNothingMayJudge() throws {
        let body = JevClient.partBody(PartCheck.question, about: "THE REQUEST: x")
        XCTAssertEqual(body["model"] as? String, JevClient.openRouterModelID)
        XCTAssertEqual(body["state"] as? String, "THE REQUEST: x")
        let provider = try XCTUnwrap(body["provider"] as? [String: Any])
        XCTAssertEqual(provider["data_collection"] as? String, "deny")
        XCTAssertEqual(provider["zdr"] as? Bool, true)
        let asked = try XCTUnwrap(body["questions"] as? [String: [String: String]])
        XCTAssertEqual(asked, ["part_missing": ["type": "noul", "instructions": PartCheck.question]])
    }

    func testANumberIsToldWithItsNameAndWhatIsSaidToo() {
        XCTAssertEqual(
            PartCheck.words(
                request: "only direct ones", before: [StepOutcome(step: ActionStep(op: "press", target: "Flights"), ok: true, detail: "Pressed  Link\n\"Flights\"")],
                last: [ActionStep(op: "click", id: 7)], name: { $0 == 7 ? "Direct only" : nil }, says: "Only direct flights now."
            ),
            "THE REQUEST: only direct ones\n\nTHE STEPS:\n1. press Flights -> OK: Pressed Link \"Flights\"\n2. click #7 'Direct only' -> OK\n\nWITH THE LAST STEPS IT TELLS THE USER (telling counts as done, claims about steps do not): Only direct flights now."
        )
    }

    func testTheSecondQuestionTellsWhatHasCome() {
        let steps = [StepOutcome(step: ActionStep(op: "press", target: "Red"), ok: true, detail: "Pressed Button \"Red\"")]
        XCTAssertEqual(
            PartCheck.wordsAfter(request: "red, then continue", steps: steps, news: [item("Continue"), item("Continue"), item("Help", role: "AXLink")]),
            "THE REQUEST: red, then continue\n\nTHE STEPS:\n1. press Red -> OK: Pressed Button \"Red\"\n\nNEW ON SCREEN SINCE THE LAST STEPS: button 'Continue', link 'Help'"
        )
        XCTAssertTrue(PartCheck.wordsAfter(request: "red", steps: steps, news: []).hasSuffix("NEW ON SCREEN SINCE THE LAST STEPS: no new controls"))
    }

    func testWhatWasPressedOnceIsNoNews() {
        var gate = DoneGate()
        gate.pressed([AXNodeSnapshot(id: 1, role: "AXButton", title: "Continue", value: nil, x: 0, y: 0, w: 80, h: 24)])
        gate.pressed([])
        XCTAssertEqual(gate.brought(seen: screen(["Red"]), now: screen(["Red", "Continue", "Show details"])).map(\.title), ["Show details"])
        XCTAssertEqual(gate.brought(seen: nil, now: screen(["Red"])), [])
    }

    func testOnlyTheModelThatAnswersAtOnceIsAsked() {
        XCTAssertTrue(PartCheck.isFor(OpenRouterCatalog.deepSeekFlashDecModel))
        XCTAssertFalse(PartCheck.isFor(OpenRouterCatalog.haikuModel))
        XCTAssertFalse(PartCheck.isFor("openai/gpt-6.1-terra"))
        XCTAssertFalse(PartCheck.isFor(""))
    }

    func testItThinksALittleWhereOtherShortQuestionsDoNot() {
        let model = OpenRouterCatalog.deepSeekFlashDecModel, routing = OpenRouterRouting.automatic(modelID: model, privacy: nil)
        let body = EarlyQuestionClient.body(instructions: PartCheck.instructions, words: "x", maxTokens: PartCheck.tokens, modelID: model, routing: routing, effort: PartCheck.effort)
        XCTAssertEqual(body["reasoning_effort"] as? String, "low")
        XCTAssertNil(body["reasoning"])
        XCTAssertNil(body["temperature"])
        let other = EarlyQuestionClient.body(instructions: "x", words: "x", maxTokens: 20, modelID: model, routing: routing)
        XCTAssertEqual((other["reasoning"] as? [String: Bool])?["enabled"], false)
        XCTAssertNil(other["reasoning_effort"])
    }
}
