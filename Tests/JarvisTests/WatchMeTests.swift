import AppKit
import XCTest
@testable import JarvisCore

/// "Watch me do this": what starts it, what ends it, and what is noted meanwhile.
@MainActor
final class WatchMeTests: XCTestCase {
    override func tearDown() async throws {
        AppState.shared.replyText = nil
        AppState.shared.isSessionAwake = false
    }

    // MARK: - The words

    func testItStarts() {
        for said in [
            "watch me do this", "Watch me.", "Hey Benson, watch me do my invoices", "okay so can you watch me send the weekly report", "Benson, watch how I do this",
            "watch what I do", "I want you to watch how I file an expense", "let me show you how I do it", "I'll show you how to export the numbers",
            "I'm going to teach you how I book a room", "Let me teach you a new skill", "can I show you a task", "learn how I do my timesheet", "learn this from me",
            "please observe me while I sort these files", "see how I do this one"
        ] { XCTAssertTrue(ShowingOrders.starts(said), said) }
    }

    func testItDoesNotStart() {
        for said in [
            "watch me by Jason Derulo", "watch the news", "watch this video", "show me how to export the numbers", "can you show me how you do that", "teach me how to juggle",
            "tell me when the download is done", "keep an eye on the build", "learn more about sourdough", "open the watch app", "did I show you how to do it",
            "send Anna watch me later", "make a skill called gym time", "look up flights to Lisbon", "see what is on my calendar"
        ] { XCTAssertFalse(ShowingOrders.starts(said), said) }
    }

    func testOtherWordsLeaveItToTheModel() {
        for said in ["remember what I'm about to do", "copy what I do now", "record my steps for this", "follow along while I do the taxes"] {
            XCTAssertFalse(ShowingOrders.starts(said), said)
            XCTAssertTrue(ShowingOrders.mayStart(said), said)
        }
    }

    func testWhileItWatches_AFewWordsAreForIt() {
        let orders: [(String, ShowingOrder)] = [
            ("done", .done), ("Okay, I'm done.", .done), ("that's it", .done), ("and that was it", .done), ("That's everything, thanks", .done), ("stop watching", .done),
            ("all finished now", .done), ("that is all for now, thank you", .done), ("Benson, you can stop now", .done), ("pause", .pause), ("hold on a second", .pause),
            ("don't watch this", .pause), ("wait", .pause), ("okay go on", .goOn), ("continue", .goOn), ("you can watch again", .goOn), ("cancel that", .drop),
            ("never mind", .drop), ("forget it", .drop), ("let's start over", .again), ("start again from the beginning", .again)
        ]
        for (said, order) in orders { XCTAssertEqual(ShowingOrders.read(said), order, said) }
    }

    func testEverythingElseIsARemark() {
        for said in [
            "I'm done with Anna's mail, now Tom's", "I always pick the newest one", "scratch that, wrong button", "then I stop the timer", "this is the important part",
            "wait for the green tick here", "never send it before Friday", "click on finish order when it's complete", "this is my list", "if it says cancel, press that",
            "I forget the name of this one every time"
        ] { XCTAssertNil(ShowingOrders.read(said), said) }
    }

    // MARK: - The keys and the mouse

    func testWhichLetterWasTypedIsNeverTold() {
        let letter = HandMove.ofKey("p", writes: true, command: [], shift: true, time: 5)
        XCTAssertEqual(letter?.kind, .typed)
        XCTAssertEqual(letter?.keys, [])
        XCTAssertEqual(HandMove.ofKey("backspace", writes: true, command: [], shift: false, time: 5)?.kind, .typed)
        XCTAssertEqual(HandMove.ofKey("t", writes: true, command: ["cmd"], shift: false, time: 5)?.keys, ["cmd", "t"])
        XCTAssertEqual(HandMove.ofKey("tab", writes: false, command: [], shift: true, time: 5)?.keys, ["shift", "tab"])
        XCTAssertEqual(HandMove.ofKey("f5", writes: false, command: [], shift: false, time: 5)?.keys, ["f5"])
        XCTAssertNil(HandMove.ofKey(nil, writes: false, command: [], shift: true, time: 5))
    }

    func testAButtonThatIsLetGoElsewhereHasDragged() {
        let told = Told()
        var teller = HandTeller { told.moves.append($0) }
        teller.down(CGPoint(x: 10, y: 10), isRight: false, time: 1)
        teller.up(CGPoint(x: 13, y: 10), time: 2)
        teller.down(CGPoint(x: 10, y: 10), isRight: false, time: 3)
        teller.up(CGPoint(x: 200, y: 10), time: 4)
        teller.wheel(0, time: 5)
        teller.wheel(-2, time: 6)
        XCTAssertEqual(told.moves.map(\.kind), [.press, .press, .drag, .scroll])
        XCTAssertEqual(told.moves[2].to, CGPoint(x: 200, y: 10))
    }

    private final class Told: @unchecked Sendable { var moves: [HandMove] = [] }

    // MARK: - A person at a desk

    /// What they do comes with the pauses that people make.
    private final class Person: ShownScreen, @unchecked Sendable {
        var now = 100_000
        var app = "Mail", title = "Inbox", label = "", value = ""
        var pid: pid_t = 7
        var page: String?, bar: String?
        var hasField = false, isSecret = false
        var things: [String: ShownHit] = [:]
        var nodes: [AXNodeSnapshot] = []
        var texts: [AXNodeSnapshot] = []
        var drawn: [String: String] = [:]
        var fieldReads = 0

        func front() async -> ShownApp? { ShownApp(pid: pid, name: app) }
        func at(_ point: CGPoint) async -> ShownHit? { things[Self.place(point)] }
        func isBenson(_ pid: pid_t) -> Bool { pid == 1 }
        func isHidden(_ app: ShownApp) async -> Bool { app.name == "Bank" }
        func isPrivateField() async -> Bool { isSecret }
        func field() async -> ShownField? {
            fieldReads += 1
            return hasField && !isSecret ? ShownField(value: value, label: label) : nil
        }
        func addressBar(_ app: ShownApp) async -> String? { bar }
        func window(_ app: ShownApp) async -> String { title }
        func address(_ app: ShownApp) async -> String? { page }
        func controls() async -> ShownControls? { ShownControls(pid: pid, elements: nodes, anchors: texts) }
        func words(at point: CGPoint) async -> String? { drawn[Self.place(point)] }
        static func place(_ point: CGPoint) -> String { "\(Int(point.x)),\(Int(point.y))" }

        func thing(_ x: Int, _ y: Int, _ name: String, role: String = "AXButton", app: String? = nil, pid: pid_t? = nil, isContainer: Bool = false) {
            things["\(x),\(y)"] = ShownHit(app: ShownApp(pid: pid ?? self.pid, name: app ?? self.app), role: role, title: name, isContainer: isContainer)
        }

        func row(_ y: Int, _ words: [String], button: String) {
            for (i, word) in words.enumerated() {
                texts.append(AXNodeSnapshot(id: -1 - texts.count, role: "StaticText", title: word, value: nil, x: 20 + i * 180, y: y, w: 120, h: 24))
            }
            nodes.append(AXNodeSnapshot(id: nodes.count + 1, role: "Button", title: button, value: nil, x: 400, y: y, w: 80, h: 24))
        }
    }

    private var person = Person()
    private var task: ShownTask!

    private func begin(_ setUp: (Person) -> Void = { _ in }) async {
        person = Person()
        setUp(person)
        task = ShownTask(screen: person, now: { [person] in person.now })
        await task.begin()
    }

    private func wait(_ ms: Int) async {
        let until = person.now + ms
        while let next = task.nextLookIn, person.now + next <= until {
            person.now += max(1, next)
            await task.look()
        }
        person.now = until
    }

    private func press(_ x: Int, _ y: Int, then ms: Int = 900) async {
        await task.take(HandMove(kind: .press, time: person.now, at: CGPoint(x: x, y: y)))
        await wait(ms)
    }

    private func key(_ keys: String...) async {
        await task.take(HandMove(kind: .keys, time: person.now, keys: keys))
        await wait(700)
    }

    /// One key after the other, as fast as people type.
    private func write(_ text: String, each: Int = 90, then ms: Int = 600) async {
        for c in text {
            await task.take(HandMove(kind: .typed, time: person.now))
            if person.bar != nil { person.bar?.append(c) } else { person.value.append(c) }
            await wait(each)
        }
        await wait(ms)
    }

    private func notes() async -> [String] {
        await task.end()
        return task.inWords().components(separatedBy: "\n")
    }

    private func everything() async -> String { await notes().joined(separator: "\n") + task.forModel() }

    // MARK: - The notes

    func testAMessageIsNotedStepByStep_WithWhatWasSaidMeanwhile() async {
        await begin()
        person.thing(10, 10, "New mail")
        person.thing(50, 50, "To", role: "AXTextField")
        await press(10, 10)
        (person.hasField, person.label) = (true, "To")
        await press(50, 50)
        await write("anna")
        task.say("I always send it to Anna")
        await key("tab")
        (person.label, person.value) = ("Subject", "")
        await wait(500)
        await write("Weekly report")
        await key("cmd", "enter")
        let lines = await notes()
        XCTAssertEqual(task.steps.map(\.op), ["press", "press", "fill", "key", "fill", "hotkey"], lines.joined(separator: "\n"))
        guard task.steps.count == 6 else { return }
        XCTAssertEqual(task.steps[2].text, "anna")
        XCTAssertEqual(task.steps[4].label, "Subject")
        XCTAssertEqual(lines[0], "In Mail:")
        XCTAssertTrue(lines.contains("You said: \u{201C}I always send it to Anna\u{201D}"))
        XCTAssertTrue(task.forModel().contains("Weekly report"))
    }

    func testAFieldThatHadTextOnlyGivesWhatWasAdded() async {
        await begin { ($0.hasField, $0.label, $0.value) = (true, "Notes", "Monday\nTuesday\n") }
        await write("Wednesday")
        _ = await notes()
        XCTAssertEqual(task.steps.map(\.op), ["type_text"])
        XCTAssertEqual(task.steps.first?.text, "Wednesday")
    }

    func testReturnRightAfterTheLastLetter_StillGivesTheText_AlsoWhenTheFieldIsEmptiedByIt() async {
        await begin { ($0.hasField, $0.label) = (true, "Message") }
        await write("see you at noon", each: 100, then: 0)
        person.value = ""
        await key("enter")
        _ = await notes()
        XCTAssertTrue(task.steps.first?.text?.hasPrefix("see you at noo") == true, "\(task.steps)")
        XCTAssertEqual(task.steps.last?.key, "enter")
    }

    func testAPasswordIsNeverRead() async {
        await begin { ($0.hasField, $0.isSecret, $0.label) = (true, true, "Password") }
        person.thing(10, 10, "Password", role: "AXTextField")
        await press(10, 10)
        let before = person.fieldReads
        await write("hunter2hunter2")
        await key("enter")
        let all = await everything()
        XCTAssertFalse(all.contains("hunter2"))
        XCTAssertTrue(task.steps.contains { $0.op == "secret" }, all)
        XCTAssertEqual(person.fieldReads, before)
    }

    func testWhereBensonDoesNotLook_NothingIsNotedButThatSomethingWasDone() async {
        await begin { ($0.app, $0.hasField) = ("Bank", true) }
        person.thing(10, 10, "Account 12345")
        await press(10, 10)
        await write("4000 euros")
        let all = await everything()
        for word in ["12345", "4000", "Bank"] { XCTAssertFalse(all.contains(word), all) }
        XCTAssertEqual(task.lines.count, 1)
    }

    func testBensonsOwnBarIsNoPartOfTheTask() async {
        await begin()
        person.thing(5, 5, "Pause", app: "Benson", pid: 1)
        await press(5, 5)
        XCTAssertEqual(task.count, 0)
    }

    /// `open_url` refuses these, so a skill with one would stop at its first step.
    func testWhatIsNoPageOfTheWebIsPutInWords() {
        let cases: [(String, String?)] = [
            ("file:///srv/forms/new%20order.html", "open the file /srv/forms/new order.html"), ("chrome://downloads/", "open chrome://downloads/"),
            ("https://weather.example/today", nil), ("weather.example/a:/b", nil), ("localhost:3000/", nil),
        ]
        for (address, words) in cases {
            guard case .step(let step) = SkillStepBuilder.build(ActionStep(op: "open_url", url: address)) else { XCTFail(address); continue }
            XCTAssertEqual(step.op, words == nil ? "open_url" : "look", address)
            XCTAssertEqual(words == nil ? step.url : step.command, words ?? address)
        }
    }

    func testAnAddressIsNotedAsThePageItLedTo() async {
        await begin { ($0.app, $0.page, $0.bar) = ("Safari", "https://start.example/", "") }
        await write("wea")
        await task.take(HandMove(kind: .keys, time: person.now, keys: ["enter"]))
        person.bar = nil
        await wait(1_000)
        person.page = "https://weather.example/today"
        await wait(2_000)
        _ = await notes()
        XCTAssertEqual(task.steps.map(\.op), ["open_url"])
        XCTAssertEqual(task.steps.first?.url, "https://weather.example/today")
        XCTAssertEqual(task.steps.first?.asked, true)
    }

    func testTwoPressesAreADoubleClick_AndADragSaysFromWhereToWhere() async {
        await begin { $0.app = "Finder" }
        person.thing(10, 10, "report.pdf", role: "AXImage")
        person.thing(200, 200, "Archive", role: "AXImage")
        await press(10, 10, then: 150)
        await press(10, 10)
        XCTAssertEqual(task.steps.map(\.op), ["double_click"])
        await press(10, 10, then: 200)
        await task.take(HandMove(kind: .drag, time: person.now, at: CGPoint(x: 10, y: 10), to: CGPoint(x: 200, y: 200)))
        _ = await notes()
        XCTAssertEqual(task.steps.last?.command, "drag \u{201C}report.pdf\u{201D} to \u{201C}Archive\u{201D}")
    }

    func testAnotherAppInFrontIsAStep_UnlessAPressInItBroughtItThere() async {
        await begin()
        person.thing(10, 10, "New mail")
        await press(10, 10)
        (person.app, person.pid) = ("Numbers", 8)
        await key("ctrl", "2")
        person.thing(30, 30, "Save")
        await press(30, 30)
        _ = await notes()
        XCTAssertEqual(task.steps.map(\.op), ["press", "hotkey", "open_app", "press"])
        XCTAssertEqual(task.steps.first { $0.op == "open_app" }?.target, "Numbers")
    }

    func testOneOfSeveralButtonsOfTheSameName_IsNotedWithItsRow() async {
        await begin {
            $0.app = "Books"
            $0.row(100, ["Anna Weber", "09 Dec"], button: "Bill")
            $0.row(140, ["Lerato Dube", "28 Dec"], button: "Bill")
        }
        person.thing(420, 150, "Bill")
        await press(420, 150)
        let lines = await notes()
        XCTAssertEqual(lines.last, "1. Click \u{201C}Bill\u{201D} (in the row \u{201C}Lerato Dube\u{201D}, \u{201C}28 Dec\u{201D})")
        XCTAssertTrue(task.forModel().contains("28 Dec"))
    }

    func testAButtonThatIsGoneTheMomentItIsPressed_IsStillNotedWithItsRow() async {
        await begin {
            $0.app = "Books"
            $0.row(100, ["Anna Weber"], button: "Bill")
            $0.row(140, ["Lerato Dube"], button: "Bill")
        }
        person.thing(420, 150, "", role: "AXGroup", isContainer: true)
        await press(420, 150)
        let lines = await notes()
        XCTAssertEqual(lines.last, "1. Click \u{201C}Bill\u{201D} (in the row \u{201C}Lerato Dube\u{201D})")
        XCTAssertEqual(task.steps.first?.near, "Lerato Dube")
    }

    func testWhereAnAppNamesNothing_TheWordsOnTheScreenAreTheName() async {
        await begin { $0.app = "Game" }
        person.thing(10, 10, "", role: "AXGroup", isContainer: true)
        person.drawn["10,10"] = "Play"
        await press(10, 10)
        await press(300, 300)
        _ = await notes()
        XCTAssertEqual(task.steps.first?.label, "Play")
        XCTAssertEqual(task.steps.last?.op, "look")
    }

    func testWhatWasPastedIsInTheNote_AndAKeyIsNot() async {
        let secret = "sk-ant-" + "api03-" + String(repeating: "aB3dE5fG7h", count: 9)
        await begin { ($0.hasField, $0.label) = (true, "Search") }
        await task.take(HandMove(kind: .keys, time: person.now, keys: ["cmd", "v"]))
        person.value = "invoice 2041"
        await wait(800)
        person.value = ""
        await wait(500)
        await task.take(HandMove(kind: .scroll, time: person.now, turns: -2))
        await wait(500)
        await task.take(HandMove(kind: .keys, time: person.now, keys: ["cmd", "v"]))
        person.value = secret
        await wait(800)
        let all = await everything()
        XCTAssertTrue(all.contains("invoice 2041"), all)
        XCTAssertFalse(all.contains(secret))
    }

    func testScrollingAndTheSameKeyAgainAreOneLine() async {
        await begin()
        for _ in 0..<5 {
            await task.take(HandMove(kind: .scroll, time: person.now, turns: -1))
            await wait(80)
        }
        for _ in 0..<3 { await key("down") }
        XCTAssertEqual(task.lines.count, 2)
        XCTAssertEqual(task.lines.first?.step?.dy, -5)
        XCTAssertEqual(task.lines.last?.times, 3)
        XCTAssertEqual(task.steps.count, 4)
    }

    func testWhileItIsPausedNothingIsTaken() async {
        person = Person()
        for (at, name) in [(10, "First"), (20, "Private"), (30, "Second")] { person.thing(at, at, name) }
        func now() -> Int { Int(ProcessInfo.processInfo.systemUptime * 1000) }
        var counts: [Int] = []
        let showing = Showing(ShownTask(screen: person, now: now), changed: { counts.append($0) }, forgotten: {})
        showing.take(HandMove(kind: .press, time: now(), at: CGPoint(x: 10, y: 10)))
        showing.isPaused = true
        showing.take(HandMove(kind: .press, time: now(), at: CGPoint(x: 20, y: 20)))
        showing.say("this is not for you")
        showing.isPaused = false
        showing.take(HandMove(kind: .press, time: now() + 5_000, at: CGPoint(x: 30, y: 30)))
        let shown = await showing.end()
        XCTAssertEqual(shown.steps.map(\.label), ["First", "Second"])
        XCTAssertEqual(shown.remarks, [])
        XCTAssertTrue(counts.contains(2))
    }

    // MARK: - From the first word to the lesson

    @MainActor private final class Hands { var take: HandWatch.Taker? }

    /// A desk with nobody at it: no tap, no bar, no model.
    private func quietDesk(yes: Bool, cards: @escaping (SafetyRisk) -> Void, learned: @escaping @MainActor (String) -> Void) -> (ShowingDesk, SkillAssistant, Hands) {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-watch-\(UUID().uuidString)")
        addTeardownBlock { try? FileManager.default.removeItem(at: folder) }
        let skills = SkillAssistant(store: SkillStore(fileURL: folder.appendingPathComponent("skills.json")), recorder: SkillRecorder())
        let desk = ShowingDesk()
        let hands = Hands()
        desk.makeScreen = { [person] in person }
        desk.watchHands = { hands.take = $0; return true }
        desk.leaveHands = { hands.take = nil }
        desk.isForBenson = { _ in false }
        desk.keepListening = {}
        desk.skills = skills
        desk.confirm = { cards($0); return yes }
        desk.learn = learned
        return (desk, skills, hands)
    }

    private func until(_ isSo: () -> Bool) async {
        for _ in 0..<400 where !isSo() { try? await Task.sleep(for: .milliseconds(10)) }
    }

    func testTheNotesAreShownFirst_AndGoToTheModelAfterAYes() async {
        person = Person()
        person.thing(10, 10, "New mail")
        var cards: [SafetyRisk] = [], commands: [String] = []
        let (desk, skills, hands) = quietDesk(yes: true, cards: { cards.append($0) }, learned: { commands.append($0) })
        let reply = desk.begin("watch me write a mail")
        XCTAssertTrue(reply.hasPrefix("I'm watching."), reply)
        XCTAssertEqual(AppState.shared.showing, ShowingSign())
        XCTAssertTrue(skills.isDescribing("scroll down"), "nothing is begun early while the user shows a task")
        XCTAssertEqual(desk.begin("watch me"), "I'm watching already.")
        hands.take?(HandMove(kind: .press, time: Int(ProcessInfo.processInfo.systemUptime * 1000), at: CGPoint(x: 10, y: 10)))
        desk.take("I always start here")
        await until { AppState.shared.showing?.steps == 1 }
        desk.take("that's it")
        await until { !commands.isEmpty }
        XCTAssertNil(AppState.shared.showing)
        XCTAssertTrue(hands.take == nil, "the hands are left alone again")
        XCTAssertEqual(cards.map(\.summary), ["Learn this task?"])
        XCTAssertTrue(cards.first?.fullPayload?.contains("Click \u{201C}New mail\u{201D}") == true)
        XCTAssertTrue(cards.first?.fullPayload?.contains("I always start here") == true)
        XCTAssertEqual(commands, [SkillAssistant.learnCommand])
        XCTAssertTrue(skills.isLearning(SkillAssistant.learnCommand))
        XCTAssertTrue(skills.note(for: SkillAssistant.learnCommand)?.contains("<shown_task>") == true)
    }

    func testANoThrowsTheNotesAway() async {
        person = Person()
        person.thing(10, 10, "New mail")
        var cards = 0, commands = 0
        let (desk, skills, hands) = quietDesk(yes: false, cards: { _ in cards += 1 }, learned: { _ in commands += 1 })
        _ = desk.begin("watch me")
        hands.take?(HandMove(kind: .press, time: Int(ProcessInfo.processInfo.systemUptime * 1000), at: CGPoint(x: 10, y: 10)))
        await until { AppState.shared.showing?.steps == 1 }
        desk.tell(.done)
        await until { cards == 1 }
        await until { AppState.shared.replyText?.contains("threw the notes away") == true }
        XCTAssertEqual(commands, 0)
        XCTAssertFalse(skills.hasLesson)
        XCTAssertFalse(desk.isOn)
    }

    func testWithoutTheRightsToSeeHands_ItSaysSo() {
        let (desk, _, _) = quietDesk(yes: true, cards: { _ in }, learned: { _ in })
        desk.watchHands = { _ in false }
        XCTAssertTrue(desk.begin("watch me").contains("Accessibility"))
        XCTAssertFalse(desk.isOn)
        XCTAssertNil(AppState.shared.showing)
    }

    // MARK: - The sign and the shortcut

    func testTheBarSaysItAllTheWhile() {
        XCTAssertEqual(ShowingSign().text, "Watching you")
        XCTAssertEqual(ShowingSign(steps: 1).text, "Watching, 1 step")
        XCTAssertEqual(ShowingSign(steps: 5).text, "Watching, 5 steps")
        XCTAssertEqual(ShowingSign(steps: 5, isPaused: true).text, "Not watching")
        func mode(typing: Bool = false, asking: Bool = false, undo: Bool = false) -> UnifiedBarDisplayMode {
            StatusPillController.resolvedUnifiedBarMode(
                isTyping: typing, isSteeringTyping: false, alwaysShowCommandBar: false, phase: .sleeping, isSessionAwake: true, isListeningEnabled: true, isPausedForLock: false,
                hasPendingConfirmation: asking, isScreenRecording: false, recordingCountdown: nil, canUndoLastTask: undo, errorPillLabel: nil, pausedByUserTakeover: false,
                isGuideActive: false, isBeingShown: true
            )
        }
        XCTAssertEqual(mode(), .showing)
        XCTAssertEqual(mode(undo: true), .showing)
        XCTAssertEqual(mode(typing: true), .typing(isSteering: false))
        XCTAssertEqual(mode(asking: true), .working)
        XCTAssertFalse(StatusPillController.fitsNotch(mode: .showing, isPaused: false, hasError: false, isGuiding: false))
        XCTAssertGreaterThanOrEqual(StatusPillController.fullBarWidth(mode: .showing, notchWidth: 185, isPaused: false, isNotchWide: true), StatusPillController.showingRowWidth)
    }

    func testTheShortcutNeverEndsIt() {
        var now = TalkShortcut.Situation()
        now.isOpenMicOn = true
        XCTAssertEqual(TalkShortcut.act(now), .stopListening)
        now.isBeingShown = true
        XCTAssertEqual(TalkShortcut.act(now), .nothing)
        now.isHearingCommand = true
        XCTAssertEqual(TalkShortcut.act(now), .nothing)
        now.hasHeardWords = true
        XCTAssertEqual(TalkShortcut.act(now), .finish)
    }
}
