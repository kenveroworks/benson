import Foundation

/// What this Mac can do for images, and the way to set it up — the guidance Benson gives when the
/// user asks for an image and nothing can make one yet, and the voice path's answers (spec §5.9).
/// Pure: the orchestrator feeds it the machine's state, tests feed it everything.
enum ImageSetup {
    struct State {
        /// This Mac's memory clears the local model's floor (16 GB — the RAM gate, §5.4).
        let canRunLocal: Bool
        /// The weights are on this Mac — Benson's folder, or the user's Hugging Face cache (§5.3).
        let downloaded: Bool
        /// The download would fit: 20 GB left over after it (the disk gate, §5.4).
        let roomForDownload: Bool
        let hasOpenRouterKey: Bool
        let hasOpenAIKey: Bool
    }

    /// What to tell the LLM when no image model can make one — or, for `image {kind: setup}`, what
    /// this Mac can do at all. Nil on a Mac that cannot run the local model at all: there the
    /// current message stands — an OpenRouter or OpenAI key is the only way (decision 2026-12-30).
    static func guidance(_ state: State) -> String? {
        guard state.canRunLocal else { return nil }
        let model = LocalImageModel.klein4B
        let cloud = cloudSentence(hasOpenRouterKey: state.hasOpenRouterKey, hasOpenAIKey: state.hasOpenAIKey)
        if !state.downloaded {
            if state.roomForDownload {
                return "No image model is set up yet. This Mac can run \(model.name) here — a one-time download of \(model.approximateDownload), free and private, nothing leaves the Mac — but it is not on this Mac yet. \(cloud) Tell the user their options briefly. When they say to download it, take image with kind download. When they name the one to use, take image with kind model. When they want Settings, take image with kind settings."
            }
            let needed = LocalModelDisk.formatted(Int64(LocalImageDisk.requiredDownloadBytes(for: model)))
            return "No image model is set up yet. This Mac could run \(model.name) locally, but the download needs about \(needed) free and there is not that room right now — the user can free up disk space, or \(cloud) Tell the user. When they want Settings, take image with kind settings."
        }
        // On this Mac and ready: the on-demand "what can I do?" answer — the guard above never
        // reaches here, because something could already make one.
        return "\(model.name) is on this Mac and can make images here. \(cloud)"
    }

    private static func cloudSentence(hasOpenRouterKey: Bool, hasOpenAIKey: Bool) -> String {
        switch (hasOpenRouterKey, hasOpenAIKey) {
        case (true, _): return "Cloud models are set up too — when this Mac cannot make one, a cloud model can."
        case (_, true): return "A cloud model is set up too — when this Mac cannot make one, that one can."
        case (false, false): return "The user can also add an OpenRouter or OpenAI key in Settings > Model & Keys for cloud models, and set up both."
        }
    }

    /// Maps what the user named to a model id, for `image {kind: model}`: local (or the model's
    /// own name), a cloud provider, or automatic. Voice names providers, not models, so a provider
    /// maps to the first of its models in the registry — the picker's order. "" is Automatic.
    static func modelID(named text: String) -> String? {
        let said = text.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        func first(of provider: ImageModel.Provider) -> String? { ImageModels.all.first { $0.provider == provider }?.id }
        if said.isEmpty || ["automatic", "auto", "default"].contains(said) { return "" }
        if ["local", "flux", "klein", "on this mac"].contains(where: { said.contains($0) }) { return first(of: .local) }
        if said.contains("openrouter") { return first(of: .openRouter) }
        if ["openai", "gpt", "chatgpt"].contains(where: { said.contains($0) }) { return first(of: .openAI) }
        return nil
    }
}
