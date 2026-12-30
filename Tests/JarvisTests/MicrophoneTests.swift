import AVFoundation
import os
import XCTest
@testable import JarvisCore

/// macOS's part, played by the test: a microphone that opens at once, late, or not at all.
private final class StandInMicrophones: MicrophoneHardware, @unchecked Sendable {
    final class Recording: MicrophoneRecording, @unchecked Sendable {
        let device: MicrophoneDevice
        let hear: Microphone.Hear
        let changed: @Sendable () -> Void
        private let owner: StandInMicrophones

        init(_ device: MicrophoneDevice, _ hear: @escaping Microphone.Hear, _ changed: @escaping @Sendable () -> Void, _ owner: StandInMicrophones) {
            (self.device, self.hear, self.changed, self.owner) = (device, hear, changed, owner)
        }

        var soundCount: Int { owner.nextSound() }

        func close() { owner.closed(self) }

        func say(_ value: Float = 0.5) {
            let sound = AVAudioPCMBuffer(pcmFormat: SoundPieces.format(rate: device.rate)!, frameCapacity: 1)!
            sound.frameLength = 1
            sound.floatChannelData![0][0] = value
            hear(sound, 0)
        }
    }

    private struct State {
        var device = MicrophoneDevice(id: 1, rate: 48_000)
        var trouble: String?
        var isDeaf = false
        var sounds = 0
        var looks: DispatchSemaphore?
        var opens: DispatchSemaphore?
        var open: [Recording] = []
        var events: [String] = []
        var most = 0
    }

    private let state = OSAllocatedUnfairLock(uncheckedState: State())

    private func with<Result>(_ body: (inout State) -> Result) -> Result { state.withLockUnchecked(body) }

    var device: MicrophoneDevice {
        get { with { $0.device } }
        set { with { $0.device = newValue } }
    }
    var trouble: String? {
        get { with { $0.trouble } }
        set { with { $0.trouble = newValue } }
    }
    var isDeaf: Bool {
        get { with { $0.isDeaf } }
        set { with { $0.isDeaf = newValue } }
    }
    var open: [Recording] { with { $0.open } }
    var events: [String] { with { $0.events } }
    var mostOpen: Int { with { $0.most } }

    func note(_ event: String) { with { $0.events.append(event) } }

    /// From now on macOS does not answer when a microphone is opened (or looked for), until the semaphore is signalled. The
    /// tries after `goesOn` are answered again.
    func opensHang() -> DispatchSemaphore {
        let hang = DispatchSemaphore(value: 0)
        with { $0.opens = hang }
        return hang
    }

    func looksHang() -> DispatchSemaphore {
        let hang = DispatchSemaphore(value: 0)
        with { $0.looks = hang }
        return hang
    }

    func goesOn() { with { ($0.looks, $0.opens) = (nil, nil) } }

    func device(preferring uid: String) throws -> MicrophoneDevice {
        XCTAssertFalse(Thread.isMainThread, "nothing on the main thread waits for macOS")
        with { $0.looks }?.wait()
        return device
    }

    func open(_ device: MicrophoneDevice, hear: @escaping Microphone.Hear, changed: @escaping @Sendable () -> Void) throws -> any MicrophoneRecording {
        XCTAssertFalse(Thread.isMainThread, "nothing on the main thread waits for macOS")
        with { $0.opens }?.wait()
        if let trouble { throw MicrophoneTrouble(text: trouble) }
        let new = Recording(device, hear, changed, self)
        with {
            $0.open.append(new)
            $0.most = max($0.most, $0.open.count)
            $0.events.append("open \(device.id)")
        }
        return new
    }

    fileprivate func nextSound() -> Int {
        with {
            if !$0.isDeaf { $0.sounds += 1 }
            return $0.sounds
        }
    }

    fileprivate func closed(_ recording: Recording) {
        XCTAssertFalse(Thread.isMainThread, "nothing on the main thread waits for macOS")
        with {
            $0.open.removeAll { $0 === recording }
            $0.events.append("close \(recording.device.id)")
        }
    }
}

@MainActor
private func eventually(
    _ what: String, within seconds: Double = 5, file: StaticString = #filePath, line: UInt = #line, _ condition: () -> Bool
) async {
    let end = ContinuousClock.now + .seconds(seconds)
    while !condition() {
        guard ContinuousClock.now < end else { return XCTFail("never: \(what)", file: file, line: line) }
        try? await Task.sleep(for: .milliseconds(5))
    }
}

@MainActor
final class MicrophoneTests: XCTestCase {
    private let hardware = StandInMicrophones()
    private let heard = OSAllocatedUnfairLock(initialState: [Float]())

    /// The stand-in answers at once. A second leaves room for a Mac that is busy with other tests.
    private func impatient() -> Microphone {
        Microphone(hardware: hardware, patience: .seconds(1), stuckAfter: .milliseconds(50))
    }

    private func open(_ microphone: Microphone) async -> Microphone.Answer {
        await microphone.open(
            preferring: "", before: { [hardware] in hardware.note("ready") },
            hear: { [heard] sound, _ in heard.withLock { [value = sound.floatChannelData![0][0]] in $0.append(value) } },
            changed: {}
        )
    }

    func testItStaysOpenWhileItIsTheRightOneAndHears() async {
        let microphone = Microphone(hardware: hardware), first = hardware.device
        var answer = await open(microphone)
        XCTAssertEqual(answer, .opened(first))
        answer = await open(microphone)
        XCTAssertEqual(answer, .asBefore(first))
        XCTAssertEqual(hardware.events, ["ready", "open 1"])

        hardware.isDeaf = true
        answer = await open(microphone)
        XCTAssertEqual(answer, .opened(first), "no sound came in any more")
        hardware.isDeaf = false

        hardware.device.rate = 24_000
        answer = await open(microphone)
        XCTAssertEqual(answer, .opened(hardware.device), "a headset that joined a call")

        hardware.device.id = 2
        answer = await open(microphone)
        XCTAssertEqual(answer, .opened(hardware.device))
        XCTAssertEqual(hardware.events, ["ready", "open 1", "close 1", "ready", "open 1", "close 1", "ready", "open 1", "close 1", "ready", "open 2"])
        XCTAssertEqual(hardware.mostOpen, 1)
    }

    func testAMicrophoneThatDoesNotOpenSaysWhy() async {
        let microphone = Microphone(hardware: hardware)
        hardware.trouble = "another app has it"
        var answer = await open(microphone)
        XCTAssertEqual(answer, .failed("another app has it"))
        hardware.trouble = nil
        answer = await open(microphone)
        XCTAssertEqual(answer, .opened(hardware.device))
    }

    func testMacOSDoesNotAnswerInTimeAndOpensItAfterAll() async {
        let microphone = impatient(), hang = hardware.opensHang()
        var late = 0
        microphone.onLateOpening = { late += 1 }
        var answer = await open(microphone)
        XCTAssertEqual(answer, .silent)
        XCTAssertTrue(microphone.isUnanswered)
        hang.signal()
        await eventually("told of the late opening") { late == 1 }
        XCTAssertFalse(microphone.isUnanswered)
        hardware.goesOn()
        answer = await open(microphone)
        XCTAssertEqual(answer, .asBefore(hardware.device))
    }

    func testALateOpeningThatNobodyWantsAnyMoreIsClosed() async {
        let microphone = impatient(), hang = hardware.opensHang()
        var late = 0
        microphone.onLateOpening = { late += 1 }
        let answer = await open(microphone)
        XCTAssertEqual(answer, .silent)
        microphone.close()
        hang.signal()
        await eventually("closed again") { self.hardware.events == ["ready", "open 1", "close 1"] }
        XCTAssertEqual(late, 0)
    }

    func testTheNextTryDoesNotWaitBehindTheOneThatHangs() async {
        let microphone = impatient(), hang = hardware.opensHang()
        var late = 0
        microphone.onLateOpening = { late += 1 }
        var answer = await open(microphone)
        XCTAssertEqual(answer, .silent)
        hardware.goesOn()
        hardware.device.id = 2
        answer = await open(microphone)
        XCTAssertEqual(answer, .opened(hardware.device))
        XCTAssertTrue(microphone.isUnanswered, "the first is still waited for")
        hang.signal()
        await eventually("the first closed again") { self.hardware.events.last == "close 1" }
        await eventually("nothing is waited for") { !microphone.isUnanswered }
        XCTAssertEqual(hardware.open.map(\.device.id), [2])
        XCTAssertEqual(late, 0)
    }

    func testAMicrophoneLeftAloneIsNotHeardBesideTheNewOne() async throws {
        let microphone = impatient()
        var answer = await open(microphone)
        let hang = hardware.looksHang()
        answer = await open(microphone)
        XCTAssertEqual(answer, .silent)
        hardware.open[0].say(0.1)
        XCTAssertEqual(heard.withLock { $0 }, [0.1], "macOS does not answer, but it still hears")
        hardware.goesOn()
        answer = await open(microphone)
        XCTAssertEqual(answer, .opened(hardware.device))
        XCTAssertEqual(hardware.open.count, 2)
        hardware.open[0].say(0.2)
        hardware.open[1].say(0.3)
        XCTAssertEqual(heard.withLock { $0 }, [0.1, 0.3])
        let new = hardware.open[1]
        hang.signal()
        await eventually("only the new one is open") { self.hardware.open.count == 1 }
        XCTAssertTrue(hardware.open.first === new)
    }

    func testNothingIsHeardOnceItIsClosed() async {
        let microphone = Microphone(hardware: hardware)
        _ = await open(microphone)
        let recording = hardware.open[0]
        recording.say(0.1)
        microphone.close()
        recording.say(0.2)
        XCTAssertEqual(heard.withLock { $0 }, [0.1], "at once, not when macOS has turned it off")
        await eventually("closed") { self.hardware.open.isEmpty }
    }

    func testClosedWhileItOpens() async {
        let microphone = Microphone(hardware: hardware), hang = hardware.opensHang()
        let opening = Task { await self.open(microphone) }
        await eventually("opening") { self.hardware.events == ["ready"] }
        microphone.close()
        hang.signal()
        let answer = await opening.value
        XCTAssertEqual(answer, .notWanted)
        await eventually("closed again") { self.hardware.open.isEmpty }
    }

    // MARK: - The sound

    func testSoundComesInTenthsOfASecondWithItsTimes() async {
        let got = OSAllocatedUnfairLock(initialState: [(first: Float, last: Float, count: Int, seconds: Double)]())
        let pieces = SoundPieces { sound, seconds in
            let samples = sound.floatChannelData![0], count = Int(sound.frameLength)
            got.withLock { [first = samples[0], last = samples[count - 1]] in $0.append((first, last, count, seconds)) }
        }
        give(pieces, from: 0, count: 512, at: 100)
        XCTAssertEqual(pieces.count, 0, "not before it is wanted")
        pieces.begin(rate: 48_000)
        // Several times round what it can hold.
        let buffers = 1_875, start = 200.0
        for i in 0..<buffers {
            give(pieces, from: i * 512, count: 512, at: start + Double(i * 512) / 48_000)
            if i % 90 == 89 { await eventually("passed on") { got.withLock { $0.count } == (i + 1) * 512 / 4_800 } }
        }
        XCTAssertGreaterThan(buffers * 512, SoundPieces.capacity * 7)
        XCTAssertEqual(pieces.count, buffers)
        await eventually("all of it") { got.withLock { $0.count } == 200 }
        let all = got.withLock { $0 }
        for (i, piece) in all.enumerated() {
            XCTAssertEqual(piece.count, 4_800)
            XCTAssertEqual(piece.first, Float(i * 4_800))
            XCTAssertEqual(piece.last, Float(i * 4_800 + 4_799))
            XCTAssertEqual(piece.seconds, start + Double(i) / 10, accuracy: 0.000_01)
        }
        pieces.end()
        give(pieces, from: 0, count: 4_800, at: 300)
        XCTAssertEqual(pieces.count, buffers, "not after it has ended")
    }

    func testOnlyTheFirstChannelIsHeardAndABigPieceIsCutUp() async {
        let got = OSAllocatedUnfairLock(initialState: [[Float]]())
        let pieces = SoundPieces { sound, _ in
            let samples = Array(UnsafeBufferPointer(start: sound.floatChannelData![0], count: Int(sound.frameLength)))
            got.withLock { $0.append(samples) }
        }
        pieces.begin(rate: 16_000)
        give(pieces, from: 0, count: 4_000, channels: 2, at: 1)
        await eventually("two and a half pieces") { got.withLock { $0.count } == 2 }
        XCTAssertEqual(got.withLock { $0.flatMap { $0 } }, (0..<3_200).map(Float.init))
        pieces.end()
    }

    /// A headset that joins a call sends its sound at another rate from one moment to the next.
    func testSoundAtAnotherRateIsNotTaken() {
        let pieces = SoundPieces { _, _ in }
        pieces.begin(rate: 48_000)
        pieces.follow(rate: 48_000)
        give(pieces, from: 0, count: 512, at: 1)
        XCTAssertEqual(pieces.count, 1)
        pieces.follow(rate: 24_000)
        give(pieces, from: 0, count: 256, at: 2)
        XCTAssertEqual(pieces.count, 1, "it counts as deaf, and is opened again")
        pieces.end()
    }

    /// As macOS hands it over. Sample `n` of the first channel holds `n`, those of the others -1.
    private func give(_ pieces: SoundPieces, from first: Int, count: Int, channels: Int = 1, at seconds: Double) {
        var samples = [Float](repeating: -1, count: count * channels)
        for i in 0..<count { samples[i * channels] = Float(first + i) }
        var time = AudioTimeStamp()
        time.mHostTime = AVAudioTime.hostTime(forSeconds: seconds)
        time.mFlags = .hostTimeValid
        samples.withUnsafeMutableBytes { bytes in
            var list = AudioBufferList(
                mNumberBuffers: 1,
                mBuffers: AudioBuffer(mNumberChannels: UInt32(channels), mDataByteSize: UInt32(bytes.count), mData: bytes.baseAddress)
            )
            pieces.take(&list, heardAt: &time)
        }
    }
}

/// All of Benson with a microphone that macOS opens at once, late, or not at all.
@MainActor
final class ListeningOnAndOffTests: XCTestCase {
    private let manager = WakeAndSTTManager.shared
    private let state = AppState.shared
    private let hardware = StandInMicrophones()

    private func withStandIn(_ body: () async throws -> Void) async throws {
        try XCTSkipIf(manager.isRunning, "Another test is listening")
        let before = (state.isWakeListeningEnabled, manager.microphone, manager.hasMicrophone, manager.understandsSpeech)
        manager.microphone = Microphone(hardware: hardware, patience: .milliseconds(900), stuckAfter: .milliseconds(100))
        manager.hasMicrophone = { true }
        manager.understandsSpeech = false
        state.isWakeListeningEnabled = true
        defer {
            hardware.goesOn()
            manager.retryMicrophone()
            manager.stopListening()
            state.isMuted = false
            (state.isWakeListeningEnabled, manager.microphone, manager.hasMicrophone, manager.understandsSpeech) = before
        }
        try await body()
    }

    func testTurnedOnAndOffAgainAndAgain() async throws {
        try await withStandIn {
            for i in 0..<30 {
                manager.startListening()
                XCTAssertTrue(manager.isRunning)
                // Sometimes it gets to open, sometimes it is turned off before that.
                if i % 2 == 0 { await eventually("open") { manager.isMicrophoneOpen } }
                manager.stopListening()
                XCTAssertFalse(manager.isRunning || manager.isMicrophoneOpen)
                if i % 3 == 0 { await eventually("closed") { hardware.open.isEmpty } }
            }
            manager.startListening()
            await eventually("open") { manager.isMicrophoneOpen }
            XCTAssertEqual(hardware.open.count, 1)
            XCTAssertEqual(hardware.mostOpen, 1, "never two at a time")
            XCTAssertNil(state.micFailureNote)
        }
    }

    /// Turned on for the second time, macOS did not answer, and all of Benson hung for as long as that took.
    func testAMicrophoneThatDoesNotOpenIsSaidAndHoldsNothingUp() async throws {
        try await withStandIn {
            manager.startListening()
            await eventually("open") { manager.isMicrophoneOpen }
            manager.stopListening()
            await eventually("closed") { hardware.open.isEmpty }

            let hang = hardware.opensHang()
            manager.startListening()
            await eventually("the bar says that it starts") { state.isMicrophoneStarting }
            XCTAssertTrue(manager.isRunning)
            await eventually("it is said") { state.micFailureNote != nil }
            XCTAssertFalse(manager.isRunning || state.isMicrophoneStarting)
            XCTAssertEqual(state.replyActionLabel, "Reopen")
            manager.startListening()
            XCTAssertFalse(manager.isRunning, "Setup asks again and again")

            hang.signal()
            await eventually("listens after all") { manager.isMicrophoneOpen }
            XCTAssertTrue(manager.isRunning)
            XCTAssertNil(state.micFailureNote)
            XCTAssertNil(state.replyActionLabel, "the card is no longer true")
            XCTAssertEqual(hardware.open.count, 1)
        }
    }

    func testMutedWhileItOpens() async throws {
        try await withStandIn {
            let hang = hardware.opensHang()
            manager.startListening()
            state.isMuted = true
            manager.stopListeningAfterCommand()
            XCTAssertFalse(manager.isRunning)
            hang.signal()
            try await Task.sleep(for: .milliseconds(100))
            await eventually("closed") { hardware.open.isEmpty }
            XCTAssertFalse(manager.isRunning || manager.isMicrophoneOpen)
            XCTAssertNil(state.micFailureNote)
        }
    }

    func testHeadphonesThatConnectWhileItListens() async throws {
        try await withStandIn {
            manager.startListening()
            await eventually("open") { manager.isMicrophoneOpen }
            let first = hardware.open[0]
            hardware.device = MicrophoneDevice(id: 2, rate: 24_000)
            // macOS tells of one change several times.
            for _ in 0..<4 { first.changed() }
            await eventually("the other one is open") { hardware.open.first?.device.id == 2 }
            XCTAssertEqual(hardware.mostOpen, 1)
            hardware.open[0].changed()
            try await Task.sleep(for: .milliseconds(700))
            XCTAssertEqual(hardware.events.filter { $0.hasPrefix("open") }, ["open 1", "open 2"], "it is the right one, and hears")
            XCTAssertTrue(manager.isRunning && manager.isMicrophoneOpen)
        }
    }

    func testItTriesForAWhile() async throws {
        try await withStandIn {
            hardware.trouble = "another app has it"
            manager.startListening()
            await eventually("tried once") { state.isMicrophoneStarting }
            XCTAssertTrue(manager.isRunning && !manager.isMicrophoneOpen, "nothing else begins a try of its own")
            XCTAssertNil(state.micFailureNote)
            hardware.trouble = nil
            await eventually("open") { manager.isMicrophoneOpen }
            XCTAssertFalse(state.isMicrophoneStarting)

            hardware.trouble = "another app has it"
            manager.stopListening()
            manager.startListening()
            await eventually("said", within: 12) { state.micFailureNote != nil }
            XCTAssertEqual(state.replyActionLabel, "Retry")
            XCTAssertFalse(manager.isRunning || state.isMicrophoneStarting)
        }
    }

    /// Held open by a key, with listening off.
    func testAKeyThatOpensItWithListeningOff() async throws {
        try await withStandIn {
            state.isWakeListeningEnabled = false
            hardware.trouble = "another app has it"
            manager.startListening()
            await eventually("said at once", within: 2) { state.micFailureNote != nil }
            XCTAssertFalse(manager.isRunning)
        }
    }
}
