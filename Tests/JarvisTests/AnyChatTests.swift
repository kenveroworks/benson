import CoreGraphics
import XCTest
@testable import JarvisCore

/// Return beside a Send button is that button, on every site and in every app.
final class AnyChatTests: XCTestCase {
    private final class Node {
        let role: String, name: String, frame: CGRect?, children: [Node]
        private(set) weak var parent: Node?
        init(_ role: String, _ name: String = "", _ frame: CGRect? = nil, _ children: [Node] = []) {
            (self.role, self.name, self.frame, self.children) = (role, name, frame, children)
            for child in children { child.parent = self }
        }
    }

    private var read = 0

    private func button(beside field: Node, isOutOfTime: @escaping () -> Bool = { false }) -> String? {
        SendButtonReader<Node>(
            traits: { self.read += 1; return .init(isButton: $0.role == "button", name: $0.name, frame: $0.frame) },
            parent: { $0.parent }, children: { $0.children }, isSame: { $0 === $1 }, isOutOfTime: isOutOfTime
        ).name(beside: field, sends: SafetyGate.sendsWhatIsTyped)
    }

    private let chat = CGRect(x: 600, y: 900, width: 500, height: 40)

    func testTheSendButtonOfAChatIsFound() {
        // As on a page: the field in some boxes, the button in others, with an emoji button between them.
        let field = Node("text", "Message", chat)
        let page = Node("web", "X", CGRect(x: 0, y: 0, width: 1400, height: 1000), [
            Node("group", "", CGRect(x: 0, y: 0, width: 300, height: 1000), [Node("link", "Home", CGRect(x: 10, y: 10, width: 100, height: 30))]),
            Node("group", "", CGRect(x: 560, y: 890, width: 620, height: 60), [
                Node("button", "Add photo", CGRect(x: 565, y: 905, width: 30, height: 30)),
                Node("group", "", chat, [Node("group", "", chat, [field])]),
                Node("group", "", CGRect(x: 1100, y: 900, width: 80, height: 40), [
                    Node("button", "Add emoji", CGRect(x: 1105, y: 905, width: 30, height: 30)),
                    Node("button", "Send", CGRect(x: 1140, y: 905, width: 30, height: 30)),
                ]),
            ]),
        ])
        XCTAssertEqual(button(beside: field), "Send")
        XCTAssertNil(button(beside: field, isOutOfTime: { true }))
        withExtendedLifetime(page) {}
    }

    func testOtherButtonsAndFarAwayOnesDoNotCount() {
        func page(_ name: String, at place: CGRect?) -> Node {
            let field = Node("text", "", chat)
            all.append(Node("web", "", CGRect(x: 0, y: 0, width: 1400, height: 1000), [Node("group", "", chat, [field]), Node("button", name, place)]))
            return field
        }
        var all: [Node] = []
        let beside = CGRect(x: 1110, y: 905, width: 40, height: 30)
        XCTAssertEqual(button(beside: page("Post", at: beside)), "Post")
        for name in ["Search", "Attach", "Send feedback", "Save", "Ask", "Submit", ""] { XCTAssertNil(button(beside: page(name, at: beside)), name) }
        XCTAssertNil(button(beside: page("Send", at: CGRect(x: 1110, y: 100, width: 40, height: 30))))
        XCTAssertNil(button(beside: page("Send", at: nil)), "nobody can see where it is")
        XCTAssertNil(button(beside: page("Send", at: .zero)))
    }

    func testAHugePageIsReadOnlyInPart() {
        let field = Node("text", "", chat)
        let rows = (0..<5_000).map { _ in Node("group", "", chat, [Node("group", "", chat, [Node("text", "", chat)])]) }
        let page = Node("web", "", chat, rows + [Node("group", "", chat, [field])] + rows)
        XCTAssertNil(button(beside: field))
        XCTAssertLessThan(read, SendButtonReader<Node>.maxNodes + 5)
        withExtendedLifetime(page) {}
    }

    func testReturnOnlyBeginsANewLineInTheBoxOfALetter() {
        func sends(_ height: CGFloat, _ text: String) -> Bool { SendButtonReader<Node>.returnSends(in: CGRect(x: 0, y: 0, width: 500, height: height), text: text) }
        XCTAssertTrue(sends(24, "I'm late"))
        XCTAssertTrue(sends(110, "I'm late"))
        XCTAssertFalse(sends(320, "I'm late"))
        // The field of a chat grows with a long message.
        XCTAssertTrue(sends(300, String(repeating: "word ", count: 120)))
        XCTAssertTrue(sends(220, "a\nb\nc\nd\ne\nf\ng"))
    }

    // MARK: - The question

    private func context(_ text: String = "I'm late", title: String = "X", button: String = "") -> SafetyOutboundContext {
        var context = SafetyOutboundContext(recentTypedText: text, windowTitle: title)
        context.sendButton = button
        return context
    }

    private func risk(_ context: SafetyOutboundContext, _ step: ActionStep = ActionStep(op: "key", key: "return"), app: String = "Brave Browser") -> SafetyRisk? {
        SafetyGate.evaluateRisk(for: step, frontmostApp: app, outbound: context)
    }

    func testReturnBesideASendButtonAsksLikeTheButton() throws {
        XCTAssertNil(risk(context()))
        let asked = try XCTUnwrap(risk(context(button: "Send")))
        XCTAssertEqual(asked.message, "I'm late")
        XCTAssertTrue(asked.isSensitive)
        XCTAssertEqual(asked.reason, "Every message needs your OK first.")
        XCTAssertEqual(risk(context(button: "Send"), ActionStep(op: "hotkey", keys: ["cmd", "return"]))?.message, "I'm late")
        XCTAssertNil(risk(context(button: "Send"), ActionStep(op: "hotkey", keys: ["shift", "return"])))
        XCTAssertNil(risk(context("", button: "Send")), "nothing is typed")
        // What everyone can read has its card.
        XCTAssertEqual(risk(context(button: "Post"))?.isSensitive, true)
        var said = context(button: "Send")
        said.userSaidSend = true
        XCTAssertNotNil(risk(said), "a message to a person waits for its yes, whatever was said before")
        // An AI gets what the user said to send.
        said.windowTitle = "Claude"
        XCTAssertNil(risk(said))
    }
}
