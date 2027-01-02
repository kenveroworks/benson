using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Updates;

public enum OtherModelKind
{
    /// <summary>It was the default once.</summary>
    Haiku,
    /// <summary>Another one over OpenRouter.</summary>
    OnOpenRouter,
    /// <summary>Somewhere else, with a key of their own.</summary>
    OwnKey,
    ChatGPTPlan,
    /// <summary>DeepSeek at DeepSeek itself, with a key from there.</summary>
    DeepSeekItself,
    /// <summary>A model that runs on this computer.</summary>
    OwnComputer
}

/// <summary>
/// What somebody works with when it is not DeepSeek V4.1 Flash over OpenRouter, the model Benson does best with, and what they
/// read when that one is offered to them (<see cref="UpdateCardKind.OtherModel"/>).
/// </summary>
/// <param name="NeedsSignIn">They have no key for OpenRouter, so a yes leads to the browser first.</param>
public sealed record OtherModel(OtherModelKind Kind, bool NeedsSignIn = false)
{
    public string Title => Kind == OtherModelKind.DeepSeekItself ? "Switch to OpenRouter?" : "Switch to DeepSeek?";

    public string Message
    {
        get
        {
            string pays = NeedsSignIn ? "It needs an account at OpenRouter, where you pay per use" : "You pay OpenRouter per use";
            const string runs = "It runs only at American companies with zero data retention.";
            return Kind switch
            {
                OtherModelKind.Haiku => "DeepSeek V4.1 Flash is ultrafast through OpenRouter and gets more right than Haiku in our tests. It costs a bit more per task, and runs only at American companies with zero data retention.",
                OtherModelKind.OnOpenRouter => $"DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. {runs}",
                OtherModelKind.OwnKey => $"DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. {pays}. {runs}",
                OtherModelKind.ChatGPTPlan => $"DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. {pays}, on top of your ChatGPT plan. {runs}",
                OtherModelKind.DeepSeekItself => $"DeepSeek V4.1 Flash is ultrafast there and costs more. {pays}. It runs only at American companies with zero data retention, never at DeepSeek itself.",
                _ => $"DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. But your requests and screenshots then leave this computer. {pays}. {runs}"
            };
        }
    }

    public string Yes => NeedsSignIn ? "Sign in" : "Switch";

    public string No => Kind switch
    {
        OtherModelKind.Haiku => "Keep Haiku",
        OtherModelKind.ChatGPTPlan => "Keep my plan",
        OtherModelKind.DeepSeekItself => "Keep my key",
        _ => "Keep my model"
    };

    /// <summary>Null when they work with DeepSeek over OpenRouter already, and when nothing works yet: there is nothing to change then.</summary>
    public static OtherModel? InUse(AppState state)
    {
        bool needsSignIn = !state.HasOpenRouterKey;
        switch (state.ProviderChoice)
        {
            case LLMProviderChoice.OpenRouter:
                return needsSignIn || OpenRouterCatalog.IsRecommended(state.OpenRouterModelId) ? null
                    : new(OpenRouterCatalog.IsHaiku(state.OpenRouterModelId) ? OtherModelKind.Haiku : OtherModelKind.OnOpenRouter);
            case LLMProviderChoice.Pro:
                return null;
            case LLMProviderChoice.ChatGPT:
                return state.HasChatGPTSignIn ? new(OtherModelKind.ChatGPTPlan, needsSignIn) : null;
            case LLMProviderChoice.DeepSeek:
                return state.HasDeepSeekKey ? new(OtherModelKind.DeepSeekItself, needsSignIn) : null;
            case LLMProviderChoice.Gemini:
                return state.HasGeminiKey ? new(OtherModelKind.OwnKey, needsSignIn) : null;
            default:
                // One of these stands in for another that has no key.
                bool hasKey = state.HasAnthropicKey || state.HasOpenAIKey;
                if (!hasKey && !state.HasCustomKey && !state.HasKeylessLocalCustomEndpoint) return null;
                bool isOwn = state.HasKeylessLocalCustomEndpoint && (state.ProviderChoice == LLMProviderChoice.Custom || !hasKey);
                return new(isOwn ? OtherModelKind.OwnComputer : OtherModelKind.OwnKey, needsSignIn);
        }
    }
}

/// <summary>What Benson says after somebody said yes to DeepSeek.</summary>
public enum ModelSwitchSaid
{
    Done,
    NoSignIn,
    NoCredit,
    KeyRefused,
    NoAnswer
}

/// <summary>
/// Takes somebody to DeepSeek V4.1 Flash over OpenRouter once they said yes to it. What they work with stays in use until the
/// new one has answered: a key may be old, and a new account at OpenRouter has no credit yet.
/// </summary>
/// <param name="say">Tells the user what became of it.</param>
/// <param name="ask">Asks DeepSeek for a word with this key. Nothing of the user's goes along. Tests have their own.</param>
public sealed class ModelSwitch(
    AppState state, ISecretStore secrets, Func<Uri, Task<bool>> openBrowser, Action<ModelSwitchSaid> say,
    Func<string, Task>? ask = null, Func<HttpClient>? makeClient = null)
{
    public static readonly Uri CreditPage = new("https://openrouter.ai/settings/credits");
    private bool _isRunning;

    public static string Text(ModelSwitchSaid said) => said switch
    {
        ModelSwitchSaid.Done => "Benson now works with DeepSeek V4.1 Flash.",
        ModelSwitchSaid.NoSignIn => "The sign-in did not finish, so you keep your model. You can switch in Settings.",
        ModelSwitchSaid.NoCredit => "Your OpenRouter account has no credit yet, so you keep your model. Add some there, then switch in Settings.",
        ModelSwitchSaid.KeyRefused => "OpenRouter did not take your key, so you keep your model. You can sign in again in Settings.",
        _ => "DeepSeek did not answer, so you keep your model. You can switch in Settings."
    };

    public async Task RunAsync()
    {
        if (_isRunning || OtherModel.InUse(state) is not { } was) return;
        _isRunning = true;
        try
        {
            // Their account and its credit are in use already.
            if (was.Kind is OtherModelKind.Haiku or OtherModelKind.OnOpenRouter)
            {
                Use();
                return;
            }
            string? key = await Task.Run(() => secrets.Load(SecretAccount.OpenRouter));
            if (string.IsNullOrWhiteSpace(key))
            {
                await new OpenRouterSignIn(state, secrets, openBrowser, makeClient).StartAsync(usesItAtOnce: false);
                key = await Task.Run(() => secrets.Load(SecretAccount.OpenRouter));
            }
            if (string.IsNullOrWhiteSpace(key))
            {
                say(ModelSwitchSaid.NoSignIn);
                return;
            }
            try { await (ask ?? AskAsync)(key); }
            catch (Exception error)
            {
                say(LlmErrorClassifier.KindOf(error) switch
                {
                    LlmErrorKind.Billing => ModelSwitchSaid.NoCredit,
                    LlmErrorKind.InvalidKey or LlmErrorKind.Permission => ModelSwitchSaid.KeyRefused,
                    _ => ModelSwitchSaid.NoAnswer
                });
                return;
            }
            // They may have picked something else in the meantime.
            if (OtherModel.InUse(state)?.Kind != was.Kind) return;
            Use();
            say(ModelSwitchSaid.Done);
        }
        finally { _isRunning = false; }
    }

    private void Use()
    {
        state.OpenRouterModelId = OpenRouterCatalog.DefaultModel;
        state.ProviderChoice = LLMProviderChoice.OpenRouter;
    }

    private static Task AskAsync(string key) => SideRequest.PatientlyAsync(
        new SideRequest(new(SideRequest.Api.Chat, OpenRouterCatalog.DefaultModel, key, OpenRouterCatalog.BaseUrl), "Answer with one word.", "Are you there?", []) { MaxTokens = 64 }.SendAsync,
        TimeSpan.FromSeconds(15));
}
