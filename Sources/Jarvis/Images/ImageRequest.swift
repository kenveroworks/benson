import Foundation

/// An AI that makes images, and whose key it runs on.
struct ImageModel: Identifiable, Equatable, Sendable {
    enum Provider: String, Sendable { case openRouter = "OpenRouter", openAI = "OpenAI", local = "On this Mac" }

    let id: String
    let name: String
    let provider: Provider
    /// Whether it can be told how much work goes into an image.
    var hasQualities = true
    /// For `Provider.local`: the registry entry that runs on this Mac. Nil for cloud models.
    var localID: String? = nil
}

/// How much work goes into an image.
enum ImageQuality: String, CaseIterable, Sendable {
    case automatic = "", fast, best

    var name: String { self == .automatic ? "Automatic" : rawValue.capitalized }
    /// In OpenRouter's words.
    var resolution: String { self == .fast ? "1K" : self == .best ? "4K" : "2K" }
    /// In OpenAI's.
    var rendering: String { self == .fast ? "low" : self == .best ? "high" : "medium" }
}

enum ImageModels {
    static let all = [
        ImageModel(id: "google/gemini-nano-banana-3", name: "Nano Banana 3", provider: .openRouter),
        ImageModel(id: "google/gemini-3.1-flash-lite-image", name: "Nano Banana 2 Lite", provider: .openRouter, hasQualities: false),
        ImageModel(id: "gpt-image-2.6-flare", name: "GPT Image 2.6 Flare", provider: .openAI),
        ImageModel(id: "gpt-image-2.6-sunburst", name: "GPT Image 2.6 Sunburst", provider: .openAI),
        // Local goes last: unless the user picks it, the picker's fallback stays a cloud model.
        ImageModel(id: "local/flux2-klein-4b", name: LocalImageModel.klein4B.name, provider: .local, localID: LocalImageModel.klein4B.id)
    ]

    /// The ones that can run: a key is there for cloud models, the weights are on this Mac for local ones.
    static func there(hasOpenRouterKey: Bool, hasOpenAIKey: Bool, hasLocalImage: Bool = false) -> [ImageModel] {
        all.filter { model in
            switch model.provider {
            case .openRouter: return hasOpenRouterKey
            case .openAI: return hasOpenAIKey
            case .local: return hasLocalImage
            }
        }
    }

    /// The one the user picked, when it can run. Else the first of the provider in use, else of whichever key there is.
    static func inUse(picked: String?, prefersOpenAI: Bool, hasOpenRouterKey: Bool, hasOpenAIKey: Bool, hasLocalImage: Bool = false) -> ImageModel? {
        let there = there(hasOpenRouterKey: hasOpenRouterKey, hasOpenAIKey: hasOpenAIKey, hasLocalImage: hasLocalImage)
        return there.first { $0.id == picked } ?? there.first { ($0.provider == .openAI) == prefersOpenAI } ?? there.first
    }
}

/// Has an image made, or one that is there changed. Only the words and that image go out.
struct ImageRequest: Sendable {
    enum Kind: String, Sendable {
        case png, jpeg, webp

        /// By what the file begins with, whatever it is called.
        init?(_ data: Data) {
            let head = [UInt8](data.prefix(12))
            if head.starts(with: [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) { self = .png }
            else if head.starts(with: [0xFF, 0xD8, 0xFF]) { self = .jpeg }
            else if head.count == 12, head.starts(with: Array("RIFF".utf8)), head[8...] == Array("WEBP".utf8)[...] { self = .webp }
            else { return nil }
        }

        var fileEnding: String { self == .jpeg ? "jpg" : rawValue }
    }

    struct Picture: Sendable, Equatable {
        let data: Data
        let kind: Kind
        /// What its maker wants to get back, as it is, when the image is changed.
        var memory: Data?

        fileprivate var address: String { "data:image/\(kind.rawValue);base64,\(data.base64EncodedString())" }
    }

    struct Reply: Sendable, Equatable {
        let picture: Picture
        let usage: LLMTokenUsage
    }

    enum Problem: Error {
        case noKey, dailyLimit, noPicture, notKept, noWallpaper
        /// A local model was picked, but its weights are not on this Mac.
        case modelNotDownloaded
        /// This Mac does not have the memory the chosen quantization needs.
        case needsMemory(neededGB: Int, availableGB: Int)
        /// A generation ran out of memory.
        case outOfMemory
        /// The wall-clock guard stopped a generation.
        case tookTooLong
        /// A local model reached the HTTP path; local models run in-process.
        case localNotRemote
    }

    let model: ImageModel
    let key: String
    let prompt: String
    /// The image to change.
    var before: Picture?
    var quality = ImageQuality.automatic

    func send() async throws -> Reply {
        guard model.provider != .local else { throw Problem.localNotRemote }
        let (data, response) = try await Self.session.data(for: request())
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else {
            throw LLMClientError.httpError(status, LLMNetworking.scrubErrorBody(String(decoding: data.prefix(4_000), as: UTF8.self), secretKey: key))
        }
        guard let reply = Self.reply(from: data, model: model) else { throw Problem.noPicture }
        return reply
    }

    // MARK: - The request

    var url: URL {
        switch model.provider {
        case .openRouter: return URL(string: "https://openrouter.ai/api/v1/images")!
        case .openAI: return URL(string: "https://api.openai.com/v1/images/\(before == nil ? "generations" : "edits")")!
        case .local:
            // Never reached: send() guards first, and local models run in-process (LocalImageSend).
            // 0.0.0.0 fails fast if that ever changes.
            return URL(string: "http://0.0.0.0")!
        }
    }

    func body() -> [String: Any] {
        var body: [String: Any] = ["model": model.id, "prompt": prompt]
        switch model.provider {
        case .openRouter:
            // Only companies that keep nothing.
            body["provider"] = ["zdr": true, "data_collection": "deny"] as [String: Any]
            if model.hasQualities { body["resolution"] = quality.resolution }
            if let before {
                body["input_references"] = [["type": "image_url", "image_url": ["url": before.address]] as [String: Any]]
                if let memory = before.memory, let entry = try? JSONSerialization.jsonObject(with: memory) { body["image_edit_details"] = [entry] }
            }
        case .openAI:
            body["size"] = "auto"
            body["quality"] = quality.rendering
            body["output_format"] = "jpeg"
            if let before {
                body["images"] = [["image_url": before.address]]
                body["store"] = false
                if let memory = before.memory { body["encrypted_edit_state"] = String(decoding: memory, as: UTF8.self) }
            }
        case .local:
            break // Never reached; local models never build HTTP bodies.
        }
        return body
    }

    func request() throws -> URLRequest {
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        if model.provider == .openRouter {
            request.setValue(OpenRouterCatalog.appTitle, forHTTPHeaderField: "X-Title")
            request.setValue(OpenRouterCatalog.appReferer, forHTTPHeaderField: "HTTP-Referer")
        }
        request.httpBody = try JSONSerialization.data(withJSONObject: body(), options: [.withoutEscapingSlashes, .sortedKeys])
        return request
    }

    /// The best ones think for up to two minutes.
    private static let session = LLMNetworking.makeHardenedSession(requestTimeout: 240, resourceTimeout: 300)

    // MARK: - The answer

    static func reply(from data: Data, model: ImageModel) -> Reply? {
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let item = (root["data"] as? [[String: Any]])?.first,
              let text = item["b64_json"] as? String, let bytes = Data(base64Encoded: text, options: .ignoreUnknownCharacters), let kind = Kind(bytes) else { return nil }
        let usage = root["usage"] as? [String: Any] ?? [:]
        func count(_ key: String, in part: [String: Any]) -> Int { max(0, (part[key] as? NSNumber)?.intValue ?? 0) }
        switch model.provider {
        case .openRouter:
            let entry = (item["image_edit_details"] as? [[String: Any]])?.first
            return Reply(
                picture: Picture(data: bytes, kind: kind, memory: entry.flatMap { try? JSONSerialization.data(withJSONObject: $0) }),
                usage: LLMTokenUsage(
                    inputTokens: count("prompt_tokens", in: usage), outputTokens: count("completion_tokens", in: usage),
                    estimatedUSD: LLMTokenUsage.openRouterCost(in: usage, endpointURL: URL(string: "https://openrouter.ai")) ?? 0
                )
            )
        case .openAI:
            let told = count("input_tokens", in: usage), made = count("output_tokens", in: usage)
            let seen = min(told, count("image_tokens", in: usage["input_tokens_details"] as? [String: Any] ?? [:]))
            return Reply(
                picture: Picture(data: bytes, kind: kind, memory: (item["encrypted_edit_state"] as? String).flatMap { $0.isEmpty ? nil : Data($0.utf8) }),
                usage: LLMTokenUsage(
                    inputTokens: told, outputTokens: made,
                    estimatedUSD: (Double(told - seen) * 5 + Double(seen) * 8 + Double(made) * 30) / 1_000_000
                )
            )
        case .local:
            return nil // Never reached; local models do not parse HTTP replies.
        }
    }

    /// For the user, in plain words.
    static func explain(_ error: any Error) -> String {
        switch error {
        case Problem.noKey: return "Images need an OpenRouter or OpenAI key. Add one in Settings > Model & Keys."
        case Problem.dailyLimit: return "Today\u{2019}s spending limit is reached."
        case Problem.noPicture: return "No image came back. Try again, or say it in other words."
        case Problem.notKept: return "The image could not be saved on this Mac."
        case Problem.noWallpaper: return "macOS did not give me your wallpaper. Say what it should show instead."
        case Problem.modelNotDownloaded: return "FLUX.2 Klein isn't on this Mac yet. Download it (about 17 GB) in Settings > On this Mac, or pick a cloud model."
        case Problem.needsMemory(let neededGB, let availableGB): return "This model needs about \(neededGB) GB of memory; this Mac has \(availableGB) GB to give it. Try a lower quality setting, or a cloud model."
        case Problem.outOfMemory: return "It ran out of memory on this Mac. Try a smaller size, or close other memory-heavy apps."
        case Problem.tookTooLong: return "The image took too long on this Mac. Try a smaller size, or fewer steps."
        case LLMClientError.httpError(let status, let body):
            let said = body.lowercased()
            if said.contains("moderation") || said.contains("content_policy") || said.contains("content policy") || said.contains("safety") {
                return "The AI turned this one down. Say it in other words."
            }
            if said.contains("must be verified") { return "OpenAI makes images only for organizations it has verified. You can do that in your OpenAI account." }
            if status == 402 || said.contains("insufficient_quota") || said.contains("billing_hard_limit") { return "Your AI account has no credit left." }
            if said.contains("key_limit") { return "Your OpenRouter key has reached its limit." }
            if status == 404 { return "This image model isn\u{2019}t available for your key. Pick another one in Settings > Model & Keys." }
            return SideRequest.explain(error)
        case let url as URLError where url.code == .timedOut: return "The image took too long. Try again."
        default: return SideRequest.explain(error)
        }
    }
}
