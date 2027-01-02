import Foundation

/// Voxtral, the voice by Mistral, through OpenRouter: natural, in many languages, and nothing to download. Only the text of a
/// reply goes out, and only to a place that keeps nothing. Without the key, the internet or credit the system voice speaks.
@MainActor
final class VoxtralVoice {
    static let shared = VoxtralVoice()

    nonisolated static let model = "mistralai/voxtral-mini-tts-3-1"
    nonisolated static let usdPerCharacter = 0.000013
    private nonisolated static let address = URL(string: OpenRouterCatalog.baseURL + "/audio/speech")!
    /// After 4 s without a sound the system voice says it.
    private nonisolated let session = LLMNetworking.makeHardenedSession(requestTimeout: 4, resourceTimeout: 40)
    /// The next sentence is made while this one is heard, so that there is no gap between them.
    private var next: (sentence: String, voice: DarianVoiceChoice, sound: AsyncStream<ReplyAudioEvent>)?

    private var warmAt = -Double.infinity

    /// The connection is there before the first sentence is.
    func warmUp(_ voice: DarianVoiceChoice) {
        let now = ProcessInfo.processInfo.systemUptime
        guard voice.isVoxtral, now - warmAt > 25, KeychainStore.exists(.openRouter) else { return }
        warmAt = now
        var request = URLRequest(url: Self.address, timeoutInterval: 3)
        request.httpMethod = "HEAD"
        session.dataTask(with: request).resume()
    }

    func getReady(_ sentence: String, voice: DarianVoiceChoice) {
        guard next?.sentence != sentence || next?.voice != voice else { return }
        next = (sentence, voice, make(sentence, voice: voice))
    }

    /// What was made ready is not wanted any more.
    func forget() { next = nil }

    /// One sentence as samples, as they come in. Ends with `.finished(false)` when there are none.
    func render(_ sentence: String, voice: DarianVoiceChoice) -> AsyncStream<ReplyAudioEvent> {
        defer { next = nil }
        if let next, next.sentence == sentence, next.voice == voice { return next.sound }
        return make(sentence, voice: voice)
    }

    nonisolated static func request(_ sentence: String, voice: String, key: String) -> URLRequest {
        var request = URLRequest(url: address)
        request.httpMethod = "POST"
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(OpenRouterCatalog.appReferer, forHTTPHeaderField: "HTTP-Referer")
        request.setValue(OpenRouterCatalog.appTitle, forHTTPHeaderField: "X-Title")
        let body: [String: Any] = [
            "model": model, "input": sentence, "voice": voice, "response_format": "pcm",
            "provider": ["zdr": true, "data_collection": "deny"] as [String: Any]
        ]
        request.httpBody = try? JSONSerialization.data(withJSONObject: body, options: [.sortedKeys, .withoutEscapingSlashes])
        return request
    }

    private func make(_ sentence: String, voice: DarianVoiceChoice) -> AsyncStream<ReplyAudioEvent> {
        let (stream, out) = AsyncStream<ReplyAudioEvent>.makeStream(bufferingPolicy: .unbounded)
        let state = AppState.shared
        guard let name = voice.voxtralName, let key = KeychainStore.load(.openRouter),
              !SpendingGuard.isOverDailyLimit(todaySpendUSD: state.todaySpendUSD, dailyLimitUSD: state.spendLimitTodayUSD) else {
            out.yield(.finished(false))
            out.finish()
            return stream
        }
        let request = Self.request(sentence, voice: name, key: key), session = session
        let work = Task.detached(priority: .userInitiated) {
            let began = ContinuousClock.now
            var quiet = LeadingQuiet(), piece = Data(), hasSound = false
            do {
                let (bytes, response) = try await session.bytes(for: request)
                let status = (response as? HTTPURLResponse)?.statusCode ?? 0
                guard status == 200 else {
                    await state.appendLog("Voxtral: not spoken, HTTP \(status)")
                    throw URLError(.badServerResponse)
                }
                for try await byte in bytes {
                    piece.append(byte)
                    guard piece.count == 4_800 else { continue }
                    let sound = quiet.without(piece)
                    piece.removeAll(keepingCapacity: true)
                    guard !sound.isEmpty else { continue }
                    if !hasSound {
                        hasSound = true
                        let waited = (ContinuousClock.now - began) / .milliseconds(1)
                        await state.appendLog("Voxtral: first sound after \(Int(waited)) ms, \(sentence.count) characters")
                        await state.recordUsage(inputTokens: 0, cachedReadTokens: 0, outputTokens: 0,
                                                estimatedUSD: Double(sentence.count) * Self.usdPerCharacter, provider: "OpenRouter")
                    }
                    out.yield(.chunk(sound))
                }
                let sound = quiet.without(piece)
                if !sound.isEmpty { out.yield(.chunk(sound)) }
                out.yield(.finished(hasSound || !sound.isEmpty))
            } catch {
                // What was heard of the sentence so far is not said a second time.
                out.yield(.finished(hasSound))
            }
            out.finish()
        }
        out.onTermination = { _ in work.cancel() }
        return stream
    }
}

/// The quarter of a second of silence that every sentence begins with.
struct LeadingQuiet {
    private var isOver = false
    /// Louder than this, of 32,767, is speech. What comes 40 ms before it stays.
    private static let audible: Int16 = 160, kept = 2 * 24 * 40

    /// 16-bit samples, in whole ones.
    mutating func without(_ piece: Data) -> Data {
        guard !isOver else { return piece }
        let first = piece.withUnsafeBytes { raw in raw.bindMemory(to: Int16.self).firstIndex { $0 > Self.audible || $0 < -Self.audible } }
        guard let first else { return Data() }
        isOver = true
        return Data(piece.dropFirst(max(0, first * 2 - Self.kept)))
    }
}

extension DarianVoiceChoice {
    /// How Voxtral calls the voice. Nil for the voices that speak on the Mac.
    var voxtralName: String? {
        switch self {
        case .oliver: "gb_oliver_neutral"
        case .jane: "gb_jane_neutral"
        case .paul: "en_paul_neutral"
        default: nil
        }
    }

    var isVoxtral: Bool { voxtralName != nil }

    /// The one that Live speaks with: the chosen one, or the one that is most like it.
    var nearestVoxtral: DarianVoiceChoice {
        switch self {
        case .oliver, .jane, .paul: self
        case .heart, .isabella: .jane
        case .puck: .paul
        default: .oliver
        }
    }
}
