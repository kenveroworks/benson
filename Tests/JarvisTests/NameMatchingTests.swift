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

    func testEveryNameThatChangesByItselfIsKnownAsWritten() throws {
        for c in try cases("signs") {
            let asked = try XCTUnwrap(c["asked"] as? String), control = try XCTUnwrap(c["control"] as? String)
            XCTAssertEqual(NameMatching.differsOnlyInSigns(asked, control), try XCTUnwrap(c["same"] as? Bool), "\"\(asked)\" for \"\(control)\"")
            XCTAssertEqual(NameMatching.differsOnlyInSigns(control, asked), try XCTUnwrap(c["same"] as? Bool), "\"\(control)\" for \"\(asked)\"")
        }
        for c in try cases("cuts") {
            let asked = try XCTUnwrap(c["asked"] as? String), control = try XCTUnwrap(c["control"] as? String)
            XCTAssertEqual(NameMatching.isCutOff(asked, from: control), try XCTUnwrap(c["goesOn"] as? Bool), "\"\(asked)\" for \"\(control)\"")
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
            let role = c["role"] as? String, near = c["near"] as? String
            let match = TargetResolver.bestMatch(label: asked, role: role, near: near, in: nodes, orLonger: try XCTUnwrap(c["seen"] as? Bool))
                ?? TargetResolver.differingInSigns(label: asked, role: role, near: near, in: nodes)
            XCTAssertEqual(match?.node.id, c["press"] as? Int, why)
            if let tied = c["tied"] as? Int { XCTAssertEqual(match.map { $0.ties + 1 }, tied, why) }
        }
    }

    func testANameThatIsToldCutOffFindsItsControl() {
        let name = "Quarterly report for the northern region and its many partners, second draft"
        func node(_ id: Int, _ title: String) -> AXNodeSnapshot { AXNodeSnapshot(id: id, role: "Link", title: title, value: nil, x: 0, y: id * 40, w: 80, h: 30) }
        let nodes = [node(1, name), node(2, "Quarterly report for the southern region")]
        let told = NamesOnly.short(name)
        XCTAssertEqual(told, "Quarterly report for the northern region and its many partn\u{2026}")
        XCTAssertTrue(nodes[0].compactLine(redactSecrets: false).contains("\"\(told)\""))
        XCTAssertEqual(TargetResolver.similarNames("northern", in: nodes), [told])
        XCTAssertEqual(TargetResolver.bestMatch(label: told, in: nodes, orLonger: true)?.node.id, 1)
        XCTAssertEqual(NamesOnly.short(String(name.prefix(60))), String(name.prefix(60)), "it fits as it is")
    }

    /// The entries of a list to choose from are often longer than what the model is told of them, and it leaves out the dots.
    func testAnEntryIsFoundByAsMuchOfItsNameAsWasTold() {
        func node(_ id: Int, _ title: String) -> AXNodeSnapshot { AXNodeSnapshot(id: id, role: "MenuItem", title: title, value: nil, x: 0, y: id * 40, w: 80, h: 30) }
        let names = ["Notebook 14\" (2027, second edition) - 8 cores / 8 GB / standard drive", "Notebook 14\" (2027, second edition) - 8 cores / 16 GB / standard drive"]
        let entries = names.enumerated().map { node($0.offset, $0.element) }
        for (i, told) in names.map(NamesOnly.short).enumerated() {
            for asked in [told, String(told.dropLast()), told.uppercased()] {
                let match = TargetResolver.optionCalled(asked, among: entries)
                XCTAssertEqual(match.map { [$0.node.id, $0.ties] }, [i, 0], asked)
                XCTAssertEqual(match?.fit, .same, "nothing better can come")
                XCTAssertEqual(TargetResolver.bestMatch(label: asked, in: entries)?.node.id, i, asked)
                XCTAssertEqual(DropdownPolicy.option(for: asked, in: names), .one(i), asked)
            }
        }
        XCTAssertNil(TargetResolver.optionCalled(String(names[0].prefix(58)), among: entries), "that is not how it was told")
        let spaced = "Notebook  " + names[0].dropFirst(9)
        XCTAssertTrue(NameMatching.isAsTold(NamesOnly.short(spaced), spaced), "a list tells it with the spaces it has")
        XCTAssertTrue(NameMatching.isAsTold(NamesOnly.short(names[0]), spaced), "and what a step has changed with one")
        XCTAssertEqual(TargetResolver.optionCalled("Notebook 14\" (2027, sec\u{2026}", among: entries)?.ties, 1)

        // Told like that they are the same, so more of them is told.
        let alike = ["\(names[0]), silver", "\(names[0]), black"]
        XCTAssertEqual(DropdownPolicy.option(for: NamesOnly.short(alike[0]), in: alike), .several([0, 1]))
        XCTAssertTrue(DropdownPolicy.severalDetail(asked: "Notebook", options: alike).contains("\"\(alike[1])\""))
        XCTAssertTrue(TargetResolver.severalDetail(label: "Notebook", controls: alike.enumerated().map { node($0.offset, $0.element) }, elements: [], anchors: []).contains("\"\(alike[1])\""))
        XCTAssertEqual(NamesOnly.toChoose(names), names.map(NamesOnly.short))
    }

    /// On the Mac the words of a page are not in the list of its controls.
    func testAValueIsForTheFieldThatTheWordsBelongTo() {
        func node(_ id: Int, _ role: String, _ title: String, y: Int) -> AXNodeSnapshot {
            AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: 100, y: y, w: 240, h: 24)
        }
        let words = [node(1, "StaticText", "Years of work", y: 100)], fields = [node(2, "TextField", "Years of work Leave out part-time jobs.", y: 130)]
        let value = TargetResolver.roleWithValue
        XCTAssertEqual(TargetResolver.bestMatch(label: "Years of work", role: value, in: fields, anchors: words)?.node.id, 2)
        XCTAssertEqual(TargetResolver.bestMatch(label: "Years of work", role: value, in: fields, anchors: words)?.fit, .same, "the words at it leave no doubt, so nothing is waited for")
        XCTAssertNil(TargetResolver.bestMatch(label: "Years of work", role: value, in: fields), "without these words on screen nobody knows whether this one is meant")
        XCTAssertNil(TargetResolver.bestMatch(label: "Years of work", role: value, in: fields, anchors: [node(1, "StaticText", "Years of work", y: 400)]), "they belong to something else")
        XCTAssertNil(TargetResolver.bestMatch(label: "Years of work", role: "button", in: fields, anchors: words))
        XCTAssertNil(TargetResolver.bestMatch(label: "Years of work", in: fields, anchors: words), "only a value cannot be meant for the words")
        XCTAssertEqual(TargetResolver.optionCalled("Years of work", among: words + fields, role: value)?.node.id, 2, "in a dialog that has just opened")
        XCTAssertEqual(TargetResolver.optionCalled("Years of work", among: words + fields)?.node.id, 1)
    }

    /// "Country" is a list, and "Country code" the field beside it.
    func testAFieldOfALongerNameIsNotMeantWhenSomethingElseHasTheName() {
        func node(_ id: Int, _ role: String, _ title: String) -> AXNodeSnapshot {
            AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: 100, y: id * 40, w: 240, h: 24)
        }
        let code = node(1, "TextField", "Country code"), list = node(2, "PopUpButton", "Country"), button = node(3, "Button", "Country")
        XCTAssertNil(TargetResolver.field(called: "Country", in: [code, list]))
        XCTAssertEqual(TargetResolver.field(called: "Country", in: [code, button])?.id, 1, "a button holds nothing")
        XCTAssertEqual(TargetResolver.field(called: "Country code", in: [code, list])?.id, 1)
        XCTAssertEqual(TargetResolver.field(called: "Country", in: [code, list, node(4, "TextField", "Country")])?.id, 4)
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
