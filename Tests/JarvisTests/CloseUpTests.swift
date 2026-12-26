import XCTest
@testable import JarvisCore

/// What the model wants to see larger, and points that it takes up again when the picture has another size. The same
/// examples as in `CloseUpTests.cs`.
final class CloseUpTests: XCTestCase {
    private static let screen = CGRect(x: 0, y: 0, width: 1920, height: 1080)
    private func frame(_ wide: Double = 1280, shows: CGRect = screen) -> CapturedFrame {
        CapturedFrame(jpegData: Data([1]), logicalBounds: shows, encodedSize: CGSize(width: wide, height: wide * shows.height / shows.width), dHash: 1, captureMs: 1, isWindowCrop: false, redactedCount: 0, cursorInImage: nil)
    }

    private func region(_ x: Double, _ y: Double, _ w: Double?, _ h: Double?, _ space: ModelCoordinateSpace = .pixels) -> [Int] {
        let r = CloseUp.region(frame(), x: x, y: y, width: w, height: h, space: space)
        return [r.minX, r.minY, r.width, r.height].map { Int($0.rounded()) }
    }

    /// A screen of 1920 x 1080 in a picture of 1280 x 720. The part is a tenth larger on each side.
    func testThePartIsGivenByItsCornerAndSize() {
        XCTAssertEqual(region(100, 100, 400, 200), [90, 120, 720, 360])
        XCTAssertEqual(region(1100, 600, 300, 200), [1380, 720, 540, 360], "by its corner it would reach over the edge, around its middle not")
        XCTAssertEqual(region(1000, 640, 300, 200), [1380, 720, 540, 360], "over the edge either way: the corner of the screen")
        XCTAssertEqual(region(20, 540, 1240, 30), [0, 765, 1920, 135], "a strip as wide as the screen")
        XCTAssertEqual(region(600, 300, nil, nil), [516, 234, 768, 432], "only a point")
        let part = region(320, 180, 256, 144)
        XCTAssertEqual(region(250, 250, 200, 200, .normalized1000), part)
        XCTAssertEqual(region(0.25, 0.25, 0.2, 0.2, .normalized1), part)
    }

    func testSmallPrintIsMadeLargerAndNoPictureTooLarge() {
        for (width, height, times) in [(240.0, 135.0, 3.0), (1920, 135, 1), (3840, 200, 0.5), (1000, 800, 1.5.squareRoot())] {
            XCTAssertEqual(CloseUp.scale(CGSize(width: width, height: height)), times, accuracy: 0.001)
        }
        XCTAssertEqual(CloseUp.within(CGRect(x: 2850, y: -10, width: 1900, height: 60), CGRect(x: 1920, y: 0, width: 1920, height: 1080)), CGRect(x: 1940, y: 0, width: 1900, height: 60), "on the second screen")
    }

    func testTheModelIsToldWhatTheSecondPictureIs() {
        let part = CGRect(x: 90, y: 120, width: 720, height: 360)
        let text = JarvisOrchestrator.composeTurnText(
            command: nil, preOpenedNote: nil, turn: 2, defaultBrowser: "Safari",
            desktop: DesktopContextSnapshot(appName: "Notes", bundleID: "com.apple.Notes", pid: 1, windowTitle: "", windowFrame: .zero, screenSize: Self.screen.size, elements: [], secureFieldRects: [], elapsedMs: 1),
            cdpSummary: nil, frame: frame(), cursorGlobal: .zero, previousResults: ["OK zoom: a close-up comes with the next picture"], liveSteering: [], unchangedStreak: 0,
            repetitionHint: nil, shellAllowed: false, backgroundMode: false, privacyEnabled: false, closeUp: frame(1536, shows: part)
        )
        XCTAssertTrue(text.contains("SCREENSHOT ATTACHED (FULL DISPLAY): 1280x720"), text)
        XCTAssertTrue(text.contains("SECOND PICTURE: the part of the first from (60,80) to (540,320), 3.2 times as large"), text)
    }

    func testEveryClientSendsBothPicturesAndOnlyAsLongAsTheyAreKept() throws {
        var message = ConversationMessage(role: .user, text: "look", imageBase64: "AAAA", imageWidth: 1280, imageHeight: 720, closeUpBase64: "BBBB")
        func sent(_ model: String, _ body: (LLMRequestPayload) -> [String: Any], _ messages: [ConversationMessage]) throws -> String {
            let payload = LLMRequestPayload(systemPrompt: "s", messages: messages, tier: .vision, modelID: model, apiKey: "k")
            return try XCTUnwrap(String(data: JSONSerialization.data(withJSONObject: body(payload)), encoding: .utf8))
        }
        let clients: [(String, (LLMRequestPayload) -> [String: Any])] = [
            ("claude-haiku-5-5", { AnthropicClient.shared.buildRequestBody($0) }), ("gpt-6.1-terra", { OpenAIClient.shared.buildRequestBody($0) }),
            ("qwen/qwen4-vl", { CustomOpenAIClient.shared.buildRequestBody($0) })
        ]
        for (model, body) in clients {
            let text = try sent(model, body, [message, ConversationMessage(role: .user, text: "and?")])
            let first = try XCTUnwrap(text.range(of: "AAAA"), model), second = try XCTUnwrap(text.range(of: "BBBB"), model)
            XCTAssertLessThan(first.lowerBound, second.lowerBound, model)
        }
        message.clearImage()
        XCTAssertEqual(message.picturesBase64, [])
        for (model, body) in clients { XCTAssertFalse(try sent(model, body, [message]).contains("BBBB"), model) }
    }

    /// The mouse would stop at the edge of the picture, and click what is there.
    func testAPointOutsideThePictureIsTold() {
        let shown = frame(1280)
        let size = shown.encodedSize
        XCTAssertNil(shown.outside(size.width - 1, size.height - 1, space: .pixels))
        XCTAssertNil(shown.outside(0, 0, space: .pixels))
        XCTAssertNil(shown.outside(nil, 5, space: .pixels))
        let told = shown.outside(size.width + 200, 100, space: .pixels)
        XCTAssertEqual(told, "nothing done: (\(Int(size.width) + 200),100) is outside the picture, which is \(Int(size.width)) wide and \(Int(size.height)) high")
        XCTAssertNotNil(shown.outside(100, -40, space: .pixels))
        XCTAssertNil(shown.outside(999, 999, space: .normalized1000))
        XCTAssertNotNil(shown.outside(-60, 500, space: .normalized1000))
    }

    // MARK: Points of earlier pictures

    private func picture(_ wide: Double, shows: CGRect = screen) -> GivenPoints.Picture? { GivenPoints.Picture(frame(wide, shows: shows), space: .pixels) }
    private func click(_ x: Double, _ y: Double) -> ActionStep { ActionStep(op: "click", x: x, y: y) }
    private func numbers(_ step: ActionStep) -> [Double] { [step.x, step.y, step.end_x, step.end_y, step.width, step.height].compactMap { $0 } }

    func testAPointFromAPictureOfAnotherSizeIsMeantWhereItWas() {
        var points = GivenPoints()
        let small = picture(1280), large = picture(1920)
        func meant(_ x: Double, _ y: Double, _ now: GivenPoints.Picture?) -> [Double] { numbers(points.inThisPicture(click(x, y), now, middles: [])) }
        XCTAssertEqual(meant(988, 148, large), [988, 148], "a new point")
        for _ in 0..<2 { XCTAssertEqual(meant(990, 148, small), [660, 99], "it takes it up again") }
        XCTAssertEqual(meant(660, 99, small), [660, 99], "that one is in this picture")
        XCTAssertEqual(meant(988, 148, large), [988, 148], "and this one in the large one")
        XCTAssertEqual(meant(980, 148, small), [980, 148], "another point")
        // Benson asked for a part first, and shows the whole screen now.
        let part = picture(1280, shows: CGRect(x: 640, y: 200, width: 640, height: 640))
        XCTAssertEqual(meant(200, 100, part), [200, 100])
        XCTAssertEqual(meant(200, 100, large), [740, 250])
    }

    func testAPointThatIsAControlsMiddleNowIsFromTheNewList() {
        var points = GivenPoints()
        points.add(CGPoint(x: 700, y: 300), picture(1280))
        XCTAssertEqual(numbers(points.inThisPicture(click(700, 300), picture(1920), middles: [CGPoint(x: 701.5, y: 298)])), [700, 300])
        XCTAssertNil(GivenPoints.Picture(frame(), space: .normalized1000), "shares of a picture mean the same in every size")
        XCTAssertEqual(numbers(points.inThisPicture(click(700, 300), nil, middles: [])), [700, 300])
    }

    func testBothEndsOfADragAndTheSizeOfAPartGoAlong() {
        var points = GivenPoints()
        points.add(CGPoint(x: 300, y: 150), picture(1920))
        points.add(CGPoint(x: 900, y: 600), picture(1920))
        XCTAssertEqual(numbers(points.inThisPicture(ActionStep(op: "drag", x: 300, y: 150, end_x: 900, end_y: 600), picture(1280), middles: [])), [200, 100, 600, 400])
        XCTAssertEqual(numbers(points.inThisPicture(ActionStep(op: "drag", x: 40, y: 50, end_x: 900, end_y: 600), picture(1280), middles: [])), [40, 50, 600, 400])
        var zoom = ActionStep(op: "zoom", x: 300, y: 150)
        (zoom.width, zoom.height) = (600, 90)
        XCTAssertEqual(numbers(points.inThisPicture(zoom, picture(1280), middles: [])), [200, 100, 400, 60])
    }

    func testAStepIsToldInThePixelsOfTheNewestPicture() throws {
        var ledger = TaskStateLedger(goal: "press the dot twice")
        ledger.recordExecution(actions: [click(990, 600), click(30, 30)], resultLines: ["OK click: click (990,600)", "ERR click: nothing there"], stateFingerprint: "a", turn: 1, picture: picture(1920))
        let now = try XCTUnwrap(ledger.trustedPromptBlock(picture: picture(1280)))
        XCTAssertTrue(now.contains("OK: click (660,400)") && now.contains("FAILED: click (20,20)"), now)
        XCTAssertTrue(try XCTUnwrap(ledger.trustedPromptBlock()).contains("OK: click (990,600)"))
        XCTAssertEqual(frame().told(CGPoint(x: 660, y: 468), space: .pixels), "(440,312)")
        XCTAssertEqual(frame().told(CGPoint(x: 2100, y: 468), space: .pixels), "(1400,312)", "also beside the picture, never in the pixels of the screen")
    }
}
