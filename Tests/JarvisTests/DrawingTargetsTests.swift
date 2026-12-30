import CoreGraphics
import Foundation
import XCTest
@testable import JarvisCore

/// The same examples as in `DrawingTargetsTests.cs`.
final class DrawingTargetsTests: XCTestCase {
    private let screen = CGRect(x: 0, y: 0, width: 1000, height: 600)
    private let controls = [
        AXNodeSnapshot(id: 5, role: "AXButton", title: "Save as…", value: nil, x: 700, y: 100, w: 80, h: 30),
        AXNodeSnapshot(id: 7, role: "AXButton", title: "√", value: nil, x: 100, y: 500, w: 40, h: 30),
        AXNodeSnapshot(id: 8, role: "AXTextArea", title: "Notes", value: nil, x: 20, y: 40, w: 960, h: 540)
    ]
    private let read = ["submit order": CGRect(x: 400, y: 300, width: 120, height: 24)]

    private func place(_ asked: PlanAnnotation...) -> PlacedDrawings {
        DrawingTargets(
            screen: screen,
            controls: controls,
            control: { number in self.controls.first { $0.id == number } },
            cell: { ["C2": CGRect(x: 230, y: 60, width: 70, height: 20), "C2:C4": CGRect(x: 230, y: 60, width: 70, height: 60)][$0] },
            read: { words, near in
                self.read[words.lowercased()].flatMap { found in
                    near.map { hypot(found.midX - $0.x, found.midY - $0.y) <= DrawingTargets.reach } ?? true ? found : nil
                }
            },
            line: { spot in self.read.values.first { $0.contains(spot) } },
            draw: { spec in
                guard let x = spec.x, let y = spec.y else { return nil }
                let kind = HUDDrawing.Kind(rawValue: spec.kind) ?? .circle
                if kind == .circle, let right = spec.end_x, let bottom = spec.end_y {
                    return HUDDrawing(kind: kind, x: (x + right) / 2, y: (y + bottom) / 2, width: right - x, height: bottom - y, label: spec.label)
                }
                return HUDDrawing(kind: kind, x: x, y: y, endX: spec.end_x, endY: spec.end_y, width: spec.width ?? 48, height: spec.height ?? 48, label: spec.label, colorHex: spec.color)
            },
            settle: { $1 }
        ).place(asked)
    }

    private func isAt(_ item: HUDDrawing?, _ x: Double, _ y: Double, _ width: Double, _ height: Double, line: UInt = #line) {
        guard let item else { return XCTFail("nothing drawn", line: line) }
        XCTAssertEqual([item.x, item.y, item.width, item.height].map { ($0 * 10).rounded() / 10 }, [x, y, width, height], line: line)
    }

    private func goes(_ item: HUDDrawing?, _ x: Double, _ y: Double, _ endX: Double, _ endY: Double, line: UInt = #line) {
        guard let item else { return XCTFail("nothing drawn", line: line) }
        XCTAssertEqual([item.x, item.y, item.endX ?? -1, item.endY ?? -1].map { ($0 * 10).rounded() / 10 }, [x, y, endX, endY], line: line)
    }

    func testANumberOrANameIsPlaceEnough() {
        isAt(place(PlanAnnotation(kind: "box", ax_id: 5)).drawings.first, 692, 95, 96, 40)
        isAt(place(PlanAnnotation(kind: "box", target_text: "Save as")).drawings.first, 692, 95, 96, 40)
        isAt(place(PlanAnnotation(kind: "circle", target_text: "√")).drawings.first, 120, 515, 40, 30)
        isAt(place(PlanAnnotation(kind: "box", target_text: "Submit order")).drawings.first, 392, 295, 136, 34)
        isAt(place(PlanAnnotation(kind: "box", ax_id: 99, target_text: "Submit order")).drawings.first, 392, 295, 136, 34)
        XCTAssertEqual(place(PlanAnnotation(kind: "underline", target_text: "Submit order")).drawings.map(\.isOnTarget), [true])
    }

    /// In the corner of the screen it would mark something else.
    func testWhatIsNotOnTheScreenIsNotMarked() {
        let placed = place(PlanAnnotation(kind: "point", target_text: "Print"), PlanAnnotation(kind: "box", ax_id: 99), PlanAnnotation(kind: "box", ax_id: 5))
        XCTAssertEqual(placed.missing, ["Print", "control 99"])
        XCTAssertEqual([placed.shapes, placed.drawings.count], [1, 1])
        XCTAssertEqual(place(PlanAnnotation(kind: "arrow", target_text: "Submit order", end_target_text: "Print")).missing, ["Submit order"])
        XCTAssertTrue(DrawingTargets.notFound(["Print", "Print", "Send"]).hasPrefix("'Print', 'Send' not found on the screen"))
    }

    /// A box, and an arrow that comes to it from the side of the middle, where there is room.
    func testAPointIsABoxAndAnArrowToIt() throws {
        let drawn = place(PlanAnnotation(kind: "point", label: "Keeps a copy", color: "red", ax_id: 5)).drawings
        XCTAssertEqual(drawn.map(\.kind), [.box, .arrow])
        XCTAssertEqual(drawn.map(\.label), [nil, "Keeps a copy"])
        XCTAssertEqual(drawn.map(\.colorHex), ["red", "red"])
        XCTAssertEqual(drawn.map(\.isOnTarget), [true, true])
        isAt(drawn[0], 692, 95, 96, 40)
        let from = CGPoint(x: drawn[1].x, y: drawn[1].y), to = try CGPoint(x: XCTUnwrap(drawn[1].endX), y: XCTUnwrap(drawn[1].endY)), box = CGRect(x: 692, y: 95, width: 96, height: 40)
        XCTAssertEqual(hypot(from.x - to.x, from.y - to.y), 90, accuracy: 0.1)
        XCTAssertLessThan(hypot(from.x - screen.midX, from.y - screen.midY), hypot(to.x - screen.midX, to.y - screen.midY))
        XCTAssertFalse(box.contains(to))
        XCTAssertTrue(box.insetBy(dx: -12, dy: -12).contains(to))
        XCTAssertFalse(InkPage.isDiagram(drawn))
    }

    func testAPointAtAPlaceHasThatPlaceInTheMiddle() {
        let drawn = place(PlanAnnotation(kind: "point", x: 300, y: 200)).drawings
        isAt(drawn.first, 276, 176, 48, 48)
        XCTAssertEqual(drawn.map(\.kind), [.box, .arrow])
        isAt(place(PlanAnnotation(kind: "point", x: 300, y: 200, end_x: 400, end_y: 260)).drawings.first, 300, 200, 100, 60)
    }

    /// The control or the words that are there, and not the page around them.
    func testAPointAtAPlaceGoesAroundWhatIsThere() {
        isAt(place(PlanAnnotation(kind: "point", x: 750, y: 112)).drawings.first, 692, 95, 96, 40)
        isAt(place(PlanAnnotation(kind: "point", x: 410, y: 316)).drawings.first, 392, 295, 136, 34)
        isAt(place(PlanAnnotation(kind: "point", x: 750, y: 112, width: 20, height: 20)).drawings.first, 740, 102, 20, 20)
    }

    /// The cells of a sheet have no number in the list. They go by their address, like for `press`.
    func testACellGoesByItsAddress() {
        isAt(place(PlanAnnotation(kind: "point", target_text: "C2")).drawings.first, 222, 55, 86, 30)
        isAt(place(PlanAnnotation(kind: "box", target_text: "C2:C4")).drawings.first, 222, 55, 86, 70)
        isAt(place(PlanAnnotation(kind: "box", x: 400, y: 400, target_text: " C2 ")).drawings.first, 222, 55, 86, 30)
        XCTAssertEqual(place(PlanAnnotation(kind: "point", target_text: "D9")).missing, ["D9"])
    }

    func testWhatFillsTheScreenGetsNoArrow() {
        let drawn = place(PlanAnnotation(kind: "point", label: "Write here", ax_id: 8)).drawings
        XCTAssertEqual(drawn.map(\.kind), [.box])
        XCTAssertEqual(drawn.map(\.label), ["Write here"])
    }

    /// The name stands there already.
    func testAPointDoesNotRepeatTheNameOfWhatItMarks() {
        XCTAssertEqual(place(PlanAnnotation(kind: "point", label: "Save as", ax_id: 5)).drawings.compactMap(\.label), [])
        XCTAssertEqual(place(PlanAnnotation(kind: "point", label: "submit order", target_text: "Submit order")).drawings.compactMap(\.label), [])
        XCTAssertEqual(place(PlanAnnotation(kind: "box", label: "Save as", ax_id: 5)).drawings.map(\.label), ["Save as"], "asked for as it is")
    }

    func testWordsAboutSomethingStandBesideIt() {
        let alone = place(PlanAnnotation(kind: "label", label: "This one", ax_id: 5)).drawings
        XCTAssertEqual(alone.map(\.kind), [.arrow])
        XCTAssertEqual(alone.map(\.label), ["This one"])
        XCTAssertNotNil(alone.first?.endX)
        let both = place(PlanAnnotation(kind: "circle", ax_id: 5), PlanAnnotation(kind: "label", label: "This one", ax_id: 5))
        XCTAssertEqual(both.drawings.map(\.kind), [.circle])
        XCTAssertEqual(both.drawings.map(\.label), ["This one"])
        XCTAssertEqual(both.shapes, 2, "the model hears that both are there")
    }

    func testAnArrowNeedsNoMoreThanWhatItPointsAt() throws {
        let arrow = try XCTUnwrap(place(PlanAnnotation(kind: "arrow", ax_id: 5)).drawings.first)
        XCTAssertTrue(CGRect(x: 688, y: 88, width: 104, height: 54).contains(CGPoint(x: arrow.endX ?? 0, y: arrow.endY ?? 0)))
        goes(place(PlanAnnotation(kind: "arrow", x: 500, y: 400, ax_id: 5)).drawings.first, 500, 400, 696, 134)
        goes(place(PlanAnnotation(kind: "arrow", target_text: "Submit order", end_target_text: "Save as")).drawings.first, 524, 296, 696, 134)
    }

    /// The boxes of a diagram stay where they are, also when their words can be read elsewhere.
    func testADiagramStaysWhereItIsPut() {
        let placed = place(
            PlanAnnotation(kind: "box", x: 350, y: 250, width: 120, height: 60), PlanAnnotation(kind: "label", x: 410, y: 280, label: "Submit order"),
            PlanAnnotation(kind: "box", x: 600, y: 250, width: 120, height: 60), PlanAnnotation(kind: "label", x: 660, y: 280, label: "Done")
        )
        isAt(placed.drawings.first, 350, 250, 120, 60)
        XCTAssertEqual(placed.drawings.map(\.isOnTarget), [false, false, false, false])
        isAt(place(PlanAnnotation(kind: "box", x: 380, y: 280, label: "Submit order")).drawings.first, 392, 295, 136, 34)
    }
}
