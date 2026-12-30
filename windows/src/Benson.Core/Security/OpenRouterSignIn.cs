using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// Drives "Sign in with OpenRouter" for setup and Settings on Windows and Linux: opens the browser, waits for the approval and
/// saves the new key as a pasted one is saved.
/// </summary>
public sealed class OpenRouterSignIn(AppState state, ISecretStore secrets, Func<Uri, Task<bool>> openBrowser, Func<HttpClient>? makeClient = null)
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

    /// <summary>The provider that setup shows first. With no key yet that is OpenRouter: signing in takes one approval in the browser.</summary>
    public static LLMProviderChoice FirstShown(AppState state) => state.ProviderChoice switch
    {
        LLMProviderChoice.OpenAI or LLMProviderChoice.ChatGPT or LLMProviderChoice.OpenRouter or LLMProviderChoice.DeepSeek or LLMProviderChoice.Custom => state.ProviderChoice,
        _ => state.HasAnthropicKey || state.HasOpenAIKey || state.HasOpenRouterKey ? LLMProviderChoice.Anthropic : LLMProviderChoice.OpenRouter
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
            string key = await OpenRouterOAuth.SignInAsync(http, openBrowser, ct: running.Token);
            saved = await Task.Run(() => secrets.Save(key, SecretAccount.OpenRouter));
            if (saved)
            {
                state.RefreshSecretStatus();
                if (usesItAtOnce) state.ProviderChoice = LLMProviderChoice.OpenRouter;
            }
            else problem = $"Could not save the key in {KeyPlace}.";
        }
        catch (SignInException ex) { problem = ex.Message; }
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

    private const string DidNotFinish = "Sign-in did not finish. Try again, or paste a key.";

    public void Cancel()
    {
        CancellationTokenSource? running;
        lock (_lock) running = _running;
        running?.Cancel();
    }
}
