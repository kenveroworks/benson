import AppKit
import XCTest
@testable import JarvisCore

final class BensonFaceTests: XCTestCase {
    private struct Example: Decodable {
        let mood: String, seconds: Double, level: Double, eyes: String, lift: Double, lookX: Double, lookY: Double, open: Double
    }

    /// The same examples as on Windows and Linux: Tests/Shared/mascot-poses.json.
    func testItMovesAsOnWindowsAndLinux() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared/mascot-poses.json")
        let examples = try JSONDecoder().decode([Example].self, from: Data(contentsOf: file))
        XCTAssertGreaterThan(examples.count, 80)
        for e in examples {
            let mood = try XCTUnwrap(BensonFace.Mood.allCases.first { "\($0)" == e.mood }, e.mood)
            let pose = BensonFace.pose(mood, seconds: e.seconds, level: e.level)
            let name = "\(e.mood) after \(e.seconds) s"
            XCTAssertEqual("\(pose.eyes)", e.eyes, name)
            XCTAssertEqual(pose.lift, e.lift, accuracy: 0.0006, name)
            XCTAssertEqual(pose.lookX, e.lookX, accuracy: 0.0006, name)
            XCTAssertEqual(pose.lookY, e.lookY, accuracy: 0.0006, name)
            XCTAssertEqual(pose.open, e.open, accuracy: 0.0006, name)
        }
    }

    /// Each movement is back at its beginning when it starts again.
    func testEveryMovementGoesRound() {
        for mood in BensonFace.Mood.allCases {
            let periods = BensonFace.periods(mood)
            for period in [periods.look, periods.lids, periods.hop].compactMap({ $0 }) {
                let first = BensonFace.pose(mood, seconds: 0), last = BensonFace.pose(mood, seconds: period - 0.0001)
                if period == periods.look { XCTAssertEqual(first.lookX, last.lookX, accuracy: 0.01, "\(mood)") }
                if period == periods.lids { XCTAssertEqual(first.open, last.open, accuracy: 0.01, "\(mood)") }
                if period == periods.hop { XCTAssertEqual(first.lift, last.lift, accuracy: 0.01, "\(mood)") }
            }
            if [periods.look, periods.lids, periods.hop].allSatisfy({ $0 == nil }) {
                XCTAssertEqual(BensonFace.pose(mood, seconds: 0), BensonFace.pose(mood, seconds: 7.3), "\(mood)")
            }
        }
    }

    func testEachStateHasItsFace() {
        func mood(_ phase: JarvisPhase, recording: Bool = false, error: Bool = false, paused: Bool = false) -> BensonFace.Mood {
            let look = BensonMark.look(phase: phase, isRecording: recording, isError: error, isPaused: paused)
            return BensonFace.mood(look.palette, look.motion)
        }
        XCTAssertEqual(mood(.listening), .listening)
        XCTAssertEqual(mood(.thinking), .thinking)
        XCTAssertEqual(mood(.acting), .working)
        XCTAssertEqual(mood(.confirming), .asking)
        XCTAssertEqual(mood(.sleeping), .ready)
        XCTAssertEqual(mood(.acting, paused: true), .resting)
        XCTAssertEqual(mood(.acting, recording: true), .ready)
        XCTAssertEqual(mood(.error, error: true), .ready)
    }

    func testAtRestItShowsWhetherItHears() {
        func mood(_ openMic: Bool, _ listening: Bool, _ muted: Bool, _ smiling: Bool) -> BensonFace.Mood {
            let look = BensonMark.restingLook(isOpenMic: openMic, isListening: listening, isMuted: muted, isSmiling: smiling)
            return BensonFace.mood(look.palette, look.motion)
        }
        XCTAssertEqual(mood(false, true, false, false), .ready)
        XCTAssertEqual(mood(true, true, false, false), .listening)
        XCTAssertEqual(mood(true, true, false, true), .happy)
        XCTAssertEqual(mood(false, true, false, true), .happy)
        XCTAssertEqual(mood(false, false, false, false), .resting)
        XCTAssertEqual(mood(false, true, true, true), .resting)
    }
}

@MainActor
final class BensonFaceLayerTests: XCTestCase {
    /// The face moves only while Benson does something, and the user can have the pointer in its place.
    func testTheMarkHasTheFaceOrThePointer() throws {
        let window = NSWindow(contentRect: CGRect(x: 0, y: 0, width: 40, height: 40), styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let mark = BensonMarkView(size: 30, figure: .mascot)
        window.contentView?.addSubview(mark)
        let disc = try XCTUnwrap(mark.layer?.sublayers?.first)
        // After the three rings: the pointer, then the face with the head and the eyes.
        let pointer = try XCTUnwrap(disc.sublayers?[3]), face = try XCTUnwrap(disc.sublayers?[4])
        func isMoving(_ layer: CALayer) -> Bool { layer.animation(forKey: "motion") != nil || (layer.sublayers ?? []).contains(where: isMoving) }

        XCTAssertEqual([pointer.isHidden, face.isHidden], [true, false])
        for (motion, moves) in [(BensonMark.Motion.still, false), (.breathing, true), (.voice, false), (.tapping, true), (.happy, false), (.pulsing, true)] {
            mark.show(motion == .pulsing ? .amber : .blue, motion: motion)
            XCTAssertEqual(isMoving(face), moves, "\(motion)")
        }
        // Less movement: the face is there, and still.
        mark.show(.blue, motion: .breathing, moves: false)
        XCTAssertFalse(isMoving(disc))
        XCTAssertEqual(face.transform.m42, -0.4 * 30 / 26, accuracy: 0.001)

        mark.show(.blue, motion: .breathing)
        mark.figure = .pointer
        XCTAssertEqual([pointer.isHidden, face.isHidden], [false, true])
        XCTAssertFalse(isMoving(face))
        mark.figure = .none
        XCTAssertEqual([pointer.isHidden, face.isHidden], [true, true])
    }

    /// Set BENSON_MARK_PICTURES to a folder to look at every face.
    func testPicturesOfEveryFace() throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_MARK_PICTURES"] else { throw XCTSkip("BENSON_MARK_PICTURES is not set") }
        let looks: [(BensonMark.Palette, BensonMark.Motion)] = [
            (.blue, .still), (.blue, .voice), (.blue, .breathing), (.blue, .tapping), (.blue, .happy), (.amber, .pulsing), (.softBlue, .still), (.amber, .still), (.red, .still)
        ]
        let size = 120, gap = 14
        let width = looks.count * (size + gap) + gap, height = size + 2 * gap
        let context = try XCTUnwrap(CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ))
        for (index, look) in looks.enumerated() {
            let mark = BensonMarkView(size: CGFloat(size), figure: .mascot)
            mark.show(look.0, motion: look.1, moves: false)
            context.saveGState()
            // The layers count from the top, as the mark's view does.
            context.translateBy(x: CGFloat(gap + index * (size + gap)), y: CGFloat(height - gap))
            context.scaleBy(x: 1, y: -1)
            mark.layer?.sublayers?.first?.render(in: context)
            context.restoreGState()
        }
        let picture = NSBitmapImageRep(cgImage: try XCTUnwrap(context.makeImage()))
        try XCTUnwrap(picture.representation(using: .png, properties: [:])).write(to: URL(fileURLWithPath: folder).appendingPathComponent("mac-marks.png"))
    }
}
