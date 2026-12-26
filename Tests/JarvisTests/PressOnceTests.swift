import ApplicationServices
import CryptoKit
import Network
import XCTest
@testable import JarvisCore

/// A press is done once. Another way of pressing follows only when it is certain that the first did nothing.
final class PressOnceTests: XCTestCase {
    /// An app that carries out a press and then answers `answer`, like one that opens a dialog and answers late.
    private final class FakeApp {
        var facts: PressFacts
        var presses: [String] = []
        private let answers: [String: AXError]
        private let effect: (inout PressFacts) -> Void
        private var waited = 0
        private let effectAfterMs: Int

        init(_ facts: [String: String], answers: [String: AXError], effectAfterMs: Int = 0, effect: @escaping (inout PressFacts) -> Void = { _ in }) {
            self.facts = PressFacts(facts)
            self.answers = answers
            self.effectAfterMs = effectAfterMs
            self.effect = effect
        }

        func press(_ control: String, offersPress: Bool? = true) -> PressOutcome {
            PressCheck.attempt(
                offersPress: offersPress,
                facts: { self.facts },
                perform: {
                    self.presses.append(control)
                    let answer = self.answers[control] ?? .success
                    if self.effectAfterMs == 0, !PressCheck.provesNothingHappened(answer, offersPress: offersPress) { self.effect(&self.facts) }
                    return answer
                },
                sleep: { ms in
                    self.waited += ms
                    if self.effectAfterMs > 0, self.waited >= self.effectAfterMs { self.effect(&self.facts) }
                }
            ).outcome
        }
    }

    /// A value that two threads share.
    private final class Shared<Value>: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: Value
        init(_ value: Value) { stored = value }
        var value: Value {
            get { lock.withLock { stored } }
            set { lock.withLock { stored = newValue } }
        }
    }

    func testADialogThatKeepsTheAppFromAnsweringIsAnswerEnough() {
        // The app answers only when its dialog is closed.
        let closed = DispatchSemaphore(value: 0), presses = Shared(0)
        let began = Date()
        let tried = PressCheck.attempt(
            offersPress: true, facts: { PressFacts(["windows": presses.value > 0 ? "2" : "1"]) },
            perform: {
                presses.value += 1
                _ = closed.wait(timeout: .now() + 3)
                return .success
            }
        )
        XCTAssertLessThan(Date().timeIntervalSince(began), 1.5)
        closed.signal()
        XCTAssertEqual(tried.outcome, .pressed)
        XCTAssertEqual(tried.change, "windows")
        XCTAssertNil(tried.error)
        XCTAssertEqual(presses.value, 1)
    }

    func testALateAnswerCountsWhenNothingElseShowsThePress() {
        func press(answers answer: AXError, afterMs: Int, slowFacts: Bool = false) -> (outcome: PressOutcome, seconds: Double) {
            let asked = Shared(0), began = Date()
            let outcome = PressCheck.attempt(
                offersPress: true,
                facts: {
                    asked.value += 1
                    if slowFacts, asked.value > 1 { usleep(2_500_000) }
                    return PressFacts(["windows": "1"])
                },
                perform: { usleep(UInt32(afterMs) * 1_000); return answer }
            ).outcome
            return (outcome, Date().timeIntervalSince(began))
        }
        XCTAssertEqual(press(answers: .actionUnsupported, afterMs: 400).outcome, .notPressed)
        let slow = press(answers: .success, afterMs: 300, slowFacts: true)
        XCTAssertEqual(slow.outcome, .pressed)
        XCTAssertLessThan(slow.seconds, 1.5, "facts that never come do not hold up the answer")
    }

    func testAPressThatTheAppAnswersLateIsNotRepeated() {
        let cases: [(what: String, app: FakeApp)] = [
            ("a modal dialog", FakeApp(["windows": "12"], answers: ["Export": .cannotComplete]) { $0["windows"] = "12,13" }),
            ("a switch", FakeApp(["value": "0"], answers: ["Export": .cannotComplete]) { $0["value"] = "1" }),
            ("a button that renames itself", FakeApp(["title": "Follow"], answers: ["Export": .failure]) { $0["title"] = "Following" }),
            ("a dialog that closes with its button", FakeApp(["control": "there"], answers: ["Export": .cannotComplete]) { $0["control"] = "gone" }),
            ("a sheet that takes a second to open", FakeApp(["windows": "4"], answers: ["Export": .cannotComplete], effectAfterMs: 900) { $0["windows"] = "4,5" })
        ]
        for (what, app) in cases {
            var clicked = 0
            let result = PressCheck.orElse(PressResult(app.press("Export"), detail: "")) {
                clicked += 1
                return PressResult(.pressed, detail: "clicked")
            }
            XCTAssertEqual(result.outcome, .pressed, what)
            XCTAssertEqual(app.presses.count, 1, what)
            XCTAssertEqual(clicked, 0, "\(what): no click on top")
        }
    }

    func testAPressWithoutAnyAnswerOrSignIsReportedAndNotRepeated() {
        for answer in [AXError.cannotComplete, .failure, .attributeUnsupported] {
            let app = FakeApp(["windows": "12", "value": "0"], answers: ["Send": answer])
            var clicked = 0
            let first = app.press("Send") == .uncertain ? PressResult.uncertain("AXPress #4") : PressResult(.notPressed, detail: "")
            let result = PressCheck.orElse(first) { clicked += 1; return PressResult(.pressed, detail: "clicked") }
            XCTAssertEqual(result.outcome, .uncertain, "\(answer.rawValue)")
            XCTAssertFalse(result.ok)
            XCTAssertTrue(PressCheck.isUncertain(result.detail))
            XCTAssertEqual(app.presses, ["Send"])
            XCTAssertEqual(clicked, 0)
        }
    }

    func testAPressThatCannotHaveHappenedMayBeDoneAnotherWay() {
        let certain: [(AXError, Bool?)] = [
            (.actionUnsupported, true), (.invalidUIElement, true), (.apiDisabled, nil), (.notImplemented, true),
            (.illegalArgument, nil), (.failure, false), (.attributeUnsupported, false)
        ]
        for (answer, offers) in certain {
            let app = FakeApp(["windows": "12"], answers: ["Row": answer])
            var clicked = 0
            let result = PressCheck.orElse(PressResult(app.press("Row", offersPress: offers), detail: "")) {
                clicked += 1
                return PressResult(.pressed, detail: "clicked")
            }
            XCTAssertEqual(result.outcome, .pressed, "\(answer.rawValue)")
            XCTAssertEqual(clicked, 1, "\(answer.rawValue)")
        }
        // Not listing a press is no proof when the app never answered the press either.
        XCTAssertFalse(PressCheck.provesNothingHappened(.cannotComplete, offersPress: false))
    }

    func testAnAppTooBusyToBeReadIsNotTakenForAChange() {
        let before = PressFacts(["value": "0", "windows": "3"])
        XCTAssertNil(PressFacts(["windows": "3"]).change(since: before), "its value could not be read any more")
        XCTAssertNil(PressFacts(["value": "0", "windows": "3", "title": "Mute"]).change(since: before), "read for the first time")
        XCTAssertEqual(PressFacts(["value": "1"]).change(since: before), "value")
    }

    func testTheContainerIsPressedOnlyWhenTheControlInItCertainlyWasNot() {
        func pressed(_ answers: [String: AXError]) -> (result: PressResult, presses: [String]) {
            let app = FakeApp(["value": "0"], answers: answers)
            let path = ["icon", "button", "row", "list"]
            let result = PressCheck.pressNearest("icon", press: { node in
                node == "icon" ? .skip : .tried(app.press(node), detail: node)
            }, parent: { node in path.firstIndex(of: node).flatMap { $0 + 1 < path.count ? path[$0 + 1] : nil } })
            return (result, app.presses)
        }
        let late = pressed(["button": .cannotComplete])
        XCTAssertEqual(late.presses, ["button"], "the row may do the same as its button")
        XCTAssertEqual(late.result.outcome, .uncertain)
        let refused = pressed(["button": .actionUnsupported])
        XCTAssertEqual(refused.presses, ["button", "row"])
        XCTAssertEqual(refused.result.outcome, .pressed)
        let nothing = pressed(["button": .actionUnsupported, "row": .invalidUIElement, "list": .actionUnsupported])
        XCTAssertEqual(nothing.result.outcome, .notPressed)
    }

    // MARK: - What the model hears

    func testAnUnconfirmedPressIsNeitherDoneNorFailedForThePlanner() throws {
        var ledger = TaskStateLedger(goal: "send the report to Sam")
        let detail = PressResult.uncertain("pressed Button \"Send\"").detail
        ledger.recordExecution(
            actions: [ActionStep(op: "press", label: "Send"), ActionStep(op: "press", label: "Archive")],
            resultLines: ["ERR press: \(detail)", "ERR press: no match for Archive"], stateFingerprint: "a", turn: 1
        )
        XCTAssertEqual(ledger.failedAttempts.map(\.mayHaveWorked), [true, false])
        XCTAssertTrue(ledger.completedSteps.isEmpty)
        let prompt = try XCTUnwrap(ledger.trustedPromptBlock())
        XCTAssertTrue(prompt.contains("MAY HAVE WORKED"), prompt)
        let failed = prompt.components(separatedBy: "\n").filter { $0.contains("FAILED:") }
        XCTAssertEqual(failed.count, 1, prompt)
        XCTAssertTrue(failed.first?.contains("Archive") ?? false, prompt)
    }

    func testAPressCheckedOnScreenAndRepeatedIsNotBlockedAsAFailedStep() {
        let state = StateFingerprint(bundleID: "com.example.mail", windowTitle: "Report", screenHash: 7)
        var breaker = LoopBreaker()
        let unsure = "ERR press: " + PressResult.uncertain("pressed Button \"Send\"").detail
        _ = breaker.recordTurn(turn: 1, preState: state, postState: state, actionSignature: "press send", failed: true, failureReason: unsure)
        XCTAssertNil(breaker.failedReasonIfExactRepeat(state: state, actionSignature: "press send"))
        _ = breaker.recordTurn(turn: 2, preState: state, postState: state, actionSignature: "press archive", failed: true, failureReason: "ERR press: no match")
        XCTAssertNotNil(breaker.failedReasonIfExactRepeat(state: state, actionSignature: "press archive"))
    }

    // MARK: - The browser's debug port

    func testAScriptTheBrowserHasIsNotRunASecondTime() async throws {
        let browser = try await FakeDevTools.start()
        defer { browser.stop() }
        let tools = SystemToolsEngine.shared
        // Reading leaves a kept connection behind, which the browser then drops as it gets the next request.
        let title = await tools.browserEvalJS("document.title", port: browser.port, onlyReads: true)
        XCTAssertTrue(title.ok, title.output)
        browser.dropsNext = 2

        let sent = await tools.browserEvalJS("document.querySelector('#send').click()", port: browser.port)
        XCTAssertFalse(sent.ok)
        XCTAssertTrue(PressCheck.isUncertain(sent.output), sent.output)
        XCTAssertEqual(browser.scripts.filter { $0.contains("click()") }.count, 1)
    }

    func testReadingThePageIsAskedAgainOnANewConnection() async throws {
        let browser = try await FakeDevTools.start()
        defer { browser.stop() }
        let tools = SystemToolsEngine.shared
        _ = await tools.browserEvalJS("document.title", port: browser.port, onlyReads: true)
        browser.dropsNext = 1
        let text = await tools.browserEvalJS("document.body.innerText", port: browser.port, onlyReads: true)
        XCTAssertTrue(text.ok, text.output)
        XCTAssertEqual(browser.scripts.filter { $0.contains("innerText") }.count, 2)
    }

    func testInputToAPageIsNeverSentTwice() {
        for method in ["Input.dispatchMouseEvent", "Input.dispatchKeyEvent", "Input.insertText", "Runtime.evaluate", "Runtime.callFunctionOn"] {
            XCTAssertFalse(SystemToolsEngine.isRepeatableCDPMethod(method), method)
        }
        for method in ["Page.captureScreenshot", "Page.navigate", "DOM.getDocument"] {
            XCTAssertTrue(SystemToolsEngine.isRepeatableCDPMethod(method), method)
        }
    }
}

/// A browser's debug port on this Mac: lists one tab and answers scripts over a WebSocket.
private final class FakeDevTools: @unchecked Sendable {
    let port: Int
    private let listener: NWListener
    private let lock = NSLock()
    private var received: [String] = []
    private var drops = 0

    var scripts: [String] { lock.withLock { received } }
    /// How many of the next requests are taken without an answer, the connection closed instead.
    var dropsNext: Int {
        get { lock.withLock { drops } }
        set { lock.withLock { drops = newValue } }
    }

    private init(listener: NWListener, port: Int) {
        self.listener = listener
        self.port = port
    }

    static func start() async throws -> FakeDevTools {
        let parameters = NWParameters.tcp
        parameters.requiredInterfaceType = .loopback
        let listener = try NWListener(using: parameters)
        let box = Box()
        listener.newConnectionHandler = { connection in
            connection.start(queue: .global())
            box.server?.readRequest(connection, Data())
        }
        let port: Int = try await withCheckedThrowingContinuation { continuation in
            listener.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    listener.stateUpdateHandler = nil
                    continuation.resume(returning: Int(listener.port?.rawValue ?? 0))
                case .failed(let error):
                    listener.stateUpdateHandler = nil
                    continuation.resume(throwing: error)
                default: break
                }
            }
            listener.start(queue: .global())
        }
        let server = FakeDevTools(listener: listener, port: port)
        box.server = server
        return server
    }

    private final class Box: @unchecked Sendable { var server: FakeDevTools? }

    func stop() { listener.cancel() }

    private func readRequest(_ connection: NWConnection, _ soFar: Data) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { data, _, done, error in
            var all = soFar
            if let data { all.append(data) }
            guard let end = all.range(of: Data("\r\n\r\n".utf8)) else {
                if error == nil, !done { self.readRequest(connection, all) }
                return
            }
            let head = String(decoding: all[..<end.lowerBound], as: UTF8.self)
            if let key = head.components(separatedBy: "\r\n").first(where: { $0.lowercased().hasPrefix("sec-websocket-key:") }) {
                let value = key.split(separator: ":", maxSplits: 1)[1].trimmingCharacters(in: .whitespaces)
                let accept = Data(Insecure.SHA1.hash(data: Data((value + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").utf8))).base64EncodedString()
                self.send(connection, Data("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: \(accept)\r\n\r\n".utf8))
                self.readFrames(connection, Data(all[end.upperBound...]))
            } else {
                let tab = #"[{"id":"T1","type":"page","title":"Mail","url":"https://example.com/","webSocketDebuggerUrl":"ws://127.0.0.1:\#(self.port)/devtools/page/T1"}]"#
                self.send(connection, Data("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: \(tab.utf8.count)\r\nConnection: close\r\n\r\n\(tab)".utf8))
            }
        }
    }

    private func readFrames(_ connection: NWConnection, _ buffer: Data) {
        var bytes = [UInt8](buffer)
        while let (opcode, payload, used) = Self.frame(bytes) {
            bytes.removeFirst(used)
            guard opcode == 1, let request = try? JSONSerialization.jsonObject(with: Data(payload)) as? [String: Any], let id = request["id"] as? Int else { continue }
            let script = (request["params"] as? [String: Any])?["expression"] as? String ?? ""
            let dropped = lock.withLock { () -> Bool in
                received.append(script)
                guard drops > 0 else { return false }
                drops -= 1
                return true
            }
            if dropped {
                connection.cancel()
                return
            }
            let answer = Data(#"{"id":\#(id),"result":{"result":{"type":"string","value":"done"}}}"#.utf8)
            send(connection, Data([0x81, UInt8(answer.count)]) + answer)
        }
        connection.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { data, _, done, error in
            guard let data, error == nil, !done else { return }
            self.readFrames(connection, Data(bytes) + data)
        }
    }

    /// One masked client frame: its opcode, its text and its length. Nil until all of it has arrived.
    private static func frame(_ b: [UInt8]) -> (UInt8, [UInt8], Int)? {
        guard b.count >= 2 else { return nil }
        var length = Int(b[1] & 0x7F), at = 2
        if length == 126 {
            guard b.count >= 4 else { return nil }
            length = Int(b[2]) << 8 | Int(b[3])
            at = 4
        }
        guard b.count >= at + 4 + length else { return nil }
        let mask = Array(b[at..<(at + 4)])
        let payload = b[(at + 4)..<(at + 4 + length)].enumerated().map { $0.element ^ mask[$0.offset % 4] }
        return (b[0] & 0x0F, payload, at + 4 + length)
    }

    private func send(_ connection: NWConnection, _ data: Data) {
        connection.send(content: data, completion: .contentProcessed { _ in })
    }
}
