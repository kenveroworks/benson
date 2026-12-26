import Foundation
import XCTest
@testable import JarvisCore

/// Skills written and changed by hand in Settings.
final class SkillDraftTests: XCTestCase {
    private func build(_ draft: SkillDraft, apps: Set<String> = ["slack", "discord", "terminal", "notes"]) -> Result<[SemanticStep], SkillDraft.Problem> {
        draft.built(browser: "Safari", appName: { $0.prefix(1).uppercased() + $0.dropFirst() }, hasApp: { apps.contains($0.lowercased()) })
    }

    private func made(_ rows: [SkillDraft.Step], file: StaticString = #filePath, line: UInt = #line) throws -> [SemanticStep] {
        var draft = SkillDraft()
        draft.steps = rows
        return try XCTUnwrap(try? build(draft).get(), file: file, line: line)
    }

    private func problem(_ rows: [SkillDraft.Step]) -> String? {
        var draft = SkillDraft()
        draft.steps = rows
        if case .failure(let found) = build(draft) { return found.text }
        return nil
    }

    // MARK: Writing one

    func testEachKindOfStepIsWhatBensonWouldHaveSaved() throws {
        let steps = try made([
            .init(.openApp, "slack"), .init(.click, "Threads"), .init(.type, "hello there"), .init(.keys, "Return"), .init(.arrange, place: .left),
            .init(.openSite, "chess.com"), .init(.openSite, "https://news.example.org/today?x=1", place: .right), .init(.keys, "Command Shift T"),
            .init(.words, "Play the newest video from my subscriptions"), .init(.closeApp, "notes")
        ])
        XCTAssertEqual(steps.map(\.op), ["open_app", "press", "type_text", "key", "arrange_window", "open_url", "open_url", "hotkey", "look", "close_app"])
        XCTAssertEqual(steps[0].target, "Slack")
        XCTAssertEqual(steps[1].label, "Threads")
        XCTAssertEqual(steps[1...4].map(\.app), ["Slack", "Slack", "Slack", "Slack"], "Steps happen in the app opened before them")
        XCTAssertEqual(steps[4].layout, "left")
        XCTAssertEqual(steps[5].url, "https://chess.com")
        XCTAssertEqual(steps[5].asked, true, "The user wrote the address")
        XCTAssertNil(steps[5].layout)
        XCTAssertEqual(steps[6].url, "https://news.example.org/today?x=1")
        XCTAssertEqual(steps[6].layout, "right")
        XCTAssertEqual(steps[7].keys, ["cmd", "shift", "t"])
        XCTAssertEqual(steps[7].app, "Safari")
        XCTAssertEqual(steps[8].command, "Play the newest video from my subscriptions")
        XCTAssertEqual(SkillText.describe(steps[6]), "Open news.example.org/today in its own window on the right")
    }

    func testKeysAreReadHoweverTheyAreWritten() {
        for (written, keys) in [
            ("Command T", ["cmd", "t"]), ("cmd+t", ["cmd", "t"]), ("⌘T", ["cmd", "t"]), ("⌘⇧T", ["cmd", "shift", "t"]), ("shift and command and 4", ["shift", "cmd", "4"]),
            ("Return", ["return"]), ("the", nil), ("page down", ["pagedown"]), ("Up arrow", ["up"]), ("ctrl-c", ["ctrl", "c"]), ("Command", nil), ("a b", nil),
            ("option + space bar", ["option", "space"]), ("enter key", ["enter"])
        ] as [(String, [String]?)] {
            XCTAssertEqual(SkillDraft.keys(written), keys, written)
        }
    }

    func testAddresses() {
        XCTAssertEqual(SkillDraft.address("chess.com"), "https://chess.com")
        XCTAssertEqual(SkillDraft.address("http://localhost:3000/a"), "http://localhost:3000/a")
        for bad in ["chess", "my favourite site", "file:///etc/passwd", "javascript:alert(1)", ".com", "chess."] { XCTAssertNil(SkillDraft.address(bad), bad) }
    }

    func testWhatIsWrongIsSaidWithTheNumberOfTheStep() {
        XCTAssertEqual(problem([]), "Add at least one step.")
        XCTAssertEqual(problem([.init(.openApp, "Slack"), .init(.click, "  ")]), "Step 2 is empty. Fill it in or remove it.")
        XCTAssertEqual(problem([.init(.openApp, "youtube")])?.hasPrefix("Step 1 needs an app on this Mac"), true)
        XCTAssertEqual(problem([.init(.openSite, "the news")])?.hasPrefix("Step 1 needs a web address"), true)
        XCTAssertEqual(problem([.init(.keys, "the big one")])?.hasPrefix("Step 1 needs a key"), true)
        XCTAssertEqual(problem([.init(.words, String(repeating: "look ", count: 100))])?.hasPrefix("Step 1 is too long"), true)
    }

    func testPrivateTextIsNeverSaved() {
        let key = "sk-" + "ant-api03-" + String(repeating: "Ab3dEf6h", count: 6)
        XCTAssertEqual(problem([.init(.openApp, "Notes"), .init(.type, key)])?.contains("never saved"), true)
        XCTAssertEqual(problem([.init(.words, "log in with \(key)")])?.contains("never saved"), true)
    }

    // MARK: Changing one

    private let recorded = BensonSkill(name: "standup", steps: [
        SemanticStep(op: "open_app", target: "Slack"),
        SemanticStep(op: "press", label: "Standup", role: "AXButton", near: "Channels", app: "Slack"),
        SemanticStep(op: "type_text", text: "Good morning", app: "Slack", needsFocus: true),
        SemanticStep(op: "press", label: "Do not disturb", role: "AXCheckBox", app: "Slack", state: "on"),
        SemanticStep(op: "look", app: "Slack", note: "it clicked something that has no name")
    ])

    func testStepsThatAreLeftAloneStayExactlyAsTheyWere() throws {
        XCTAssertEqual(try build(SkillDraft(recorded)).get(), recorded.steps)
        // Moved, with one taken out.
        var draft = SkillDraft(recorded)
        draft.move(draft.steps[1].id, by: 1)
        draft.steps.removeLast()
        XCTAssertEqual(try build(draft).get(), [recorded.steps[0], recorded.steps[2], recorded.steps[1], recorded.steps[3]])
        draft.move(draft.steps[0].id, by: -1)
        XCTAssertEqual(draft.steps.count, 4, "The first one can't go higher")
    }

    func testAChangedTextKeepsWhatIsKnownAboutTheStep() throws {
        var draft = SkillDraft(recorded)
        draft.steps[2].text = "Morning all"
        let steps = try build(draft).get()
        XCTAssertEqual(steps[2].text, "Morning all")
        XCTAssertEqual(steps[2].needsFocus, true)
        XCTAssertEqual(steps[2].app, "Slack")
        XCTAssertEqual(steps[1], recorded.steps[1])
    }

    func testAnotherAppTakesItsStepsWithIt() throws {
        var draft = SkillDraft(recorded)
        draft.steps[0].text = "discord"
        XCTAssertEqual(draft.elsewhere(browser: "Safari", appName: { $0.capitalized }), [:])
        let steps = try build(draft).get()
        XCTAssertEqual(steps[0].target, "Discord")
        XCTAssertEqual(steps.dropFirst().map(\.app), ["Discord", "Discord", "Discord", "Discord"])
        XCTAssertEqual(steps[1].near, "Channels")
    }

    func testAStepThatHappensSomewhereElseSaysWhere() {
        var draft = SkillDraft(recorded)
        XCTAssertEqual(draft.elsewhere(browser: "Safari"), [:])
        draft.steps.insert(.init(.openApp, "Notes"), at: 1)
        XCTAssertEqual(draft.elsewhere(browser: "Safari"), [draft.steps[2].id: "Slack"], "The ones after it are in Slack again")
        // A page opens in whichever browser is the default one now.
        let site = SkillDraft(BensonSkill(name: "x", steps: [
            SemanticStep(op: "open_url", url: "https://chess.com"), SemanticStep(op: "arrange_window", layout: "left", app: "Brave Browser")
        ]))
        XCTAssertEqual(site.elsewhere(browser: "Safari"), [:])
    }

    func testAStepWithoutATargetCanBePutInWords() throws {
        var draft = SkillDraft(recorded)
        XCTAssertEqual(draft.steps[3].kind, .fixed, "\u{201C}Turn on\u{201D} is more than a click")
        XCTAssertEqual(draft.steps[4].kind, .words)
        XCTAssertEqual(draft.steps[4].text, "")
        draft.steps[4].text = "Open the thread from Anna"
        let last = try XCTUnwrap(try build(draft).get().last)
        XCTAssertEqual(last.command, "Open the thread from Anna")
        XCTAssertNil(last.note)
        XCTAssertEqual(last.app, "Slack")
    }

    func testAnotherKindStartsAnewAndGoingBackBringsTheOldOne() {
        var row = SkillDraft.Step(recorded.steps[1])
        row.become(.type)
        XCTAssertEqual(row.text, "Standup")
        row.become(.arrange)
        XCTAssertEqual(row.text, "")
        XCTAssertEqual(row.place, .left)
        row.become(.openSite)
        XCTAssertEqual(row.place, .tab)
        row.become(.click)
        XCTAssertTrue(row.isAsSaved)
    }

    // MARK: Keeping it

    private func store() -> SkillStore {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("benson-draft-\(UUID().uuidString).json")
        addTeardownBlock { try? FileManager.default.removeItem(at: file) }
        return SkillStore(fileURL: file)
    }

    func testAChangedSkillIsStillTheSameOne() throws {
        let store = store()
        let old = try XCTUnwrap(store.saveSkill(name: "standup", steps: recorded.steps))
        store.setUseAutomatically(name: "standup", enabled: true)
        for _ in 0..<3 { store.recordFailure(id: old.id) }
        guard case .saved(let new) = store.keep(id: old.id, name: "Daily standup", steps: Array(recorded.steps.prefix(2))) else { return XCTFail() }
        XCTAssertEqual(new.id, old.id)
        XCTAssertEqual(new.createdAt, old.createdAt)
        XCTAssertTrue(new.useAutomatically)
        XCTAssertFalse(new.flaggedNeedsReview, "New steps get a fresh start")
        XCTAssertNil(store.lookupByName("standup"))
        XCTAssertEqual(store.lookupByName("daily standup")?.steps.count, 2)
        XCTAssertEqual(store.allSkills().count, 1)
    }

    func testANewSkillNeedsItsOwnName() throws {
        let store = store()
        let steps = [SemanticStep(op: "open_app", target: "Slack")]
        guard case .saved(let first) = store.keep(id: nil, name: "Morning", steps: steps) else { return XCTFail() }
        XCTAssertEqual(store.keep(id: nil, name: "morning", steps: steps), .nameTaken)
        guard case .saved(let second) = store.keep(id: nil, name: "Evening", steps: steps) else { return XCTFail() }
        XCTAssertEqual(store.keep(id: second.id, name: "Morning!", steps: steps), .nameTaken)
        XCTAssertEqual(store.keep(id: nil, name: "  ", steps: steps), .failed)
        XCTAssertEqual(store.keep(id: nil, name: "Nothing", steps: []), .failed)
        // Deleted by voice while its window was open: what was written is kept.
        store.deleteSkill(name: "Morning")
        guard case .saved = store.keep(id: first.id, name: "Morning", steps: steps) else { return XCTFail() }
        XCTAssertEqual(store.allSkills().count, 2)
    }
}

/// One yes for the terminal a skill opens and the line it types there.
@MainActor
final class SkillTerminalQuestionTests: XCTestCase {
    private func steps(_ typed: String, between: [SemanticStep] = []) -> [SemanticStep] {
        [SemanticStep(op: "open_app", target: "Terminal"), SemanticStep(op: "arrange_window", layout: "right", app: "Terminal")] + between
            + [SemanticStep(op: "type_text", text: typed, app: "Terminal"), SemanticStep(op: "key", key: "return", app: "Terminal")]
    }

    private func opening(_ context: SafetyOutboundContext) -> SafetyRisk? {
        SafetyGate.evaluateRisk(for: ActionStep(op: "open_app", target: "Terminal"), frontmostApp: "Safari", webTainted: true, outbound: context)
    }

    private func typing(_ text: String, _ context: SafetyOutboundContext) -> SafetyRisk? {
        SafetyGate.evaluateRisk(for: ActionStep(op: "type_text", text: text), frontmostApp: "Terminal", webTainted: true, outbound: context)
    }

    func testTheQuestionSaysWhatTheLineDoes() throws {
        XCTAssertEqual(SkillRunner.terminalLine(after: 0, in: steps("claude")), "claude")
        var context = SafetyOutboundContext()
        context.runsNext = "npm run deploy"
        let risk = try XCTUnwrap(opening(context))
        let card = ConfirmCopy(summary: risk.summary, reason: risk.reason, preview: risk.preview, plain: risk.plain)
        XCTAssertEqual(card.title, "Open Terminal and start something there?")
        XCTAssertEqual(card.message, "Benson can’t tell everything this does.")
        XCTAssertEqual(card.detail, "")
        // Opening it, or starting an assistant there, harms nothing.
        XCTAssertNil(opening(SafetyOutboundContext()))
        context.runsNext = "claude"
        XCTAssertNil(opening(context))
    }

    func testOnlyTheLineThatWasShownIsCovered() {
        var context = SafetyOutboundContext(windowTitle: "notes \u{2014} -zsh \u{2014} 80\u{00D7}24")
        XCTAssertNotNil(typing("npm run deploy", context))
        XCTAssertNil(typing("claude", context))
        context.typedTextAllowed = true
        XCTAssertNil(typing("npm run deploy", context))
        XCTAssertNotNil(typing("rm -rf ~/Documents", context), "A dangerous line is always asked about by itself")
        XCTAssertEqual(typing("security find-generic-password -w", context)?.hardBlocked, true)
        // Something else happens in between, or the line is not one line: two questions, as before.
        XCTAssertNil(SkillRunner.terminalLine(after: 0, in: steps("claude", between: [SemanticStep(op: "open_url", url: "https://x.com")])))
        XCTAssertNil(SkillRunner.terminalLine(after: 0, in: steps("one\ntwo")))
        XCTAssertNil(SkillRunner.terminalLine(after: 1, in: steps("claude")))
    }

    /// Waiting because the user said so is part of that one time, not of the skill.
    func testAPauseIsNoStepOfASkill() {
        XCTAssertEqual(SkillStepBuilder.build(ActionStep(op: "pause")), .nothing)
        XCTAssertEqual(SkillStepBuilder.build(ActionStep(op: "save_skill")), .nothing)
        XCTAssertNotEqual(SkillStepBuilder.build(ActionStep(op: "press", target: "Save")), .nothing)
    }
}
