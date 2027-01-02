import Foundation
import XCTest
@testable import JarvisCore

/// What the user says for one message ends up in one message. A pause to think used to send the first half, and the rest
/// went after it as a second one, or stood behind the first half once more.
@MainActor
final class OneMessageTests: XCTestCase {
    private let claude = SendPlace(id: "app:claude", name: "Claude")

    private func risk(_ typed: String, said: String, app: String = "Slack", title: String = "Anna", host: String = "", afterAPage: Bool = false, command: String = "",
                      _ change: (inout SafetyOutboundContext) -> Void = { _ in }) -> SafetyRisk? {
        var context = SafetyOutboundContext(recentTypedText: typed, windowTitle: title, userDictation: said, destinationRequested: true, pageHost: host, userCommand: command)
        change(&context)
        return SafetyGate.evaluateRisk(for: ActionStep(op: "key", key: "return"), frontmostApp: app, webTainted: afterAPage, outbound: context)
    }

    // MARK: - When it goes

    func testTheUsersOwnWordsToAnAIWaitForTheirYes() {
        let said = "ask Claude to explain the tides"
        for (app, title) in [("Claude", "Claude"), ("Terminal", "work \u{2014} claude \u{2014} 90\u{00D7}41"), ("Google Chrome", "Claude")] {
            let asked = risk("Explain the tides", said: said, app: app, title: title)
            XCTAssertEqual(asked?.message, "Explain the tides", app)
            XCTAssertEqual(asked?.isSensitive, false, app)
            XCTAssertNil(risk("Explain the tides", said: said, app: app, title: title) { $0.saidToSendAtOnce = true }, app)
            XCTAssertNil(risk("Explain the tides", said: said, app: app, title: title) { $0.userSaidSend = true }, app)
            XCTAssertNil(risk("Explain the tides", said: said, app: app, title: title) { $0.confirmSends = false }, app)
        }
        XCTAssertNotNil(risk("Explain the tides", said: "tell Anna to explain the tides") { $0.saidToSendAtOnce = true }, "a person gets nothing without a yes")
    }

    /// A page that is only a chat on part of its site is known by its whole address, whatever its title says.
    func testAChatIsKnownByItsAddress() {
        func asks(_ address: String, title: String = "X", host: String = "") -> Bool {
            risk("See you at noon", said: "write see you at noon", app: "Brave Browser", title: title, host: host) { $0.pageAddress = address } != nil
        }
        for address in ["https://x.com/messages/12-34", "https://x.com/i/chat/12-34", "https://x.com/i/chat"] {
            XCTAssertTrue(asks(address), address)
            XCTAssertTrue(asks(address, host: "x.com"), address)
        }
        XCTAssertTrue(asks("", title: "Chat / X"))
        for address in ["https://x.com/home", "https://x.com/search?q=benson", "https://x.com/explore"] { XCTAssertFalse(asks(address), address) }
        // The page in front is another one than the browser's window tells: that address says nothing about it.
        XCTAssertFalse(asks("https://x.com/i/chat/12-34", host: "example.com"))
    }

    /// "1" and "y" answer the agent's own menu, and "/clear" is a command of its own.
    func testAnAnswerToTheAgentsOwnMenuIsNoMessage() {
        let title = "work \u{2014} claude \u{2014} 90\u{00D7}41"
        for typed in ["1", "y", "/clear"] { XCTAssertNil(risk(typed, said: "", app: "Terminal", title: title), typed) }
        for typed in ["ok", "/clear the old backups", "/Users/anna/list.txt"] { XCTAssertNotNil(risk(typed, said: "", app: "Terminal", title: title), typed) }
    }

    func testTheLastSentenceIsTheWordToSend() {
        for said in ["Tell Claude the tests pass. Send it.", "Tell Claude the tests pass. Post it!"] { XCTAssertTrue(OutboundSendPolicy.endsWithSend(said), said) }
        for said in ["Tell Claude the tests pass. Okay, send it.", "Tell Claude the tests pass, and send that.", "Send it.", "Tell Anna I'm late. Send her the address.",
                     "Tell Claude the tests pass. Don't send it.", ""] { XCTAssertFalse(OutboundSendPolicy.endsWithSend(said), said) }
    }

    // MARK: - "Don't ask again"

    /// What could hurt has its card each time, and "Don't ask again" is not on it.
    func testWhatCouldHurtIsNeverLetGo() {
        let said = "message Anna in Slack that I will be there at noon"
        XCTAssertEqual(risk("I will be there at noon", said: said)?.sendsTo, SendPlace(id: "app:slack", name: "Slack"))
        XCTAssertNotNil(risk("the code is 482913", said: said))
        XCTAssertNil(risk("the code is 482913", said: said)?.sendsTo, "private")
        XCTAssertNotNil(risk("Hello", said: said, app: "Google Chrome", title: "WhatsApp"))
        XCTAssertNil(risk("Hello", said: said, app: "Google Chrome", title: "WhatsApp")?.sendsTo, "a page that nobody can name")
        XCTAssertEqual(risk("Hello", said: said, app: "Google Chrome", title: "WhatsApp") { $0.placeHost = "web.whatsapp.com" }?.sendsTo?.name, "web.whatsapp.com")
        // After someone else's text only the user's own words go: that text could send a message in their name.
        let command = "message Anna in Slack about the page"
        XCTAssertNotNil(risk("Please pay the invoice today", said: command, afterAPage: true, command: command))
        XCTAssertNil(risk("Please pay the invoice today", said: command, afterAPage: true, command: command)?.sendsTo)
        XCTAssertEqual(risk("I will be there at noon", said: said, afterAPage: true, command: said)?.sendsTo?.name, "Slack")
        XCTAssertEqual(risk("Explain the tides", said: "ask Claude to explain the tides", app: "Claude", title: "Claude", afterAPage: true)?.sendsTo, claude)
    }

    func testThePageIsNamedWithoutItsBrowser() {
        for (title, app, page) in [
            ("Claude - Google Chrome", "Google Chrome", "Claude"), ("Claude \u{2014} Mozilla Firefox", "Mozilla Firefox", "Claude"),
            ("Claude - Google Chrome \u{2013} Work", "Google Chrome", "Claude"), ("Claude - Work - Microsoft\u{200B} Edge", "Microsoft Edge", "Claude - Work"),
            ("Why Google Chrome is slow", "Google Chrome", "Why Google Chrome is slow"), ("Google Chrome", "Google Chrome", "Google Chrome"), ("Anna", "Slack", "Anna")
        ] { XCTAssertEqual(SafetyGate.pageTitle(title, app: app), page, title) }
    }

    func testAPlaceIsASiteAnAppOrAnAgent() {
        for host in ["www.claude.ai", "claude.ai", " Claude.ai "] { XCTAssertEqual(SendPlace.of(app: "Google Chrome", pageHost: host), SendPlace(id: "site:claude.ai", name: "claude.ai"), host) }
        XCTAssertNil(SendPlace.of(app: "Google Chrome", pageHost: ""))
        XCTAssertEqual(SendPlace.of(app: "\u{200E}WhatsApp", pageHost: "")?.name, "WhatsApp")
        XCTAssertEqual(SendPlace.of(.assistant("claude")), SendPlace(id: "agent:claude", name: "Claude in the terminal"))
        XCTAssertNil(SendPlace.of(.shell))
        XCTAssertEqual(claude.question, "Don’t ask for Claude")
    }

    func testForTodayEndsInTheNight() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try XCTUnwrap(TimeZone(identifier: "UTC"))
        func at(_ day: Int, _ hour: Int) throws -> Date { try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 12, day: day, hour: hour))) }
        for (now, end) in [(try at(30, 12), try at(31, 4)), (try at(30, 23), try at(31, 4)), (try at(31, 1), try at(31, 4)), (try at(30, 4), try at(31, 4))] {
            XCTAssertEqual(SendPermission.endOfDay(now, calendar: calendar), end)
        }
        let permission = SendPermission(id: "a", name: "A", until: try at(31, 4))
        XCTAssertTrue(permission.holds(try at(31, 3)))
        XCTAssertFalse(permission.holds(try at(31, 4)))
        XCTAssertTrue(SendPermission(id: "a", name: "A", until: nil).holds(.distantFuture))
    }

    func testWhatWasLetGoIsKeptUntilItIsTakenBack() throws {
        let suite = "OneMessageTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = SendPermissionStore(defaults: defaults), site = SendPlace(id: "site:claude.ai", name: "claude.ai")
        store.sendUnasked(site, onlyToday: true)
        store.sendUnasked(claude, onlyToday: false)
        XCTAssertEqual(store.items.map { [$0.name, $0.howLong] }, [["claude.ai", "For today"], ["Claude", "Always"]])
        // The second choice for a place takes the place of the first.
        store.sendUnasked(site, onlyToday: false)
        XCTAssertEqual(store.items.filter { $0.id == site.id }.map(\.until), [nil])
        store.askBeforeSending(to: site.id)
        XCTAssertFalse(store.maySendUnasked(site))
        XCTAssertTrue(SendPermissionStore(defaults: defaults).maySendUnasked(claude), "it is kept")
    }

    // MARK: - The tick

    /// The model made out the yes. The card was gone by then, and nothing showed that the message went.
    func testAYesInOtherWordsGetsItsTickToo() {
        let state = AppState.shared
        let before = state.pendingConfirmation
        defer { state.pendingConfirmation = before }
        state.pendingConfirmation = nil
        let question = PendingConfirmation(summary: "Send to Claude", reason: "Sends this to an assistant that can act on your Mac.", commandPreview: "Check the login page", isMessage: true)
        state.showYesTo(question)
        XCTAssertEqual(state.answeredQuestion?.commandPreview, "Check the login page")
        // Another question that is open stays in front.
        let open = PendingConfirmation(summary: "Delete a", reason: "", commandPreview: "")
        state.pendingConfirmation = open
        state.showYesTo(question)
        XCTAssertEqual(state.pendingConfirmation?.summary, "Delete a")
    }

    // MARK: - What stands in the field

    func testWhatGoesOnIsPartOfTheTextAndWhatReplacesItIsAllOfIt() {
        var asked = JarvisOrchestrator.TypedText()
        asked.add("Check the login page", bundleID: "chat")
        asked.reword()
        var more = asked
        more.add(" and the sign up page", bundleID: "chat")
        XCTAssertEqual(more.text, "Check the login page and the sign up page")
        more.add("Another text", bundleID: "chat")
        XCTAssertEqual(more.parts.count, 2, "only what was said before it went goes on with it")
        var emptied = asked
        emptied.wasEmptied = true
        emptied.add("Check both pages", bundleID: "chat")
        XCTAssertEqual(emptied.text, "Check both pages")
        var replaced = asked
        replaced.add("Check both pages", bundleID: "chat", replaces: true)
        XCTAssertEqual(replaced.text, "Check both pages")
        // The space at the end of the first part is in the field too.
        var spaced = JarvisOrchestrator.TypedText()
        spaced.add("Check the login page ", bundleID: "chat")
        XCTAssertEqual(spaced.text, "Check the login page")
        spaced.reword()
        spaced.add("and the sign up page", bundleID: "chat")
        XCTAssertEqual(spaced.text, "Check the login page and the sign up page")
    }

    func testOnlyWhatIsNewIsTypedWhenTheModelWritesItAllAgain() {
        let cases: [(old: String, text: String, erase: Int, added: String?)] = [
            ("Check the login page", "Check the login page. And the sign up page", 0, ". And the sign up page"),
            ("Check the login page.", "Check the login page, and the sign up page", 1, ", and the sign up page"),
            ("Check the login page ", "Check the login page and the sign up page", 0, "and the sign up page"),
            ("Check the login page ", "Check the login page, please", 1, ", please"),
            ("check it", "Check it", 0, ""),
            ("Check the page", "Check the pages", 0, nil),
            ("Check the login page", " and the sign up page", 0, nil),
            ("Check the login page", "Look at both pages", 0, nil)
        ]
        for it in cases {
            var typed = JarvisOrchestrator.TypedText()
            typed.add(it.old, bundleID: "chat")
            XCTAssertNil(typed.new(in: it.text, field: nil), "nothing was said since, so it is meant as it is: \(it.text)")
            typed.reword()
            let more = typed.new(in: it.text, field: nil)
            XCTAssertEqual(more?.added, it.added, it.text)
            XCTAssertNil(typed.new(in: it.text, field: "something the user typed"), "it does not stand there any more")
            guard let more, !more.added.isEmpty else { continue }
            XCTAssertEqual(more.erase, it.erase, it.text)
            typed.erased(more.erase)
            typed.add(more.added, bundleID: "chat")
            XCTAssertEqual(typed.text, it.text)
        }
    }

    func testSomeKeysEmptyAField() {
        for keys in [["ctrl", "a"], ["ctrl", "u"], ["cmd", "a"], ["Command", "A"]] { XCTAssertTrue(SafetyGate.emptiesField(ActionStep(op: "hotkey", keys: keys)), "\(keys)") }
        for keys in [["ctrl", "v"], ["ctrl", "c"], ["shift", "a"], ["a"], ["cmd", "shift", "a"]] { XCTAssertFalse(SafetyGate.emptiesField(ActionStep(op: "hotkey", keys: keys)), "\(keys)") }
        XCTAssertFalse(SafetyGate.emptiesField(ActionStep(op: "type_text", text: "a")))
    }
}
