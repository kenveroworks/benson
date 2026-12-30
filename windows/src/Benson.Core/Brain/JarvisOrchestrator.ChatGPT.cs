using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.Brain;

public sealed partial class JarvisOrchestrator
{
    /// <summary>The user's ChatGPT plan. It has no key: the client gets a token of its own for each request.</summary>
    private ProviderRoute? ChatGPTRoute()
    {
        if (!_state.HasChatGPTSignIn) return null;
        string model = ChatGPTPlanCatalog.Selection(_state.ChatGPTModelId, _state.ChatGPTModels);
        var client = new ChatGPTPlanClient(_state.ChatGPT, _state.ChatGPTPlanOptions);
        return new ProviderRoute(
            Client: new ResilientLlmClient(client, ChatGPTPlanClient.Label, fallback: null, onNotice: _state.AppendLog),
            PrimaryClient: client,
            ApiKey: string.Empty,
            ModelId: model,
            VisionModelId: model,
            Label: ChatGPTPlanClient.Label,
            CustomBaseUrl: null,
            IsLocal: false,
            CoordSpace: ModelCoordinateSpace.Pixels,
            Choice: LLMProviderChoice.ChatGPT,
            IsDirectAnthropic: false);
    }
}
