@testable import JarvisCore
import Network
import WebKit
import XCTest

@MainActor
final class MiniAppTests: XCTestCase {
    private var folder: URL!

    override func setUp() async throws { folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-mini-\(UUID().uuidString)") }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: folder) }

    private func page(_ title: String = "Tip Calculator", size: String = "300x330", body: String = "<p>hello</p>") -> String {
        "<!doctype html><html><head><title>\(title)</title><meta name=\"size\" content=\"\(size)\"></head><body>\(body)</body></html>"
    }

    private func wait(_ what: String, _ isTrue: () -> Bool) async throws {
        for _ in 0..<400 where !isTrue() { try await Task.sleep(for: .milliseconds(20)) }
        XCTAssertTrue(isTrue(), what)
    }

    // MARK: - What the AI wrote

    func testThePageIsFoundInWhatTheAIWrote() throws {
        let app = try MiniApp(reply: "Sure!\n```html\n\(page())\n```\nEnjoy.", wasCutOff: false, name: nil)
        XCTAssertEqual(app.name, "Tip Calculator")
        XCTAssertEqual([app.width, app.height], [300, 330])
        XCTAssertTrue(app.html.hasPrefix("<!doctype") && app.html.hasSuffix("</html>"))
        XCTAssertEqual(try MiniApp(reply: page(), wasCutOff: false, name: "tip splitter").name, "Tip splitter", "the user's name for it wins")
        let odd = try MiniApp(reply: page("", size: "9000x20"), wasCutOff: false, name: " ")
        XCTAssertEqual(odd.name, "Mini app")
        XCTAssertEqual([odd.width, odd.height], [900, 140])
        for (reply, cutOff, problem) in [("I can't do that.", false, MiniApp.Problem.noPage), (page(), true, .cutOff), ("<!doctype html><p>half", false, .cutOff),
                                         (page(body: String(repeating: "x", count: MiniApp.maxPageBytes)), false, .tooBig)] {
            XCTAssertThrowsError(try MiniApp(reply: reply, wasCutOff: cutOff, name: nil)) { XCTAssertEqual($0 as? MiniApp.Problem, problem) }
        }
    }

    /// 28 of 48 apps never got done on 31 December: the model had thought until there was no room left to write in.
    func testItIsWrittenWithoutThinkingFirstAndWithRoomForABigOne() throws {
        func body(_ route: SideRequest.Route) throws -> [String: Any] {
            let request = MiniAppWriter.request(asked: "chess", changing: nil, route: route)
            return request.body(url: try XCTUnwrap(SideRequest.url(route)))
        }
        let quick = try body(.init(api: .chat, modelID: OpenRouterCatalog.deepSeekFlashDecModel, key: "k", baseURL: OpenRouterCatalog.baseURL, routing: .init(denyDataCollection: true, zeroRetention: true, fastestFirst: true)))
        XCTAssertEqual(quick["reasoning"] as? [String: String], ["effort": "none"])
        XCTAssertNil(quick["reasoning_effort"])
        XCTAssertEqual(quick["temperature"] as? Double, 0.2)
        XCTAssertEqual(quick["max_tokens"] as? Int, 32_000)
        let other = try body(.init(api: .chat, modelID: "some/model", key: "k", baseURL: OpenRouterCatalog.baseURL))
        XCTAssertNil(other["temperature"], "not every model takes one")
        let claude = try body(.init(api: .messages, modelID: "claude-haiku-5-5", key: "k"))
        XCTAssertNil(claude["temperature"])
        XCTAssertEqual(claude["max_tokens"] as? Int, 32_000)
        XCTAssertEqual(try body(.init(api: .chat, modelID: "qwen", key: "", baseURL: "http://localhost:11434/v1"))["max_tokens"] as? Int, 16_000)
    }

    func testAPageThatDoesNotRunGoesBackWithItsError() async throws {
        let route = SideRequest.Route(api: .messages, modelID: "m", key: "k")
        var asked: [String] = [], answers: [SideRequest.Reply] = []
        func write(_ slips: [String?]) async throws -> MiniApp {
            asked = []
            var slips = slips
            return try await MiniAppWriter.write(asked: "a timer", changing: nil, name: "timer", route: route) { request in
                asked.append(request.turns[0].text)
                return answers.removeFirst()
            } slips: { _ in slips.isEmpty ? nil : slips.removeFirst() }
        }
        answers = [.init(text: page(body: "one"))]
        var app = try await write([nil])
        XCTAssertTrue(app.html.contains("one"))
        XCTAssertEqual(asked, ["a timer"])

        answers = [.init(text: page(body: "one")), .init(text: page(body: "two"))]
        app = try await write(["Can't find variable: letI (line 3)", nil])
        XCTAssertTrue(app.html.contains("two"))
        XCTAssertTrue(asked[1].contains("letI (line 3)") && asked[1].contains("a timer") && asked[1].contains("one"))

        answers = (1...3).map { .init(text: page(body: "try \($0)")) }
        app = try await write(["a", "b", "c"])
        XCTAssertTrue(app.html.contains("try 3"), "after two times it is shown as it is")

        answers = (1...3).map { .init(text: page(body: "try \($0)")) }
        do {
            _ = try await write(["a", "b", MiniAppSeal.endless])
            XCTFail("one that never ends is not shown")
        } catch { XCTAssertEqual(error as? MiniApp.Problem, .cutOff) }

        answers = [.init(text: page(body: "one")), .init(text: "Sorry.")]
        app = try await write(["a"])
        XCTAssertTrue(app.html.contains("one"), "an answer without a page mends nothing")

        answers = [.init(text: "<!doctype html><p>", wasCutOff: true), .init(text: page(body: "short"))]
        app = try await write([nil])
        XCTAssertTrue(asked[1].hasSuffix(MiniAppWriter.tooLong) && app.html.contains("short"))
        answers = Array(repeating: .init(text: "<!doctype html><p>", wasCutOff: true), count: 2)
        do { _ = try await write([nil]); XCTFail("broke off twice") } catch { XCTAssertEqual(error as? MiniApp.Problem, .cutOff) }
    }

    func testWhatStopsAPageIsFoundOutOfSight() async throws {
        let fine = await MiniAppSeal.slips(in: page(body: "<p id=p></p><script>p.textContent = benson.saved; benson.save('x')</script>"), saved: "seven")
        XCTAssertNil(fine)
        let slip = await MiniAppSeal.slips(in: page(body: "<script>\nletI = I + 1</script>"))
        XCTAssertTrue(slip?.contains("letI") == true && slip?.contains("In this line: letI = I + 1") == true, slip ?? "nil")
        let broken = await MiniAppSeal.slips(in: page(body: "<script>const a = 1; const a = 2</script>"))
        XCTAssertEqual(broken?.hasPrefix("SyntaxError"), true, broken ?? "nil")
        let later = await MiniAppSeal.slips(in: page(body: "<script>addEventListener('load', () => { const a = 1; a = 2 })</script>"))
        XCTAssertEqual(later?.hasPrefix("TypeError"), true, later ?? "nil")
        let promise = await MiniAppSeal.slips(in: page(body: "<script>(async () => { null.x })()</script>"))
        XCTAssertNotNil(promise)
        let endless = await MiniAppSeal.slips(in: page(body: "<script>setTimeout(() => { for (;;) {} }, 10)</script>"))
        XCTAssertEqual(endless?.contains("never ends"), true)
    }

    func testEachProviderIsAskedInItsOwnWay() throws {
        func sent(_ route: SideRequest.Route, _ token: String = "test-token") throws -> (request: URLRequest, body: [String: Any]) {
            let request = try MiniAppWriter.request(asked: "a timer", changing: nil, route: route).request(token: token)
            return (request, try XCTUnwrap(JSONSerialization.jsonObject(with: try XCTUnwrap(request.httpBody)) as? [String: Any]))
        }
        let claude = try sent(.init(api: .messages, modelID: "claude-haiku-5-5", key: "k"))
        XCTAssertEqual(claude.request.url?.host, "api.anthropic.com")
        XCTAssertEqual(claude.request.value(forHTTPHeaderField: "x-api-key"), "test-token")
        XCTAssertNil(claude.request.value(forHTTPHeaderField: "Authorization"))
        XCTAssertEqual(claude.body["system"] as? String, MiniAppWriter.instructions)

        let private_ = OpenRouterRouting(denyDataCollection: true, zeroRetention: true, fastestFirst: true)
        let deepSeek = try sent(.init(api: .chat, modelID: OpenRouterCatalog.deepSeekFlashDecModel, key: "k", baseURL: OpenRouterCatalog.baseURL, routing: private_))
        XCTAssertEqual(deepSeek.request.url?.host, "openrouter.ai")
        XCTAssertEqual(deepSeek.request.value(forHTTPHeaderField: "Authorization"), "Bearer test-token")
        let provider = try XCTUnwrap(deepSeek.body["provider"] as? [String: Any])
        XCTAssertEqual(provider["zdr"] as? Bool, true)
        XCTAssertEqual(provider["data_collection"] as? String, "deny")
        XCTAssertEqual(provider["only"] as? [String], OpenRouterRouting.fastestServices, "where its other requests go")

        let openAI = try sent(.init(api: .responses, modelID: "gpt-6-luna", key: "k"))
        XCTAssertEqual(openAI.body["store"] as? Bool, false)
        XCTAssertNotNil(openAI.body["max_output_tokens"])
        let plan = try sent(.init(api: .chatGPTPlan, modelID: "gpt-6-luna", key: ""))
        XCTAssertEqual(plan.body["stream"] as? Bool, true)
        XCTAssertNil(plan.body["max_output_tokens"])
        let local = try sent(.init(api: .chat, modelID: "qwen", key: "", baseURL: "http://localhost:11434/v1"), "")
        XCTAssertNil(local.request.value(forHTTPHeaderField: "Authorization"))
        XCTAssertNil(local.body["provider"])
    }

    func testEachProvidersAnswerIsRead() throws {
        let url = try XCTUnwrap(URL(string: "https://example.com"))
        func read(_ api: SideRequest.API, _ json: String) -> SideRequest.Reply {
            SideRequest.reply(from: Data(json.utf8), route: .init(api: api, modelID: "m", key: "k"), url: url)
        }
        let claude = read(.messages, #"{"content":[{"type":"thinking","thinking":"no"},{"type":"text","text":"<p>"}],"stop_reason":"max_tokens","usage":{"input_tokens":5,"output_tokens":7}}"#)
        XCTAssertEqual(claude.text, "<p>")
        XCTAssertTrue(claude.wasCutOff)
        XCTAssertEqual(claude.usage?.outputTokens, 7)
        let chat = read(.chat, #"{"choices":[{"message":{"content":"<p>"},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":7}}"#)
        XCTAssertEqual(chat.text, "<p>")
        XCTAssertFalse(chat.wasCutOff)
        XCTAssertEqual(chat.usage?.outputTokens, 7)
        let openAI = read(.responses, #"{"status":"completed","output":[{"type":"reasoning"},{"type":"message","content":[{"type":"output_text","text":"<p>"}]}],"usage":{"input_tokens":5,"output_tokens":7}}"#)
        XCTAssertEqual(openAI.text, "<p>")
        let plan = read(.chatGPTPlan, "event: x\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"<\"}\n\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"p>\"}\n\ndata: [DONE]\n")
        XCTAssertEqual(plan.text, "<p>")
        XCTAssertNil(plan.usage, "the plan has paid for it")
        XCTAssertEqual(read(.chat, "no json"), .init())
    }

    // MARK: - Names

    func testAnAppIsFoundByItsNameHoweverItIsSaid() throws {
        let store = MiniAppStore(folder: folder), windows = MiniAppWindows(store: store)
        XCTAssertNil(windows.note())
        XCTAssertEqual(windows.leavingOutNames("open my tip calculator"), "open my tip calculator")
        store.keep(MiniApp(name: "Tip Calculator", html: page()))
        store.keep(MiniApp(name: "To-do", html: page()))
        for said in ["tip calculator", "my Tip Calculator", "the tip calculator app"] { XCTAssertEqual(windows.find(said)?.name, "Tip Calculator", said) }
        for said in ["calculator", "tip", "", nil] { XCTAssertNil(windows.find(said), said ?? "nil") }
        XCTAssertEqual(windows.leavingOutNames("Open my Tip Calculator, please"), "Open my please", "nothing left that is the Mac's own calculator")
        XCTAssertFalse(windows.names(oneIn: "open the calculator"))
        XCTAssertEqual(windows.note(), "MINI APPS THERE ARE: Tip Calculator, To-do")
    }

    /// "Open calculator", heard as "cogulator", opened the Mac's own one on 26 December.
    func testTheUsersOwnAppComesBeforeOneOfTheMacsWithItsName() {
        let windows = MiniAppWindows(store: MiniAppStore(folder: folder))
        windows.store.keep(MiniApp(name: "Calculator", html: page()))
        windows.store.keep(MiniApp(name: "Habit Tracker", html: page()))
        let others = ["Calculator", "Calendar", "Notes", "Contacts"].map { NamedThing(name: $0, place: .mine, target: .app($0), habit: 1) }
        for said in ["cogulator", "calculator", "calculater"] {
            guard case .one(let thing) = NameMatcher.match(said, among: windows.named + others) else { XCTFail(said); continue }
            XCTAssertEqual(thing.target, .miniApp("Calculator"), said)
        }
        guard case .one(let habits) = NameMatcher.match("habit tracer", among: windows.named + others) else { return XCTFail("habit tracer") }
        XCTAssertEqual(habits.target, .miniApp("Habit Tracker"))
        for said in ["calendar", "notes", "contacts"] {
            guard case .one(let thing) = NameMatcher.match(said, among: windows.named + others) else { XCTFail(said); continue }
            XCTAssertNotEqual(thing.target, .miniApp("Calculator"), said)
        }
    }

    func testAnAppCanBeRenamed() throws {
        let store = MiniAppStore(folder: folder), windows = MiniAppWindows(store: store), app = MiniApp(name: "Calculator", html: page(), saved: "7")
        store.keep(app)
        windows.rename(app.id, to: "  ")
        XCTAssertEqual(store.all.map(\.name), ["Calculator"], "no name is no change")
        windows.rename(app.id, to: " my  sums ")
        XCTAssertEqual(MiniAppStore(folder: folder).all.map(\.name), ["My sums"], "also after a restart")
        XCTAssertEqual(store.all.first?.saved, "7")
        XCTAssertEqual(windows.find("sums")?.id, app.id)
        XCTAssertNil(windows.find("calculator"))
    }

    // MARK: - Deleting

    /// "Delete all of your mini apps" on 26 December: there was no way to do it, so the model went for the files.
    func testAppsAreDeletedByNameOrAllAtOnce() throws {
        let store = MiniAppStore(folder: folder), windows = MiniAppWindows(store: store)
        for name in ["Tip Calculator", "To-do", "Timer"] { store.keep(MiniApp(name: name, html: page())) }
        windows.show(try XCTUnwrap(windows.find("timer")))
        XCTAssertEqual(windows.toDelete("delete", name: "my to-do app").map(\.name), ["To-do"])
        XCTAssertEqual(windows.toDelete("delete_all", name: nil).map(\.name), ["Timer", "Tip Calculator", "To-do"], "each once")
        for (kind, name) in [("delete", nil), ("delete", "notes"), ("close", "To-do"), (nil, "To-do")] as [(String?, String?)] {
            XCTAssertTrue(windows.toDelete(kind, name: name).isEmpty)
        }
        windows.delete(windows.toDelete("delete", name: "to-do"))
        XCTAssertEqual(MiniAppStore(folder: folder).all.map(\.name), ["Timer", "Tip Calculator"])
        windows.delete(windows.toDelete("delete_all", name: nil))
        XCTAssertTrue(MiniAppStore(folder: folder).all.isEmpty, "also after a restart")
        XCTAssertTrue(windows.open.isEmpty)
    }

    func testDeletingAKeptAppIsAskedAboutOnce() throws {
        func risk(_ names: [String]) -> SafetyRisk? {
            var context = SafetyOutboundContext()
            context.miniAppsToDelete = names
            return SafetyGate.evaluateRisk(for: ActionStep(op: "mini_app", kind: "delete_all"), outbound: context)
        }
        XCTAssertNil(risk([]), "opening, making and closing one harm nothing")
        let one = try XCTUnwrap(risk(["To-do"])), two = try XCTUnwrap(risk(["Timer", "To-do"]))
        for (risk, title, detail) in [(one, "Delete the mini app “To-do”?", ""), (two, "Delete 2 mini apps?", "Timer, To-do")] {
            XCTAssertFalse(risk.hardBlocked)
            XCTAssertFalse(risk.canAlwaysAllow)
            XCTAssertFalse(risk.isMinor)
            let card = ConfirmCopy(summary: risk.summary, reason: risk.reason, preview: risk.preview)
            XCTAssertEqual(card.title, title)
            XCTAssertEqual(card.detail, detail)
            XCTAssertEqual(card.message, "This can’t be undone.")
        }
    }

    // MARK: - Keeping

    func testAKeptAppIsThereAfterANewStart() throws {
        let store = MiniAppStore(folder: folder)
        var app = MiniApp(name: "Shopping", html: page(), saved: "milk")
        XCTAssertTrue(store.keep(app))
        let file = folder.appendingPathComponent("\(app.id.uuidString).json")
        XCTAssertEqual((try FileManager.default.attributesOfItem(atPath: file.path)[.posixPermissions] as? NSNumber)?.intValue, 0o600)
        app.saved = "milk, eggs"
        store.keep(app)
        try Data("broken".utf8).write(to: folder.appendingPathComponent("x.json"))
        let again = MiniAppStore(folder: folder)
        XCTAssertEqual(again.all.map(\.saved), ["milk, eggs"], "one app, and a broken file is no reason to lose it")
        again.delete(app.id)
        XCTAssertTrue(MiniAppStore(folder: folder).all.isEmpty)
    }

    // MARK: - The window

    func testAnAppIsWrittenWhileEverythingElseGoesOnAndKeepsWhatItSaved() async throws {
        let store = MiniAppStore(folder: folder), windows = MiniAppWindows(store: store)
        let html = page(body: "<p id=p></p><script>p.textContent = 'last: ' + benson.saved; benson.save('seven')</script>")
        let isMine = NSApp?.isActive ?? false
        XCTAssertEqual(windows.make(name: "counter") { before in
            XCTAssertNil(before)
            try await Task.sleep(for: .milliseconds(50))
            return try MiniApp(reply: html, wasCutOff: false, name: "counter")
        }, .new)
        let window = try XCTUnwrap(windows.open.first)
        defer { window.close() }
        XCTAssertTrue(window.isBuilding)
        XCTAssertEqual(windows.make(name: "Counter") { _ in throw MiniApp.Problem.noPage }, .stillBuilding)
        XCTAssertEqual(windows.note(), "MINI APPS THERE ARE: Counter (being made)")
        try await wait("the app says what to remember") { window.app?.saved == "seven" }
        XCTAssertFalse(window.panel.isKeyWindow, "the keyboard stays where it is")
        XCTAssertEqual(NSApp?.isActive ?? false, isMine)
        XCTAssertTrue(store.all.isEmpty, "nothing is kept unless the user says so")
        window.toggleKept()
        XCTAssertEqual(store.all.first?.saved, "seven")

        // A change that does not work leaves the app as it is. One that does keeps its name and what it saved.
        XCTAssertEqual(windows.make(name: "my counter") { _ in throw MiniApp.Problem.noPage }, .change)
        try await wait("the failed change is over") { window.problem != nil }
        XCTAssertEqual(window.app?.html, html)
        let id = try XCTUnwrap(window.app?.id)
        windows.make(name: "counter") { before in
            XCTAssertEqual(before?.html, html)
            return try MiniApp(reply: self.page("Other", body: "<b id=p></b><script>p.textContent = 'last: ' + benson.saved</script>"), wasCutOff: false, name: "Other")
        }
        try await wait("the change is there") { store.all.first?.html.contains("<b id=p>") == true }
        XCTAssertEqual(store.all.map(\.id), [id])
        XCTAssertEqual(store.all.first?.name, "Counter")
        XCTAssertEqual(store.all.first?.saved, "seven")
        window.close()
        XCTAssertTrue(windows.open.isEmpty)
        XCTAssertEqual(store.all.count, 1)
    }

    // MARK: - The seal

    /// Everything here gets out of an ordinary web view.
    func testNothingGetsOutOfAnApp() async throws {
        final class Hits: @unchecked Sendable {
            private let lock = NSLock()
            private var all: [String] = []
            func add(_ hit: String) { lock.withLock { all.append(hit) } }
            var now: [String] { lock.withLock { all } }
        }
        let hits = Hits()
        func listen(_ parameters: NWParameters) async throws -> (NWListener, UInt16) {
            let listener = try NWListener(using: parameters, on: .any)
            listener.newConnectionHandler = { connection in
                connection.start(queue: .global())
                connection.receive(minimumIncompleteLength: 1, maximumLength: 200) { data, _, _, _ in
                    hits.add(String(decoding: data ?? Data(), as: UTF8.self))
                    connection.cancel()
                }
            }
            await withCheckedContinuation { ready in
                listener.stateUpdateHandler = { state in
                    if case .ready = state { listener.stateUpdateHandler = nil; ready.resume() }
                }
                listener.start(queue: .global())
            }
            return (listener, try XCTUnwrap(listener.port).rawValue)
        }
        let (web, port) = try await listen(.tcp), (calls, callPort) = try await listen(.udp)
        defer { web.cancel(); calls.cancel() }
        let to = "http://127.0.0.1:\(port)/"
        let body = """
        <link rel=stylesheet href="\(to)css"><link rel=preconnect href="\(to)"><link rel=prefetch href="\(to)prefetch"><meta http-equiv=refresh content="0;url=\(to)refresh">
        <style>body{background:url(\(to)bg)} @font-face{font-family:x;src:url(\(to)font)} p{font-family:x}</style><p>x</p><img src="\(to)img"><iframe src="\(to)frame"></iframe>
        <iframe srcdoc="<script>fetch('\(to)inner')</script>"></iframe><object data="\(to)object"></object><video src="\(to)video" autoplay></video><script src="\(to)script"></script>
        <form id=f action="\(to)form" method=post></form><a id=l href="\(to)link">x</a><a id=b target=_blank href="\(to)blank">x</a><a id=d download href="\(to)download">x</a>
        <script>
        const tried = [], go = (name, f) => { try { const r = f(); tried.push(name); r?.catch?.(() => {}) } catch (e) { tried.push(name) } };
        go("fetch", () => fetch("\(to)fetch", { mode: "no-cors" })); go("file", () => fetch("file:///etc/hosts").then(r => r.text()).then(t => { window.read = t }));
        go("xhr", () => { const x = new XMLHttpRequest(); x.open("GET", "\(to)xhr"); x.send() }); go("beacon", () => navigator.sendBeacon("\(to)beacon", "x"));
        go("socket", () => { new WebSocket("ws://127.0.0.1:\(port)/ws") }); go("events", () => { new EventSource("\(to)events") });
        go("worker", () => { new Worker(URL.createObjectURL(new Blob(["fetch('\(to)worker')"]))) }); go("import", () => import("\(to)module.js")); go("open", () => window.open("\(to)open"));
        const call = w => { const C = w.RTCPeerConnection || w.webkitRTCPeerConnection, p = new C({ iceServers: [{ urls: "stun:127.0.0.1:\(callPort)" }] }); p.createDataChannel("a"); return p.createOffer().then(o => p.setLocalDescription(o)) };
        go("call", () => call(window)); go("inner call", () => { const f = document.createElement("iframe"); document.body.append(f); call(f.contentWindow) });
        go("camera", () => navigator.mediaDevices.getUserMedia({ video: true }));
        for (const i of ["l", "b", "d"]) go("click", () => document.getElementById(i).click());
        go("form", () => f.submit()); go("away", () => { location.href = "\(to)away" });
        document.title = "still here " + tried.length;
        </script>
        """
        let configuration = await MiniAppSeal.configuration()
        let view = WKWebView(frame: CGRect(x: 0, y: 0, width: 200, height: 200), configuration: try XCTUnwrap(configuration)), seal = MiniAppGuard()
        await seal.load(page(body: body), in: view)
        try await Task.sleep(for: .seconds(2))
        XCTAssertEqual(hits.now, [])
        let title = try await view.evaluateJavaScript("document.title") as? String, place = try await view.evaluateJavaScript("location.href + ' ' + typeof window.read") as? String
        XCTAssertEqual(title, "still here 17", "all of it was tried")
        XCTAssertEqual(place, "about:blank undefined")
        XCTAssertGreaterThan(seal.refused, 3)
    }

    // MARK: - In Benson

    func testTheModelCanAskForOne() throws {
        XCTAssertTrue(JarvisPrompts.executeBatchSchemaOrderedJSON.contains("\"mini_app\""))
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "mini_app"), frontmostApp: "Finder", frontmostBundleID: "com.apple.finder"))
        guard case .look = SkillStepBuilder.build(ActionStep(op: "mini_app")) else { return XCTFail("a skill that opens one has a step for it") }
    }
}
