import Foundation
import XCTest
@testable import JarvisCore

/// Little animations: what their formulas come to, and what is drawn at a moment. Windows and Linux test the same (InkMotionTests.cs).
final class InkMotionTests: XCTestCase {
    private static let pendulum = """
    {"title": "Pendulum", "width": 420, "height": "340", "seconds": 6, "values": {"by": "30+220*cos(a)", "a": "0.6*cos(2*pi*t/3)", "bx": "210+220*sin(a)"}, "parts": [
    {"kind": "box", "x": "100", "y": "200", "width": "200", "height": "60", "fill": true, "color": "orange"},
    {"kind": "line", "x": "210", "y": 30, "end_x": "bx", "end_y": "by"},
    {"kind": "oval", "x": "bx", "y": "by", "width": "44", "color": "steelblue", "fill": true, "show": "t < 5"},
    {"kind": "circle", "x": "60+40*i", "y": "300", "width": "30", "times": 3},
    {"kind": "curve", "x": "400*u", "y": "150+20*sin(2*pi*u+t)"},
    {"kind": "label", "x": "200", "y": "230", "label": "at {t} s of {{2*3}}"},
    {"kind": "label", "x": "2", "y": "2", "label": "in the corner", "color": "white"},
    {"kind": "star", "x": "1", "y": "1"},
    {"kind": "line", "x": "system(1)", "y": "1"}]}
    """

    private func size(_ text: String, _ size: CGFloat) -> CGSize { CGSize(width: CGFloat(text.count) * size * 0.5, height: size * 1.3) }

    private func marks(_ parts: String, values: String = "{}", at time: Double = 0, onDark: Bool = false) throws -> [InkMotion.Mark] {
        try XCTUnwrap(InkMotion(answer: "{\"width\": 400, \"height\": 300, \"values\": \(values), \"parts\": [\(parts)]}"))
            .marks(at: time, id: UUID(), onDark: onDark, lineSize: size)
    }

    func testWhatWouldTakeTooLongIsNotDrawn() throws {
        XCTAssertEqual(try marks(#"{"kind": "circle", "x": "10*i", "y": "10", "width": "30", "times": 1e30}"#).count, InkMotion.mostTimes)
        // Numbers in words may be large, places may not.
        XCTAssertEqual(try marks(#"{"kind": "label", "x": "200", "y": "20", "label": "{300000} km/s"}, {"kind": "line", "x": "0", "y": "0", "end_x": "90000", "end_y": "9e4"}"#).count, 1)
        XCTAssertTrue(try XCTUnwrap(InkMotion(answer: Self.pendulum)).isQuick(.milliseconds(200)))
        let long = "sin(u)" + String(repeating: "+sin(u*t)", count: 40), one = #"{"kind": "curve", "x": "\#(long)", "y": "\#(long)", "times": 40}"#
        let slow = try XCTUnwrap(InkMotion(answer: "{\"parts\": [\(Array(repeating: one, count: 6).joined(separator: ", "))]}"))
        XCTAssertFalse(slow.isQuick())
    }

    func testFormulas() throws {
        let right: [(String, Double)] = [
         ("2+3*4", 14.0),
         ("-2^2", -4.0),
         ("2^-1", 0.5),
         ("2^3^2", 512.0),
         ("(1+2)(3+4)", 21.0),
         ("2pi", 6.283185307179586),
         ("3(t+1)", 9.0),
         ("7 % 3", 1.0),
         ("mod(-1, 4)", 3.0),
         ("t<3 and t>1", 1.0),
         ("t<3 or u>9", 1.0),
         ("!0 + !5", 1.0),
         ("t > 1 ? 10 : 20", 10.0),
         ("if(t>=2, 5, 6)", 5.0),
         ("ease(0, 4)", 0.5),
         ("ease(3, 5)", 0.0),
         ("ease(0, 1)", 1.0),
         ("ease(2, 2)", 1.0),
         ("ease(0, 10, 5)", 0.5),
         ("pick(1, 7, 8, 9)", 8.0),
         ("pick(9, 7, 8, 9)", 9.0),
         ("pick(-3, 7, 8, 9)", 7.0),
         ("clamp(12, 0, 10)", 10.0),
         ("min(4, 2, 3)", 2.0),
         ("max(4, 2, 30)", 30.0),
         ("atan2(1, 1)", 0.7853981633974483),
         ("pow(2, 10)", 1024.0),
         ("2**5", 32.0),
         ("Math.sin(pi/2)", 1.0),
         ("floor(2.7) + ceil(2.1) + round(2.5)", 8.0),
         ("sqrt(16) - abs(-3)", 1.0),
         ("210+220*sin(0.6*cos(2*pi*t/3))", 144.98555453450524),
         ("1.5e2", 150.0),
         ("6×7", 42.0),
         ("8 − 3", 5.0),
         (".5+.25", 0.75),
         ("u*100", 25.0),
         ("i+1", 4.0),
         ("sign(-4)", -1.0),
         ("exp(0)+log(e)", 2.0),
         ("1 - t/4 >= 0.5", 1.0),
         ("if(t<1, 1, if(t<3, 2, 3))", 2.0),
         ("0.1^2", 0.010000000000000002),
         ("5 % -3", -1.0),
         ("- -3", 3.0),
         ("2*-3", -6.0)]
        for (formula, number) in right {
            // The time, the way along a curve, and which one of several.
            XCTAssertEqual(try XCTUnwrap(InkFormula.read(formula), formula)([2, 0.25, 3]), number, accuracy: 1e-9, formula)
        }
        for formula in ["", "2+", "(1", "foo(2)", "sin()", "1 2 +", "x y", "a b", "pick(1)", "\"a\"", "t;u", "system", "min()", "if(1,2)", "ease(1)"] { XCTAssertNil(InkFormula.read(formula), formula) }
        // Deep or endless ones are not read at all.
        XCTAssertNil(InkFormula.read(String(repeating: "(", count: 200) + "1" + String(repeating: ")", count: 200)))
        XCTAssertNil(InkFormula.read(String(repeating: "1+", count: 400) + "1"))
        XCTAssertTrue(try XCTUnwrap(InkFormula.read("max(1, sqrt(-1))"))([0, 0, 0]).isNaN)
    }

    func testAnAnswerIsRead() throws {
        let motion = try XCTUnwrap(InkMotion(answer: "Here it is:\n```json\n\(Self.pendulum)\n```"))
        XCTAssertEqual(motion.title, "Pendulum")
        XCTAssertEqual(motion.size, CGSize(width: 420, height: 340))
        XCTAssertEqual(motion.seconds, 6)
        XCTAssertEqual(motion, InkMotion(answer: Self.pendulum))
        for nothing in ["", "no", "{}", "{\"parts\": []}", "{\"parts\": [{\"kind\": \"box\"}]}", "{\"parts\": [{\"kind\": \"box\", \"x\": \"a\", \"y\": 1}], \"values\": {\"a\": \"a+1\"}}"] {
            XCTAssertNil(InkMotion(answer: nothing), nothing)
        }
    }

    func testTheSheetThatShowsFirstCanBeDrawn() throws {
        XCTAssertTrue(try XCTUnwrap(AnimationWriter.beingMade).isQuick(.milliseconds(200)))
    }

    /// A model that thought until there was no room left writes at once the second time.
    func testTheSecondTryDoesNotThinkFirst() throws {
        func body(_ isSecondTry: Bool) throws -> [String: Any] {
            let route = SideRequest.Route(api: .chat, modelID: "deepseek/deepseek-v4.1-flash", key: "k", baseURL: "https://openrouter.ai/api/v1", routing: OpenRouterRouting(denyDataCollection: true, zeroRetention: true, fastestFirst: true))
            let request = try AnimationWriter.request("a pendulum", route: route, isSecondTry: isSecondTry).request(token: "k")
            return try XCTUnwrap(JSONSerialization.jsonObject(with: XCTUnwrap(request.httpBody)) as? [String: Any])
        }
        let first = try body(false), second = try body(true)
        XCTAssertEqual(first["reasoning_effort"] as? String, "low")
        XCTAssertNil(first["reasoning"])
        XCTAssertEqual(first["max_tokens"] as? Int, 8_000)
        XCTAssertNil(second["reasoning_effort"])
        XCTAssertEqual((second["reasoning"] as? [String: Any])?["effort"] as? String, "none")
        XCTAssertEqual(second["max_tokens"] as? Int, 16_000)
    }

    func testOneMomentOfIt() throws {
        let motion = try XCTUnwrap(InkMotion(answer: Self.pendulum)), id = UUID()
        let start = motion.marks(at: 0, id: id, onDark: false, lineSize: size)
        // The box, the line, the bob, three circles, the wave and two labels. What it can't read is left out.
        XCTAssertEqual(start.count, 9)
        XCTAssertEqual(motion.marks(at: 5.5, id: id, onDark: false, lineSize: size).count, 8)
        guard case .stroke(let line) = start[1].shape, case .area(let bob) = start[2].shape, let end = line.points.last else { return XCTFail("line and bob") }
        let x = 210 + 220 * sin(0.6), y = 30 + 220 * cos(0.6)
        XCTAssertEqual(end.x, x, accuracy: 2)
        XCTAssertEqual(end.y, y, accuracy: 2)
        XCTAssertEqual(bob.map(\.x).reduce(0, +) / CGFloat(bob.count), x, accuracy: 0.5)
        guard case .words(let words, _, _) = start[7].shape, case .words(_, let corner, _) = start[8].shape else { return XCTFail("labels") }
        XCTAssertEqual(words, "at 0 s of 6")
        // It stays on the picture, and white words on a white page are black.
        XCTAssertGreaterThan(corner.x, 60)
        XCTAssertLessThan(start[8].color.luminance, 0.2)
        // It starts again when it is through.
        guard case .area(let again) = motion.marks(at: 6, id: id, onDark: false, lineSize: size)[2].shape else { return XCTFail("bob") }
        XCTAssertEqual(again[0].x, bob[0].x, accuracy: 0.001)
    }

    func testInkCanBeSeenOnWhatItLiesOn() throws {
        let words = "{\"kind\": \"label\", \"x\": \"100\", \"y\": \"100\", \"label\": \"5\"}"
        func box(_ color: String) -> String { "{\"kind\": \"box\", \"x\": \"50\", \"y\": \"50\", \"width\": \"100\", \"height\": \"100\", \"fill\": true, \"color\": \"\(color)\"}" }
        XCTAssertLessThan(try marks(box("#ffee88") + "," + words, onDark: true).last!.color.luminance, 0.2)
        XCTAssertGreaterThan(try marks(box("#102040") + "," + words).last!.color.luminance, 0.8)
        XCTAssertLessThan(try marks(words).last!.color.luminance, 0.2)
        XCTAssertGreaterThan(try marks(words, onDark: true).last!.color.luminance, 0.8)
        // White on white gets a line around it.
        XCTAssertEqual(try marks(box("white")).count, 2)
        XCTAssertEqual(try marks(box("#2563eb")).count, 1)
    }

    func testItNeverGetsOutOfHand() throws {
        XCTAssertEqual(try marks("{\"kind\": \"circle\", \"x\": \"i\", \"y\": \"9\", \"times\": 100000}").count, InkMotion.mostTimes)
        XCTAssertEqual(try marks(Array(repeating: "{\"kind\": \"circle\", \"x\": \"i\", \"y\": \"9\", \"times\": 40}", count: 60).joined(separator: ",")).count, InkMotion.mostMarks)
        XCTAssertEqual(try marks("{\"kind\": \"circle\", \"x\": \"1/t\", \"y\": \"9\"}, {\"kind\": \"circle\", \"x\": \"10^9\", \"y\": \"9\"}").count, 0)
        // A value that uses which one it is, or the way along a curve, is worked out for each.
        let two = try marks("{\"kind\": \"circle\", \"x\": \"a\", \"y\": \"9\", \"width\": \"20\", \"fill\": true, \"times\": 2}", values: "{\"a\": \"100*i\"}")
        guard case .area(let one) = two[0].shape, case .area(let other) = two[1].shape else { return XCTFail("circles") }
        XCTAssertEqual(other[0].x - one[0].x, 100, accuracy: 0.001)
    }

    func testNumbersAndColors() {
        for (number, text) in [(0, "0"), (3, "3"), (2.5, "2.5"), (-0.004, "0"), (1.0 / 3, "0.33"), (-1.05, "-1.05"), (1234.999, "1235")] { XCTAssertEqual(InkMotion.shown(number), text) }
        XCTAssertEqual(InkMotion.color("#abc", onDark: false), InkColor(0xAABBCC))
        XCTAssertEqual(InkMotion.color("#A8C8E8", onDark: false), InkColor(0xA8C8E8))
        XCTAssertEqual(InkMotion.color("steelblue", onDark: false), InkColor.named("blue", onDark: false))
        XCTAssertNotNil(InkMotion.color("lightgray", onDark: true))
        XCTAssertNil(InkMotion.color("mystery", onDark: true))
        XCTAssertNil(InkMotion.color(nil, onDark: true))
    }

    private func animation(_ motion: InkMotion, x: Double = 640, y: Double = 400) -> HUDDrawing {
        var item = HUDDrawing(kind: .animation, x: x, y: y, width: motion.paper.width, height: motion.paper.height, label: motion.title)
        item.motion = motion
        return item
    }

    func testItLiesOnPaperOnTheScreen() throws {
        let motion = try XCTUnwrap(InkMotion(answer: Self.pendulum)), item = animation(motion)
        XCTAssertEqual(motion.paper, CGSize(width: 452, height: 416))
        XCTAssertEqual(motion.origin, CGPoint(x: 16, y: 60))
        func page(_ item: HUDDrawing, _ screen: CGSize) -> InkPage {
            InkPage.compose([item], in: CGRect(origin: .zero, size: screen), notchHeight: 0, bar: nil, drawn: [], aside: nil, textSize: size, luminance: { _ in 0.1 })
        }
        let there = page(item, CGSize(width: 1280, height: 800))
        guard there.parts.count == 1, case .motion(_, let r) = there.parts[0].ink, case .motion(_, let moved) = there.parts[0].moved(by: CGVector(dx: 10, dy: -5)).ink else { return XCTFail("one part") }
        XCTAssertEqual(r, CGRect(x: 414, y: 192, width: 452, height: 416))
        XCTAssertEqual(moved, CGRect(x: 424, y: 187, width: 452, height: 416))
        XCTAssertTrue(there.parts[0].onDark)
        // Taken anywhere, and all of it moves.
        XCTAssertEqual(InkGrab.item(at: CGPoint(x: 420, y: 200), on: there, textSize: size), item.id)
        XCTAssertNil(InkGrab.item(at: CGPoint(x: 400, y: 200), on: there, textSize: size))
        // On a small screen it is smaller, in the same shape, and it never hangs over the edge.
        guard case .motion(_, let small) = page(animation(motion, x: 0, y: 0), CGSize(width: 400, height: 300)).parts[0].ink else { return XCTFail("one part") }
        XCTAssertEqual(small.width / small.height, 452.0 / 416, accuracy: 0.001)
        XCTAssertTrue(CGRect(x: 0, y: 0, width: 400, height: 300).contains(small))
        XCTAssertEqual(item.moved(by: CGVector(dx: 5, dy: 5)).motion, motion)
    }

    func testItCountsAsAPicture() throws {
        let motion = try XCTUnwrap(InkMotion(answer: Self.pendulum)), item = animation(motion)
        XCTAssertTrue(DrawingsOnScreen.isPicture([item]))
        XCTAssertEqual(DrawingsOnScreen.passing([item]), [])
        // Marks beside it leave it there, another picture over it takes its place.
        var mark = HUDDrawing(kind: .circle, x: 100, y: 100)
        mark.isOnTarget = true
        XCTAssertEqual(DrawingsOnScreen.kept([item], adding: [mark], sameTask: false), [item])
        let other = animation(try XCTUnwrap(InkMotion(answer: Self.pendulum.replacingOccurrences(of: "Pendulum", with: "Clock"))), x: 660)
        XCTAssertEqual(DrawingsOnScreen.kept([item], adding: [other], sameTask: true), [])
    }
}
