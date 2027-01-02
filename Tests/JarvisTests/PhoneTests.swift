import CryptoKit
import Foundation
import os
import XCTest
@testable import JarvisCore

/// Benson from the user's phone.
@MainActor
final class PhoneTests: XCTestCase {
    // MARK: - A stand-in for the page

    /// Does what phone.html does.
    @MainActor
    private final class Phone {
        var id = "", start = "", key = Data()
        var desk: PhoneDesk
        private(set) var last: Int64 = 1_000
        private(set) var sent = Data()

        init(_ desk: PhoneDesk) { self.desk = desk }

        static func paired(_ desk: PhoneDesk, name: String = "iPhone") async throws -> Phone {
            let phone = Phone(desk), code = desk.newCode(for: "http://127.0.0.1")
            let secret = try XCTUnwrap(PhoneSeal.bytes(code.components(separatedBy: "#p=").last))
            let answer = await phone.ask(["op": "pair", "name": name], as: "pair", with: secret)
            let got = try XCTUnwrap(answer)
            phone.id = try XCTUnwrap(got["id"] as? String)
            phone.key = try XCTUnwrap(PhoneSeal.bytes(got["key"] as? String))
            phone.start = try XCTUnwrap(got["s"] as? String)
            return phone
        }

        /// Nil when it is a stranger.
        func ask(_ op: String, _ more: [String: Any] = [:]) async -> [String: Any]? {
            await ask(more.merging(["op": op]) { $1 }, as: id, with: key)
        }

        func ask(_ what: [String: Any], as id: String, with key: Data) async -> [String: Any]? {
            last += 1
            let number = last
            let text = try? JSONSerialization.data(withJSONObject: what.merging(["n": number, "s": start]) { $1 })
            sent = text.flatMap { PhoneSeal.seal($0, with: key, about: "ask:\(id)") } ?? Data()
            guard let answer = await desk.sealed(from: id, body: sent) else { return nil }
            let plain = PhoneSeal.open(answer, with: key, about: "answer:\(id):\(number)")
            XCTAssertNotNil(plain, "sealed to this request")
            return plain.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
        }

        /// Whether it has a PIN, told when something changed since `since`.
        func hasPin(since: Int) async -> Bool? { await ask("look", ["v": since])?["pin"] as? Bool }

        /// What it shows now.
        func look() async -> [String: Any] { await ask("look", ["v": -1]) ?? [:] }

        func lines() async -> [String] {
            (await look()["lines"] as? [[String: Any]] ?? []).map { "\($0["who"] as? String ?? ""): \($0["text"] as? String ?? "")" }
        }

        func question() async -> (id: Int, takes: String)? {
            guard let open = await look()["ask"] as? [String: Any], let id = open["id"] as? Int, let takes = open["takes"] as? String else { return nil }
            return (id, takes)
        }

        func problem(_ op: String, _ more: [String: Any] = [:]) async -> String? { await ask(op, more)?["problem"] as? String }
    }

    private let state = AppState.shared
    private var file = URL(fileURLWithPath: "/")
    private var desk: PhoneDesk!
    private var said: [String] = [], answers: [Bool] = [], stops = 0
    private let clock = OSAllocatedUnfairLock(initialState: Date(timeIntervalSince1970: 1_798_718_400))
    private let kept = OSAllocatedUnfairLock<String?>(initialState: nil)

    override func setUp() async throws {
        file = FileManager.default.temporaryDirectory.appendingPathComponent("benson-phones-\(UUID().uuidString).json")
        rest()
        desk = newDesk()
    }

    override func tearDown() async throws {
        desk.close()
        rest()
        try? FileManager.default.removeItem(at: file)
    }

    private func rest() {
        (state.phase, state.replyText, state.barNote, state.pendingConfirmation) = (.sleeping, nil, nil, nil)
        (state.liveStatusText, state.liveStatusTarget, state.isListeningPausedForLock) = ("", "", false)
    }

    private var secret: PhoneSecret { PhoneSecret(load: { [kept] in kept.withLock { $0 } }, save: { [kept] new in kept.withLock { $0 = new } }) }

    private var hands: PhoneDesk.Hands {
        PhoneDesk.Hands(
            say: { [unowned self] in said.append($0) }, stop: { [unowned self] in stops += 1 },
            answer: { [unowned self] in answers.append($0); state.pendingConfirmation = nil },
            picture: { Data([1, 2, 3]) }, hear: { "\($0.count) samples, the first \($0[0])" })
    }

    private func newDesk() -> PhoneDesk {
        PhoneDesk(state: state, secret: secret, hands: hands, file: file) { [clock] in clock.withLock { $0 } }
    }

    private func passes(_ time: TimeInterval) { clock.withLock { $0 += time } }

    private func asks(_ question: PendingConfirmation) { (state.phase, state.pendingConfirmation) = (.confirming, question) }

    private var sends: PendingConfirmation { PendingConfirmation(summary: "Send this message", reason: "", commandPreview: "On my way", isMessage: true) }

    private var opens: PendingConfirmation {
        var question = PendingConfirmation(summary: "Open example.com", reason: "", commandPreview: "https://example.com")
        question.onlyOpens = true
        return question
    }

    // MARK: - The seal

    /// The same as the page, Windows and Linux: Tests/Shared/phone.json.
    func testTheSealIsTheOneOfThePage() throws {
        let shared = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared/phone.json")
        let all = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: shared)) as? [String: Any])
        let seals = try XCTUnwrap(all["seals"] as? [[String: String]])
        XCTAssertGreaterThan(seals.count, 2)
        for one in seals {
            let about = try XCTUnwrap(one["about"]), text = Data(try XCTUnwrap(one["text"]).utf8)
            let key = Data(SHA256.hash(data: Data(try XCTUnwrap(one["keyFrom"]).utf8))), packed = try XCTUnwrap(PhoneSeal.bytes(one["sealed"]))
            let nonce = try ChaChaPoly.Nonce(data: XCTUnwrap(PhoneSeal.bytes(one["nonce"])))
            XCTAssertEqual(PhoneSeal.seal(text, with: key, about: about, nonce: nonce), packed)
            XCTAssertEqual(PhoneSeal.open(packed, with: key, about: about), text)
            XCTAssertNil(PhoneSeal.open(packed, with: key, about: about + "0"), "for something else")
            for at in stride(from: 0, to: packed.count, by: 7) {
                var changed = [UInt8](packed)
                changed[at] ^= 1
                XCTAssertNil(PhoneSeal.open(Data(changed), with: key, about: about), "byte \(at) changed")
            }
        }
    }

    // MARK: - Pairing

    func testACodePairsOnePhoneOnce() async throws {
        let code = try XCTUnwrap(PhoneSeal.bytes(desk.newCode(for: "http://127.0.0.1").components(separatedBy: "#p=").last))
        let first = await Phone(desk).ask(["op": "pair", "name": "  My\u{7} phone "], as: "pair", with: code)
        XCTAssertNotNil(first?["key"])
        XCTAssertEqual(desk.paired.map(\.name), ["My phone"])
        XCTAssertFalse(desk.hasCode)
        let second = await Phone(desk).ask(["op": "pair", "name": "Other"], as: "pair", with: code)
        XCTAssertNil(second)
    }

    func testACodeDiesAfterFiveMinutes() async throws {
        let code = try XCTUnwrap(PhoneSeal.bytes(desk.newCode(for: "http://127.0.0.1").components(separatedBy: "#p=").last))
        passes(PhoneDesk.codeLife + 1)
        XCTAssertFalse(desk.hasCode)
        let late = await Phone(desk).ask(["op": "pair"], as: "pair", with: code)
        XCTAssertNil(late)
    }

    func testPairedPhonesStayPaired_AndTheFileAloneOpensNothing() async throws {
        let phone = try await Phone.paired(desk)
        let file = try String(contentsOf: self.file, encoding: .utf8)
        XCTAssertFalse(file.contains(phone.key.base64EncodedString()) || file.contains(PhoneSeal.text(phone.key)))
        XCTAssertEqual(try FileManager.default.attributesOfItem(atPath: self.file.path)[.posixPermissions] as? Int, 0o600)
        desk = newDesk()
        phone.desk = desk
        // Another start: the phone is told its name once, and nothing is done.
        let told = await phone.ask("say", ["text": "open notes"])
        phone.start = try XCTUnwrap(told?["s"] as? String)
        XCTAssertEqual(said, [])
        let again = await phone.problem("say", ["text": "open notes"])
        XCTAssertNil(again)
        XCTAssertEqual(said, ["open notes"])
        kept.withLock { $0 = nil }
        desk = newDesk()
        phone.desk = desk
        let stranger = await phone.ask("look")
        XCTAssertNil(stranger, "the key is not in the file")
    }

    func testARemovedPhoneIsAStranger() async throws {
        let phone = try await Phone.paired(desk)
        desk.remove(try XCTUnwrap(desk.paired.first))
        let answer = await phone.ask("say", ["text": "open notes"])
        XCTAssertNil(answer)
        XCTAssertEqual(said, [])
    }

    func testNothingCountsTwice() async throws {
        let phone = try await Phone.paired(desk)
        _ = await phone.ask("say", ["text": "open notes"])
        let again = await desk.sealed(from: phone.id, body: phone.sent)
        XCTAssertNotNil(again)
        XCTAssertEqual(said, ["open notes"])
        let wrongKey = await phone.ask(["op": "say", "text": "open mail"], as: phone.id, with: PhoneSeal.random(32))
        XCTAssertNil(wrongKey)
        XCTAssertEqual(said, ["open notes"])
    }

    // MARK: - The server

    func testOnlyTheOwnNetworkGetsIn() {
        for (address, isNear) in [([127, 0, 0, 1], true), ([192, 168, 1, 20], true), ([10, 0, 0, 4], true), ([172, 16, 0, 1], true), ([172, 32, 0, 1], false),
                                  ([100, 101, 102, 103], true), ([100, 128, 0, 1], false), ([8, 8, 8, 8], false)] as [([UInt8], Bool)] {
            XCTAssertEqual(PhoneServer.isNear(Data(address)), isNear, "\(address)")
        }
        for (host, isOurs) in ["192.168.1.5:47113": true, "[::1]:47113": true, "localhost:47113": true, "desk.tail1234.ts.net:47113": true,
                               "evil.example": false, "ts.net.evil.example:47113": false, "": false] {
            XCTAssertEqual(PhoneServer.isOurs(host), isOurs, host)
        }
    }

    /// Over a real connection, from this Mac to itself.
    func testTheServerHandsOutThePageAndNothingElse() async throws {
        XCTAssertTrue(desk.open(port: 0, onlyFromHere: true))
        let root = "http://127.0.0.1:\(desk.port)"
        func get(_ path: String, _ change: (inout URLRequest) -> Void = { _ in }) async throws -> (Int, HTTPURLResponse, Data) {
            var request = try URLRequest(url: XCTUnwrap(URL(string: root + path)))
            change(&request)
            let (body, reply) = try await URLSession.shared.data(for: request)
            let http = try XCTUnwrap(reply as? HTTPURLResponse)
            return (http.statusCode, http, body)
        }
        let (status, reply, body) = try await get("/")
        XCTAssertEqual(status, 200)
        let page = try XCTUnwrap(String(data: body, encoding: .utf8))
        let script = try XCTUnwrap(page.components(separatedBy: "<script>").last?.components(separatedBy: "</script>").first)
        let policy = try XCTUnwrap(reply.value(forHTTPHeaderField: "Content-Security-Policy"))
        XCTAssertTrue(policy.contains("'sha256-\(Data(SHA256.hash(data: Data(script.utf8))).base64EncodedString())'"), policy)
        let icon = try await get("/icon.png").0, other = try await get("/phones.json").0
        XCTAssertEqual([icon, other], [200, 404])
        let stranger = try await get("/m") { $0.httpMethod = "POST"; $0.httpBody = Data(count: 100); $0.setValue("nobody", forHTTPHeaderField: "X-Benson-Phone") }.0
        XCTAssertEqual(stranger, 403)
        let port = desk.port
        desk.close()
        XCTAssertTrue(desk.open(port: port, onlyFromHere: true))
        XCTAssertEqual(desk.port, port, "the port is free again at once")
    }

    // MARK: - Commands

    func testWhatIsSaidThereIsDoneHere_AndTheAnswerComesBack() async throws {
        let phone = try await Phone.paired(desk)
        _ = await phone.ask("say", ["text": " what's on my list? "])
        XCTAssertEqual(said, ["what's on my list?"])
        state.phase = .thinking
        for text in ["Two", "Two things."] { state.replyText = text }
        state.phase = .sleeping
        let lines = await phone.lines()
        XCTAssertEqual(lines, ["you: what's on my list?", "benson: Two things."])
    }

    func testATaskWithoutWordsStillSaysHowItEnded() async throws {
        let phone = try await Phone.paired(desk)
        _ = await phone.ask("say", ["text": "tidy up"])
        (state.phase, state.phase) = (.acting, .sleeping)
        _ = await phone.ask("say", ["text": "tidy up more"])
        state.phase = .acting
        _ = await phone.ask("stop")
        state.phase = .sleeping
        _ = await phone.ask("say", ["text": "message Sam"])
        asks(sends)
        let open = await phone.question()
        _ = await phone.ask("answer", ["id": try XCTUnwrap(open?.id), "yes": false])
        state.phase = .sleeping
        let lines = await phone.lines()
        XCTAssertEqual(lines, ["you: tidy up", "benson: Done.", "you: tidy up more", "benson: Stopped.", "you: message Sam", "benson: OK, I left it."])
        XCTAssertEqual(stops, 1)
    }

    func testALockedMacTakesNoCommand() async throws {
        let phone = try await Phone.paired(desk)
        state.isListeningPausedForLock = true
        let problem = await phone.problem("say", ["text": "open notes"])
        XCTAssertEqual(problem, "locked")
        XCTAssertEqual(said, [])
    }

    func testScreenAndSpeech() async throws {
        let phone = try await Phone.paired(desk)
        let seen = await phone.ask("screen")
        XCTAssertEqual(seen?["jpeg"] as? String, "AQID")
        let again = await phone.ask("screen", ["have": seen?["p"] as? String ?? ""])
        XCTAssertEqual(again?["same"] as? Bool, true, "nothing has changed, so nothing is sent")
        XCTAssertNil(again?["jpeg"])
        let talk = [Int16](repeating: 258, count: 8_000).withUnsafeBytes { Data($0) }
        let heard = await phone.ask("hear", ["pcm": talk.base64EncodedString()])?["text"] as? String
        XCTAssertEqual(heard, "8000 samples, the first 258")
    }

    // MARK: - Yes and no

    func testNoAlwaysCounts_YesNeedsMoreThanThePhone() async throws {
        let phone = try await Phone.paired(desk)
        asks(sends)
        let first = await phone.question()
        XCTAssertEqual(first?.takes, "computer")
        for words in ["yes", "send it"] {
            let problem = await phone.problem("say", ["text": words])
            XCTAssertEqual(problem, "press", words)
        }
        let yes = await phone.problem("answer", ["id": try XCTUnwrap(first?.id), "yes": true])
        XCTAssertEqual(yes, "computer")
        XCTAssertEqual(answers, [])
        _ = await phone.ask("answer", ["id": try XCTUnwrap(first?.id), "yes": false])
        XCTAssertEqual(answers, [false])
    }

    func testThePinIsForOpeningAPage_NotForSending() async throws {
        let phone = try await Phone.paired(desk)
        for pin in ["123", "abcd", "123456789"] {
            let problem = await phone.problem("guard", ["pin": pin])
            XCTAssertEqual(problem, "pin", pin)
        }
        let before = await phone.look()["v"] as? Int
        async let waiting = phone.hasPin(since: before ?? 0)
        _ = await phone.ask("guard", ["pin": "4711"])
        let told = await waiting
        XCTAssertEqual(told, true, "the page hears of it, or its card would stay")
        let second = await phone.problem("guard", ["pin": "9999"])
        XCTAssertEqual(second, "pin", "it is chosen once")
        asks(opens)
        let page = await phone.question()
        XCTAssertEqual(page?.takes, "pin")
        let wrong = await phone.problem("answer", ["id": try XCTUnwrap(page?.id), "yes": true, "pin": "4712"])
        let other = await phone.problem("answer", ["id": try XCTUnwrap(page?.id) + 1, "yes": true, "pin": "4711"])
        XCTAssertEqual([wrong, other], ["pin", "gone"])
        let right = await phone.problem("answer", ["id": try XCTUnwrap(page?.id), "yes": true, "pin": "4711"])
        XCTAssertNil(right)
        XCTAssertEqual(answers, [true])
        asks(sends)
        let message = await phone.question()
        let sending = await phone.problem("answer", ["id": try XCTUnwrap(message?.id), "yes": true, "pin": "4711"])
        XCTAssertEqual(sending, "computer")
        XCTAssertEqual(answers, [true])
    }

    func testFiveWrongPinsLockIt() async throws {
        let phone = try await Phone.paired(desk)
        _ = await phone.ask("guard", ["pin": "4711"])
        asks(opens)
        let open = await phone.question(), id = try XCTUnwrap(open?.id)
        var problems: [String?] = []
        for _ in 1...PairedPhone.mostWrongPins { problems.append(await phone.problem("answer", ["id": id, "yes": true, "pin": "0000"])) }
        XCTAssertEqual(problems, ["pin", "pin", "pin", "pin", "pin-locked"])
        // From now on it is answered at the Mac.
        let right = await phone.problem("answer", ["id": id, "yes": true, "pin": "4711"]), after = await phone.question()
        XCTAssertEqual([right, after?.takes], ["computer", "computer"])
        XCTAssertEqual(answers, [])
    }

    func testHowAYesIsProvedIsChosenRightAfterPairing_OrNeverAgain() async throws {
        let phone = try await Phone.paired(desk)
        passes(PhoneDesk.settingUp + 1)
        let late = await phone.problem("guard", ["pin": "4711"])
        XCTAssertEqual(late, "late")
    }

    func testAFaceSaysYesToAnything_OnceAndToOneQuestion() async throws {
        let phone = try await Phone.paired(desk), face = P256.Signing.PrivateKey(), host = "desk.tail1234.ts.net"
        func client(_ kind: String, _ number: Any?, at page: String) throws -> Data {
            try JSONSerialization.data(withJSONObject: ["type": kind, "challenge": number ?? "", "origin": page])
        }
        func make(at page: String) async throws -> String? {
            let number = await phone.ask("number", ["id": 0])?["number"]
            return await phone.problem("guard", ["pass": "k", "key": PhoneSeal.text(face.publicKey.derRepresentation),
                                                 "client": PhoneSeal.text(try client("webauthn.create", number, at: page))])
        }
        let plain = try await make(at: "http://192.168.1.5:47113"), sealed = try await make(at: "https://\(host):47113")
        XCTAssertEqual(plain, "face", "only on an https page")
        XCTAssertNil(sealed)

        func proof(_ id: Int, flags: UInt8 = 5, for host: String = "desk.tail1234.ts.net") async throws -> [String: Any] {
            let number = await phone.ask("number", ["id": id])?["number"]
            let about = Data(SHA256.hash(data: Data(host.utf8))) + Data([flags, 0, 0, 0, 1]), said = try client("webauthn.get", number, at: "https://\(host):47113")
            let signature = try face.signature(for: about + Data(SHA256.hash(data: said)))
            return ["id": id, "yes": true, "about": PhoneSeal.text(about), "client": PhoneSeal.text(said), "signature": PhoneSeal.text(signature.derRepresentation)]
        }
        asks(sends)
        let first = await phone.question(), id = try XCTUnwrap(first?.id)
        XCTAssertEqual(first?.takes, "face")
        for (what, wrong) in [("nobody was recognised", try await proof(id, flags: 1)), ("another page", try await proof(id, for: "evil.example")), ("no proof", ["id": id, "yes": true])] {
            let problem = await phone.problem("answer", wrong)
            XCTAssertEqual(problem, "face", what)
        }
        let right = try await proof(id), good = await phone.problem("answer", right)
        XCTAssertNil(good)
        XCTAssertEqual(answers, [true])
        asks(sends)
        let second = await phone.question(), next = try XCTUnwrap(second?.id)
        let again = await phone.problem("answer", right.merging(["id": next]) { $1 })
        XCTAssertEqual(again, "face", "a proof is for one question")
        XCTAssertEqual(answers, [true])
    }

    // MARK: - Tailscale

    func testTheCodeIsThereByItselfUntilAPhoneIs() async throws {
        let name = "benson-phone-\(UUID().uuidString)", defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        // Through Tailscale, so that nothing in the test listens on the network.
        defaults.set(PhoneWay.tailscale.rawValue, forKey: "jarvis.phone.way")
        let isTailscaleOn = OSAllocatedUnfairLock(initialState: false)
        let tailscale = Tailscale(run: { arguments in
            (0, arguments[0] != "status" ? "" : isTailscaleOn.withLock { $0 } ? #"{"BackendState":"Running","Self":{"DNSName":"desk.tail1234.ts.net."}}"# : #"{"BackendState":"Stopped"}"#)
        })
        let remote = PhoneRemote(state: state, secret: secret, hands: hands, file: nil, tailscale: tailscale, defaults: defaults)
        func until(_ what: String, _ isSo: () -> Bool) async {
            for _ in 0..<400 where !isSo() { try? await Task.sleep(for: .milliseconds(20)) }
            XCTAssertTrue(isSo(), what)
        }
        await remote.turn(true)
        XCTAssertTrue(remote.showsCode)
        XCTAssertNil(remote.code, "nobody looks at it")
        remote.watch(true)
        await until("it says what is missing") { remote.problem != nil }
        XCTAssertNil(remote.code)
        isTailscaleOn.withLock { $0 = true }
        await until("it looks again by itself") { remote.code != nil }
        XCTAssertNil(remote.problem)
        remote.watch(false)
        XCTAssertNil(remote.code)
        XCTAssertFalse(remote.desk.hasCode, "a code nobody looks at is no longer good")
        remote.watch(true)
        await until("a new one") { remote.code != nil }
        _ = try await Phone.paired(remote.desk)
        await until("it makes room for the phone") { !remote.showsCode && remote.code == nil }
        remote.add()
        await until("one more") { remote.code != nil }
        remote.watch(false)
        remote.watch(true)
        XCTAssertFalse(remote.showsCode, "only for that click")
        remote.remove(try XCTUnwrap(remote.phones.first))
        await until("without a phone it is there again") { remote.code != nil }
        await remote.turn(false)
        XCTAssertFalse(remote.showsCode)
        XCTAssertNil(remote.code)
    }

    func testTailscaleIsAskedForOneAddress_AndGivesItBack() async {
        let asked = OSAllocatedUnfairLock<[String]>(initialState: [])
        func tool(_ status: String, serve: (Int32, String) = (0, "")) -> Tailscale {
            Tailscale(run: { arguments in
                asked.withLock { $0.append(arguments.joined(separator: " ")) }
                return arguments[0] == "status" ? (0, status) : serve
            })
        }
        let good = tool(#"{"BackendState":"Running","Self":{"DNSName":"desk.tail1234.ts.net."}}"#)
        let state = await good.look()
        XCTAssertEqual(state, Tailscale.State(isThere: true, name: "desk.tail1234.ts.net"))
        let problem = await good.open(port: 47_113)
        XCTAssertNil(problem)
        await good.close(port: 47_113)
        XCTAssertEqual(asked.withLock { $0 }, ["status --json", "serve --bg --https=47113 http://127.0.0.1:47113", "serve --https=47113 off"])
        let off = await tool(#"{"BackendState":"Stopped"}"#).look(), missing = await Tailscale(run: { _ in nil }).look()
        XCTAssertEqual([off, missing], [Tailscale.State(isThere: true, name: nil), Tailscale.State(isThere: false, name: nil)])
        let refused = await tool("", serve: (1, "HTTPS is not enabled\n")).open(port: 47_113)
        XCTAssertNotNil(refused)
    }
}
