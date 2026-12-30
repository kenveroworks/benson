import Foundation

/// When one maker cannot finish an image, the other can — announced, toggle-gated, and never
/// around a refusal or a stop (spec §5.10). Pure: the desk feeds it the error and the machine's
/// truth, tests feed it everything.
enum ImageFailover {
    /// The model to retry with, or nil when the error says no to failing over.
    ///
    /// A **local** failure fails over to cloud when the user set cloud up (the toggle, default
    /// on): out of memory (the too-large case), the wall-clock guard, weights that went missing
    /// mid-session (an unmounted volume), damaged weights — anything that stopped *this Mac*.
    /// A stop is never retried around.
    ///
    /// A **cloud** failure fails over to local when the weights are here — the free, private
    /// rescue for a spending limit, no credit, a missing model, the network. It needs no toggle:
    /// nothing leaves the Mac, nothing is spent. A moderation refusal is respected, not routed
    /// around, and the same disk that would not save a picture stops both.
    static func target(
        for error: any Error,
        from failed: ImageModel,
        toggleOn: Bool,
        hasOpenRouterKey: Bool,
        hasOpenAIKey: Bool,
        prefersOpenAI: Bool,
        localReady: Bool
    ) -> ImageModel? {
        if error is CancellationError { return nil }
        switch failed.provider {
        case .local:
            guard toggleOn else { return nil }
            return ImageModels.inUse(
                picked: nil, prefersOpenAI: prefersOpenAI,
                hasOpenRouterKey: hasOpenRouterKey, hasOpenAIKey: hasOpenAIKey, hasLocalImage: false)
        case .openRouter, .openAI:
            guard localReady, isCloudInfrastructureFailure(error) else { return nil }
            return ImageModels.all.first { $0.provider == .local && $0.localID != nil }
        }
    }

    /// Whether a cloud failure is the provider's plumbing rather than the user's words or the
    /// provider's judgment: a limit, no credit, a missing model, a rejected key, the network.
    private static func isCloudInfrastructureFailure(_ error: any Error) -> Bool {
        switch error {
        case ImageRequest.Problem.dailyLimit, ImageRequest.Problem.noPicture:
            return true
        case ImageRequest.Problem.notKept, ImageRequest.Problem.noWallpaper:
            return false // the same disk, and the wallpaper was never sent anywhere
        case is URLError:
            return true // offline, timed out
        case LLMClientError.httpError(_, let body):
            let said = body.lowercased()
            if said.contains("moderation") || said.contains("content_policy") || said.contains("content policy") || said.contains("safety") { return false }
            return true // 401/402/404/429/5xx — the key, the credit, the model, the provider
        default:
            return false
        }
    }

    /// The card's words while the retry runs — what stopped the first maker, and who is next.
    /// The local-to-cloud hop says so plainly every time: the words and the reference image go to
    /// the cloud provider (redacted first when Privacy Shield is on, as always).
    static func note(for error: any Error, to target: ImageModel) -> String {
        let reason: String
        switch error {
        case ImageRequest.Problem.outOfMemory: reason = "This Mac ran out of memory"
        case ImageRequest.Problem.needsMemory: reason = "This Mac does not have the memory for it"
        case ImageRequest.Problem.tookTooLong: reason = "It took too long on this Mac"
        case ImageRequest.Problem.modelNotDownloaded: reason = "The model is not on this Mac"
        case ImageRequest.Problem.dailyLimit: reason = "Today\u{2019}s spending limit is reached"
        case ImageRequest.Problem.noPicture: reason = "No image came back"
        default:
            reason = target.provider == .local ? "The cloud could not make it" : "This Mac could not finish it"
        }
        return target.provider == .local
            ? "\(reason) — finishing it on this Mac instead."
            : "\(reason) — making it with \(target.name) instead."
    }
}
