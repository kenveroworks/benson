import XCTest
@testable import JarvisCore

/// "Benson, open flights" is for Benson; "Benson is really good at finding flights" is about it.
final class NameCheckTests: XCTestCase {
    private func address(_ live: String, woke: Bool = true) -> SpokenAddress {
        SpokenAddress(live: live, wakeWord: "benson", wokeBenson: woke)
    }

    func testTheSentenceIsPutBackTogether() {
        XCTAssertEqual(address("benson is really good at").sentence(command: "is really good at finding flights."),
                       "Benson is really good at finding flights.")
        XCTAssertEqual(address("yeah so benson basically").sentence(command: "basically clicks things for you"),
                       "yeah so Benson basically clicks things for you")
        XCTAssertEqual(address("benson").sentence(command: "open my email"), "Benson open my email")
        XCTAssertEqual(address("Benson's really quick now").sentence(command: "really quick now"), "Benson's really quick now")
    }

    func testOnlyAFewWordsBeforeTheNameAreKept() {
        let before = (1...40).map { "word\($0)" }.joined(separator: " ")
        let lead = address(before + ". benson open my email").lead.split(separator: " ")
        XCTAssertEqual(lead.count, SpokenAddress.maxLeadWords)
        XCTAssertEqual(lead.last, "word40.")
        XCTAssertFalse(lead.contains("word1"))
    }

    /// Benson is awake and the live transcript wrote "bans" for its name; the final pass has it right.
    func testANameOnlyTheFinalWordingHasIsCheckedToo() {
        func sentence(_ text: String) -> String? {
            let command = TranscriptHelpers.cleanRefinedTranscript(text, wakeWord: "benson", capturedViaWakeWord: false)
            return SpokenAddress(openMic: text, wakeWord: "benson")?.sentence(command: command)
        }
        XCTAssertEqual(sentence("Benson can sort out your photos."), "Benson can sort out your photos")
        XCTAssertEqual(sentence("Okay, Benson, add milk to the list"), "Okay, Benson add milk to the list")
        XCTAssertNil(sentence("Add milk to the list"))
        XCTAssertNil(sentence("Play the song Bohemian Rhapsody"))
    }

    /// "Tell Sam the soup is ready, Benson typed this for me" used to arrive as its last words only.
    func testAListeningBensonKeepsWhatWasSaidBeforeItsName() {
        for said in ["Tell Sam the soup is ready, Benson typed this for me.",
                     "I said tell her we're late. Benson is driving, so I can't type.",
                     "Reply that it works now, Benson fixed it while I made coffee",
                     "See you at five. Benson, open my email",
                     "No, the part where Benson books the table should come first"] {
            let kept = TranscriptHelpers.cleanRefinedTranscript(said, wakeWord: "benson", capturedViaWakeWord: false)
            XCTAssertEqual(kept, said)
            let edge = CharacterSet(charactersIn: ".")
            XCTAssertEqual(WakeAndSTTManager.extractActiveCommand(fullText: said, wakeWord: "benson", capturedViaWakeWord: false, baseline: ""),
                           said.trimmingCharacters(in: edge))
            XCTAssertNil(WakeAndSTTManager.openMicAddress(in: said, wakeWord: "benson", isHeldForMedia: false), said)
            // Who it was said to is still judged, by the whole sentence.
            XCTAssertEqual(SpokenAddress(openMic: said, wakeWord: "benson")?.sentence(command: kept), said)
        }
    }

    func testANameAtTheFrontIsTakenOff() {
        for (said, command) in [("Benson, open my email.", "open my email"), ("Hey Benson open my email", "open my email"),
                                ("Okay, Benson, tell him Benson wrote this", "tell him Benson wrote this"), ("Benson", "")] {
            XCTAssertEqual(WakeAndSTTManager.afterLeadingName(in: said, wakeWord: "benson"), command, said)
        }
        XCTAssertNil(WakeAndSTTManager.afterLeadingName(in: "open my email", wakeWord: "benson"))
        XCTAssertEqual(WakeAndSTTManager.said(in: "scroll down. Benson, open my email", after: "scroll down."), "Benson, open my email")
    }

    func testOtherNamesForTheAssistant() {
        XCTAssertEqual(SpokenAddress(live: "so friday can you", wakeWord: "friday", wokeBenson: false).sentence(command: "can you see this"),
                       "so Friday can you see this")
    }

    func testTheQuestionGoesToAnOpenRouterEndpointThatKeepsNothing() async throws {
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [StubJevServer.self]
        StubJevServer.last = nil
        let triage = await JevClient(session: URLSession(configuration: config)).classifyVoiceUtterance(
            "Benson is really quick", wakeWord: "Benson", frontmostApp: "Notes", access: .openRouter(key: "test-key")
        )
        let (request, body) = try XCTUnwrap(StubJevServer.last)
        XCTAssertEqual(request.url?.absoluteString, "https://openrouter.ai/api/v1/decisions")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer test-key")
        XCTAssertEqual(body["model"] as? String, "typesafe/jev-1.16")
        XCTAssertEqual(body["state"] as? String, "Assistant name: Benson\nActive macOS app: Notes\nTranscript: Benson is really quick")
        let provider = try XCTUnwrap(body["provider"] as? [String: Any])
        XCTAssertEqual(provider["data_collection"] as? String, "deny")
        XCTAssertEqual(provider["zdr"] as? Bool, true)
        let answer = try XCTUnwrap(triage)
        XCTAssertTrue(answer.isLikelySideChatter)
        XCTAssertEqual(try XCTUnwrap(answer.costUSD), 0.000008, accuracy: 0.0000001)
    }

    /// The live transcript often has the name first and its 's a moment later.
    func testAnApostropheThatArrivesLateStillCounts() {
        func name(_ heard: String, _ then: String) -> String {
            let live = WakeAndSTTManager.transcriptWithName(heard, then: then, wakeWord: "benson")
            return SpokenAddress(live: live, wakeWord: "benson", wokeBenson: true).sentence(command: "really quick")
        }
        XCTAssertEqual(name("Benson", "Benson's really quick"), "Benson's really quick")
        XCTAssertEqual(name("yeah so Benson", "yeah so Benson\u{2019}s really quick"), "yeah so Benson's really quick")
        XCTAssertEqual(name("Benson", "Benson open what's new"), "Benson really quick")
        XCTAssertEqual(name("Benson", "I think Benson's really quick"), "Benson really quick", "other words in front: another sentence")
        XCTAssertEqual(WakeAndSTTManager.transcriptWithName("", then: "Benson's quick", wakeWord: "benson"), "", "the name was never heard")
    }

    @MainActor
    func testAnOpenRouterKeyIsUsedOnlyWhileTheModelRunsThere() {
        let state = AppState.shared
        let provider = state.providerChoice
        defer { state.providerChoice = provider }
        state.providerChoice = .anthropic
        if !state.hasJevKey { XCTAssertNil(state.nameCheckAccess) }
    }
}

final class StubJevServer: URLProtocol, @unchecked Sendable {
    nonisolated(unsafe) static var last: (URLRequest, [String: Any])?

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        var data = Data()
        if let stream = request.httpBodyStream {
            stream.open()
            var buffer = [UInt8](repeating: 0, count: 4_096)
            while case let n = stream.read(&buffer, maxLength: buffer.count), n > 0 { data.append(contentsOf: buffer[..<n]) }
            stream.close()
        }
        Self.last = (request, (try? JSONSerialization.jsonObject(with: data) as? [String: Any]) ?? [:])
        let reply = #"{"answers":{"addressed_to_assistant":{"noul":0.02},"wants_sleep":{"noul":0.01}},"usage":{"input_tokens":380,"cost":0.000008}}"#
        client?.urlProtocol(self, didReceive: HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(reply.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    /// "What should the message say?" "Say it's from you, Benson, as a test": an answer is never judged as talk about Benson.
    func testWhatIsSaidAfterBensonsOwnQuestionIsTheAnswer() {
        let asked = Date()
        XCTAssertTrue(JarvisOrchestrator.isAnswer(askedAt: asked, now: asked.addingTimeInterval(7)))
        XCTAssertFalse(JarvisOrchestrator.isAnswer(askedAt: asked, now: asked.addingTimeInterval(60)), "too long ago")
        XCTAssertFalse(JarvisOrchestrator.isAnswer(askedAt: nil, now: asked), "nothing was asked")
    }
}
