import XCTest
@testable import JarvisCore

/// Copying a passage by its first and last words. The first page has the shape a real browser reported for a made-up post:
/// a name in a box of its own in the middle of a sentence, an emoji drawn as a picture, and an end that is off screen.
final class TextPassageTests: XCTestCase {
    private typealias Node = TextPassage.Node

    private func text(_ s: String) -> Node { Node(role: "AXStaticText", text: s) }
    private func link(_ s: String) -> Node { Node(role: "AXLink", children: [text(s)]) }
    private func group(_ children: Node...) -> Node { Node(role: "AXGroup", children: children) }

    private let ending = "\n\n- one litre\n- two handles\n\n"

    private var page: Node {
        var page = Node(role: "AXWebArea", children: [
            group(link("Home"), link("Explore")),
            group(
                link("Marta Lind"),
                group(
                    Node(role: "AXImage", text: "⚡"), text("Shipping a new kettle today:\n\nIt boils in "), link("#nineseconds"),
                    text(", which my old one never did. Thanks to "), group(link("@oddkettles")), text(" for the parts!" + ending),
                    text("And that is the whole story.")
                ),
                Node(role: "AXButton", text: "12 replies"), Node(role: "AXButton", text: "40 reposts")
            ),
            group(group(text("A different post, with a new kettle in it too."))),
            group(
                Node(role: "AXHeading", children: [text("An article")]),
                group(text("First paragraph with "), text("bold words"), text(" in it.")),
                Node(role: "AXButton", text: "Copy link"),
                group(text("Second paragraph,"), text("with a break.")),
                Node(role: "AXList", children: [
                    group(Node(role: "AXListMarker", text: "• "), text("apple")), group(Node(role: "AXListMarker", text: "• "), text("pear")),
                ])
            ),
            Node(role: "AXTable", children: [
                Node(role: "AXRow", children: [group(text("Kettle")), group(text("9 s"))]), Node(role: "AXRow", children: [group(text("Pan")), group(text("70 s"))]),
            ]),
        ])
        page.whole = "HomeExploreMarta Lind\u{FFFC}Shipping a new kettle today:\n\nIt boils in #nineseconds, which my old one never did. Thanks to @oddkettles for the parts!"
            + ending + "And that is the whole story.12 replies40 repostsA different post, with a new kettle in it too.An articleFirst paragraph with bold words in it.Copy link"
            + "Second paragraph,\nwith a break.• apple• pearKettle9 sPan70 s"
        return page
    }

    private func copy(_ first: String, _ last: String? = nil, from node: Node? = nil) -> TextPassage.Found {
        TextPassage.find(from: first, until: last, in: TextPassage.pieces(of: node ?? page))
    }

    private var post: String {
        "⚡Shipping a new kettle today:\n\nIt boils in #nineseconds, which my old one never did. Thanks to @oddkettles for the parts!" + ending + "And that is the whole story."
    }

    func testAWholePostIsCopiedFromItsFirstWords() {
        let after = "12 replies\n40 reposts\nA different post, with a new kettle in it too.\nAn article\nFirst paragraph with bold words in it.\nCopy link\nSecond paragraph,\nwith a break.\n• apple\n• pear\nKettle\t9 s\nPan\t70 s"
        XCTAssertEqual(copy("Shipping a new kettle"), .passage(post, after: String(after.prefix(199))))
        // Quotes, dots, capitals and emoji may be written another way.
        for first in ["⚡️ SHIPPING a new kettle…", "“Shipping a new kettle today", "shipping a new"] {
            guard case .passage(let text, _) = copy(first) else { return XCTFail(first) }
            XCTAssertEqual(text, post, first)
        }
    }

    func testAPassageRunsFromTheFirstToTheLastWords() {
        func passage(_ first: String, _ last: String) -> String? {
            if case .passage(let text, _) = copy(first, last) { return text }
            return nil
        }
        XCTAssertEqual(passage("It boils in", "never did"), "It boils in #nineseconds, which my old one never did.")
        XCTAssertEqual(passage("Shipping a new", "whole story"), post)
        // Paragraphs, a break inside one, a list and a table keep their lines; the button between them is left out.
        XCTAssertEqual(passage("First paragraph", "pear"), "First paragraph with bold words in it.\nSecond paragraph,\nwith a break.\n• apple\n• pear")
        XCTAssertEqual(passage("Kettle 9 s", "70 s"), "Kettle\t9 s\nPan\t70 s")
        // Of two places it takes the one where the last words follow soonest.
        XCTAssertEqual(passage("a new kettle", "in it too"), "a new kettle in it too.")
    }

    func testAParagraphEndsWhereItEnds() {
        guard case .passage(let text, let after) = copy("First paragraph with") else { return XCTFail() }
        XCTAssertEqual(text, "First paragraph with bold words in it.")
        XCTAssertTrue(after.hasPrefix("Copy link\nSecond paragraph"))
    }

    func testWhatIsNotThereIsSaid() {
        XCTAssertEqual(copy("Selling an old teapot"), .noStart)
        XCTAssertEqual(copy("…"), .noStart)
        guard case .noEnd(let goesOn) = copy("Second paragraph", "words that are nowhere") else { return XCTFail() }
        XCTAssertTrue(goesOn.hasPrefix("Second paragraph,\nwith a break."))
    }

    func testOtherScriptsAndPlainTextWork() {
        let note = Node(role: "AXWindow", children: [Node(role: "AXTextArea", text: "買い物リスト\n牛乳と卵\n\nПривет, мир! Как дела?")])
        XCTAssertEqual(copy("牛乳", "мир", from: note), .passage("牛乳と卵\n\nПривет, мир!", after: "Как дела?"))
        let plain = TextPassage.pieces(ofPlainText: "Title\n\nOne line\nand the next.\n\nAnother one.")
        XCTAssertEqual(TextPassage.find(from: "one line", until: nil, in: plain), .passage("One line\nand the next.", after: "Another one."))
    }

    func testAnEmojiDrawnAsAPictureIsKeptAndAPhotoIsNot() {
        XCTAssertEqual(TextPassage.emoji(in: "⚡. To get missing image descriptions, open the context menu."), "⚡")
        XCTAssertEqual(TextPassage.emoji(in: "🧑‍🍳"), "🧑‍🍳")
        for photo in ["A kettle on a stove", "", "3 people", "#1 kettle"] { XCTAssertEqual(TextPassage.emoji(in: photo), "", photo) }
    }

    func testAHugePageIsQuick() {
        let rows = (0..<6000).map { group(text("Row \($0) tells something about kettles and pans")) }
        let pieces = TextPassage.pieces(of: Node(role: "AXWebArea", children: rows))
        let start = Date()
        guard case .passage(let text, _) = TextPassage.find(from: "Row 10 tells", until: "Row 5990 tells something about kettles and pans", in: pieces) else { return XCTFail() }
        XCTAssertEqual(text.split(separator: "\n").count, 5981)
        XCTAssertLessThan(Date().timeIntervalSince(start), 3)
    }

    /// By hand, on a real browser window: BENSON_PASSAGE_PID=<process id> BENSON_PASSAGE_FROM=<first words> [BENSON_PASSAGE_UNTIL=<last words>].
    func testARealWindow() throws {
        let given = ProcessInfo.processInfo.environment
        guard let pid = given["BENSON_PASSAGE_PID"].flatMap(Int32.init), let first = given["BENSON_PASSAGE_FROM"] else { throw XCTSkip("needs a window") }
        let start = Date()
        let pieces = try XCTUnwrap(TextPassage.readWindow(pid: pid))
        print("PASSAGE read \(pieces.count) runs in \(Int(Date().timeIntervalSince(start) * 1000)) ms")
        print("PASSAGE \(TextPassage.find(from: first, until: given["BENSON_PASSAGE_UNTIL"], in: pieces))")
    }
}
