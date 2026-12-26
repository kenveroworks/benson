import XCTest
@testable import JarvisCore

/// Runs the examples that the Windows and Linux tests run too: `Tests/Shared/name-matching-cases.json`.
final class NameMatchingTests: XCTestCase {
    private func cases(_ part: String) throws -> [[String: Any]] {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Shared/name-matching-cases.json")
        let all = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        let some = try XCTUnwrap(all[part] as? [[String: Any]])
        XCTAssertFalse(some.isEmpty)
        return some
    }

    func testEveryNameInTheSharedExamplesFitsAsWritten() throws {
        let names: [String: NameFit] = ["none": .none, "partOfAsked": .partOfAsked, "inside": .inside, "longer": .longer, "part": .part, "same": .same]
        for c in try cases("names") {
            let asked = try XCTUnwrap(c["asked"] as? String), control = try XCTUnwrap(c["control"] as? String)
            XCTAssertEqual(NameMatching.fit(asked, control), try XCTUnwrap(names[c["fit"] as? String ?? ""]), "\"\(asked)\" for \"\(control)\"")
        }
    }

    func testEveryPressInTheSharedExamplesLandsAsWritten() throws {
        for c in try cases("presses") {
            let nodes = try XCTUnwrap(c["controls"] as? [[Any]]).enumerated().map { i, n in
                AXNodeSnapshot(
                    id: i, role: n[0] as! String, title: n[1] as! String, value: n.count > 6 ? n[6] as? String : nil,
                    x: n[2] as! Int, y: n[3] as! Int, w: n[4] as! Int, h: n[5] as! Int,
                    isEnabled: n.count > 7 && n[7] as? String == "disabled" ? false : nil
                )
            }
            let asked = try XCTUnwrap(c["asked"] as? String), why = "\"\(asked)\": \(c["why"] ?? "")"
            let match = TargetResolver.bestMatch(
                label: asked, role: c["role"] as? String, near: c["near"] as? String, in: nodes, orLonger: try XCTUnwrap(c["seen"] as? Bool)
            )
            XCTAssertEqual(match?.node.id, c["press"] as? Int, why)
            if let tied = c["tied"] as? Int { XCTAssertEqual(match.map { $0.ties + 1 }, tied, why) }
        }
    }

    func testOfTwoRowsTheGreyedOutButtonAskedForDoesNotGiveWayToTheNextRow() {
        func node(_ id: Int, _ role: String, _ title: String, x: Int, y: Int, enabled: Bool? = nil) -> AXNodeSnapshot {
            AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: x, y: y, w: 80, h: 20, isEnabled: enabled)
        }
        let rows = [
            node(1, "StaticText", "report.pdf", x: 40, y: 100), node(2, "Button", "Delete", x: 600, y: 100, enabled: false),
            node(3, "StaticText", "photo.jpg", x: 40, y: 140), node(4, "Button", "Delete", x: 600, y: 140)
        ]
        XCTAssertEqual(TargetResolver.bestMatch(label: "Delete", near: "report.pdf", in: rows)?.node.id, 2)
        XCTAssertEqual(TargetResolver.bestMatch(label: "Delete", in: rows)?.node.id, 4, "without a place, the one that can be pressed")
    }
}
