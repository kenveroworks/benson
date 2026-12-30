import Foundation

/// The `Means.send` branch for `Provider.local`: the model runs in-process on this Mac.
/// Skips the keychain, the spending guard and the privacy redactor — nothing leaves the Mac,
/// so there is no key, no cost, and redacting the prompt would only degrade the image
/// (docs/DESIGN-local-images.md §5.6).
enum LocalImageSend {
    @MainActor
    static func send(prompt: String, before: ImageRequest.Picture?, model: ImageModel) async throws -> ImageRequest.Picture {
        guard let id = model.localID, let local = LocalImageModel.withID(id) else {
            // A local row whose registry entry went away: treat it as not downloaded.
            throw ImageRequest.Problem.modelNotDownloaded
        }
        let clock = ContinuousClock.now
        let picture = try await LocalImageEngine.shared.generate(prompt: prompt, before: before, model: local)
        let state = AppState.shared
        state.recordUsage(inputTokens: 0, cachedReadTokens: 0, outputTokens: 0, estimatedUSD: 0, provider: "local")
        let seconds = Int((ContinuousClock.now - clock).components.seconds)
        state.appendLog("Image: \(picture.data.count / 1_024) KB from \(local.name) on this Mac in \(seconds) s")
        return picture
    }
}