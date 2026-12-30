import CoreGraphics
import Foundation
import XCTest
@testable import JarvisCore

/// Instant answers (which commands go the fast way), the prompt rules for searching and staying quiet, and the
/// completion check that no longer doubts a send that went through.
final class QuickAnswerAndCompletionTests: XCTestCase {

    // MARK: - Classification

    func testQuestionsAnsweredFromKnowledge() {
        let answers = [
            "what are the three ways to become articulate",
            "What are the three ways to become articulate?",
            "um so what's the capital of Australia",
            "Benson, how do I become a better public speaker",
            "who was Ada Lovelace",
            "why is the sky blue",
            "how many feet are in a mile",
            "what time is it in Tokyo",
            "what's the difference between affect and effect",
            "should I learn Swift or Rust first",
            "is it going to rain tomorrow",
            "can dogs eat grapes",
            "can you explain how vaccines work",
            "could you tell me a fun fact about octopuses",
            "tell me a joke",
            "give me three tips for sleeping better",
            "explain quantum entanglement simply",
            "define serendipity",
            "translate good morning into Spanish",
            "convert 5 miles to kilometers",
            "what's 15 percent of 80",
            "write me a haiku about rain",
            "help me understand compound interest",
            "summarize the plot of Hamlet",
            "what's the best way to learn piano as an adult",
            "how do I open a terminal on a Mac",
            "what are the pros and cons of electric cars",
            "who won the world cup in 2022 and what was the score",
            "what's the weather like this weekend",
            "do you know who invented the telephone",
            "thanks",
            "thank you Benson",
            "how are you",
            "what can you do",
            "can you hear me",
            "Can you hear me all right?",
            "Benson, can you hear me?",
            "hey Benson do you still hear me okay",
            "are you hearing me now",
            "Can you understand me well?",
        ]
        for q in answers {
            XCTAssertEqual(QuickAnswerPolicy.classify(q, wakeWord: "benson"), .answer, q)
        }
    }

    func testQuestionsAboutTheScreen() {
        let screen = [
            "what's on my screen",
            "what is this",
            "what does this email say",
            "summarize this page",
            "summarize the article",
            "who is that guy",
            "what does that mean",
            "translate this to French",
            "explain this code",
            "what am I looking at",
            "what does the error mean",
            "how do I fix it",
            "what's the weather here",
            "what is in my clipboard",
            "what just happened",
            "what flashed on screen",
            "what disappeared",
            "did that finish loading",
            "read me what I selected",
            "is this correct",
            "what's under my cursor",
        ]
        for q in screen {
            XCTAssertEqual(QuickAnswerPolicy.classify(q), .screenQuestion, q)
        }
    }

    /// Benson can only point at what it has seen.
    func testWhereSomethingIsNeedsALook() {
        for q in ["Where do I turn on dark mode?", "where do I change the paper size", "Benson, where's the export button?", "where can I see my downloads",
                  "do you know where I change the font", "okay so where is the settings icon"] {
            XCTAssertNotEqual(QuickAnswerPolicy.classify(q, wakeWord: "benson"), .answer, q)
        }
        for q in ["why is the sky blue", "who invented the telephone", "how do I open a terminal on a Mac"] {
            XCTAssertEqual(QuickAnswerPolicy.classify(q, wakeWord: "benson"), .answer, q)
        }
    }

    func testTellMeWhenNeedsALook() {
        for q in ["Tell me when the download is done", "tell me once she has answered", "Benson, tell me if the build fails", "tell me as soon as it's my turn"] {
            XCTAssertNotEqual(QuickAnswerPolicy.classify(q, wakeWord: "benson"), .answer, q)
        }
        for q in ["tell me a joke", "tell me about the French Revolution", "tell me how a pendulum works"] {
            XCTAssertEqual(QuickAnswerPolicy.classify(q, wakeWord: "benson"), .answer, q)
        }
    }

    func testQuestionsAboutWhatBensonDidLookAtTheScreen() {
        for q in ["Why haven't you written it?", "why didn't you send that one", "what did you click", "where have you put the file",
                  "did you finish", "how did you get there", "have you replied to her yet"] {
            XCTAssertNotEqual(QuickAnswerPolicy.classify(q), .answer, q)
        }
        for q in ["how do you make pancakes", "what do you think about electric cars", "how do you say hello in French", "why do cats purr"] {
            XCTAssertEqual(QuickAnswerPolicy.classify(q), .answer, q)
        }
    }

    /// An answer turn saw no screen, so what clicks or types waits for a look; what does not depend on the screen runs.
    func testStepsOnTheScreenWaitForALook() {
        for op in ["click", "press", "ax_press", "type_text", "key", "hotkey", "ocr_click", "drag"] { XCTAssertTrue(QuickAnswerPolicy.needsALook(op), op) }
        for op in ["web_search", "fetch_url", "open_app", "open_url", "schedule", "calendar_events"] { XCTAssertFalse(QuickAnswerPolicy.needsALook(op), op) }
        // Once the plan is known to need a look, nothing after the held step runs either.
        let gate = OpenMicActionGate(open: true)
        XCTAssertEqual(gate.offer(ActionStep(op: "web_search")).count, 1)
        gate.seal()
        XCTAssertTrue(gate.offer(ActionStep(op: "click")).isEmpty)
        XCTAssertTrue(gate.release().isEmpty)
        XCTAssertTrue(TaskStateLedger.partitionResults([QuickAnswerPolicy.lookFirstNote]).externalToolOutputs.isEmpty)
    }

    func testOnlyTestVersionsKeepALongLog() {
        XCTAssertEqual(AppState.logLines(version: "0.8.2.10"), 2_000)
        for v in ["0.9.0", "0.8.2", "dev", nil] { XCTAssertEqual(AppState.logLines(version: v), 80) }
    }

    func testCommandsAndPersonalDataStayOnTheNormalPath() {
        let tasks = [
            "open YouTube",
            "take me to X.",
            "can you open Safari",
            "search YouTube for lofi and play the first one",
            "play some jazz",
            "send an email to Sam about the meeting",
            "turn on dark mode",
            "set a timer for ten minutes",
            "remind me to call mom at 5",
            "look up the capital of Peru",
            "what's on my calendar today",
            "do I have any meetings tomorrow",
            "how much battery do I have",
            "what's my IP address",
            "how many tabs are open",
            "what song is playing",
            "is my wifi on",
            "what did John say in his last email",
            "what's the capital of France and open its Wikipedia page",
            "write an email to my boss",
            "tell Sam I'm running late",
            "why don't you open the settings",
            "circle the submit button",
            "no, the other one",
            "yes",
            "if I say stop, it stops",
            "can you hear me and open Safari",
            "can you hear me, play some jazz",
            "can you hear the song that is on",
            "can you hear this",
            "why can't you hear me",
            "tell Anna you can hear me",
        ]
        for c in tasks {
            XCTAssertNotEqual(QuickAnswerPolicy.classify(c), .answer, c)
        }
        XCTAssertEqual(QuickAnswerPolicy.classify("open YouTube"), .task)
        XCTAssertEqual(QuickAnswerPolicy.classify("what's on my calendar today"), .task)
    }

    func testAnswerTextShowsFromItsFirstWord() {
        XCTAssertFalse(QuickAnswerPolicy.shouldPublishAnswerText("Thr"))
        XCTAssertTrue(QuickAnswerPolicy.shouldPublishAnswerText("Three "))
        XCTAssertTrue(QuickAnswerPolicy.shouldPublishAnswerText("Yes,"))
        XCTAssertTrue(QuickAnswerPolicy.shouldPublishAnswerText("Three ways"))
        // The normal gate still holds short action notes back.
        XCTAssertFalse(JarvisOrchestrator.shouldPublishStreamingSay("Three ways"))
    }

    func testAnswerStaysTextOnlyWhileItOnlySearches() {
        XCTAssertTrue(QuickAnswerPolicy.continuesTextOnly(afterOps: []))
        XCTAssertTrue(QuickAnswerPolicy.continuesTextOnly(afterOps: ["web_search"]))
        XCTAssertTrue(QuickAnswerPolicy.continuesTextOnly(afterOps: ["web_search", "fetch_url"]))
        XCTAssertFalse(QuickAnswerPolicy.continuesTextOnly(afterOps: ["web_search", "open_url"]))
        XCTAssertFalse(QuickAnswerPolicy.continuesTextOnly(afterOps: ["click"]))
    }

    func testAnswerTurnListsAFewElementsAndKeepsTheFocusedOne() {
        let elements = (1...40).map { i in
            AXNodeSnapshot(id: i, role: "AXButton", title: "Button \(i)", value: nil, x: i, y: i, w: 10, h: 10, isFocused: i == 30)
        }
        let desktop = DesktopContextSnapshot(
            appName: "Safari", bundleID: "com.apple.Safari", pid: 1, windowTitle: "Home",
            windowFrame: .zero, screenSize: CGSize(width: 1440, height: 900),
            elements: elements, secureFieldRects: [], elapsedMs: 0
        )
        let trimmed = desktop.listing(atMost: QuickAnswerPolicy.accessibilityElements)
        XCTAssertEqual(trimmed.elements.count, QuickAnswerPolicy.accessibilityElements)
        XCTAssertEqual(trimmed.elements.first?.id, 30, "the focused element stays")
        XCTAssertEqual(trimmed.windowTitle, "Home")
    }

    func testFirstTurnCarriesTheLocalTime() {
        let tz = TimeZone(secondsFromGMT: 2 * 3600)!
        let date = Date(timeIntervalSince1970: 1_798_000_000)
        let text = JarvisOrchestrator.localTimeString(date, timeZone: tz)
        XCTAssertTrue(text.hasSuffix("UTC+02:00"), text)
        XCTAssertEqual(text.count, "17:42 UTC+02:00".count)
        XCTAssertEqual(JarvisOrchestrator.localTimeString(date, timeZone: TimeZone(secondsFromGMT: -(5 * 3600 + 1800))!).suffix(9), "UTC-05:30")

        let desktop = DesktopContextSnapshot(
            appName: "Notes", bundleID: "com.apple.Notes", pid: 1, windowTitle: "",
            windowFrame: .zero, screenSize: CGSize(width: 1440, height: 900),
            elements: [], secureFieldRects: [], elapsedMs: 0
        )
        let turn = JarvisOrchestrator.composeTurnText(
            command: "what time is it in Tokyo", preOpenedNote: nil, turn: 1, defaultBrowser: "Safari",
            desktop: desktop, cdpSummary: nil, frame: nil, cursorGlobal: .zero, previousResults: [],
            liveSteering: [], unchangedStreak: 0, repetitionHint: nil, shellAllowed: false,
            backgroundMode: false, privacyEnabled: true
        )
        XCTAssertTrue(turn.contains("| TIME: "), turn)
    }

    func testTimingRecordsAnAnswersFirstWordAndRoundTrips() {
        final class Clock: @unchecked Sendable { var t = 10.0 }
        let clock = Clock()
        let recorder = StageTimingRecorder(now: { clock.t })
        recorder.beginTurn(source: "wake", wordCount: 8)
        recorder.mark(.dispatch)
        recorder.noteAnswerTurn()
        var rec = LLMRequestRecord(provider: "OpenRouter", api: "messages", model: "m", streaming: true)
        rec.startUptime = 10.1
        rec.sentMs = 5
        recorder.noteModelRequest(rec)
        clock.t = 10.9
        recorder.mark(.firstWord)
        clock.t = 11.5
        recorder.mark(.firstWord)
        recorder.noteModelRequest(rec)
        let turn = recorder.finishTurn()
        XCTAssertEqual(turn?.answer, true)
        XCTAssertEqual(turn?.firstWordMs, 900, "the first time the reply showed text")
        XCTAssertEqual(turn?.modelRequests, 2)
        XCTAssertEqual(turn?.requestSentMs, 105, "the first request stays on the timeline")
        XCTAssertTrue(StageTimingRecorder.summaryLine(turn!).contains("first word 900 ms"))
    }

}
