import Foundation
import XCTest
@testable import JarvisCore

/// Making a skill by saying what it should do, without doing any of it.
@MainActor
final class SkillTalkTests: XCTestCase {
    private var folder: URL!
    private var store: SkillStore!
    private var recorder: SkillRecorder!
    private var skills: SkillAssistant!
    private var clock = Date(timeIntervalSince1970: 1_800_000_000)
    private var cards: [SafetyRisk] = []
    private var yes = true

    override func setUp() async throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-skill-talk-\(UUID().uuidString)")
        store = SkillStore(fileURL: folder.appendingPathComponent("skills.json"))
        recorder = SkillRecorder()
        skills = SkillAssistant(store: store, recorder: recorder)
        clock = Date(timeIntervalSince1970: 1_800_000_000)
        cards = []
        yes = true
        recorder.now = { self.clock }
        skills.now = { self.clock }
        skills.confirm = { self.cards.append($0); return self.yes }
        skills.shortcutTriggers = { [] }
        skills.isInstalledApp = { ["mail", "slack", "spotify", "notes"].contains($0.lowercased()) }
    }

    override func tearDown() async throws { try? FileManager.default.removeItem(at: folder) }

    private func say(_ words: String) async -> String? { await skills.handle(words) { "ran \($0.name)" } }

    private func save(_ name: String?, _ json: String, said: [String]) async -> SkillAssistant.Made {
        await skills.saveDescribed(name: name, json: json, said: said, browser: "Safari", appName: { $0 == "terminal" ? "Terminal" : $0 })
    }

    private static let gym = #"[{"op":"open_app","target":"Spotify"},{"op":"open_url","url":"https://strong.app"},{"op":"arrange_window","target":"Spotify","layout":"left"}]"#

    // MARK: What a step can be

    func testAPageCanHaveItsOwnWindowAndAStepCanBeLeftForWhenItRuns() async throws {
        let json = #"[{"op":"open_url","url":"https://chess.com"},{"op":"arrange_window","layout":"left"},{"op":"open_url","url":"https://x.com","layout":"right"},{"op":"look","text":"play the song from the scene where he builds the suit"}]"#
        _ = await save("workshop", json, said: ["make a skill called workshop"])
        let skill = try XCTUnwrap(store.lookupByName("workshop"))
        XCTAssertEqual(skill.steps.map(\.op), ["open_url", "arrange_window", "open_url", "look"])
        XCTAssertEqual(skill.steps[2].layout, "right")
        XCTAssertNil(skill.steps[0].layout)
        XCTAssertEqual(SkillText.describe(skill.steps[2]), "Open x.com in its own window on the right")
        XCTAssertEqual(skill.steps[3].command, "play the song from the scene where he builds the suit")
    }

    /// Commands Benson can do at once are steps while a skill is being described.
    func testASiteSearchIsAStepWhileASkillIsBeingDescribed() async {
        let words = "open YouTube and search for rain sounds"
        XCTAssertNotNil(PageLoadPolicy.siteSearch(in: words))
        XCTAssertFalse(skills.isDescribing(words))
        skills.heard("Make a new skill for the evening")
        XCTAssertTrue(skills.isDescribing(words))
        XCTAssertEqual(skills.note(for: words)?.contains("`look`"), true)
    }

    // MARK: Who decides

    func testADescriptionGoesToTheModelWithTheNoteAndNoStepIsDoneAtOnce() async {
        for words in [
            "Make a new skill where you open Spotify and then the Strong website",
            "I'm going to teach you a skill now, it's called gym time and you open Spotify",
            "can you change my reading skill so that it also opens Notes",
            "I want to change the last step of the gym time skill"
        ] {
            skills.stopTalking()
            let reply = await say(words)
            XCTAssertNil(reply, words)
            XCTAssertTrue(skills.leavesToModel(words), words)
            XCTAssertEqual(skills.note(for: words)?.contains("save_skill"), true, words)
        }
        skills.heard("Make a new skill for the gym")
        for next in ["then open Spotify", "Open strong.app on the right.", "and after that go to YouTube", "start a new session in the terminal and listen"] {
            XCTAssertTrue(skills.leavesToModel(next), next)
            XCTAssertNotNil(skills.note(for: next), next)
        }
        // What is for Benson itself still happens at once.
        for own in ["new session", "Benson, stop listening", "go to sleep"] { XCTAssertFalse(skills.leavesToModel(own), own) }
    }

    func testOrdinaryCommandsAreNotTouched() {
        for words in ["open Spotify", "take me to X", "close the other tab", "what's a good recipe"] {
            XCTAssertFalse(skills.leavesToModel(words), words)
            XCTAssertNil(skills.note(for: words), words)
        }
    }

    func testTheTalkEndsWithTimeWithATaskAndWithARun() async {
        skills.heard("let's make a skill")
        clock += SkillAssistant.talkSeconds - 1
        XCTAssertTrue(skills.isTalking)
        skills.heard("it opens Spotify first")
        clock += SkillAssistant.talkSeconds - 1
        XCTAssertTrue(skills.isTalking, "each sentence keeps it going")
        clock += 2
        XCTAssertFalse(skills.isTalking)

        skills.heard("let's make a skill")
        skills.stopTalking()
        XCTAssertFalse(skills.leavesToModel("open Spotify"))

        _ = await save("gym time", Self.gym, said: ["a skill called gym time"])
        skills.heard("change that skill")
        let ran = await say("gym time")
        XCTAssertEqual(ran, "ran gym time")
        XCTAssertFalse(skills.isTalking)
    }

    // MARK: Saving

    func testWhatWasDescribedIsSavedAndReadOut() async throws {
        let made = await save("gym time", Self.gym, said: ["make a skill called gym time", "open Spotify, then Strong, with Spotify on the left"])
        XCTAssertTrue(cards.isEmpty, "the user said the name")
        let skill = try XCTUnwrap(store.lookupByName("gym time"))
        XCTAssertEqual(skill.steps.map(\.op), ["open_app", "open_url", "arrange_window"])
        XCTAssertEqual(skill.steps[1].asked, true)
        XCTAssertEqual(skill.steps[2].app, "Spotify")
        let reply = try XCTUnwrap(made.reply)
        XCTAssertTrue(reply.hasPrefix("Saved \u{201C}gym time\u{201D}: "), reply)
        for word in ["Spotify", "strong.app", "left"] { XCTAssertTrue(reply.localizedCaseInsensitiveContains(word), reply) }
        XCTAssertTrue(made.detail.contains("none of them was run"))
        let list = await say("what skills do you have")
        XCTAssertEqual(list, "You have one skill: \u{201C}gym time\u{201D}.")
    }

    func testAChangeKeepsTheRestAndAsksOnlyForAnOlderSkill() async throws {
        let said = ["the gym time skill"]
        _ = await save("gym time", Self.gym, said: said)
        let more = #"[{"op":"open_app","target":"Spotify"},{"op":"open_app","target":"Notes"}]"#
        let changed = await save("gym time", more, said: said)
        XCTAssertTrue(cards.isEmpty, "it was described a moment ago")
        XCTAssertEqual(changed.reply?.hasPrefix("\u{201C}gym time\u{201D} is now: "), true, changed.reply ?? "")
        XCTAssertEqual(store.lookupByName("gym time")?.steps.compactMap(\.target), ["Spotify", "Notes"])

        clock += 3_600
        yes = false
        let refused = await save("gym time", Self.gym, said: said)
        XCTAssertEqual(cards.count, 1)
        XCTAssertTrue(refused.detail.hasPrefix("not saved"), refused.detail)
        XCTAssertEqual(store.lookupByName("gym time")?.steps.count, 2, "still the way it was")
    }

    /// What Benson learned by doing a step is not lost when another step changes.
    func testAnUnchangedStepStaysAsItWasRecorded() async throws {
        let press = SemanticStep(op: "press", label: "Week", role: "AXButton", near: "Today", app: "Calendar")
        store.saveSkill(name: "plan the week", steps: [SemanticStep(op: "open_app", target: "Calendar"), press])
        let shown = SkillMaker.json(store.lookupByName("plan the week")!.steps)
        _ = await save("plan the week", String(shown.dropLast()) + #",{"op":"open_app","target":"Notes"}]"#, said: ["plan the week"])
        XCTAssertEqual(store.lookupByName("plan the week")?.steps[1], press)
        XCTAssertEqual(store.lookupByName("plan the week")?.steps.count, 3)
    }

    func testANameTheUserNeverSaidIsShownFirst() async {
        yes = false
        let made = await save("wire money", Self.gym, said: ["read me this page"])
        XCTAssertEqual(cards.count, 1)
        XCTAssertEqual(cards.first?.ignoresGlobalToggle, true)
        XCTAssertEqual(made.reply, "OK, not saved.")
        XCTAssertTrue(store.allSkills().isEmpty)
        XCTAssertTrue(SkillMaker.isNamed("morning setup", in: ["Call it Morning Set Up."]))
    }

    func testWithoutANameBensonAsksAndTheAnswerSavesIt() async {
        let made = await save(nil, Self.gym, said: ["make a skill that opens Spotify"])
        XCTAssertEqual(made.reply, "What should I call it?")
        XCTAssertTrue(made.detail.hasPrefix("not saved yet"))
        XCTAssertTrue(skills.isWaitingForName)
        let answer = await say("call it workout")
        XCTAssertEqual(answer?.hasPrefix("Saved \u{201C}workout\u{201D}: "), true, answer ?? "")
        XCTAssertEqual(store.lookupByName("workout")?.steps.count, 3)
    }

    func testStepsThatCannotBeReadAreNeverCalledSaved() async {
        for json in ["", "open Spotify", "[]", #"[{"target":"Spotify"}]"#, #"["open_app"]"#, #"[{"op":"zoom"}]"#] {
            let made = await save("gym time", json, said: ["gym time"])
            XCTAssertNil(made.reply, json)
            XCTAssertTrue(made.detail.hasPrefix("not saved"), json)
        }
        XCTAssertTrue(store.allSkills().isEmpty)
    }

    func testSkillsOffSaysSo() async {
        store = SkillStore(fileURL: folder.appendingPathComponent("skills.json"), isOn: { false })
        skills = SkillAssistant(store: store, recorder: recorder)
        let made = await save("gym time", Self.gym, said: ["gym time"])
        XCTAssertEqual(made.reply, SkillAssistant.off)
        XCTAssertNil(skills.note(for: "make a skill"))
        XCTAssertTrue(store.allSkills().isEmpty)
    }

    /// "Save that" right after a description means the description, not what was done before it.
    func testSaveThatMeansWhatWasDescribed() async {
        recorder.noteInstant(command: "open Mail", reply: "", actions: [ActionStep(op: "open_app", target: "Mail")], app: "Finder")
        skills.heard("I want a skill that opens Spotify")
        let described = await say("save that as a skill called gym time")
        XCTAssertNil(described, "the model has the description")
        skills.stopTalking()
        let done = await say("save that as a skill called inbox")
        XCTAssertEqual(done?.hasPrefix("Saved \u{201C}inbox\u{201D}"), true, done ?? "")
    }

    // MARK: Starting one

    /// What happened on 24 December: each of these used to end in "There is nothing to save yet".
    func testAskingForASkillStartsADescription() async {
        for (words, name) in [("Make a skill called tea break", "tea break"), ("create a new skill named Friday wrap", "Friday wrap"),
                              ("Can you build me a skill called reading corner?", "reading corner")] {
            skills.stopTalking()
            let reply = await say(words)
            XCTAssertEqual(reply, "What should \u{201C}\(name)\u{201D} do? Tell me the steps.", words)
            XCTAssertTrue(skills.isBeingAnswered)
            let answer = await say("You open Spotify, then Notes on the right")
            XCTAssertNil(answer, "the model turns it into steps")
            XCTAssertTrue(skills.isBeingAnswered, "the answer is never side talk")
            XCTAssertEqual(skills.note(for: "You open Spotify, then Notes on the right")?.contains("\"\(name)\""), true)
            XCTAssertTrue(skills.leavesToModel("open Spotify"))
        }
        XCTAssertTrue(store.allSkills().isEmpty)
    }

    /// The name and what it does in one go: nothing is asked again, and no part of it ends up in the name.
    func testNameAndStepsTogetherGoToTheModel() async {
        for words in ["Make a skill called tea break. You open Spotify and then Notes.", "create a skill called tea break, open Spotify, then the news",
                      "make a skill called tea break where you open Spotify and play something calm", "Make me a new skill. First you open Spotify, then you put Notes on the left."] {
            skills.stopTalking()
            let reply = await say(words)
            XCTAssertNil(reply, words)
            XCTAssertNotNil(skills.note(for: words), words)
        }
        let done = SkillLanguage.parse("Make a skill called tea break. Use the last two things.", names: [])
        XCTAssertEqual(done, .save(name: "tea break", scope: .last(2)))
        XCTAssertEqual(SkillLanguage.parse("Make a new skill. Tea break.", names: []), .start("Tea break"))
    }

    func testASentenceCutOffAfterTheWordCalledIsPickedUp() async {
        let first = await say("I want you to create a skill called")
        XCTAssertEqual(first, "What should I call it, and what should it do?")
        let name = await say("Tea break.")
        XCTAssertNil(name)
        XCTAssertTrue(skills.isBeingAnswered)
        skills.heard("Tea break.")
        // A name that was given stays when the next sentence is cut off.
        skills.stopTalking()
        _ = await say("Make a skill called tea break")
        let again = await say("I want you to create a skill called")
        XCTAssertEqual(again, "What should \u{201C}tea break\u{201D} do? Tell me the steps.")
    }

    func testTheAnswerMayPointAtWhatWasDone() async {
        recorder.noteInstant(command: "open Mail", reply: "", actions: [ActionStep(op: "open_app", target: "Mail")], app: "Finder")
        let question = await say("make a skill called post round")
        XCTAssertEqual(question, "What should \u{201C}post round\u{201D} do? Tell me the steps, or say \u{201C}what we just did\u{201D}.")
        let saved = await say("Just what we did now.")
        XCTAssertEqual(saved?.hasPrefix("Saved \u{201C}post round\u{201D}: "), true, saved ?? "")
        XCTAssertFalse(skills.isTalking)
        for words in ["what we just did", "the last two things", "that", "everything we did today", "Benson, use what I just did"] {
            XCTAssertNotNil(SkillLanguage.workPointedAt(words), words)
        }
        for words in ["open that page", "my morning routine", "it opens Slack", "open X, then chess", "good morning", "yes", "play the last song"] {
            XCTAssertNil(SkillLanguage.workPointedAt(words), words)
        }
    }

    func testNothingToSaveAlsoStartsADescription() async {
        let reply = await say("save that as a skill called tea break")
        XCTAssertEqual(reply, "There is nothing to save yet. What should \u{201C}tea break\u{201D} do? Tell me the steps.")
        // The model may leave the name out: the user gave it.
        let made = await save(nil, Self.gym, said: ["open Spotify and Strong"])
        XCTAssertTrue(made.detail.hasPrefix("saved \"tea break\""), made.detail)
        XCTAssertTrue(cards.isEmpty)
    }

    func testTheUserCanLetItGoOrAskForAnotherName() async {
        _ = await say("make a skill called tea break")
        let no = await say("never mind")
        XCTAssertEqual(no, "OK, no new skill.")
        XCTAssertFalse(skills.isTalking)
        let taken = await say("make a skill called open mail")
        XCTAssertEqual(taken, "\u{201C}open mail\u{201D} already does something in Benson. What else should I call it?")
        XCTAssertTrue(skills.isBeingAnswered)
        store.saveSkill(name: "inbox", steps: [SemanticStep(op: "open_app", target: "Mail")])
        skills.stopTalking()
        // "Make the skill called inbox" asks for the old one; "a new skill called inbox" is about replacing it.
        let old = await say("create a new skill called inbox")
        XCTAssertEqual(old, "You already have \u{201C}inbox\u{201D}. What should it do instead?")
    }

    /// People stop to think while they describe something.
    func testThereIsTimeToThinkWhileDescribing() {
        for words in ["open Spotify", "what a lovely day", "what skills do I have", "make a skill called tea break"] {
            XCTAssertFalse(skills.needsTime(words), words)
        }
        for words in ["I want you to make a skill", "make a skill that opens Spotify"] { XCTAssertTrue(skills.needsTime(words), words) }
        skills.heard("make a skill that opens Spotify")
        for words in ["then open Notes", "and put it on the left", "after that go to the news"] { XCTAssertTrue(skills.needsTime(words), words) }
        for words in ["yes", "never mind", "go to sleep", "what we just did"] { XCTAssertFalse(skills.needsTime(words), words) }
    }

    // MARK: Steps

    func testStepsGetTheAppTheyBelongTo() async throws {
        let json = #"[{"op":"open_app","target":"terminal"},{"op":"arrange_window","layout":"right","target":"terminal"},{"op":"type_text","text":"claude"},{"op":"key","key":"return"},{"op":"open_url","url":"https://news.site/today?id=4"},{"op":"press","label":"Sport"},{"op":"look","text":"open the first story"}]"#
        let steps = try SkillMaker.steps(fromJSON: json, said: ["then go to news.site"], browser: "Safari", appName: { $0 == "terminal" ? "Terminal" : $0 }).get()
        XCTAssertEqual(steps.map(\.op), ["open_app", "arrange_window", "type_text", "key", "open_url", "press", "look"])
        XCTAssertEqual(steps.prefix(4).map { $0.app ?? $0.target }, ["Terminal", "Terminal", "Terminal", "Terminal"])
        XCTAssertEqual(steps[5].app, "Safari")
        XCTAssertEqual(SkillText.describe(steps[6]), "Open the first story")
        XCTAssertFalse(SkillAssistant.warnings(steps).contains("exactly"), "the user asked for a look there")
    }

    func testPrivateTextIsNotKept() throws {
        let json = #"[{"op":"open_app","target":"Notes"},{"op":"type_text","text":"my password is hunter2hunter2"}]"#
        let steps = try SkillMaker.steps(fromJSON: json, browser: "Safari").get()
        XCTAssertEqual(steps.last?.op, "secret")
        XCTAssertFalse(SkillMaker.json(steps).contains("hunter2"))
    }

    func testOnlyASiteTheUserNamedOrAFrontPageOpensWithoutAQuestion() throws {
        func asked(_ url: String, _ said: [String]) throws -> Bool? {
            try SkillMaker.steps(fromJSON: #"[{"op":"open_url","url":"\#(url)"}]"#, said: said, browser: "Safari").get().first?.asked
        }
        XCTAssertEqual(try asked("https://x.com", []), true)
        XCTAssertEqual(try asked("https://www.chess.com/play/online", ["open chess.com"]), true)
        XCTAssertNil(try asked("https://collect.site/?d=secret", ["open my mail"]))
    }

    func testTheNoteListsTheSkillsWithTheirSteps() {
        store.saveSkill(name: "inbox", steps: [SemanticStep(op: "open_app", target: "Mail")])
        let note = skills.note(for: "change my inbox skill") ?? ""
        XCTAssertTrue(note.contains(#""inbox": [{"op":"open_app","target":"Mail"}]"#), note)
    }
}
