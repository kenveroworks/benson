using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// Drives "Sign in with OpenRouter" for setup and Settings on Windows and Linux: opens the browser, waits for the approval and
/// saves the new key as a pasted one is saved. Benson Pro is signed in to in the same way.
/// </summary>
public sealed class OpenRouterSignIn(AppState state, ISecretStore secrets, Func<Uri, Task<bool>> openBrowser, Func<HttpClient>? makeClient = null, bool isPro = false)
{
    public const string Title = "Sign in with OpenRouter";
    public const string Waiting = "Waiting for your browser\u2026";
    public const string Done = "Signed in. OpenRouter key saved.";

    private readonly object _lock = new();
    private CancellationTokenSource? _running;

    /// <summary>It waits for the browser, or for the key.</summary>
    public bool IsWaiting { get; private set; }
    /// <summary>Why the last one did not work.</summary>
    public string? Problem { get; private set; }
    /// <summary>It began or ended. Comes on the thread that started it, when that is the window's.</summary>
    public event Action? Changed;

    /// <summary>What stands under the button.</summary>
    public string Note => Problem ?? (IsWaiting
        ? "Approve Benson in your browser, then come back here."
        : $"Opens your browser. Benson keeps the new key in {KeyPlace}.");

    /// <summary>The provider that setup shows first. With no key yet that is Benson Pro, or OpenRouter where the plan is not offered: each takes one approval in the browser.</summary>
    public static LLMProviderChoice FirstShown(AppState state) => state.ProviderChoice switch
    {
        LLMProviderChoice.OpenAI or LLMProviderChoice.ChatGPT or LLMProviderChoice.OpenRouter or LLMProviderChoice.DeepSeek or LLMProviderChoice.Gemini or LLMProviderChoice.Custom or LLMProviderChoice.Pro => state.ProviderChoice,
        _ => state.HasAnthropicKey || state.HasOpenAIKey || state.HasOpenRouterKey ? LLMProviderChoice.Anthropic
            : BensonPro.IsOffered(state) ? LLMProviderChoice.Pro : LLMProviderChoice.OpenRouter
    };

    private static string KeyPlace => SecretPlace.Name;

    /// <param name="usesItAtOnce">OpenRouter is then the provider in use.</param>
    /// <returns>True when a key was saved.</returns>
    public async Task<bool> StartAsync(bool usesItAtOnce = true)
    {
        CancellationTokenSource running;
        lock (_lock)
        {
            if (_running is not null) return false;
            running = _running = new CancellationTokenSource();
            (IsWaiting, Problem) = (true, null);
        }
        Changed?.Invoke();
        string? problem = null;
        bool saved = false;
        try
        {
            using var http = (makeClient ?? OpenRouterOAuth.MakeExchangeClient)();
            string key = await OpenRouterOAuth.SignInAsync(http, openBrowser, ct: running.Token, service: isPro ? BensonPro.Service : null);
            if (isPro && !BensonPro.IsKey(key)) throw new SignInException(SignInProblem.InvalidResponse);
            saved = await Task.Run(() => secrets.Save(key, isPro ? SecretAccount.Pro : SecretAccount.OpenRouter));
            if (saved)
            {
                state.RefreshSecretStatus();
                if (usesItAtOnce) state.ProviderChoice = isPro ? LLMProviderChoice.Pro : LLMProviderChoice.OpenRouter;
            }
            else problem = $"Could not save the {(isPro ? "sign-in" : "key")} in {KeyPlace}.";
        }
        // The words of the others are about OpenRouter and its keys.
        catch (SignInException ex) { problem = isPro && ex.Problem is not (SignInProblem.Denied or SignInProblem.TimedOut) ? DidNotFinish : ex.Message; }
        // Stopped with Cancel, and that needs no words. Or the exchange took too long.
        catch (OperationCanceledException) { problem = running.IsCancellationRequested ? null : DidNotFinish; }
        catch { problem = DidNotFinish; }
        lock (_lock)
        {
            _running = null;
            (IsWaiting, Problem) = (false, problem);
        }
        Changed?.Invoke();
        return saved;
    }

    private string DidNotFinish => isPro ? "Sign-in did not finish. Try again." : "Sign-in did not finish. Try again, or paste a key.";

    public void Cancel()
    {
        CancellationTokenSource? running;
        lock (_lock) running = _running;
        running?.Cancel();
    }
}
