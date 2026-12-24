import AVFoundation
import Foundation
import XCTest
@testable import JarvisCore

/// Talking over Benson, measured. Skipped without their variables; nothing is played and no microphone is opened.
@MainActor
final class TalkOverRigTests: XCTestCase {
    private var env: [String: String] { ProcessInfo.processInfo.environment }

    static let replyLanguages = ["en-US", "en-GB", "en-AU", "en-IE", "en-ZA", "en-IN"]
    static let people = ["Samantha", "Daniel", "Karen", "Moira", "Tessa", "Rishi"]

    struct Rendered: Encodable {
        var file: String
        var text: String
        var voice: String
        var seconds: Double
        var firstSampleMs: Double
        var allMs: Double
    }

    /// Every sentence of the corpus as a file: replies the way Benson makes them (`SystemVoiceSpeaker.render`), people
    /// with `say`. BENSON_TALKOVER_CLIPS is the folder.
    func testRenderCorpus() async throws {
        guard let dir = env["BENSON_TALKOVER_CLIPS"] else { throw XCTSkip("Set BENSON_TALKOVER_CLIPS") }
        setvbuf(stdout, nil, _IOLBF, 0)
        let folder = URL(fileURLWithPath: dir, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let list = try JSONLWriter(path: folder.appendingPathComponent("list.jsonl").path)
        let speaker = SystemVoiceSpeaker()
        for half in TalkOverCorpus.Half.allCases {
            for (i, reply) in TalkOverCorpus.replies(half).enumerated() {
                let language = Self.replyLanguages[i % Self.replyLanguages.count]
                var pcm = Data()
                let start = ContinuousClock.now
                var first: Double?
                for sentence in DarianTTSPlayer.speakableSentences(reply) {
                    for await event in speaker.render(sentence, language: language) {
                        guard case .chunk(let data) = event else { continue }
                        if first == nil { first = Self.ms(since: start) }
                        pcm.append(data)
                    }
                    pcm.append(Data(count: 24_000 / 20 * 2))
                }
                let file = "reply-\(half.rawValue)-\(i).wav"
                try DarianTTSPlayer.wrapPCM24kMonoInWAV(pcm).write(to: folder.appendingPathComponent(file))
                list.write(Rendered(file: file, text: reply, voice: language, seconds: Double(pcm.count) / 48_000,
                                    firstSampleMs: first ?? -1, allMs: Self.ms(since: start)))
            }
            for (kind, lines) in [("said", TalkOverCorpus.interruptions(half)), ("bystander", TalkOverCorpus.bystanders(half))] {
                for (i, line) in lines.enumerated() {
                    for k in 0..<3 {
                        let voice = Self.people[(i + k * 2 + (half == .held ? 1 : 0)) % Self.people.count]
                        guard let said = VoicePipelineDiagnosisTests.say48k(line, voice: voice, scratch: folder) else { continue }
                        let at16k = AppCapture.resample(said, from: 48_000, to: 16_000)
                        let file = "\(kind)-\(half.rawValue)-\(i)-\(voice).wav"
                        let pcm = at16k.map { Int16(max(-1, min(1, $0)) * 32_767) }
                        try TranscriptHelpers.wrapPCM16kMonoInWAV(pcm).write(to: folder.appendingPathComponent(file))
                        list.write(Rendered(file: file, text: line, voice: voice, seconds: Double(pcm.count) / 16_000, firstSampleMs: 0, allMs: 0))
                    }
                }
            }
        }
        list.close()
    }

    // MARK: - Measuring

    struct Clip { var text: String; var voice: String; var samples: [Float] }

    struct Step: Encodable {
        var at: Double
        var event: String
        var heard = ""
        var confidence: [Float] = []
        var certainty: Float = 0
        var level: Float = 0
    }

    struct Measured: Encodable {
        var id: String
        var kind: String
        var said: String
        var reply: String
        var voice: String
        var echo: Double
        var level: Double
        var usual: Float = 0
        var reverberation: Double
        var hasReplyBefore: Bool
        var replyAt: Double
        var start: Double
        var end: Double
        /// Everything that happened, and everything that was heard.
        var steps: [Step] = []
        /// What the recognizer makes of the audio that is handed over.
        var handedOver: String?
        /// The same from the person alone, with Benson silent: as good as it can get.
        var alone: String?
        var handedOverParakeet: String?
        var aloneParakeet: String?
        /// Where that audio begins.
        var floorFrom: Double?
        var cpuShare: Double = 0
    }

    /// One scene for the other platforms: what the microphone heard and Benson played, 512 samples of each in turn, is
    /// beside it.
    private struct Saved: Encodable {
        var kind, before, reply: String
        var replyAt: Int
        var usual: Float
        var steps: [String]
    }

    /// Talking over Benson in made-up rooms, through the real detector, recognizer and rules, on files.
    ///
    ///     BENSON_TALKOVER_CLIPS=<folder of testRenderCorpus> BENSON_TALKOVER_OUT=<file.jsonl>
    ///     BENSON_EVAL_DIR=<speech tests' folder, for recorded people>
    ///     BENSON_TALKOVER_HALF=tune|held BENSON_TALKOVER_SCENES=<count> BENSON_TALKOVER_KINDS=said,own,...
    ///     BENSON_TALKOVER_ECHO=<how loud Benson is at the microphone, in dB below full scale; -95 with headphones>
    ///     BENSON_TALKOVER_REACTION=<samples until the voice is quieter: 512 on a Mac, 2560 on Windows>
    ///     BENSON_TALKOVER_NEVER_SOFTER=1 (Linux)
    ///     BENSON_TALKOVER_SAVE=<folder, for the same scenes on Windows and Linux: see TalkOverTests.cs>
    func testMeasure() async throws {
        guard let dir = env["BENSON_TALKOVER_CLIPS"], let out = env["BENSON_TALKOVER_OUT"] else {
            throw XCTSkip("Set BENSON_TALKOVER_CLIPS and BENSON_TALKOVER_OUT")
        }
        let half = env["BENSON_TALKOVER_HALF"] ?? "tune", count = Int(env["BENSON_TALKOVER_SCENES"] ?? "") ?? 40
        let kinds = env["BENSON_TALKOVER_KINDS"].map { $0.split(separator: ",").compactMap { TalkOverScene.Kind(rawValue: String($0)) } }
            ?? TalkOverScene.Kind.allCases
        let replies = try Self.clips(dir, prefix: "reply-\(half)")
        // Recorded people instead of system voices.
        let real = env["BENSON_EVAL_DIR"]
        let said = try real.map { try Self.recorded($0, source: "owner") } ?? Self.clips(dir, prefix: "said-\(half)")
        let bystanders = try real.map { try Self.recorded($0, source: "edacc") } ?? Self.clips(dir, prefix: "bystander-\(half)")
        guard !said.isEmpty, !replies.isEmpty, !bystanders.isEmpty || !kinds.contains(.bystander) else {
            throw XCTSkip("The clips for this are not on this computer")
        }
        let weights = try XCTUnwrap(TalkOverDetector.bundled), model = try EarlybirdModel.loadDefault()
        let file = try JSONLWriter(path: out)
        let lock = NSLock()
        nonisolated(unsafe) var done: [(Int, Measured)] = []
        nonisolated(unsafe) var floors: [Int: (over: [Float], alone: [Float])] = [:]
        nonisolated(unsafe) var next = 0
        DispatchQueue.concurrentPerform(iterations: 3) { _ in
            while true {
                let i: Int = lock.withLock { next += 1; return next - 1 }
                guard i < count * kinds.count else { return }
                let (m, floor) = Self.measure(i, kind: kinds[i % kinds.count], half: half, replies: replies, said: said, bystanders: bystanders,
                                              weights: weights, model: model)
                lock.withLock {
                    done.append((i, m))
                    floors[i] = floor
                }
            }
        }
        // With the optional recognizer too, when the scratch home has its model.
        ParakeetLocalSTT.setActiveChoice(.englishV2)
        ParakeetLocalSTT.shared.refreshInstallState()
        let hasParakeet = ParakeetLocalSTT.isModelDownloaded(.englishV2)
        for (i, m) in done.sorted(by: { $0.0 < $1.0 }) {
            var m = m
            if hasParakeet, let floor = floors[i] {
                m.handedOverParakeet = await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: Self.pcm(floor.over))?.text ?? ""
                m.aloneParakeet = await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: Self.pcm(floor.alone))?.text ?? ""
            }
            file.write(m)
        }
        file.close()
    }

    nonisolated private static func measure(_ i: Int, kind: TalkOverScene.Kind, half: String, replies: [Clip], said: [Clip], bystanders: [Clip],
                                            weights: TalkOverDetector.Weights, model: EarlybirdModel) -> (Measured, (over: [Float], alone: [Float])?) {
        var r = SeededRandom("measure:\(half)\(i)")
        let reply = r.pick(replies), before = r.next() % 5 == 0 ? nil : r.pick(replies)
        var over: Clip?
        var distance = r.uniform(0.35, 0.8), level: Double?
        switch kind {
        case .said: over = r.pick(said)
        case .own: break
        case .bystander:
            over = r.pick(bystanders)
            distance = r.uniform(1.5, 3)
            level = r.uniform(-50, -36)
        case .noise:
            let name = r.pick(TalkOverNoise.kinds)
            over = Clip(text: name, voice: "", samples: TalkOverNoise.make(name, name: "\(half)\(i)"))
            distance = r.uniform(0.4, 1.5)
            level = r.uniform(-45, -26)
        }
        var s = TalkOverScene("\(half)\(i)", kind: kind, before: before?.samples, reply: reply.samples, over: over?.samples,
                              said: over?.text ?? "", distance: distance, level: level,
                              room: ProcessInfo.processInfo.environment["BENSON_TALKOVER_ECHO"].flatMap(Double.init).map { TalkOverRoom("\(half)\(i)", echoLevel: $0) })
        let variables = ProcessInfo.processInfo.environment
        if let v = variables["BENSON_TALKOVER_REACTION"].flatMap(Int.init) { s.reaction = v }
        let isSoftened = variables["BENSON_TALKOVER_NEVER_SOFTER"] == nil
        let sec = { (n: Int) in (Double(n) / 160).rounded() / 100 }
        var m = Measured(id: s.id, kind: kind.rawValue, said: s.said, reply: reply.text, voice: over?.voice ?? "", echo: s.room.echoLevel,
                         level: s.overLevel, reverberation: s.room.reverberation, hasReplyBefore: before != nil, replyAt: sec(s.replyAt),
                         start: sec(s.start), end: sec(s.end))
        let openings = TalkOverPolicy.openingTokens(model, wakeWord: "benson")
        var session = TalkOverSession(weights: weights) { TalkOverPolicy.makeStream(model, wakeWord: "benson", openings: openings) }
        // Another sentence of the user's, said earlier from about the same place.
        let earlier = TalkOverRoom.atLevel(s.room.person(r.pick(said).samples, distance: distance, name: s.id + "earlier"),
                                           TalkOverRoom.fromDB(s.room.personLevel + r.uniform(-3, 3)))
        session.context.usualLevel = TalkOverSession.level(of: earlier)
        m.usual = session.context.usualLevel ?? 0
        let save = variables["BENSON_TALKOVER_SAVE"]
        var heardAndPlayed: [Float] = []
        let begin = DispatchTime.now().uptimeNanoseconds
        var k = 0, last = "", floor: [Float]?
        while k < s.count {
            let e = min(s.count, k + 512)
            session.context.reply = k < s.replyAt - 8_000 ? before?.text ?? "" : reply.text
            let mic = s.mic(k..<e), own = Array(s.played[k..<e])
            if save != nil { heardAndPlayed += mic + own }
            let events = session.process(mic: mic, played: own)
            k = e
            if floor != nil {
                floor! += session.takeFloor()
                if k > s.end + 8_000 { break }
                continue
            }
            if let h = session.heard, h.text != last {
                last = h.text
                m.steps.append(Step(at: sec(k), event: "heard", heard: h.text, confidence: h.words.map(\.confidence), certainty: h.certainty, level: h.level))
            }
            for event in events {
                switch event {
                case .lower:
                    m.steps.append(Step(at: sec(k), event: "lower"))
                    if isSoftened { s.setVolume(DarianTTSPlayer.softly, at: k) }
                case .raise:
                    m.steps.append(Step(at: sec(k), event: "raise"))
                    if isSoftened { s.setVolume(1, at: k) }
                case .hush:
                    m.steps.append(Step(at: sec(k), event: "hush"))
                    s.setVolume(0, at: k)
                case .quiet: m.steps.append(Step(at: sec(k), event: "quiet"))
                case .ignored(let text): m.steps.append(Step(at: sec(k), event: "ignored", heard: text))
                case .kept: m.steps.append(Step(at: sec(k), event: "kept"))
                case .takeOver:
                    m.steps.append(Step(at: sec(k), event: "takeOver"))
                    s.setVolume(0, at: k)
                    floor = session.takeFloor()
                    m.floorFrom = sec(k - (floor?.count ?? 0))
                }
                last = ""
            }
        }
        // What the recognizer makes of the audio that is handed over, up to half a second after the person's last word.
        if let floor { m.handedOver = model.transcribe(floor).text }
        if let save {
            let to = URL(fileURLWithPath: save, isDirectory: true).appendingPathComponent(s.id)
            try? heardAndPlayed.withUnsafeBytes { Data($0) }.write(to: to.appendingPathExtension("f32"))
            let saved = Saved(kind: kind.rawValue, before: before?.text ?? "", reply: reply.text, replyAt: s.replyAt, usual: m.usual,
                              steps: m.steps.filter { $0.event != "heard" }.map { "\($0.event) \(Int(($0.at * 1000).rounded()))" })
            try? JSONEncoder().encode(saved).write(to: to.appendingPathExtension("json"))
        }
        let share = Double(DispatchTime.now().uptimeNanoseconds - begin) / 1e9 / (Double(s.count) / 16_000)
        m.cpuShare = share
        guard kind == .said else { return (m, nil) }
        let alone = Array(s.others[max(0, s.start - 7_200)..<min(s.count, s.end + 8_000)])
        m.alone = model.transcribe(alone).text
        return (m, floor.map { ($0, alone) })
    }

    /// A scene that is fed from one thread and turned down from another.
    private final class LiveScene: @unchecked Sendable {
        private let lock = NSLock()
        private var scene: TalkOverScene
        private var at = 0

        init(_ scene: TalkOverScene) { self.scene = scene }

        var position: Int { lock.withLock { at } }

        func setVolume(_ volume: Float) { lock.withLock { scene.setVolume(volume, at: at) } }

        /// The next samples of the microphone and of the reply. Once the scene is over, a quiet room.
        func next(_ n: Int) -> (mic: [Float], played: [Float]) {
            lock.withLock {
                defer { at += n }
                guard at + n <= scene.count else { return ((0..<n).map { _ in Float.random(in: -1e-4...1e-4) }, [Float](repeating: 0, count: n)) }
                return (scene.mic(at..<at + n), Array(scene.played[at..<at + n]))
            }
        }
    }

    private struct RealTime: Encodable {
        struct Said: Encodable { var at: Double; var text: String }
        var id, kind, said, reply: String
        var echo, level, start, end: Double
        var steps: [Said] = []
        var commands: [Said] = []
        /// What the app logged meanwhile.
        var log: [String] = []
    }

    @MainActor
    private final class Notes {
        var steps: [RealTime.Said] = []
        var commands: [RealTime.Said] = []
    }

    /// The same scenes at the pace of a microphone through the app's own voice loop: the closed microphone, the
    /// monitor, the hand-over and the recognizer that writes the command. Nothing is played or recorded.
    ///
    ///     CFFIXED_USER_HOME=<scratch home, with Parakeet's model or without> BENSON_TALKOVER_CLIPS=<folder>
    ///     BENSON_TALKOVER_LIVE=<file.jsonl> BENSON_TALKOVER_SCENES=<count> BENSON_TALKOVER_FROM=<first>
    func testInRealTime() async throws {
        guard let dir = env["BENSON_TALKOVER_CLIPS"], let out = env["BENSON_TALKOVER_LIVE"], env["CFFIXED_USER_HOME"]?.isEmpty == false else {
            throw XCTSkip("Set BENSON_TALKOVER_CLIPS, BENSON_TALKOVER_LIVE and CFFIXED_USER_HOME")
        }
        setvbuf(stdout, nil, _IOLBF, 0)
        let half = env["BENSON_TALKOVER_HALF"] ?? "tune", from = Int(env["BENSON_TALKOVER_FROM"] ?? "") ?? 0
        let count = Int(env["BENSON_TALKOVER_SCENES"] ?? "") ?? 8
        let replies = try Self.clips(dir, prefix: "reply-\(half)").filter { $0.samples.count < 6 * 16_000 }
        let said = try env["BENSON_EVAL_DIR"].map { try Self.recorded($0, source: "owner") } ?? Self.clips(dir, prefix: "said-\(half)")
        let state = AppState.shared, manager = WakeAndSTTManager.shared, monitor = TalkOverMonitor.shared
        state.enableChimes = false
        state.isWakeListeningEnabled = true
        state.hasGeminiDecisionKey = false
        state.hasJevKey = false
        state.transcriptionMode = .local
        state.parakeetModelChoice = .englishV2
        StatusPillController.shared.isDisplayEnabled = false
        ParakeetLocalSTT.setActiveChoice(.englishV2)
        ParakeetLocalSTT.shared.refreshInstallState()
        let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16_000, channels: 1, interleaved: false)!
        let started = await manager.startWithoutMicrophone(format: format)
        try XCTSkipUnless(started, "Earlybird did not start")
        if ParakeetLocalSTT.isModelDownloaded(.englishV2) {
            ParakeetLocalSTT.shared.warmLoadIfInstalled()
            _ = await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: [Int16](repeating: 0, count: 16_000))
        }
        let shared = await EarlybirdLocalSTT.shared.sharedModel()
        let model = try XCTUnwrap(shared)
        let openings = TalkOverPolicy.openingTokens(model, wakeWord: "benson")
        let sink = manager.makeTimedAudioSink(), file = try JSONLWriter(path: out)
        for i in from..<from + count {
            var r = SeededRandom("live:\(half)\(i)")
            let reply = r.pick(replies), before = i % 3 == 0 ? nil : r.pick(replies), over = i % 8 == 7 ? nil : r.pick(said)
            let s = TalkOverScene("live\(half)\(i)", kind: over == nil ? .own : .said, before: before?.samples, reply: reply.samples,
                                  over: over?.samples, said: over?.text ?? "")
            var m = RealTime(id: s.id, kind: s.kind.rawValue, said: s.said, reply: reply.text, echo: s.room.echoLevel, level: s.overLevel,
                             start: Double(s.start) / 16_000, end: Double(s.end) / 16_000)
            let live = LiveScene(s), notes = Notes()
            let now: @Sendable () -> Double = { (Double(live.position) / 160).rounded() / 100 }
            MediaRig.set(playing: false, headphones: false)
            manager.resetBetweenFiles()
            state.phase = .sleeping
            state.dismissReply()
            state.isSessionAwake = true
            state.appendLog(s.id)
            monitor.outputOpened()
            manager.setOutputSpeechMuted(true)
            monitor.listen { TalkOverPolicy.makeStream(model, wakeWord: "benson", openings: openings) } onEvent: { event in
                Task { @MainActor in
                    guard manager.isOutputSpeechMuted else { return }
                    notes.steps.append(.init(at: now(), text: "\(event)"))
                    switch event {
                    case .lower: live.setVolume(DarianTTSPlayer.softly)
                    case .raise: live.setVolume(1)
                    case .hush, .takeOver: live.setVolume(0)
                    case .quiet, .ignored, .kept: break
                    }
                    manager.handleTalkOver(event)
                }
            }
            var context = TalkOverPolicy.Context()
            context.reply = (before?.text ?? "") + " " + reply.text
            if let over {
                let earlier = TalkOverRoom.atLevel(s.room.person(over.samples, distance: 0.5, name: s.id + "earlier"),
                                                   TalkOverRoom.fromDB(s.room.personLevel + r.uniform(-3, 3)))
                context.usualLevel = TalkOverSession.level(of: earlier)
            }
            monitor.update(context)
            manager.onCommandReady = { text, _ in notes.commands.append(.init(at: now(), text: text)) }
            let replyEnds = s.replyAt + reply.samples.count, total = max(replyEnds, s.end) + 4 * 16_000
            await Task.detached(priority: .userInitiated) {
                let start = ContinuousClock.now, host = ProcessInfo.processInfo.systemUptime
                var at = 0
                while at < total {
                    let (mic, played) = live.next(480), seconds = host + Double(at) / 16_000
                    monitor.played(played, at: seconds)
                    let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 480)!
                    buffer.frameLength = 480
                    mic.withUnsafeBufferPointer { buffer.floatChannelData![0].update(from: $0.baseAddress!, count: 480) }
                    at += 480
                    try? await Task.sleep(until: start + .seconds(Double(at) / 16_000), clock: .continuous)
                    sink(buffer, seconds)
                    // Benson has said everything, and nobody spoke over it.
                    if at >= replyEnds + 4_000, at < replyEnds + 4_480 {
                        await MainActor.run { if manager.isOutputSpeechMuted { manager.setOutputSpeechMuted(false) } }
                    }
                }
            }.value
            manager.onCommandReady = nil
            m.steps = notes.steps
            m.commands = notes.commands
            m.log = state.recentLog.lastIndex { $0.contains(s.id) }.map { Array(state.recentLog[($0 + 1)...]) } ?? []
            file.write(m)
            print("live: \(s.id) \(m.kind) '\(m.said)' \(m.steps.map { "\($0.at) \($0.text)" }) -> \(m.commands.map(\.text))")
        }
        file.close()
    }

    private static func pcm(_ x: [Float]) -> [Int16] { x.map { Int16(max(-1, min(1, $0)) * 32_767) } }

    /// Recorded people from the speech tests, at 16 kHz: commands for `said`, conversation for `bystander`.
    private static func recorded(_ dir: String, source: String) throws -> [Clip] {
        let folder = URL(fileURLWithPath: dir, isDirectory: true)
        let manifest = try JSONDecoder().decode(EvalManifest.self, from: Data(contentsOf: folder.appendingPathComponent("manifest.json")))
        return manifest.clips.filter { $0.source == source && $0.lang == "en" && $0.core == true }.compactMap { clip in
            EvalAudio.loadSamples(folder.appendingPathComponent(clip.path)).flatMap { spoken($0, atLeast: 5) }
                .map { Clip(text: clip.ref, voice: clip.speaker ?? source, samples: $0) }
        }
    }

    /// Without the silence around the words, so that times are the person's. Recordings often begin with a click or a
    /// breath: there, speech is what stays loud for `atLeast` frames of 20 ms.
    private static func spoken(_ pcm: [Float], atLeast: Int = 1) -> [Float]? {
        let frames = stride(from: 0, to: pcm.count - 320, by: 320).map { TalkOverRoom.loudness(Array(pcm[$0..<$0 + 320])) }
        guard let loud = frames.sorted().dropLast(frames.count / 20).last, loud > 0,
              let a = frames.indices.dropLast(atLeast - 1).first(where: { i in frames[i..<i + atLeast].allSatisfy { $0 > loud * (atLeast > 1 ? 0.18 : 0.1) } }),
              let b = frames.lastIndex(where: { $0 > loud * 0.05 }) else { return nil }
        return Array(pcm[max(0, a * 320 - (atLeast > 1 ? 1_600 : 800))..<min(pcm.count, b * 320 + 1_120)])
    }

    private static func clips(_ dir: String, prefix: String) throws -> [Clip] {
        struct Row: Decodable { var file, text, voice: String }
        let folder = URL(fileURLWithPath: dir, isDirectory: true)
        return try String(contentsOf: folder.appendingPathComponent("list.jsonl"), encoding: .utf8).split(separator: "\n").compactMap { line in
            let row = try JSONDecoder().decode(Row.self, from: Data(line.utf8))
            guard row.file.hasPrefix(prefix) else { return nil }
            let data = try Data(contentsOf: folder.appendingPathComponent(row.file)).dropFirst(44)
            let pcm = stride(from: data.startIndex, to: data.endIndex - 1, by: 2).map { i -> Float in
                Float(Int16(bitPattern: UInt16(data[i]) | UInt16(data[i + 1]) << 8)) / 32_768
            }
            if prefix.hasPrefix("reply") {
                return Clip(text: row.text, voice: row.voice, samples: TalkOverRoom.atLevel(AppCapture.resample(pcm, from: 24_000, to: 16_000), 0.1))
            }
            return spoken(pcm).map { Clip(text: row.text, voice: row.voice, samples: $0) }
        }
    }

    private static func ms(since start: ContinuousClock.Instant) -> Double {
        let d = (ContinuousClock.now - start).components
        return Double(d.seconds) * 1000 + Double(d.attoseconds) / 1e15
    }
}
