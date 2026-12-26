import AppKit
import SwiftUI
import XCTest
@testable import JarvisCore

/// A reply that is too long for its card. Set BENSON_REPLY_SNAPSHOT_DIR to look at the pictures.
@MainActor
final class LongReplyCardTests: XCTestCase {
    private static let essay = [
        "The river began as a line of wet stones under the pines, too thin to float a leaf.",
        "By the second valley it had a voice, and by the third a name that two villages spelled in different ways.",
        "Boats came later, and with them the bridges, the mills and the people who argued about both.",
        "Nobody remembers who built the first one, but everyone knows which of them fell down.",
    ].map { Array(repeating: $0, count: 4).joined(separator: " ") }.joined(separator: "\n\n")

    /// The card on a window far off the screen, and what it scrolls in.
    private func show(readIn seconds: Double? = nil) throws -> (window: NSWindow, host: NSView, scroll: NSScrollView) {
        var card = TypewriterReplyCardView(fullText: Self.essay, useLightSurface: false)
        if let seconds { card.timeToRead = { _ in seconds } }
        let host = NSHostingView(rootView: card.fixedSize(horizontal: false, vertical: true))
        host.frame = CGRect(origin: .zero, size: CGSize(width: 420, height: 330))
        let window = NSWindow(contentRect: host.frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.contentView = host
        window.setFrameOrigin(NSPoint(x: -6_000, y: -6_000))
        window.orderFrontRegardless()
        wait(0.3)
        func find(_ view: NSView) -> NSScrollView? { (view as? NSScrollView) ?? view.subviews.lazy.compactMap(find).first }
        return (window, host, try XCTUnwrap(find(host)))
    }

    private func wait(_ seconds: Double) { RunLoop.main.run(until: Date().addingTimeInterval(seconds)) }

    /// How many pixels are bright in each half of the card's text.
    private func brightPixels(_ host: NSView, name: String) throws -> (upper: Int, lower: Int) {
        let picture = try XCTUnwrap(host.bitmapImageRepForCachingDisplay(in: host.bounds))
        host.cacheDisplay(in: host.bounds, to: picture)
        if let folder = ProcessInfo.processInfo.environment["BENSON_REPLY_SNAPSHOT_DIR"] {
            try picture.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: folder).appendingPathComponent("\(name).png"))
        }
        var halves = [0, 0]
        for y in 0..<picture.pixelsHigh {
            for x in stride(from: picture.pixelsWide / 5, to: picture.pixelsWide * 4 / 5, by: 2) {
                guard let color = picture.colorAt(x: x, y: y)?.usingColorSpace(.deviceRGB), color.alphaComponent > 0.5 else { continue }
                if color.brightnessComponent > 0.6 { halves[y < picture.pixelsHigh / 2 ? 0 : 1] += 1 }
            }
        }
        return (halves[0], halves[1])
    }

    /// It once came up black, because the window stood at the end of a text of which only the first words were there.
    func testTheFirstWordsAreThereAtOnce() throws {
        let (window, host, scroll) = try show()
        defer { window.close() }
        wait(0.4)
        XCTAssertGreaterThan(try brightPixels(host, name: "early").upper, 200)
        wait(3.3)
        let later = try brightPixels(host, name: "later")
        XCTAssertGreaterThan(later.upper, 1_000)
        XCTAssertGreaterThan(later.lower, 1_000)
        XCTAssertEqual(scroll.documentVisibleRect.minY, 0, accuracy: 1, "the first words are still being read")
    }

    func testItMovesOnWithTheReaderToTheEnd() throws {
        let (window, host, scroll) = try show(readIn: 7)
        defer { window.close() }
        let end = try XCTUnwrap(scroll.documentView).frame.height - scroll.documentVisibleRect.height
        XCTAssertGreaterThan(end, 300)
        // Where it is at each moment, on a Mac that may be slow.
        let start = ProcessInfo.processInfo.systemUptime
        var steps: [Double] = []
        while ProcessInfo.processInfo.systemUptime - start < 9 {
            wait(0.2)
            steps.append(scroll.documentVisibleRect.minY)
            if steps.count == 20 { _ = try brightPixels(host, name: "halfway") }
        }
        XCTAssertTrue(steps.contains { $0 > 40 && $0 < end - 40 }, "it goes there step by step: \(steps)")
        XCTAssertEqual(steps, steps.sorted(), "never back")
        XCTAssertEqual(try XCTUnwrap(steps.last), end, accuracy: 2, "in the time the reader needs, however slow the Mac is")
        XCTAssertGreaterThan(try brightPixels(host, name: "end").lower, 1_000)
    }

    func testAReaderWhoScrollsIsLeftAlone() throws {
        let (window, _, scroll) = try show(readIn: 9)
        defer { window.close() }
        wait(2)
        scroll.contentView.scroll(to: NSPoint(x: 0, y: 200))
        scroll.reflectScrolledClipView(scroll.contentView)
        wait(4)
        XCTAssertEqual(scroll.documentVisibleRect.minY, 200, accuracy: 2)
    }

    /// "New session started" is as narrow as the notch. What does not fit on one line there is not.
    func testAFewWordsAreAsNarrowAsTheNotch() {
        let wide = StatusPillController.compactBarWidth
        func width(_ text: String, notch: CGFloat? = 185, isMore: Bool = false) -> CGFloat { TypewriterReplyCardView.width(for: text, notchWidth: notch, isMore: isMore) }
        for short in ["New session started", "Nothing to undo", "Done"] { XCTAssertEqual(width(short), 185, short) }
        for long in ["There are three open tabs, and one of them plays music.", "One\nTwo"] { XCTAssertEqual(width(long), wide, long) }
        XCTAssertEqual(width("Done", notch: nil), wide, "the bar is somewhere else")
        XCTAssertEqual(width("Done", isMore: true), wide, "a button or more words are to come")
    }
}
