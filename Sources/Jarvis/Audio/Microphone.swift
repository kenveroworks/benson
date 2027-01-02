@preconcurrency import AVFoundation
import CoreAudio
import Darwin
import Foundation
import os

/// A microphone to listen with, as macOS has it now.
struct MicrophoneDevice: Equatable, Sendable {
    var id: AudioObjectID
    /// Samples a second.
    var rate: Double
    /// The one chosen in Settings, or by Benson to spare a Bluetooth headset. Nil: it follows macOS.
    var pinned: AudioInputDeviceInfo?
    /// For the log.
    var kind = ""

    func soundsLike(_ other: MicrophoneDevice) -> Bool { id == other.id && rate == other.rate }
}

/// A microphone that is open.
protocol MicrophoneRecording: AnyObject, Sendable {
    var device: MicrophoneDevice { get }
    /// Goes up with every bit of sound that comes in.
    var soundCount: Int { get }
    func close()
}

/// macOS's part. Every call may take as long as macOS likes, which is minutes when its audio service does not answer. So
/// none of them is made on the main thread.
protocol MicrophoneHardware: Sendable {
    /// The one to listen with now.
    func device(preferring uid: String) throws -> MicrophoneDevice
    func open(_ device: MicrophoneDevice, hear: @escaping Microphone.Hear, changed: @escaping @Sendable () -> Void) throws -> any MicrophoneRecording
}

struct MicrophoneTrouble: Error {
    let text: String
}

/// Benson's microphone. It is opened and closed on a queue of its own, so nothing else waits while macOS does that.
@MainActor
final class Microphone {
    /// A piece of sound, and when its first sample was heard, on the host clock.
    typealias Hear = @Sendable (AVAudioPCMBuffer, Double) -> Void

    /// The notes hear the same sound (`NotesDesk`). In a struct: a bare closure is wrapped once more each time the lock hands
    /// it out.
    private struct Also: Sendable { var hear: Hear? }
    private nonisolated static let also = OSAllocatedUnfairLock(initialState: Also())

    nonisolated static func alsoHear(_ hear: Hear?) { also.withLock { $0.hear = hear } }

    nonisolated static func passOn(_ sound: AVAudioPCMBuffer, _ seconds: Double) { also.withLock { $0 }.hear?(sound, seconds) }

    enum Answer: Equatable, Sendable {
        case opened(MicrophoneDevice)
        /// It was open already, on the right microphone, and sound comes in.
        case asBefore(MicrophoneDevice)
        case failed(String)
        /// macOS has not answered in time. If it still opens, `onLateOpening` is called.
        case silent
        /// Closed, or asked for again, in the meantime.
        case notWanted

        var isOpen: Bool {
            switch self {
            case .opened, .asBefore: true
            case .failed, .silent, .notWanted: false
            }
        }

        var isWorthAnotherTry: Bool { if case .failed = self { true } else { false } }
    }

    /// An iPhone used as a microphone needs up to 6 seconds.
    static let patience = Duration.seconds(10)
    /// Waiting longer than this for macOS, a queue is left alone, and the next opening gets a new one.
    static let stuckAfter = Duration.seconds(2)

    var onLateOpening: (@MainActor () -> Void)?

    private let hardware: any MicrophoneHardware
    private let patience: Duration
    private let stuckAfter: Duration
    private let wishes = MicrophoneWishes()
    private var worker: MicrophoneWorker
    /// Those that macOS still keeps waiting.
    private var leftAlone: [MicrophoneWorker] = []

    init(
        hardware: any MicrophoneHardware = CoreAudioMicrophones(),
        patience: Duration = Microphone.patience, stuckAfter: Duration = Microphone.stuckAfter
    ) {
        self.hardware = hardware
        self.patience = patience
        self.stuckAfter = stuckAfter
        worker = MicrophoneWorker(hardware)
    }

    /// macOS owes an answer. An app that ends the usual way waits for the audio service too, and would hang.
    var isUnanswered: Bool { isStuck(worker) || leftAlone.contains(where: isStuck) }

    private func isStuck(_ worker: MicrophoneWorker) -> Bool { worker.isBusy(for: stuckAfter) }

    /// Opens the microphone to listen with now, unless it is open already. `before` runs just before that, and like `hear`
    /// and `changed` not on the main thread.
    func open(
        preferring uid: String, before: @escaping @Sendable () -> Void = {},
        hear: @escaping Hear, changed: @escaping @Sendable () -> Void
    ) async -> Answer {
        if isStuck(worker) {
            worker.leaveAlone()
            leftAlone = leftAlone.filter(isStuck) + [worker]
            worker = MicrophoneWorker(hardware)
        }
        let wish = wishes.new()
        let answer = await withCheckedContinuation { continuation in
            let first = FirstAnswer(continuation)
            worker.open(preferring: uid, for: wish, before: before, hear: hear, changed: changed) { [weak self] answer in
                guard !first.give(answer), answer.isOpen else { return }
                Task { @MainActor in self?.openedLate(wish) }
            }
            let deadline = DispatchTime.now() + patience / .seconds(1)
            DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: deadline) { first.give(.silent) }
        }
        return wish.isWanted ? answer : .notWanted
    }

    /// Nothing is heard from now on. macOS turns the microphone off a moment later.
    func close() {
        wishes.close()
        worker.close()
    }

    private func openedLate(_ wish: MicrophoneWishes.Wish) {
        if wish.isWanted { onLateOpening?() }
    }
}

/// The first answer counts.
private final class FirstAnswer: Sendable {
    private let waiting: OSAllocatedUnfairLock<CheckedContinuation<Microphone.Answer, Never>?>

    init(_ continuation: CheckedContinuation<Microphone.Answer, Never>) {
        waiting = OSAllocatedUnfairLock(initialState: continuation)
    }

    /// False when another came first.
    @discardableResult
    func give(_ answer: Microphone.Answer) -> Bool {
        let continuation = waiting.withLock { waiting in
            defer { waiting = nil }
            return waiting
        }
        continuation?.resume(returning: answer)
        return continuation != nil
    }
}

/// What is wanted of the microphone now, for every thread to ask.
private final class MicrophoneWishes: Sendable {
    private struct State: Sendable {
        var newest = 0
        var closes = 0
    }

    struct Wish: Sendable {
        fileprivate let all: MicrophoneWishes
        fileprivate let number: Int
        fileprivate let closes: Int

        /// Not closed, or asked for again, since.
        var isWanted: Bool { all.state.withLock { $0.newest == number } }
        /// Not closed since, so what the microphone hears still counts.
        var isOpen: Bool { all.state.withLock { $0.closes == closes } }
    }

    private let state = OSAllocatedUnfairLock(initialState: State())

    func new() -> Wish {
        let now = state.withLock { state in
            state.newest += 1
            return state
        }
        return Wish(all: self, number: now.newest, closes: now.closes)
    }

    func close() {
        state.withLock {
            $0.newest += 1
            $0.closes += 1
        }
    }
}

/// A queue that macOS may keep waiting, and the microphone that was opened on it.
private final class MicrophoneWorker: @unchecked Sendable {
    /// Long enough for sound to come from any microphone that is on.
    private static let listensFor = 0.15

    private let queue = DispatchQueue(label: "com.kenveroworks.benson.microphone", qos: .userInitiated)
    private let busySince = OSAllocatedUnfairLock<SuspendingClock.Instant?>(initialState: nil)
    private let isLeftAlone = OSAllocatedUnfairLock(initialState: false)
    private let hardware: any MicrophoneHardware
    /// Only on `queue`.
    private var recording: (any MicrophoneRecording)?

    init(_ hardware: any MicrophoneHardware) {
        self.hardware = hardware
    }

    func isBusy(for time: Duration) -> Bool { busySince.withLock { $0.map { SuspendingClock.now - $0 > time } ?? false } }

    func open(
        preferring uid: String, for wish: MicrophoneWishes.Wish, before: @escaping @Sendable () -> Void,
        hear: @escaping Microphone.Hear, changed: @escaping @Sendable () -> Void,
        then answer: @escaping @Sendable (Microphone.Answer) -> Void
    ) {
        queue.async { [self] in
            answer(timed { opened(preferring: uid, for: wish, before: before, hear: hear, changed: changed) })
        }
    }

    func close() {
        queue.async { [self] in timed { closeRecording() } }
    }

    /// Another takes its place. What it has open is no longer heard, and closed once macOS lets it.
    func leaveAlone() {
        isLeftAlone.withLock { $0 = true }
        close()
    }

    private func timed<Result>(_ work: () -> Result) -> Result {
        busySince.withLock { $0 = .now }
        defer { busySince.withLock { $0 = nil } }
        return work()
    }

    private func closeRecording() {
        recording?.close()
        recording = nil
    }

    private func opened(
        preferring uid: String, for wish: MicrophoneWishes.Wish, before: () -> Void,
        hear: @escaping Microphone.Hear, changed: @escaping @Sendable () -> Void
    ) -> Microphone.Answer {
        guard wish.isWanted else { return .notWanted }
        do {
            let device = try hardware.device(preferring: uid)
            if let recording, recording.device.soundsLike(device), isHearing(recording) { return .asBefore(device) }
            closeRecording()
            before()
            let new = try hardware.open(device, hear: { [isLeftAlone] sound, seconds in
                guard wish.isOpen, !isLeftAlone.withLock({ $0 }) else { return }
                hear(sound, seconds)
                Microphone.passOn(sound, seconds)
            }, changed: changed)
            recording = new
            guard wish.isWanted else {
                closeRecording()
                return .notWanted
            }
            return .opened(new.device)
        } catch {
            closeRecording()
            return .failed((error as? MicrophoneTrouble)?.text ?? "\(error)")
        }
    }

    private func isHearing(_ recording: any MicrophoneRecording) -> Bool {
        let before = recording.soundCount
        Thread.sleep(forTimeInterval: Self.listensFor)
        return recording.soundCount != before
    }
}

// MARK: - Core Audio

/// The Mac's microphones, each recorded by itself. `AVAudioEngine` opens the speakers along with the microphone, for as long
/// as it listens, and keeps time by them. Where macOS does not get the two going together, the app that asked hangs.
struct CoreAudioMicrophones: MicrophoneHardware {
    func device(preferring uid: String) throws -> MicrophoneDevice {
        // Tests put another in place of this one.
        guard NSClassFromString("XCTestCase") == nil else { throw MicrophoneTrouble(text: "tests open no real microphone") }
        switch AudioInputDevices.resolveLive(preferredUID: uid) {
        case .use(let device):
            return try Self.look(at: device.deviceID, pinned: device)
        case .followSystemDefault:
            guard let id = AudioInputDevices.defaultInputDeviceID() else { throw MicrophoneTrouble(text: "there is no microphone") }
            return try Self.look(at: id, pinned: nil)
        }
    }

    func open(_ device: MicrophoneDevice, hear: @escaping Microphone.Hear, changed: @escaping @Sendable () -> Void) throws -> any MicrophoneRecording {
        try CoreAudioRecording(device, hear: hear, changed: changed)
    }

    private static func look(at id: AudioObjectID, pinned: AudioInputDeviceInfo?) throws -> MicrophoneDevice {
        MicrophoneDevice(id: id, rate: try rate(of: id), pinned: pinned, kind: AudioInputDevices.kind(of: id))
    }

    /// macOS hands over every sound that it can mix itself as 32-bit floats.
    fileprivate static func rate(of device: AudioObjectID) throws -> Double {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioDevicePropertyStreams, mScope: kAudioObjectPropertyScopeInput, mElement: kAudioObjectPropertyElementMain
        )
        var size: UInt32 = 0
        try check(AudioObjectGetPropertyDataSize(device, &address, 0, nil, &size), "looking at the microphone")
        var streams = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard !streams.isEmpty else { throw MicrophoneTrouble(text: "the microphone is gone") }
        try check(AudioObjectGetPropertyData(device, &address, 0, nil, &size, &streams), "looking at the microphone")
        address = AudioObjectPropertyAddress(
            mSelector: kAudioStreamPropertyVirtualFormat, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain
        )
        var format = AudioStreamBasicDescription()
        size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        try check(AudioObjectGetPropertyData(streams[0], &address, 0, nil, &size, &format), "asking for its format")
        guard format.mFormatID == kAudioFormatLinearPCM, format.mFormatFlags & kAudioFormatFlagIsFloat != 0,
              format.mFormatFlags & kAudioFormatFlagIsBigEndian == 0, format.mBitsPerChannel == 32,
              format.mSampleRate >= 8_000 else {
            throw MicrophoneTrouble(text: "its sound comes in a format Benson does not know")
        }
        return format.mSampleRate
    }

    fileprivate static func check(_ status: OSStatus, _ doing: String) throws {
        guard status != noErr else { return }
        let letters = withUnsafeBytes(of: status.bigEndian) { String(decoding: $0, as: UTF8.self) }
        let isReadable = letters.allSatisfy { $0.isASCII && !$0.isNewline && ($0.isLetter || $0.isNumber || "!?#* ".contains($0)) }
        throw MicrophoneTrouble(text: "error \(isReadable ? "'\(letters)'" : "\(status)") while \(doing)")
    }
}

/// Opened, closed and freed on the worker's queue only.
private final class CoreAudioRecording: MicrophoneRecording, @unchecked Sendable {
    private(set) var device: MicrophoneDevice
    private let pieces: SoundPieces
    private let changes: DeviceChanges
    private var proc: AudioDeviceIOProcID?
    private var isClosed = false

    var soundCount: Int { pieces.count }

    init(_ wanted: MicrophoneDevice, hear: @escaping Microphone.Hear, changed: @escaping @Sendable () -> Void) throws {
        device = wanted
        pieces = SoundPieces(hear: hear)
        // First of all, so that no change is missed.
        changes = DeviceChanges(of: wanted.id) { [pieces] in
            pieces.follow(rate: try? CoreAudioMicrophones.rate(of: wanted.id))
            changed()
        }
        do {
            // Kept for macOS's thread until `close`.
            let status = AudioDeviceCreateIOProcID(wanted.id, takeSound, Unmanaged.passRetained(pieces).toOpaque(), &proc)
            try CoreAudioMicrophones.check(status, "asking for the microphone")
            try CoreAudioMicrophones.check(AudioDeviceStart(wanted.id, proc), "starting the microphone")
            // A Bluetooth headset sends sound at another rate once its microphone is on.
            device.rate = try CoreAudioMicrophones.rate(of: wanted.id)
            pieces.begin(rate: device.rate)
        } catch {
            close()
            throw error
        }
    }

    func close() {
        guard !isClosed else { return }
        isClosed = true
        pieces.end()
        changes.end()
        if let proc {
            AudioDeviceStop(device.id, proc)
            AudioDeviceDestroyIOProcID(device.id, proc)
        }
        // macOS's thread may still be handing over a last bit of sound.
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 2) { [pieces] in Unmanaged.passUnretained(pieces).release() }
    }
}

private func takeSound(
    _: AudioObjectID, _: UnsafePointer<AudioTimeStamp>, _ sound: UnsafePointer<AudioBufferList>, _ heardAt: UnsafePointer<AudioTimeStamp>,
    _: UnsafeMutablePointer<AudioBufferList>, _: UnsafePointer<AudioTimeStamp>, _ client: UnsafeMutableRawPointer?
) -> OSStatus {
    guard let client else { return noErr }
    Unmanaged<SoundPieces>.fromOpaque(client)._withUnsafeGuaranteedRef { $0.take(sound, heardAt: heardAt) }
    return noErr
}

/// Takes the microphone's sound on macOS's own thread, which must never wait or ask for memory, and passes it on from there in
/// pieces: its first channel, ten times a second. That is how often `AVAudioEngine` gave it, and what listens is tuned to it.
final class SoundPieces: @unchecked Sendable {
    /// Samples: a few seconds, should the Mac be too busy to take the sound at once.
    static let capacity = 1 << 17
    private static let mask = capacity - 1

    private struct Marks: Sendable {
        /// Samples in a piece. None while nothing is wanted.
        var piece = 0
        var rate = 0.0
        var written = 0
        var taken = 0
        /// When the sample at `known` was heard.
        var known = 0
        var knownTime: UInt64 = 0
        var count = 0
    }

    private let ring = UnsafeMutablePointer<Float>.allocate(capacity: capacity)
    private let marks = OSAllocatedUnfairLock(initialState: Marks())
    private let ready: any DispatchSourceUserDataAdd
    private let hear: Microphone.Hear
    /// Set before the first piece is wanted.
    private var format: AVAudioFormat?

    init(hear: @escaping Microphone.Hear) {
        self.hear = hear
        ring.initialize(repeating: 0, count: Self.capacity)
        ready = DispatchSource.makeUserDataAddSource(
            queue: DispatchQueue(label: "com.kenveroworks.benson.microphone.sound", qos: .userInteractive)
        )
        ready.setEventHandler { [weak self] in self?.passOn() }
        ready.activate()
    }

    deinit {
        ring.deallocate()
    }

    /// How often sound has come in.
    var count: Int { marks.withLock { $0.count } }

    static func format(rate: Double) -> AVAudioFormat? {
        AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: 1, interleaved: false)
    }

    func begin(rate: Double) {
        format = Self.format(rate: rate)
        marks.withLock { ($0.piece, $0.rate) = (Int(rate / 10), rate) }
    }

    /// Sound that comes at another rate than was said would be heard too high or too low. So nothing more is taken, and the
    /// microphone counts as deaf until it is opened again.
    func follow(rate: Double?) {
        marks.withLock { if $0.rate != rate { $0.piece = 0 } }
    }

    func end() {
        marks.withLock { $0.piece = 0 }
        ready.cancel()
    }

    func take(_ list: UnsafePointer<AudioBufferList>, heardAt: UnsafePointer<AudioTimeStamp>) {
        let now = marks.withLock { $0 }
        let sound = list.pointee.mBuffers, channels = Int(sound.mNumberChannels)
        guard now.piece > 0, list.pointee.mNumberBuffers > 0, channels > 0, let data = sound.mData else { return }
        let samples = data.assumingMemoryBound(to: Float.self)
        let count = Int(sound.mDataByteSize) / (MemoryLayout<Float>.stride * channels)
        guard count > 0, now.written + count - now.taken <= Self.capacity else { return }
        if channels == 1 {
            let start = now.written & Self.mask, first = min(count, Self.capacity - start)
            (ring + start).update(from: samples, count: first)
            ring.update(from: samples + first, count: count - first)
        } else {
            for i in 0..<count { ring[(now.written + i) & Self.mask] = samples[i * channels] }
        }
        let time = heardAt.pointee.mFlags.contains(.hostTimeValid) ? heardAt.pointee.mHostTime : mach_absolute_time()
        let isPiece = marks.withLock { marks in
            (marks.known, marks.knownTime) = (marks.written, time)
            marks.written += count
            marks.count += 1
            return marks.piece > 0 && marks.written - marks.taken >= marks.piece
        }
        if isPiece { ready.add(data: 1) }
    }

    private func passOn() {
        while true {
            let now = marks.withLock { $0 }
            guard now.piece > 0, now.written - now.taken >= now.piece, let format,
                  let sound = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(now.piece)),
                  let samples = sound.floatChannelData?[0] else { return }
            sound.frameLength = AVAudioFrameCount(now.piece)
            let start = now.taken & Self.mask, first = min(now.piece, Self.capacity - start)
            samples.update(from: ring + start, count: first)
            (samples + first).update(from: ring, count: now.piece - first)
            marks.withLock { $0.taken += now.piece }
            hear(sound, AVAudioTime.seconds(forHostTime: now.knownTime) + Double(now.taken - now.known) / format.sampleRate)
        }
    }
}

/// Says when something changes about one audio device. macOS cannot be told to stop calling a Swift closure, so it calls one
/// plain function with a number.
private final class DeviceChanges: Sendable {
    private struct Listeners: Sendable {
        var last = 0
        var all: [Int: @Sendable () -> Void] = [:]
    }

    private static let listeners = OSAllocatedUnfairLock(initialState: Listeners())
    private static let watched: [(AudioObjectPropertySelector, AudioObjectPropertyScope)] = [
        (kAudioDevicePropertyDeviceIsAlive, kAudioObjectPropertyScopeGlobal),
        (kAudioDevicePropertyNominalSampleRate, kAudioObjectPropertyScopeGlobal),
        (kAudioDevicePropertyStreamConfiguration, kAudioObjectPropertyScopeInput),
        (kAudioDevicePropertyIOStoppedAbnormally, kAudioObjectPropertyScopeGlobal)
    ]

    private let device: AudioObjectID
    private let number: Int

    init(of device: AudioObjectID, tell: @escaping @Sendable () -> Void) {
        self.device = device
        number = Self.listeners.withLock {
            $0.last += 1
            $0.all[$0.last] = tell
            return $0.last
        }
        for (selector, scope) in Self.watched {
            var address = AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
            AudioObjectAddPropertyListener(device, &address, deviceChanged, UnsafeMutableRawPointer(bitPattern: number))
        }
    }

    func end() {
        Self.listeners.withLock { $0.all[number] = nil }
        for (selector, scope) in Self.watched {
            var address = AudioObjectPropertyAddress(mSelector: selector, mScope: scope, mElement: kAudioObjectPropertyElementMain)
            AudioObjectRemovePropertyListener(device, &address, deviceChanged, UnsafeMutableRawPointer(bitPattern: number))
        }
    }

    static func tell(_ number: Int) {
        listeners.withLock { $0.all[number] }?()
    }
}

private func deviceChanged(
    _: AudioObjectID, _: UInt32, _: UnsafePointer<AudioObjectPropertyAddress>, _ client: UnsafeMutableRawPointer?
) -> OSStatus {
    DeviceChanges.tell(Int(bitPattern: client))
    return noErr
}
