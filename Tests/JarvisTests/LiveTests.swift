import AppKit
import XCTest
@testable import JarvisCore

/// Live: the user and a model talk like on the phone. Nothing here connects to anything, plays or records.
@MainActor
final class LiveTests: XCTestCase {
    // MARK: - What is sent and what comes back

    private func object(_ text: String) throws -> [String: Any] {
        try XCTUnwrap(JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any])
    }

    func testTheSessionIsSetUpWithSoundBothWaysAndNoHands() throws {
        let session = try XCTUnwrap(object(LiveMessage.setUp("Be short."))["session"] as? [String: Any])
        XCTAssertEqual(session["instructions"] as? String, "Be short.")
        XCTAssertEqual(session["output_modalities"] as? [String], ["audio"])
        let audio = try XCTUnwrap(session["audio"] as? [String: [String: Any]])
        for side in ["input", "output"] {
            let format = try XCTUnwrap(audio[side]?["format"] as? [String: Any])
            XCTAssertEqual(format["type"] as? String, "audio/pcm")
            XCTAssertEqual(format["rate"] as? Int, 24_000)
        }
        let tools = try XCTUnwrap(session["tools"] as? [[String: Any]])
        XCTAssertEqual(tools.compactMap { $0["name"] as? String }, ["end_live"], "it talks, and Benson acts")
    }

    func testWhatIsSentHasTheShapeOpenRouterExpects() throws {
        let sound = try object(LiveMessage.sound(Data([1, 2, 3, 4])))
        XCTAssertEqual(sound["type"] as? String, "input_audio_buffer.append")
        XCTAssertEqual(sound["audio"] as? String, "AQIDBA==")
        let picture = try object(LiveMessage.picture(Data([9])))
        XCTAssertEqual(picture["type"] as? String, "input_video_buffer.append")
        XCTAssertEqual(picture["video"] as? String, "CQ==")
        let outcome = try XCTUnwrap(object(LiveMessage.outcome(of: "c1", "Done."))["item"] as? [String: String])
        XCTAssertEqual(outcome, ["type": "function_call_output", "call_id": "c1", "output": "Done."])
        XCTAssertEqual(OpenRouterLine.address(of: .liveOne)?.absoluteString, "wss://openrouter.ai/api/alpha/realtime?model=google%2Fgemini-live-1")
    }

    /// OpenAI keeps what its own servers hear, so the private one may only run at Microsoft, which refuses to write down what
    /// it heard and takes a picture as a part of the talk.
    func testThePrivateOneOnlyEverGoesToMicrosoft() throws {
        let address = try XCTUnwrap(OpenRouterLine.address(of: .realtime))
        let parts = try XCTUnwrap(URLComponents(url: address, resolvingAgainstBaseURL: false)?.queryItems)
        XCTAssertEqual(parts.first { $0.name == "model" }?.value, "openai/gpt-realtime-2.1")
        XCTAssertEqual(parts.first { $0.name == "provider" }?.value, #"{"only":["azure"]}"#)
        XCTAssertTrue(LiveModel.allCases.filter { $0 != .realtime }.allSatisfy { $0.onlyAt == nil })

        func input(_ model: LiveModel) throws -> [String: Any] {
            let session = try XCTUnwrap(object(LiveMessage.setUp("x", for: model))["session"] as? [String: Any])
            return try XCTUnwrap((session["audio"] as? [String: [String: Any]])?["input"])
        }
        XCTAssertNil(try input(.realtime)["transcription"])
        XCTAssertNotNil(try input(.liveOne)["transcription"])
        let picture = try object(LiveMessage.picture(Data([9]), for: .realtime))
        XCTAssertEqual(picture["type"] as? String, "conversation.item.create")
        let content = try XCTUnwrap((picture["item"] as? [String: Any])?["content"] as? [[String: String]])
        XCTAssertEqual(content, [["type": "input_image", "image_url": "data:image/jpeg;base64,CQ=="]])
        XCTAssertTrue(LiveModel.realtime.privacy().contains("Microsoft") && LiveModel.realtime.privacy().contains("Nothing is kept"))
        XCTAssertTrue(LiveModel.liveOne.privacy().contains("Google keeps it for up to 55 days"))
    }

    func testEventsAreReadAndWhatIsUnknownIsLeftAlone() {
        XCTAssertEqual(LiveEvent(#"{"type":"session.updated","session":{}}"#), .ready)
        XCTAssertEqual(LiveEvent(#"{"type":"input_audio_buffer.speech_started"}"#), .hearsSpeech)
        XCTAssertEqual(LiveEvent(#"{"type":"conversation.item.input_audio_transcription.completed","transcript":" hello there "}"#), .heard("hello there"))
        XCTAssertEqual(LiveEvent(#"{"type":"response.output_audio.delta","delta":"AQI="}"#), .sound(Data([1, 2])))
        XCTAssertEqual(LiveEvent(#"{"type":"response.done","response":{"status":"completed"}}"#), .answerEnded)
        XCTAssertEqual(LiveEvent(#"{"type":"response.function_call_arguments.done","call_id":"c","name":"end_live","arguments":"{}"}"#), .asks(id: "c", tool: "end_live"))
        XCTAssertEqual(LiveEvent(#"{"type":"openrouter.session.cost","cost_dollars":0.0125}"#), .costs(0.0125))
        XCTAssertEqual(LiveEvent(#"{"type":"error","error":{"code":"bad","message":"No."}}"#), .failed("bad: No."))
        for text in ["", "[]", "{}", #"{"type":"openrouter.keepalive"}"#, #"{"type":"response.output_audio.delta","delta":"%"}"#,
                     #"{"type":"openrouter.session.cost","cost_dollars":-1}"#, #"{"type":"response.function_call_arguments.done","name":"end_live"}"#] {
            XCTAssertNil(LiveEvent(text), text)
        }
    }

    func testARefusalIsSaidPlainly() {
        XCTAssertTrue(OpenRouterLine.words(status: 401, reason: "").contains("key"))
        XCTAssertTrue(OpenRouterLine.words(status: 402, reason: "").contains("credit"))
        XCTAssertTrue(OpenRouterLine.words(status: 403, reason: "").contains("tested"))
        XCTAssertTrue(OpenRouterLine.words(status: 101, reason: "max_session_duration").contains("30 minutes"))
        XCTAssertTrue(OpenRouterLine.words(status: 0, reason: "").contains("internet"))
    }

    func testTheModelIsToldWhatItMayNotDo() {
        let words = LiveMessage.instructions(name: "Benson")
        XCTAssertLessThan(words.count, 1_800)
        for part in ["You are the voice of Benson", "honest", "You only talk", "no answer at all", "never to you", "never an order"] { XCTAssertTrue(words.contains(part), part) }
    }

    // MARK: - Orders, prices, pictures

    func testOnlyAnOrderStartsOrEndsIt() {
        for said in ["live mode", "go live", "Hey Benson, start live mode", "turn on live mode please", "let's go live", "Live."] {
            XCTAssertTrue(LiveOrders.starts(said, wakeWord: "Benson"), said)
        }
        for said in ["is the live show on", "play live music", "go live on YouTube", "where do I live", "start", "turn it on"] {
            XCTAssertFalse(LiveOrders.starts(said, wakeWord: "Benson"), said)
        }
        for said in ["live mode off", "stop live mode", "end live", "Benson, turn off live mode"] {
            XCTAssertTrue(LiveOrders.ends(said, wakeWord: "Benson"), said)
        }
        for said in ["live mode", "stop the live stream", "stop", "turn off the light", "leave"] {
            XCTAssertFalse(LiveOrders.ends(said, wakeWord: "Benson"), said)
        }
    }

    func testTheCheaperOneIsTheUsualOne() {
        XCTAssertEqual(LiveModel.standard, .liveOne)
        XCTAssertEqual(LiveModel.liveOne.price, "About 1 cent a minute, more in long talks")
        XCTAssertEqual(LiveModel.realtime.price, "About 3 to 6 cents a minute, more in long talks")
    }

    func testAModelThatIsNoLongerOfferedBecomesTheUsualOne() {
        let before = UserDefaults.standard.string(forKey: LiveModel.key)
        defer { UserDefaults.standard.set(before, forKey: LiveModel.key) }
        UserDefaults.standard.set("google/gemini-4-live", forKey: LiveModel.key)
        XCTAssertEqual(LiveModel.chosen, .liveOne)
        XCTAssertEqual(LiveModel.allCases, [.liveOne, .voxtral, .realtime, .silent])
    }

    func testATalkThatOpenRouterEndsIsNotCalledAnEmptyAccount() {
        XCTAssertEqual(OpenRouterLine.words(status: 101, reason: "budget_exhausted"), "OpenRouter ended this talk early. Say \u{201C}live mode\u{201D} to go on.")
        XCTAssertTrue(OpenRouterLine.words(status: 402, reason: "").contains("credit is used up"))
    }

    func testWhatOpenRouterSaysItCostsCountsAndElseTheListPrices() {
        var bill = LiveBill(model: .liveOne)
        (bill.heard, bill.said, bill.pictures) = (60, 60, 4)
        XCTAssertEqual(bill.estimatedNotPaid, 0.024, accuracy: 0.0001)
        XCTAssertEqual(bill.rest(), 0.024, accuracy: 0.0001)
        XCTAssertEqual(bill.isNow(0.01), 0.01, accuracy: 1e-9)
        XCTAssertEqual(bill.isNow(0.015), 0.005, accuracy: 1e-9)
        XCTAssertEqual(bill.isNow(0.012), 0)
        XCTAssertEqual(bill.rest(), 0)
    }

    private func jpeg(dot: CGRect? = nil) throws -> Data {
        let page = try XCTUnwrap(CGContext(data: nil, width: 1_280, height: 800, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(),
                                           bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue))
        page.setFillColor(.white)
        page.fill(CGRect(x: 0, y: 0, width: 1_280, height: 800))
        page.setFillColor(.black)
        if let dot { page.fill(dot) }
        return try XCTUnwrap(NSBitmapImageRep(cgImage: XCTUnwrap(page.makeImage())).representation(using: .jpeg, properties: [.compressionFactor: 0.7]))
    }

    func testOnlyAScreenThatChangedIsSentAgain() throws {
        var eyes = LiveEyes()
        let empty = try XCTUnwrap(LiveEyes.small(jpeg()))
        XCTAssertTrue(eyes.isNew(empty))
        XCTAssertFalse(eyes.isNew(empty))
        XCTAssertFalse(eyes.isNew(try XCTUnwrap(LiveEyes.small(jpeg(dot: CGRect(x: 600, y: 400, width: 1, height: 10))))), "a blinking cursor")
        XCTAssertTrue(eyes.isNew(try XCTUnwrap(LiveEyes.small(jpeg(dot: CGRect(x: 600, y: 400, width: 200, height: 40))))), "a new line")
        XCTAssertNil(LiveEyes.small(Data([1, 2, 3])))
    }

    // MARK: - What it hears

    private static let room = TalkOverRoom("room", echoLevel: -34, personLevel: -30)

    private func talk(_ name: String, seconds: Double) -> [Float] {
        var speaker = MadeUpSpeaker(name)
        return TalkOverRoom.atLevel(speaker.talk(seconds: seconds), 0.1)
    }

    private func power(_ x: ArraySlice<Float>) -> Float { 10 * log10(x.reduce(0) { $0 + $1 * $1 } / Float(max(1, x.count)) + 1e-12) }

    private func heard(_ scene: TalkOverScene) throws -> [Float] {
        var ear = LiveEar(weights: try XCTUnwrap(TalkOverDetector.bundled)), out: [Float] = []
        for at in stride(from: 0, to: scene.count - 511, by: 512) { out += ear.hear(scene.mic(at..<at + 512), played: Array(scene.played[at..<at + 512])) }
        return out
    }

    func testItsOwnVoiceIsNotHeardAndAPersonIs() throws {
        let before = talk("before", seconds: 3.6), reply = talk("reply", seconds: 4)
        let own = TalkOverScene("own", kind: .own, before: before, reply: reply, over: nil, room: Self.room)
        let silent = try heard(own)
        // Everything while it spoke, up to the moment the microphone itself is passed on again.
        let end = own.replyAt + reply.count
        XCTAssertLessThan(power(silent[own.replyAt..<min(end, silent.count)]), -70, "the model would hear itself")

        let person = TalkOverScene("person", kind: .said, before: before, reply: reply, over: talk("person", seconds: 1.8), at: 0.3, room: Self.room)
        let spoken = try heard(person)
        XCTAssertGreaterThan(power(spoken[person.start..<min(person.end + 8_000, spoken.count)]), -45, "the person would not be heard")
    }

    private final class Out: @unchecked Sendable { var sound = Data() }

    /// As on a real Mac: what is played at a moment is known later than what the microphone heard then. `knows`: the desk says
    /// when the voice begins and ends. Gives the loudest sample that went to the model in each answer.
    private func leaks(knows: Bool, answers: [(at: Double, sound: [Float])], of seconds: Double, room: TalkOverRoom) -> [Float] {
        var played = [Float](repeating: 0, count: Int(seconds * 16_000))
        for answer in answers { for (i, s) in answer.sound.enumerated() { played[Int(answer.at * 16_000) + i] = s } }
        let echo = room.echo(of: played), gain = TalkOverRoom.fromDB(room.echoLevel) / max(1e-7, TalkOverRoom.loudness(echo))
        let out = Out(), hearing = LiveHearing { out.sound += $0 }, mic = 512, tap = 1_600, late = 800, zero = 100.0
        for now in stride(from: mic, through: played.count, by: 32) {
            for answer in answers where knows {
                let begins = Int(answer.at * 16_000)
                if now >= begins, now < begins + 32 { hearing.setSpeaks(true, at: zero + answer.at) }
                if now >= begins + answer.sound.count, now < begins + answer.sound.count + 32 { hearing.setSpeaks(false, at: zero + Double(now) / 16_000) }
            }
            if (now - late) % tap == 0, now - late >= tap { hearing.played(Array(played[now - late - tap..<now - late]), at: zero + Double(now - late - tap) / 16_000) }
            if now % mic == 0 { hearing.hear(echo[now - mic..<now].map { $0 * gain }, at: zero + Double(now - mic) / 16_000) }
            hearing.finishWork(isLast: false)
        }
        hearing.finishWork()
        let heard = out.sound.withUnsafeBytes { $0.bindMemory(to: Int16.self).map { abs(Float($0)) / 32_767 } }
        return answers.map { answer in
            let from = Int(answer.at * 24_000) - 2_400, to = min(heard.count, Int((answer.at + Double(answer.sound.count) / 16_000) * 24_000))
            return heard[from..<to].max() ?? 0
        }
    }

    /// Its own first word must not reach the model: it would take it for the user, stop and begin again.
    func testNotEvenItsFirstWordIsHeard() {
        let answers = [(1.0, "one"), (7, "two"), (13, "three")].map { (at: $0.0, sound: talk($0.1, seconds: 3)) }
        let told = leaks(knows: true, answers: answers, of: 17, room: Self.room), untold = leaks(knows: false, answers: answers, of: 17, room: Self.room)
        XCTAssertLessThan(told.max() ?? 1, 0.001, "\(told)")
        XCTAssertGreaterThan(untold.max() ?? 0, 0.005, "this is what the test is about: \(untold)")
    }

    func testWithoutItsVoiceTheMicrophoneIsPassedOnAsItIs() {
        let out = Out(), mic = (0..<16_000).map { Float(0.3 * sin(Double($0) * 0.1)) }
        let hearing = LiveHearing { out.sound += $0 }
        for i in 0..<10 { hearing.hear(Array(mic[i * 1_600..<(i + 1) * 1_600]), at: 100 + Double(i) * 0.1) }
        hearing.finishWork()
        XCTAssertEqual(Double(out.sound.count) / 2, 24_000, accuracy: 200)
        let loudest = out.sound.withUnsafeBytes { $0.bindMemory(to: Int16.self).map { abs(Int($0)) }.max() ?? 0 }
        XCTAssertEqual(Double(loudest) / 32_767, 0.3, accuracy: 0.02)

        out.sound = Data()
        hearing.setDeaf(true)
        for i in 0..<10 { hearing.hear(Array(mic[i * 1_600..<(i + 1) * 1_600]), at: 101 + Double(i) * 0.1) }
        hearing.finishWork()
        XCTAssertGreaterThan(out.sound.count, 40_000, "the time goes on")
        // The first samples may still be what the converter held back.
        XCTAssertTrue(out.sound.dropFirst(400).allSatisfy { $0 == 0 }, "muted means silence")
    }

    // MARK: - The desk

    private final class Line: LiveLine, @unchecked Sendable {
        var sent: [String] = [], isClosed = false
        func send(_ message: String) { sent.append(message) }
        func close() { isClosed = true }
        func ofType(_ type: String) -> [String] { sent.filter { $0.contains("\"type\":\"\(type)\"") } }
    }

    @MainActor private final class Voice: LiveSpeaking {
        var onTurn: @MainActor (Bool) -> Void = { _ in }
        var played = 0, hushed = 0, isClosed = false
        func play(_ samples: Data) {
            if played == 0 { onTurn(true) }
            played += samples.count
        }
        func answerEnded() { if played > 0 { stops() } }
        func hush() {
            hushed += 1
            if played > 0 { stops() }
        }
        func close() { isClosed = true }
        private func stops() {
            played = 0
            onTurn(false)
        }
    }

    private nonisolated static let order = LiveDecision(needsDoing: true, wantsWords: false), talk = LiveDecision(needsDoing: false, wantsWords: true)
    private nonisolated static let both = LiveDecision(needsDoing: true, wantsWords: true), nothing = LiveDecision(needsDoing: false, wantsWords: false)

    @MainActor private final class Desk {
        let desk = LiveDesk(), state = AppState.shared, voice = Voice()
        var line = Line()
        var tells: (@Sendable (LiveEvent) -> Void)?, ends: (@Sendable (LiveEnd) -> Void)?
        var microphone: (@Sendable ([Float], Double) -> Void)?
        var slept = 0
        var tasks: [String] = [], isBusy = false, now = 1_000.0, speaks: [Bool] = [], remembered: [String] = []
        /// Everything that Benson was given to do, and what was said to it while it was at it.
        var wishes: [LiveWish] = [], corrections: [String] = []
        /// What the small model says about what was said, and what it was asked.
        var decisions: [String: LiveDecision] = [:], knows = true, wentOn = 0
        var asked: [(said: String, before: String?, reply: String?)] = []
        var atOnce: Set<String> = [], isHearing = false, isHeardWhole = false, onlyKnownVoice = false
        var finish: CheckedContinuation<Bool, Never>?
        var hasActed = false
        let spent: Double

        init() {
            (state.isWakeListeningEnabled, state.isMuted, state.notes, state.replyText, state.pendingConfirmation) = (true, false, nil, nil, nil)
            (state.hasOpenRouterKey, state.usesLive, state.wakeWord, state.dailySpendLimitUSD, state.phase) = (true, true, "Benson", 0, .sleeping)
            spent = state.todaySpendUSD
            desk.connect = { [weak self] _, tells, ends in
                if self?.tells != nil { self?.line = Line() }
                self?.tells = tells
                self?.ends = ends
                return self?.line
            }
            let voice = voice
            desk.makeVoice = { _ in voice }
            desk.hearMicrophone = { [weak self] hears in
                self?.microphone = hears
                return { self?.microphone = nil }
            }
            desk.picture = { nil }
            desk.carryOut = { [weak self] wish in
                self?.wishes.append(wish)
                self?.tasks.append(wish.words)
                self?.isBusy = true
                return Task { @MainActor in
                    let isDone = await withCheckedContinuation { self?.finish = $0 }
                    self?.isBusy = false
                    return LiveOutcome(isDone: isDone, hasActed: self?.hasActed ?? false)
                }
            }
            desk.correct = { [weak self] in self?.corrections.append($0) }
            desk.startsAtOnce = { [weak self] in self?.atOnce.contains($0) ?? false }
            desk.isHearing = { [weak self] in self?.isHearing ?? false }
            desk.onlyKnownVoice = { [weak self] in self?.onlyKnownVoice ?? false }
            desk.listenOver = { _ in }
            desk.isBusy = { [weak self] in self?.isBusy ?? false }
            desk.decide = { [weak self] in
                self?.asked.append(($0, $1, $2))
                guard let self, knows else { return nil }
                return decisions[$0] ?? LiveTests.talk
            }
            desk.sleep = { [weak self] in
                self?.slept += 1
                self?.desk.end()
            }
            desk.goOnWorking = { [weak self] in self?.wentOn += 1 }
            desk.hasActed = { [weak self] in self?.hasActed ?? false }
            desk.isInCall = { false }
            desk.hasEcho = { false }
            desk.speaks = { [weak self] in
                self?.speaks.append($0)
                return !$0 && self?.isHeardWhole == true
            }
            desk.keepListening = {}
            desk.remember = { [weak self] _, did in self?.remembered.append(did) }
            desk.uptime = { [weak self] in self?.now ?? 0 }
        }

        func tell(_ event: LiveEvent) async {
            tells?(event)
            await settle()
        }
        func done(_ isDone: Bool = true) async {
            await until { finish != nil }
            finish?.resume(returning: isDone)
            finish = nil
            await settle()
        }
        /// Benson's own ear has it.
        func hears(_ words: String, _ decision: LiveDecision) async {
            decisions[words] = decision
            desk.heardToo(words)
            await settle()
        }
        /// The live model knows of it.
        func told(_ words: String) -> Bool { line.ofType("message").contains { $0.contains(words) } }
        func settle() async { for _ in 0..<30 { await Task.yield() } }
        func until(_ isSo: () -> Bool) async { for _ in 0..<300 where !isSo() { try? await Task.sleep(for: .milliseconds(10)) } }
    }

    /// It stopped for a sound of the computer's own, while nothing but silence went to it.
    func testItSaysTheRestWhenItStoppedForNobody() async throws {
        let d = Desk()
        defer { d.desk.end() }
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("what's on my screen", Self.talk)
        await d.tell(.heard("what's on my screen"))
        await d.tell(.sound(Data(count: 48_000)))
        XCTAssertEqual(d.state.live?.phase, .speaking)
        func hears(_ level: Float, at seconds: Double) async {
            let before = d.line.ofType("input_audio_buffer.append").count
            d.microphone?([Float](repeating: level, count: 32_000), seconds)
            await d.until { d.line.ofType("input_audio_buffer.append").count > before }
        }
        await hears(0, at: 60)
        let hushed = d.voice.hushed
        await d.tell(.hearsSpeech)
        XCTAssertEqual(d.state.live?.phase, .speaking)
        XCTAssertEqual(d.voice.hushed, hushed)
        await hears(0.1, at: 62)
        await d.tell(.hearsSpeech)
        XCTAssertEqual(d.state.live?.phase, .listening, "somebody did speak")
    }

    func testATalkFromBeginningToEnd() async throws {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        XCTAssertEqual(d.state.live?.phase, .connecting)
        XCTAssertEqual(d.line.ofType("session.update").count, 1)

        // What is said before the connection is there is not lost.
        d.microphone?([Float](repeating: 0.1, count: 3_200), 50)
        try await Task.sleep(for: .milliseconds(200))
        XCTAssertTrue(d.line.ofType("input_audio_buffer.append").isEmpty)
        await d.tell(.ready)
        XCTAssertEqual(d.state.live?.phase, .listening)
        XCTAssertFalse(d.line.ofType("input_audio_buffer.append").isEmpty)

        await d.hears("what's on my screen", Self.talk)
        await d.tell(.heard("what's on my screen"))
        await d.tell(.sound(Data(count: 48_000)))
        XCTAssertEqual(d.state.live?.phase, .speaking)
        await d.tell(.hearsSpeech)
        XCTAssertEqual(d.state.live?.phase, .listening, "it stops for the user")
        XCTAssertEqual(d.speaks, [true, false])

        await d.tell(.costs(0.02))
        XCTAssertEqual(d.state.todaySpendUSD - d.spent, 0.02, accuracy: 1e-9)

        d.desk.heardToo("Benson, live mode off")
        XCTAssertFalse(d.desk.isOn)
        XCTAssertNil(d.state.live)
        XCTAssertTrue(d.line.isClosed && d.voice.isClosed)
        XCTAssertNil(d.microphone)
        XCTAssertEqual(d.state.todaySpendUSD - d.spent, 0.02, accuracy: 1e-9, "it is not paid twice")
        XCTAssertTrue(d.remembered.first?.contains("what's on my screen") == true)
    }

    // MARK: - Who does what

    /// Benson does it, and the live model neither begins it nor talks about it.
    func testAnOrderIsDoneAndNothingIsSaid() async {
        let d = Desk()
        d.hasActed = true
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.tell(.says("Sure, I'm opening it."))
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertEqual(d.voice.played, 0, "held back until it is clear that an answer is wanted")
        await d.hears("open the report from March", Self.order)
        XCTAssertEqual(d.wishes, [LiveWish(words: "open the report from March")])
        XCTAssertEqual(d.state.live?.isWorking, true)
        await d.tell(.sound(Data(count: 9_600)))
        await d.tell(.answerEnded)
        XCTAssertEqual(d.voice.played, 0)
        XCTAssertFalse(d.desk.context.contains("Sure"), "nobody has heard it")
        XCTAssertTrue(d.told("Being done now: open the report from March"))

        XCTAssertTrue(d.desk.tells("The report is open."), "no second voice says it")
        await d.done()
        XCTAssertTrue(d.told("The report is open."), "it knows, in case the user asks")
        XCTAssertTrue(d.line.ofType("response.create").isEmpty)
        XCTAssertEqual(d.state.live?.isWorking, false)
        d.desk.end()
        XCTAssertFalse(d.desk.tells("later"), "without Live Benson speaks for itself")
    }

    func testTalkIsAnsweredByTheLiveModelAndNothingIsDone() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.tell(.says("Canberra."))
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertEqual(d.voice.played, 0)
        await d.hears("what's the capital of Australia", Self.talk)
        XCTAssertEqual(d.voice.played, 9_600, "what was held back comes first")
        await d.tell(.sound(Data(count: 4_800)))
        XCTAssertEqual(d.voice.played, 14_400)
        await d.tell(.answerEnded)
        XCTAssertTrue(d.tasks.isEmpty)
        XCTAssertTrue(d.desk.context.contains("You: Canberra."))
        XCTAssertGreaterThan(d.wentOn, 0, "what was being done need not wait any longer")

        // An answer that was all there before it was clear.
        await d.tell(.hearsSpeech)
        await d.tell(.sound(Data(count: 9_600)))
        await d.tell(.answerEnded)
        XCTAssertEqual(d.speaks.count, 2)
        await d.hears("and of New Zealand", Self.talk)
        XCTAssertEqual(d.speaks, [true, false, true, false])
        d.desk.end()
    }

    /// Somebody in the room talks, and the live model takes it for a question.
    func testWhatIsForNobodyIsNeitherDoneNorAnswered() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.tell(.sound(Data(count: 9_600)))
        await d.hears("can you pass me the salt Tom", Self.nothing)
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertTrue(d.tasks.isEmpty)
        XCTAssertEqual(d.voice.played, 0)
        d.desk.end()
    }

    func testAnAnswerToNobodyIsNotHeardAndOneThatNobodyCouldDecideAboutIs() async {
        for hasSpoken in [false, true] {
            let d = Desk()
            XCTAssertNil(d.desk.begin(isInCall: false))
            await d.tell(.ready)
            if hasSpoken { await d.tell(.hearsSpeech) }
            await d.tell(.sound(Data(count: 9_600)))
            XCTAssertEqual(d.voice.played, 0)
            try? await Task.sleep(for: .milliseconds(1_700))
            XCTAssertEqual(d.voice.played > 0, hasSpoken)
            d.desk.end()
        }
    }

    /// "Open Notes, and what's 12 times 17?"
    func testAQuestionThatComesWithATaskIsAnsweredByBenson() async {
        let d = Desk()
        d.hasActed = true
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("open Notes and what's twelve times seventeen", Self.both)
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertEqual(d.voice.played, 0, "or it would be said twice")
        await d.tell(.answerEnded)
        XCTAssertEqual(d.tasks.count, 1)
        XCTAssertTrue(d.desk.tells("It is 204."))
        await d.done()
        XCTAssertTrue(d.told("It is 204."))
        XCTAssertEqual(d.line.ofType("response.create").count, 1)
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertGreaterThan(d.voice.played, 0, "it was asked to")
        d.desk.end()
    }

    /// Without the small model Benson's own rule decides, and then it is not certain that it was meant.
    func testWithoutAnAnswerTheWordsThemselvesDecide() async {
        let d = Desk()
        d.knows = false
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.desk.heardToo("what is the capital of Australia")
        await d.settle()
        XCTAssertTrue(d.tasks.isEmpty)
        d.desk.heardToo("open the Downloads folder and sort it by size")
        await d.settle()
        XCTAssertEqual(d.wishes, [LiveWish(words: "open the Downloads folder and sort it by size", isCertain: false)])
        await d.done()
        d.desk.end()
    }

    func testTheDecisionKnowsWhatItIsAbout() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("find a hotel in Rome", Self.order)
        await d.done()
        await d.tell(.answerEnded)
        await d.hears("is that a good area", Self.talk)
        await d.tell(.says("It is. Shall I look for one with a pool?"))
        await d.tell(.sound(Data(count: 9_600)))
        await d.tell(.answerEnded)
        await d.hears("yes please", Self.order)
        XCTAssertEqual(d.asked.map(\.said), ["find a hotel in Rome", "is that a good area", "yes please"])
        XCTAssertEqual(d.asked.last?.before, "find a hotel in Rome")
        XCTAssertEqual(d.asked.last?.reply, "It is. Shall I look for one with a pool?")
        XCTAssertEqual(d.tasks.last, "yes please")
        XCTAssertTrue(d.desk.context.contains("with a pool"), "what the yes is about")
        await d.done()
        d.desk.end()
        XCTAssertEqual(d.desk.context, "")
    }

    /// A timer, or what was typed: nobody had asked the live model for it.
    func testWhatComesByItselfIsToldByLiveAndNotByASecondVoice() async {
        let before = UserDefaults.standard.string(forKey: LiveModel.key)
        defer { UserDefaults.standard.set(before, forKey: LiveModel.key) }
        for model in [LiveModel.standard, .realtime] {
            UserDefaults.standard.set(model.rawValue, forKey: LiveModel.key)
            let d = Desk(), voice = d.state.voiceReplyChoice
            defer { d.state.voiceReplyChoice = voice }
            d.state.voiceReplyChoice = .fable
            XCTAssertTrue(d.state.speaksAloud)
            XCTAssertNil(d.desk.begin(isInCall: false))
            XCTAssertFalse(d.state.speaksAloud, "a question at a card is read, not heard in another voice")
            XCTAssertTrue(d.desk.tells("Your tea is ready."))
            XCTAssertFalse(d.told("Your tea is ready."), "the connection is not there yet")
            await d.tell(.ready)
            XCTAssertEqual(d.line.sent.filter { $0.contains("Your tea is ready.") }.count, 1)
            XCTAssertEqual(d.line.ofType("response.create").count, 1)
            await d.tell(.sound(Data(count: 9_600)))
            XCTAssertGreaterThan(d.voice.played, 0)
            await d.tell(.answerEnded)

            // What a task says is its outcome, and is told once.
            await d.hears("how many notes do I have", Self.both)
            await d.tell(.answerEnded)
            XCTAssertTrue(d.desk.tells("You have twelve notes."))
            XCTAssertFalse(d.told("twelve notes"))
            await d.done()
            XCTAssertEqual(d.line.sent.filter { $0.contains("twelve notes") }.count, 1)
            d.desk.end()
            XCTAssertTrue(d.state.speaksAloud)
        }
    }

    /// Both were asked about when they were taken for the live model's own ideas.
    func testASimpleWishInTheUsersOwnWordsNeedsNoYes() {
        func risk(_ step: ActionStep, said: String) -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: step, frontmostApp: "Safari", webTainted: true,
                                    allowedWebHosts: JarvisOrchestrator.extractHosts(from: said).union(RequestedSitePolicy.spokenNameEntries(from: said)), outbound: SafetyOutboundContext(userCommand: said))
        }
        let timer = ActionStep(op: "schedule", label: "Timer", then_command: "say {text: 'Your one-hour timer is up.'}", delay_s: 3_600)
        let site = ActionStep(op: "open_url", url: "https://x.com")
        XCTAssertNil(risk(timer, said: "Set a timer for one hour"))
        XCTAssertNil(risk(site, said: "Open X"))
        XCTAssertNotNil(risk(timer, said: ""), "nobody asked for it")
        XCTAssertNotNil(risk(site, said: ""), "nobody asked for it")
    }

    // MARK: - Whose words count

    /// What the live model has understood is only used when Benson's ear has nothing, and then nothing in it counts as asked for.
    func testTheEarComesFirstAndWithoutItNothingCountsAsTheirs() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.decisions = ["write Anna that I'm late": Self.order, "Write Hannah that I am late.": Self.order, "Open Notes.": Self.order, "open notes": Self.order]

        // The ear is a little later than the live model.
        await d.tell(.heard("Write Hannah that I am late."))
        XCTAssertTrue(d.tasks.isEmpty)
        d.desk.heardToo("write Anna that I'm late")
        await d.settle()
        XCTAssertEqual(d.wishes, [LiveWish(words: "write Anna that I'm late")])
        await d.done()
        // And now a little earlier.
        d.now += 30
        d.desk.heardToo("write Anna that I'm late")
        await d.settle()
        await d.done()
        await d.tell(.heard("Write Hannah that I am late."))
        try? await Task.sleep(for: .milliseconds(1_400))
        XCTAssertEqual(d.wishes.count, 2)

        // The ear has nothing, and then comes too late.
        d.now += 30
        await d.tell(.heard("Open Notes."))
        await d.until { d.finish != nil }
        XCTAssertEqual(d.wishes.last, LiveWish(words: "Open Notes.", isOwn: false))
        d.desk.heardToo("open notes")
        await d.settle()
        XCTAssertEqual(d.wishes.count, 3)
        XCTAssertTrue(d.corrections.isEmpty)
        await d.done()
        d.desk.end()
    }

    func testTheEarIsWaitedForLongerWhileItIsAtIt() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.isHearing = true
        d.decisions = ["Find the invoice.": Self.order, "find the invoice from March": Self.order]
        await d.tell(.heard("Find the invoice."))
        try? await Task.sleep(for: .milliseconds(1_500))
        XCTAssertTrue(d.tasks.isEmpty)
        d.desk.heardToo("find the invoice from March")
        d.isHearing = false
        await d.settle()
        XCTAssertEqual(d.wishes, [LiveWish(words: "find the invoice from March")])
        await d.done()
        d.desk.end()
    }

    /// The ear opens in the middle of a sentence that began over the voice: "don't delete it" is not "delete it".
    func testHalfASentenceIsNotWhatTheUserSaid() async {
        for (isHeardWhole, isEarFirst) in [(false, true), (false, false), (true, true)] {
            let d = Desk()
            d.isHeardWhole = isHeardWhole
            d.decisions = ["delete it": Self.order, "Don't delete it, move it.": Self.order, "sort it by date": Self.order]
            XCTAssertNil(d.desk.begin(isInCall: false))
            await d.tell(.ready)
            await d.hears("what is this file", Self.talk)
            await d.tell(.sound(Data(count: 9_600)))
            XCTAssertGreaterThan(d.voice.played, 0)
            d.now += 10
            await d.tell(.hearsSpeech)
            if isEarFirst { d.desk.heardToo("delete it") }
            await d.tell(.heard("Don't delete it, move it."))
            if !isEarFirst { d.desk.heardToo("delete it") }
            await d.until { d.finish != nil }
            XCTAssertEqual(d.wishes, [isHeardWhole ? LiveWish(words: "delete it") : LiveWish(words: "Don't delete it, move it.", isOwn: false)])
            await d.done()

            // The next sentence is heard from its beginning.
            d.now += 10
            d.desk.heardToo("sort it by date")
            await d.settle()
            XCTAssertEqual(d.wishes.last, LiveWish(words: "sort it by date"))
            await d.done()
            d.desk.end()
        }
    }

    func testAShortOrderBeginsAtOnceAndIsNotDoneTwice() async {
        let d = Desk()
        (d.atOnce, d.hasActed) = (["open Calendar"], true)
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.desk.heardToo("open Calendar")
        XCTAssertEqual(d.wishes, [LiveWish(words: "open Calendar", isCertain: false)], "before anybody was asked")
        await d.tell(.heard("Open the Calendar."))
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertEqual(d.voice.played, 0)
        await d.done()
        try? await Task.sleep(for: .milliseconds(1_400))
        XCTAssertTrue(d.asked.isEmpty)
        XCTAssertEqual(d.wishes.count, 1)
        d.desk.end()
    }

    func testTheScrollingIsDoneWhileTheyStillSpeak() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.desk.hasScrolled()
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertTrue(d.voice.played == 0 && d.tasks.isEmpty)

        d.decisions["open the first one (the scrolling in this is done)"] = Self.order
        d.desk.hasScrolled()
        d.desk.heardToo("open the first one", isScrolled: true)
        await d.settle()
        XCTAssertEqual(d.tasks, ["open the first one (the scrolling in this is done)"])
        await d.done()
        d.desk.end()
    }

    func testWithVoiceIDNothingIsDoneForAVoiceTheEarDoesNotKnow() async {
        let d = Desk()
        defer { d.desk.end() }
        d.onlyKnownVoice = true
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.decisions["Close everything."] = Self.order
        await d.tell(.heard("Close everything."))
        await d.until { d.told("say it again") }
        XCTAssertTrue(d.told("say it again"))
        XCTAssertEqual(d.tasks, [])
        d.now += 30
        await d.hears("open my notes from Monday", Self.order)
        XCTAssertEqual(d.tasks, ["open my notes from Monday"], "the ear knows this one")
        await d.done()
    }

    func testWhatIsSaidWhileItWorksGoesToWhatItIsDoing() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("find a hotel in Rome", Self.order)
        await d.hears("how is the weather there", Self.talk)
        XCTAssertTrue(d.corrections.isEmpty, "only talk")
        XCTAssertEqual(d.wentOn, 1)
        await d.hears("with a pool please", Self.order)
        XCTAssertEqual(d.corrections, ["with a pool please"])
        XCTAssertEqual(d.tasks, ["find a hotel in Rome"])

        // What only the live model has heard changes nothing: the user is asked to say it again.
        d.now += 30
        d.decisions["And a sauna."] = Self.order
        await d.tell(.heard("And a sauna."))
        await d.until { d.told("say it again") }
        XCTAssertTrue(d.told("say it again"))
        XCTAssertEqual(d.corrections.count, 1)

        // While Benson asks for a yes, nothing that is said in Live can be an answer to it.
        d.state.pendingConfirmation = PendingConfirmation(summary: "Book it?", reason: "", commandPreview: "")
        await d.hears("yes do it", Self.order)
        XCTAssertEqual(d.corrections.count, 1)
        XCTAssertEqual(d.tasks.count, 1)
        d.state.pendingConfirmation = nil
        await d.done()
        d.desk.end()
    }

    /// A short order while the one before is still being decided about.
    func testWhatIsBeingDecidedAboutIsNotLostOverTheNextOrder() async {
        let d = Desk()
        d.atOnce = ["scroll down"]
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.decisions["find the invoice from March"] = Self.order
        d.desk.heardToo("find the invoice from March")
        d.desk.heardToo("scroll down")
        await d.settle()
        XCTAssertEqual(d.tasks, ["scroll down"])
        XCTAssertEqual(d.corrections, ["find the invoice from March"])
        await d.done()
        d.desk.end()
    }

    /// Simple things are seen. What went wrong, what was asked and what took long is told.
    func testWhatIsToldAfterwards() async {
        for (reply, asked, acted, seconds, isProblem, isTold) in [
            (nil, Self.order, true, 2, false, false), ("Calendar is open.", Self.order, true, 2, false, false), ("It is 14 degrees.", Self.order, false, 2, false, true),
            ("The report is in Documents.", Self.order, true, 30, false, true), ("Which of the two?", Self.order, true, 2, false, true),
            ("The key was turned down.", Self.order, true, 2, true, true), ("There are three.", Self.both, true, 2, false, true), (nil, Self.both, true, 2, false, true),
        ] as [(String?, LiveDecision, Bool, Double, Bool, Bool)] {
            let d = Desk()
            d.hasActed = acted
            XCTAssertNil(d.desk.begin(isInCall: false))
            await d.tell(.ready)
            await d.hears("x y z", asked)
            d.now += seconds
            if let reply { XCTAssertTrue(d.desk.tells(reply, isProblem: isProblem)) }
            await d.done()
            XCTAssertEqual(!d.line.ofType("response.create").isEmpty, isTold, "\(reply ?? "-")")
            if let reply { XCTAssertTrue(d.told(reply)) }
            d.desk.end()
        }
    }

    /// OpenAI's model speaks about an outcome only when it is asked to, never over the user, and learns nothing in the middle of
    /// an answer.
    func testThePrivateOneIsAskedToGoOnOnlyWhenThereIsSomethingToTell() async {
        let before = UserDefaults.standard.string(forKey: LiveModel.key)
        UserDefaults.standard.set(LiveModel.realtime.rawValue, forKey: LiveModel.key)
        defer { UserDefaults.standard.set(before, forKey: LiveModel.key) }
        let d = Desk()
        var looked = 0
        d.desk.picture = { looked += 1; return nil }
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        XCTAssertEqual(looked, 0, "it keeps every picture, so it gets one when it is asked something")
        d.hasActed = true
        await d.tell(.hearsSpeech)
        XCTAssertEqual(looked, 1)
        await d.tell(.sound(Data(count: 9_600)))
        await d.hears("make the window bigger", Self.order)
        XCTAssertTrue(d.desk.context.contains("They: make the window bigger"), "it does not write down what it heard")
        await d.done()
        XCTAssertFalse(d.told("make the window bigger"), "it is still in the middle of its answer")
        await d.tell(.answerEnded)
        XCTAssertTrue(d.told("make the window bigger"))
        XCTAssertTrue(d.line.ofType("response.create").isEmpty)

        for (isSpeaking, count) in [(false, 1), (true, 1)] {
            await d.tell(.hearsSpeech)
            await d.hears("sum up my mail", Self.both)
            await d.tell(.answerEnded)
            d.now += 30
            if isSpeaking { await d.tell(.hearsSpeech) }
            await d.done()
            XCTAssertEqual(d.line.ofType("response.create").count, count)
            await d.tell(.answerEnded)
        }

        // Somebody who speaks over an answer ends it, and is still speaking when its end comes.
        await d.hears("how are you", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        await d.hears("sum up my notes", Self.both)
        await d.tell(.hearsSpeech)
        await d.tell(.answerEnded)
        d.now += 30
        await d.done()
        XCTAssertEqual(d.line.ofType("response.create").count, 1)
        d.desk.end()
    }

    func testWhatIsLeftOfAnAnswerStaysUnheardOnceItIsSpokenOver() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("tell me a story", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertGreaterThan(d.voice.played, 0)
        d.desk.hush()
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertEqual(d.voice.played, 0)
        await d.tell(.answerEnded)
        await d.hears("another one", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertGreaterThan(d.voice.played, 0)
        d.desk.end()
    }

    // MARK: - Voxtral

    /// Benson does all of it, as without Live: only its name is not needed, and it is quiet about what is seen.
    func testWithVoxtralBensonAnswersItself() async {
        let before = UserDefaults.standard.string(forKey: LiveModel.key)
        UserDefaults.standard.set(LiveModel.voxtral.rawValue, forKey: LiveModel.key)
        defer { UserDefaults.standard.set(before, forKey: LiveModel.key) }
        let d = Desk(), voice = d.state.voiceReplyChoice
        defer { d.state.voiceReplyChoice = voice }
        d.state.voiceReplyChoice = .heart
        d.hasActed = true
        XCTAssertNil(d.desk.begin(isInCall: false))
        XCTAssertNil(d.tells, "nobody else listens")
        XCTAssertNil(d.microphone)
        XCTAssertTrue(d.desk.isOn && !d.desk.hasLiveModel)
        XCTAssertEqual(d.state.live?.phase, .listening)
        XCTAssertEqual(d.state.spokenVoice, .jane)
        XCTAssertTrue(d.state.speaksAloud)
        XCTAssertEqual(d.desk.context, "", "Benson has said all of it itself")

        await d.hears("open the report from March", Self.order)
        XCTAssertEqual(d.tasks, ["open the report from March"])
        XCTAssertFalse(d.state.speaksAloud)
        XCTAssertTrue(d.desk.tells("The report is open."), "it is seen")
        XCTAssertFalse(d.desk.tells("There is no such report.", isProblem: true))
        await d.done()
        XCTAssertTrue(d.state.speaksAloud)

        await d.hears("what's the capital of Australia", Self.talk)
        XCTAssertEqual(d.tasks.last, "what's the capital of Australia")
        XCTAssertTrue(d.state.speaksAloud)
        XCTAssertFalse(d.desk.tells("Canberra."))
        d.desk.bensonSpeaks(true)
        XCTAssertEqual(d.state.live?.phase, .speaking)
        d.desk.bensonSpeaks(false)
        XCTAssertEqual(d.state.live?.phase, .listening)
        await d.done()
        XCTAssertFalse(d.desk.tells("Your tea is ready."), "a timer")
        await d.hears("can you pass me the salt Tom", Self.nothing)
        XCTAssertEqual(d.tasks.count, 2)

        d.now += LiveModel.liveOne.longestSilence + 1
        d.desk.check()
        XCTAssertTrue(d.desk.isOn, "nothing is paid for while nobody speaks")
        d.now += LiveModel.voxtral.longestSilence
        d.desk.check()
        XCTAssertFalse(d.desk.isOn)
        XCTAssertEqual(d.state.todaySpendUSD, d.spent, accuracy: 1e-9)
        XCTAssertEqual(d.state.spokenVoice, .heart)
    }

    func testOnlyTheTextGoesToVoxtralAndOnlyWhereNothingIsKept() throws {
        let request = VoxtralVoice.request("It is 204.", voice: "gb_jane_neutral", key: "made-up")
        XCTAssertEqual(request.url?.absoluteString, "https://openrouter.ai/api/v1/audio/speech")
        let body = try XCTUnwrap(JSONSerialization.jsonObject(with: XCTUnwrap(request.httpBody)) as? [String: Any])
        XCTAssertEqual(Set(body.keys), ["model", "input", "voice", "response_format", "provider"])
        XCTAssertEqual(body["input"] as? String, "It is 204.")
        XCTAssertEqual(body["response_format"] as? String, "pcm")
        XCTAssertEqual((body["provider"] as? [String: Any])?["zdr"] as? Bool, true)
        XCTAssertEqual((body["provider"] as? [String: Any])?["data_collection"] as? String, "deny")
    }

    /// Without a key it says so at once, and the Mac's own voice speaks.
    func testVoxtralWithoutAKeyGivesNoSound() async {
        var came: [Bool] = []
        for await event in VoxtralVoice.shared.render("Hello.", voice: .oliver) {
            switch event {
            case .chunk: XCTFail("a sound")
            case .finished(let isSaid): came.append(isSaid)
            }
        }
        XCTAssertEqual(came, [false])
    }

    func testTheSilenceBeforeASentenceIsLeftOut() {
        func samples(_ values: [Int16]) -> Data { values.withUnsafeBytes { Data($0) } }
        var quiet = LeadingQuiet()
        XCTAssertTrue(quiet.without(samples([Int16](repeating: 20, count: 2_400))).isEmpty)
        let begins = [Int16](repeating: 0, count: 2_000) + [Int16](repeating: 4_000, count: 400)
        XCTAssertEqual(quiet.without(samples(begins)).count / 2, 400 + 960, "40 ms before it stay")
        XCTAssertEqual(quiet.without(samples([0, 0, 0])).count / 2, 3, "a pause in it is a pause")
        var loud = LeadingQuiet()
        XCTAssertEqual(loud.without(samples([5_000, 5_000])).count / 2, 2)
    }

    // MARK: - The question whether something is to be done

    func testWhatIsAskedAboutEverythingThatIsSaid() throws {
        let body = JevClient.liveBody("yes please", before: "find a hotel", reply: "Shall I look for one with a pool?", name: "Benson", frontmostApp: "Safari", access: .openRouter(key: "made-up"))
        XCTAssertEqual(Set(try XCTUnwrap(body["questions"] as? [String: Any]).keys), ["needs_doing", "wants_words", "is_over"])
        XCTAssertEqual((body["provider"] as? [String: Any])?["zdr"] as? Bool, true)
        XCTAssertEqual(body["state"] as? String, """
        Assistant name: Benson
        Active macOS app: Safari
        What the speaker asked the assistant just before: find a hotel
        What the assistant said last: Shall I look for one with a pool?
        Transcript: yes please
        """)
        let own = JevClient.liveBody("hello", before: nil, reply: nil, name: "Benson", frontmostApp: "Safari", access: .typeSafe(key: "made-up"))
        XCTAssertNil(own["provider"])
        XCTAssertEqual(own["state"] as? String, "Assistant name: Benson\nActive macOS app: Safari\nTranscript: hello")
        XCTAssertFalse(String(describing: body).contains("made-up"))
    }

    func testOnlyShortPlainOrdersBeginAtOnce() {
        for said in ["open Calendar", "scroll down", "close tab", "go back", "Benson, open Notes", "volume up"] {
            XCTAssertTrue(JarvisOrchestrator.shared.startsAtOnce(said), said)
        }
        for said in ["what time is it", "what's the date", "copy", "repeat that", "is Calendar open?", "I think we should open a shop one day", "how do I open a shop",
                     "open my mail and find the one from the bank", "tell me the time", "leave it", "yes", ""] {
            XCTAssertFalse(JarvisOrchestrator.shared.startsAtOnce(said), said)
        }
    }

    func testWhileAQuestionIsOpenLiveIsQuietAndHearsNothing() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("tell me a story", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        d.state.phase = .confirming
        XCTAssertGreaterThan(d.voice.hushed, 0)
        let before = d.voice.played
        await d.tell(.sound(Data(count: 9_600)))
        XCTAssertEqual(d.voice.played, before, "it does not talk over the question")
        d.line.sent = []
        d.microphone?((0..<3_200).map { Float(0.3 * sin(Double($0) * 0.1)) }, 60)
        await d.until { !d.line.ofType("input_audio_buffer.append").isEmpty }
        let sound = d.line.ofType("input_audio_buffer.append").first.flatMap { try? object($0)["audio"] as? String }.flatMap { Data(base64Encoded: $0) }
        XCTAssertEqual(sound?.dropFirst(200).allSatisfy { $0 == 0 }, true, "the answer is not for the live model")
        d.state.phase = .sleeping
        d.desk.end()
    }

    func testStopFirstMeansQuietThenTheTaskAndThenLive() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("tell me a story", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        d.desk.wasStopped(hadTask: false)
        XCTAssertTrue(d.desk.isOn, "it was speaking: it is only quiet now")
        d.now += 10
        d.desk.wasStopped(hadTask: true)
        XCTAssertTrue(d.desk.isOn, "the task was meant")
        d.desk.heardToo("open Calendar")
        XCTAssertTrue(d.desk.isOn)
        d.desk.heardToo("stop")
        XCTAssertFalse(d.desk.isOn)
    }

    func testAStopSaidOverItsVoiceCountsAndIsNotHeardTwice() async {
        let d = Desk()
        defer { d.desk.end() }
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("tell me a story", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        d.desk.stopSaidOver()
        XCTAssertGreaterThan(d.voice.hushed, 0)
        d.now += 1
        d.desk.heardToo("stop")
        XCTAssertTrue(d.desk.isOn, "the microphone opened, and there was the same word again")
        d.now += 1
        d.desk.heardToo("stop")
        XCTAssertFalse(d.desk.isOn, "the second one")
    }

    func testTheSecondStopEndsItWhenTheFirstWasOnlyHeardOverItsVoice() async {
        let d = Desk()
        defer { d.desk.end() }
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("tell me a story", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        d.desk.stopSaidOver()
        d.now += 2
        d.desk.heardToo("stop")
        XCTAssertFalse(d.desk.isOn)
    }

    func testASecondStopEndsItAlsoRightAfterTheFirst() async {
        let d = Desk()
        defer { d.desk.end() }
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("tell me a story", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        d.desk.heardToo("okay, stop")
        XCTAssertTrue(d.desk.isOn && d.voice.hushed > 0)
        await d.tell(.answerEnded)
        await d.hears("tell me another one", Self.talk)
        await d.tell(.sound(Data(count: 9_600)))
        d.desk.heardToo("stop")
        XCTAssertTrue(d.desk.isOn, "that was about the new answer")
        d.desk.heardToo("stop")
        XCTAssertFalse(d.desk.isOn)
    }

    /// No exact words are needed for it.
    func testItEndsWhenTheyWantItTo() async {
        var over = Self.nothing
        over.isOver = true
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("me uh sleep", over)
        XCTAssertFalse(d.desk.isOn)
        XCTAssertEqual(d.slept, 1)
        XCTAssertEqual(d.tasks, [])

        let e = Desk()
        XCTAssertNil(e.desk.begin(isInCall: false))
        await e.tell(.ready)
        await e.hears("find a hotel in Rome", Self.order)
        await e.hears("okay bye", over)
        XCTAssertFalse(e.desk.isOn)
        XCTAssertEqual(e.slept, 0, "what it is doing goes on")
        XCTAssertFalse(e.state.isSessionAwake, "and nothing more is heard without the name")
        XCTAssertEqual(e.corrections, [])
        await e.done()
    }

    /// What it tells is not there to read as well, except when nobody would hear it.
    func testWhatIsToldIsNotShownAsWell() async {
        let d = Desk(), isSilent = AudioOutputProbe.isMacSilent()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.state.showReply("Your tea is ready.")
        XCTAssertEqual(d.state.replyCardText, isSilent ? "Your tea is ready." : nil)
        d.state.showReply("It is at https://example.org/tea")
        XCTAssertEqual(d.state.replyCardText, "It is at https://example.org/tea", "a link is there to be clicked")
        d.state.showReply("The kettle is broken.", isError: true)
        XCTAssertEqual(d.state.replyCardText, "The kettle is broken.")
        d.desk.end()
    }

    func testWhatItDidNotGetToTellIsShownAfterAll() async throws {
        try XCTSkipIf(AudioOutputProbe.isMacSilent(), "everything is shown while the Mac is muted")
        for (isTold, isLost) in [(false, false), (false, true), (true, false), (true, true)] {
            let d = Desk(), lost = "The connection to Live was lost."
            XCTAssertNil(d.desk.begin(isInCall: false))
            await d.tell(.ready)
            await d.hears("what's twelve times seventeen in my notes", Self.both)
            d.state.updateStreamingReply("It is")
            XCTAssertNil(d.state.replyCardText, "nor while it is being written")
            XCTAssertTrue(d.desk.tells("It is 204."))
            d.state.showReply("It is 204.")
            await d.done()
            if isTold { await d.tell(.sound(Data(count: 9_600))) }
            XCTAssertNil(d.state.replyCardText)
            if isLost { d.ends?(LiveEnd(words: lost)) } else { d.desk.end() }
            await d.settle()
            XCTAssertFalse(d.desk.isOn)
            XCTAssertEqual(d.state.replyCardText, isLost ? isTold ? lost : lost + "\n\nIt is 204." : isTold ? nil : "It is 204.")
        }
    }

    /// Nobody speaks: what Benson has to say is only shown.
    func testWithNoVoiceTheAnswersAreOnlyShown() async {
        let before = UserDefaults.standard.string(forKey: LiveModel.key)
        UserDefaults.standard.set(LiveModel.silent.rawValue, forKey: LiveModel.key)
        defer { UserDefaults.standard.set(before, forKey: LiveModel.key) }
        let d = Desk(), voice = d.state.voiceReplyChoice
        defer { d.state.voiceReplyChoice = voice }
        d.state.voiceReplyChoice = .heart
        XCTAssertNil(d.desk.begin(isInCall: false))
        XCTAssertNil(d.tells, "nobody else listens")
        XCTAssertNil(d.microphone)
        XCTAssertEqual(d.state.live?.phase, .listening)
        XCTAssertEqual(d.state.spokenVoice, .off)
        XCTAssertFalse(d.state.speaksAloud)
        await d.hears("what's the capital of Australia", Self.talk)
        XCTAssertEqual(d.tasks, ["what's the capital of Australia"])
        XCTAssertFalse(d.state.speaksAloud)
        await d.done()
        XCTAssertFalse(d.state.speaksAloud)
        XCTAssertFalse(LiveModel.silent.privacy().contains("spoken"))
        XCTAssertNil(LiveModel.silent.onlyAt)
        d.desk.end()
        XCTAssertEqual(d.state.spokenVoice, .heart)
    }

    func testATypedCommandIsStillBensons() async {
        let d = Desk()
        XCTAssertFalse(d.desk.take("live mode off"), "Live is not on")
        XCTAssertNil(d.desk.begin(isInCall: false))
        XCTAssertFalse(d.desk.take("open Calendar"))
        XCTAssertTrue(d.desk.take("live mode"), "it is on already")
        XCTAssertTrue(d.desk.isOn)
        XCTAssertTrue(d.desk.take("live mode off"))
        XCTAssertFalse(d.desk.isOn)
        d.state.usesLive = false
        XCTAssertFalse(d.desk.take("live mode"), "switched off in Settings")
    }

    func testItDoesNotStartWhereItShouldNot() {
        let d = Desk()
        XCTAssertNotNil(d.desk.begin(isInCall: true))
        d.state.isMuted = true
        XCTAssertNotNil(d.desk.begin(isInCall: false))
        d.state.isMuted = false
        d.state.hasOpenRouterKey = false
        XCTAssertNotNil(d.desk.begin(isInCall: false))
        d.state.hasOpenRouterKey = true
        XCTAssertFalse(d.desk.isOn)
        XCTAssertNil(d.tells, "nothing was connected")
    }

    func testItEndsAfterALongSilenceAndWhenTheConnectionIsLost() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        d.now += LiveModel.liveOne.longestSilence - 1
        d.desk.check()
        XCTAssertTrue(d.desk.isOn)
        await d.tell(.heard("still here"))
        d.now += LiveModel.liveOne.longestSilence - 1
        d.desk.check()
        XCTAssertTrue(d.desk.isOn)
        d.now += 1
        d.desk.check()
        XCTAssertFalse(d.desk.isOn)
        XCTAssertTrue(d.state.replyText?.contains("Live ended") == true)

        let e = Desk()
        XCTAssertNil(e.desk.begin(isInCall: false))
        e.ends?(LiveEnd(words: "The connection to Live was lost.", mayGoOn: true))
        await e.settle()
        XCTAssertFalse(e.desk.isOn)
        XCTAssertEqual(e.state.replyText, "The connection to Live was lost.")
    }

    func testATalkGoesOnWhenTheOtherSideClosesIt() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        await d.hears("what is the capital of Australia", Self.talk)
        await d.tell(.heard("What is the capital of Australia?"))
        await d.tell(.says("It is "))
        await d.tell(.says("Canberra."))
        await d.tell(.sound(Data(count: 9_600)))
        await d.tell(.answerEnded)
        await d.hears("open Calendar", Self.order)
        d.now += 120
        d.line.sent = []
        let ends = d.ends
        ends?(LiveEnd(words: "OpenRouter ended this talk early.", mayGoOn: true))
        await d.settle()
        XCTAssertTrue(d.desk.isOn)
        XCTAssertNil(d.state.replyText, "nothing to tell the user")
        XCTAssertEqual(d.state.live?.phase, .listening)
        let setUp = d.line.sent.first ?? ""
        for part in ["They: What is the capital of Australia?", "You: It is Canberra.", "open Calendar"] { XCTAssertTrue(setUp.contains(part), part) }

        // What was begun before is told over the new connection.
        await d.done()
        XCTAssertTrue(d.line.ofType("conversation.item.create").isEmpty, "not before it listens")
        await d.tell(.ready)
        XCTAssertEqual(d.line.ofType("conversation.item.create").count, 1)
        XCTAssertEqual(d.line.ofType("response.create").count, 1)

        // Silence counts on, and a connection that is closed again at once is not tried for ever.
        ends?(LiveEnd(words: "OpenRouter ended this talk early.", mayGoOn: true))
        await d.settle()
        XCTAssertFalse(d.desk.isOn)
        XCTAssertEqual(d.state.replyText, "OpenRouter ended this talk early.")

        let e = Desk()
        XCTAssertNil(e.desk.begin(isInCall: false))
        await e.tell(.ready)
        e.now += 120
        e.ends?(LiveEnd(words: "Your key was turned down."))
        await e.settle()
        XCTAssertFalse(e.desk.isOn, "a refusal stays one")
    }

    func testMutingListeningOffEndsItAndAGoodbyeToo() async {
        let d = Desk()
        XCTAssertNil(d.desk.begin(isInCall: false))
        d.state.isWakeListeningEnabled = false
        await d.settle()
        XCTAssertFalse(d.desk.isOn)
        d.state.isWakeListeningEnabled = true

        let e = Desk()
        XCTAssertNil(e.desk.begin(isInCall: false))
        await e.tell(.ready)
        await e.tell(.asks(id: "x", tool: "end_live"))
        XCTAssertTrue(e.desk.isOn, "it may still say goodbye")
        await e.tell(.sound(Data(count: 9_600)))
        await e.tell(.answerEnded)
        XCTAssertFalse(e.desk.isOn)
    }

    // MARK: - With Benson Pro

    /// What is included is never paid for on top, and what is not included never goes through it.
    func testBensonProIncludesTwoVoicesAndTheOthersNeedAKey() {
        func offer(_ picked: LiveModel, isPro: Bool = true, hasKey: Bool = false) -> LiveOffer { LiveOffer(isPro: isPro, hasKey: hasKey, picked: picked) }
        XCTAssertEqual(offer(.liveOne).models, [.liveOne, .silent])
        XCTAssertEqual(offer(.liveOne, hasKey: true).models, LiveModel.allCases)
        XCTAssertFalse(offer(.liveOne, isPro: false).isThere)
        for hasKey in [true, false] { XCTAssertTrue(offer(.liveOne, hasKey: hasKey).isIncluded(.liveOne)) }
        XCTAssertFalse(offer(.voxtral, hasKey: true).isIncluded(.voxtral))
        XCTAssertFalse(offer(.liveOne, isPro: false, hasKey: true).isIncluded(.liveOne))

        XCTAssertEqual(offer(.voxtral, hasKey: true).model, .voxtral)
        for keepsNothing in [LiveModel.voxtral, .realtime] { XCTAssertEqual(offer(keepsNothing).model, .silent, "nobody is moved to a voice that keeps something") }

        XCTAssertEqual(offer(.liveOne).price(time: .init(used: 661, of: 3_600)), "Included in Benson Pro: 12 of 60 minutes used this month.")
        XCTAssertEqual(offer(.liveOne).price(), "Included in Benson Pro.")
        XCTAssertFalse(offer(.silent).price(time: .init(used: 0, of: 3_600)).contains("minutes"))
        XCTAssertTrue(offer(.voxtral, hasKey: true).price().hasSuffix("Comes from your OpenRouter credit."))
        XCTAssertTrue(offer(.liveOne).privacy.contains("go to Google through Benson Pro and OpenRouter"))
        XCTAssertTrue(offer(.liveOne).privacy.contains("Google keeps it for up to 55 days"))
        XCTAssertFalse(offer(.liveOne, isPro: false, hasKey: true).privacy.contains("Benson Pro"))
    }

    func testTheKeyDecidesWhereItGoes() {
        XCTAssertEqual(OpenRouterLine.address(of: .liveOne, key: "kv_made.up")?.absoluteString, "wss://api.usebenson.com/v1/live")
        XCTAssertNil(OpenRouterLine.address(of: .realtime, key: "kv_made.up"))
        XCTAssertEqual(OpenRouterLine.address(of: .liveOne, key: "sk-or-made-up")?.host, "openrouter.ai")
    }

    func testItSaysWhyItIsOverAndOnlyGoesOnWhereThatHelps() {
        for problem in BensonPro.Problem.allCases {
            for status in [101, 401, 402] { XCTAssertEqual(OpenRouterLine.endInPro(status: status, reason: problem.rawValue), LiveEnd(words: problem.text)) }
        }
        for reason in ["lost", "max_session_duration", "budget_exhausted", ""] { XCTAssertTrue(OpenRouterLine.endInPro(status: 101, reason: reason).mayGoOn) }
        for status in [0, 400, 503] { XCTAssertFalse(OpenRouterLine.endInPro(status: status, reason: "busy").mayGoOn) }
        for status in [0, 101, 400, 401, 402, 503] {
            for reason in ["", "budget_exhausted", "busy"] {
                let said = OpenRouterLine.endInPro(status: status, reason: reason).words
                XCTAssertFalse(said.contains("OpenRouter") || said.contains("key"), said)
            }
        }
    }

    func testATalkThatIsIncludedCostsNothing() async {
        let d = Desk(), was = (d.state.providerChoice, d.state.hasPro), before = UserDefaults.standard.string(forKey: LiveModel.key)
        defer {
            (d.state.providerChoice, d.state.hasPro, d.state.hasOpenRouterKey) = (was.0, was.1, true)
            UserDefaults.standard.set(before, forKey: LiveModel.key)
        }
        UserDefaults.standard.removeObject(forKey: LiveModel.key)
        (d.state.providerChoice, d.state.hasPro, d.state.hasOpenRouterKey) = (.pro, true, false)
        XCTAssertNil(d.desk.begin(isInCall: false))
        await d.tell(.ready)
        for _ in 0..<40 { await d.tell(.sound(Data(count: 96_000))) }
        XCTAssertTrue(d.desk.isOn)
        d.desk.end()
        XCTAssertEqual(d.state.todaySpendUSD, d.spent)
        var bill = LiveBill(model: .liveOne, isIncluded: true)
        (bill.heard, bill.said) = (600, 60)
        XCTAssertEqual(bill.rest(), 0)
        XCTAssertFalse(bill.summary.contains("$"))
    }

    // MARK: - Where it is found

    func testTheMenuOffersItOnlyWhenItIsSwitchedOnAndThereIsAKey() {
        var input = MenuBarPanelInputs()
        (input.usesLive, input.hasOpenRouterKey) = (true, false)
        XCTAssertNil(MenuBarPanelContent(input).isLive)
        input.hasOpenRouterKey = true
        XCTAssertEqual(MenuBarPanelContent(input).isLive, false)
        XCTAssertTrue(MenuBarPanelContent(input).interactiveRows.contains(.live))
        input.hasOpenRouterKey = false
        (input.providerChoice, input.hasPro) = (.pro, true)
        XCTAssertEqual(MenuBarPanelContent(input).isLive, false, "Benson Pro includes it")
        input.hasPro = false
        XCTAssertNil(MenuBarPanelContent(input).isLive)
        (input.providerChoice, input.hasOpenRouterKey) = (.openRouter, true)
        input.isLive = true
        XCTAssertEqual(MenuBarPanelContent(input).isLive, true)
        input.usesLive = false
        XCTAssertFalse(MenuBarPanelContent(input).interactiveRows.contains(.live))
    }

    func testTheBarSaysWhatIsGoingOn() {
        XCTAssertEqual(LiveSign().text(isMuted: false, doing: ""), "Connecting\u{2026}")
        XCTAssertEqual(LiveSign(phase: .listening).text(isMuted: false, doing: ""), "Live, listening")
        XCTAssertEqual(LiveSign(phase: .listening).text(isMuted: true, doing: ""), "Live, muted")
        XCTAssertEqual(LiveSign(phase: .listening, isWorking: true).text(isMuted: false, doing: "Opening Calendar"), "Opening Calendar")
    }
}

/// The voice comes in pieces over the network, and a slow moment of it is not to be heard as a stutter.
final class LiveBufferTests: XCTestCase {
    private func sound(_ seconds: Double) -> Data { Data(count: Int(seconds * Double(LiveMessage.rate)) * 2) }
    private func seconds(_ data: Data?) -> Double { Double(data?.count ?? 0) / 2 / Double(LiveMessage.rate) }

    func testItCollectsALittleAndThenFlows() {
        var buffer = LiveBuffer()
        XCTAssertNil(buffer.add(sound(0.1)))
        XCTAssertEqual(seconds(buffer.add(sound(0.15))), 0.25, accuracy: 0.001)
        XCTAssertEqual(seconds(buffer.add(sound(0.05))), 0.05, accuracy: 0.001, "no more waiting while it flows")
    }

    func testAfterASlowMomentItWaitsForEnoughToGoOn() {
        var buffer = LiveBuffer()
        XCTAssertNotNil(buffer.add(sound(0.3)))
        buffer.ranDry()
        XCTAssertNil(buffer.add(sound(0.3)))
        XCTAssertEqual(seconds(buffer.add(sound(0.15))), 0.45, accuracy: 0.001)
    }

    func testTheEndOfAnAnswerWaitsForNothing() {
        var buffer = LiveBuffer()
        XCTAssertNil(buffer.add(sound(0.05)))
        XCTAssertFalse(buffer.isWhole)
        XCTAssertEqual(seconds(buffer.end()), 0.05, accuracy: 0.001)
        XCTAssertTrue(buffer.isWhole)
        XCTAssertNil(buffer.end())
        XCTAssertNil(buffer.add(sound(0.1)), "the next answer collects again")
    }

    func testAHalfSampleWaitsForItsOtherHalf() {
        var buffer = LiveBuffer()
        XCTAssertEqual(buffer.add(sound(0.3) + Data([1]))?.count, sound(0.3).count)
        XCTAssertEqual(buffer.add(Data([2])), Data([1, 2]))
    }
}
