import XCTest
@testable import JarvisCore

/// A name that was misheard once is heard right after it was typed or spelled.
@MainActor final class OwnWordsTests: XCTestCase {
    private let suite = "benson-own-words-tests"
    private func words() -> OwnWords {
        UserDefaults(suiteName: suite)?.removePersistentDomain(forName: suite)
        return OwnWords(defaults: UserDefaults(suiteName: suite) ?? .standard)
    }

    override func tearDown() async throws { UserDefaults(suiteName: suite)?.removePersistentDomain(forName: suite) }

    func testTypingItRightTeachesIt() {
        let own = words()
        own.heard("Write to can vero about the invoice.", now: 10)
        own.typed("write to Kanvero about the invoice", now: 30)
        XCTAssertEqual(own.words, [.init(word: "Kanvero", heard: ["can vero"])])
        XCTAssertEqual(own.corrected("Ask can vero, please."), "Ask Kanvero, please.")
        XCTAssertEqual(own.corrected("Open can vero.", exactly: true), "Open Kanvero.")
        XCTAssertEqual(own.corrected("ask kan varo"), "ask Kanvero", "and what sounds like it")
        XCTAssertEqual(OwnWords(defaults: UserDefaults(suiteName: suite) ?? .standard).names, ["Kanvero"], "it is kept")
    }

    func testSpellingItTeachesIt() {
        XCTAssertEqual(OwnWords.spelled(in: "No, it's K-A-N-V-E-R-O."), "Kanvero")
        XCTAssertEqual(OwnWords.spelled(in: "it is k a n v e r o"), "Kanvero")
        XCTAssertNil(OwnWords.spelled(in: "Is a U S site open?"))
        XCTAssertNil(OwnWords.spelled(in: "I need a plan"))
        let own = words()
        own.heard("Tell zy lo I'm late", now: 10)
        own.heard("X Y L O", now: 20)
        XCTAssertEqual(own.names, [], "a different first sound is no match")
        own.heard("Tell hen vero I'm late", now: 30)
        own.heard("H E N V E R I O", now: 40)
        XCTAssertEqual(own.words, [.init(word: "Henverio", heard: ["hen vero"])])
    }

    func testOtherWordsTeachNothing() {
        let own = words()
        own.heard("Open Brave", now: 10)
        own.typed("open Figma", now: 12)
        own.typed("what is a good name for a cat", now: 14)
        XCTAssertEqual(own.words, [])
        own.heard("Write to can vero", now: 20)
        own.typed("Kanvero", now: 20 + OwnWords.correctionSeconds + 1)
        XCTAssertEqual(own.words, [], "much later it is about something else")
    }

    /// An everyday word stays what it is, and so does every word that tells Benson what to do.
    func testEverydayWordsAreNeverReplaced() {
        let own = words()
        own.heard("Text pepper", now: 10)
        own.typed("text Peppar", now: 12)
        XCTAssertEqual(own.words, [.init(word: "Peppar")])
        XCTAssertEqual(own.corrected("Add pepper to the list"), "Add pepper to the list")
        XCTAssertNil(OwnWords.misheard("Stopp", in: "stop", isSpelled: true))
        for said in ["stop", "yes", "allow", "cancel", "send it"] { XCTAssertEqual(own.corrected(said), said) }
    }

    func testOneThingHeardMeansOneName() {
        let own = words()
        own.add("Kanvero", heard: "can vero")
        own.add("Canvaro", heard: "can vero")
        XCTAssertEqual(own.words, [.init(word: "Kanvero"), .init(word: "Canvaro", heard: ["can vero"])])
        own.add("kanvero")
        XCTAssertEqual(own.names, ["Canvaro", "kanvero"], "spelled the way it was written last")
        own.remove("kanvero")
        own.add("  ")
        XCTAssertEqual(own.names, ["Canvaro"])
        for i in 0..<250 { own.add("Name\(i)x") }
        XCTAssertEqual(own.words.count, OwnWords.most)
    }

    /// It runs between the last word of a command and the start of the work, so it must not be felt, also with a full list.
    func testAFullListCostsNoTime() {
        let own = words()
        for i in 0..<OwnWords.most { own.add("Qor\(i)vexa", heard: "core \(i) vexer") }
        let said = "Open the calendar and write to core 7 vexer that we meet on Tuesday at three in the small room next to the stairs and bring the report"
        var times: [Double] = []
        for _ in 0..<15 {
            let start = ProcessInfo.processInfo.systemUptime
            XCTAssertTrue(own.corrected(said).contains("Qor7vexa"))
            times.append((ProcessInfo.processInfo.systemUptime - start) * 1000)
        }
        let usual = times.sorted()[7]
        print("OWN WORDS: \(usual) ms with \(OwnWords.most) names")
        XCTAssertLessThan(usual, 60)
    }
}
