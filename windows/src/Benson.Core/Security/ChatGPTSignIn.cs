using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// Drives "Continue with ChatGPT" for setup and Settings on Windows and Linux: the browser sign-in, signing out, and the list of
/// models the account has. The tokens themselves stay in <see cref="ChatGPTSession"/>.
/// </summary>
/// <param name="openBrowser">Shows a page in the default browser, and returns false when it could not.</param>
/// <param name="models">For the list of models, instead of the internet.</param>
public sealed class ChatGPTSignIn(AppState state, Func<Uri, Task<bool>> openBrowser, HttpClient? models = null)
{
    public const string Title = "Continue with ChatGPT";
    public const string AnotherAccount = "Use Another Account";
    public const string ManageUsage = "Manage Usage";
    public const string ManageUsageHelp = "Opens your ChatGPT settings, where you see what Benson has used and can limit it.";
    public const string SignOutLabel = "Sign Out";
    public const string SignedInTitle = "Using ChatGPT plan";
    public const string SignedOutTitle = "ChatGPT account";
    /// <summary>The choice between a key and the plan, and its two names.</summary>
    public const string AccessTitle = "Use OpenAI with", ByKey = "API key", ByPlan = "ChatGPT plan";
    public const string PlanDetail = "Beta. Counts toward ChatGPT Plus or Pro. No API key. Quite slow, because answers stream slowly on a plan. For speed, pick OpenRouter.";
    public const string RefreshModels = "Refresh ChatGPT models";
    public const string FastModeTitle = "Fast mode";
    public const string WelcomeTitle = "You\u2019re using your ChatGPT plan";
    public const string WelcomeText =
        "What Benson asks the model now counts toward your ChatGPT plan, not an API key. You can see and limit it in your ChatGPT settings.";
    public const string WelcomeDone = "Got It";
    /// <summary>In setup, below the button and once it has worked.</summary>
    public const string SetupHint = "Beta. Uses ChatGPT Plus or Pro, no API key. Quite slow, answers stream slowly. OpenRouter is faster.";
    /// <summary>While the page of one account is open. What ChatGPT refuses there never comes back to Benson.</summary>
    public const string OneAccountHint = "Approve Benson in your browser. Account or workspace refused there? Choose Use Another Account.";
    public const string SetupDone = "Benson now uses your ChatGPT plan. You can see and limit that in your ChatGPT settings.";

    private readonly object _lock = new();
    private CancellationTokenSource? _running;
    private bool _isBusy;
    /// <summary>Done once the sign-in that waits for the browser has ended.</summary>
    private Task? _signingIn;

    /// <summary>It waits for the browser, or for the tokens.</summary>
    public bool IsWaiting { get; private set; }
    public bool IsSigningOut { get; private set; }
    /// <summary>ChatGPT turned down the first code, so its page is open once more.</summary>
    public bool AsksAgain { get; private set; }
    /// <summary>The page in the browser is for the account and workspace Benson is registered with, and ChatGPT refuses every other one there.</summary>
    public bool IsForOneAccount { get; private set; }
    /// <summary>Why the last one did not work.</summary>
    public string? Problem { get; private set; }
    public bool IsLoadingModels { get; private set; }
    public bool ModelsFailed { get; private set; }
    /// <summary>The first sign-in ever: say once what is used from now on.</summary>
    public bool ShowsWelcome { get; private set; }
    /// <summary>Who Benson is registered with, also after signing out.</summary>
    public string? Email { get; private set; }
    public bool KnowsAccount { get; private set; }
    /// <summary>A sign-in with any account is something else than the one that is offered or waits now.</summary>
    public bool OffersAnotherAccount => IsWaiting ? IsForOneAccount : KnowsAccount;

    /// <summary>Something of this changed. Comes on any thread.</summary>
    public event Action? Changed;

    public static string AccessDetail(LLMProviderChoice provider) =>
        provider == LLMProviderChoice.ChatGPT ? PlanDetail : $"You pay OpenAI for what {AssistantName.Current} uses.";

    /// <summary>What stands under the row of the account.</summary>
    public string Note => Problem ?? (state.HasChatGPTSignIn
        ? Email is { } email ? $"Signed in as {email}." : "Signed in."
        : !IsWaiting ? "Signs in with your browser."
        : AsksAgain ? "ChatGPT asks once more. Approve Benson again in your browser."
        : IsForOneAccount ? OneAccountHint
        : $"Approve Benson in your browser. The sign-in goes to {SecretPlace.Name}.");

    /// <summary>What stands under the button in setup.</summary>
    public string SetupNote => Problem ?? (!IsWaiting ? SetupHint
        : AsksAgain || IsForOneAccount ? Note : "Approve Benson in your browser, then come back here.");

    public string Connected => Email is { } email ? $"Signed in to ChatGPT as {email}" : "Signed in to ChatGPT";

    /// <summary>In setup, OpenAI runs on the plan that was signed in to, unless there is a key and that was chosen.</summary>
    public static bool IsUsed(AppState state) => state.HasChatGPTSignIn && (state.ProviderChoice == LLMProviderChoice.ChatGPT || !state.HasOpenAIKey);

    public string ModelNote => ModelsFailed
        ? "Couldn\u2019t refresh the models on your plan. Showing the last saved list."
        : "The models your plan lets Benson use. Larger ones use it up faster.";

    public string AnotherAccountHelp => Email is { } email
        ? $"Benson knows {email}. This lets you pick another ChatGPT account or workspace." : "Lets you pick any ChatGPT account.";

    public static string FastModeDetail(ChatGPTPlanModel model) => $"{model.Name} answers sooner and uses your plan faster.";

    /// <summary>The models to choose from. Before the first list has arrived, the model in use stands alone.</summary>
    public static IReadOnlyList<ChatGPTPlanModel> Choices(AppState state) => state.ChatGPTModel is not null
        ? state.ChatGPTModels
        : [new ChatGPTPlanModel(state.ChatGPTModelId, OpenRouterCatalog.DisplayName(state.ChatGPTModelId)), .. state.ChatGPTModels];

    /// <summary>Reads who is signed in from the secret store.</summary>
    public async Task RefreshAccountAsync()
    {
        var registration = await Task.Run(state.ChatGPT.Registration).ConfigureAwait(false);
        (Email, KnowsAccount) = (registration?.Email, registration is not null);
        Changed?.Invoke();
    }

    /// <summary>What a page does when it is shown.</summary>
    public async Task RefreshAsync()
    {
        await RefreshAccountAsync().ConfigureAwait(false);
        await LoadModelsAsync().ConfigureAwait(false);
    }

    // ---------------- signing in and out ----------------

    /// <param name="asNewAccount">Let the user pick any account, instead of the one Benson knows. Takes the place of a sign-in that waits.</param>
    /// <returns>True when the user is signed in now. The list of models follows by itself.</returns>
    public async Task<bool> StartAsync(bool asNewAccount = false)
    {
        Task? before;
        lock (_lock) before = asNewAccount ? _signingIn : null;
        if (before is not null)
        {
            Cancel();
            await before.ConfigureAwait(false);
            if (state.HasChatGPTSignIn) return false;
        }
        CancellationTokenSource running;
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_isBusy) return false;
            _isBusy = true;
            running = _running = new CancellationTokenSource();
            _signingIn = ended.Task;
            (IsWaiting, AsksAgain, IsForOneAccount, Problem) = (true, false, false, null);
        }
        Changed?.Invoke();
        string? problem = null;
        bool isSignedIn = false;
        try
        {
            string hostId = state.ChatGPTHostId();
            if (!asNewAccount && await Task.Run(state.ChatGPT.Registration).ConfigureAwait(false) is not null)
            {
                IsForOneAccount = true;
                Changed?.Invoke();
            }
            await Task.Run(() => state.ChatGPT.SignInAsync(hostId, openBrowser, asNewAccount, AskAgain, running.Token)).ConfigureAwait(false);
            isSignedIn = true;
        }
        // Stopped with Cancel, and that needs no words.
        catch (OperationCanceledException) when (running.IsCancellationRequested) { }
        catch (Exception ex) { problem = Explained(ex); }
        await FinishAsync(problem).ConfigureAwait(false);
        ended.SetResult();
        if (isSignedIn) _ = LoadModelsAsync();
        return isSignedIn;
    }

    private void AskAgain(ChatGPTTokenException refusal)
    {
        state.AppendLog($"ChatGPT turned down the first code ({refusal.Summary}), so its page is open once more");
        // The new page is for the registration that came with the first code.
        (AsksAgain, IsForOneAccount) = (true, true);
        Changed?.Invoke();
    }

    public void Cancel()
    {
        CancellationTokenSource? running;
        lock (_lock) running = _running;
        running?.Cancel();
    }

    public async Task SignOutAsync()
    {
        lock (_lock)
        {
            if (_isBusy) return;
            _isBusy = true;
            (IsSigningOut, Problem) = (true, null);
        }
        Changed?.Invoke();
        string? problem = null;
        try
        {
            bool isConfirmed = await Task.Run(state.ChatGPT.SignOutAsync).ConfigureAwait(false);
            state.TakeChatGPTModels([]);
            if (!isConfirmed) problem = "Signed out on this computer. ChatGPT did not confirm it, so also disconnect Benson in your ChatGPT settings.";
        }
        catch (Exception ex) { problem = Explained(ex); }
        await FinishAsync(problem).ConfigureAwait(false);
    }

    private string Explained(Exception error)
    {
        if (error is ChatGPTSignInException { Problem: ChatGPTSignInProblem.ExchangeFailed, Refusal: { } refusal })
            state.AppendLog($"ChatGPT did not finish the sign-in: {refusal.Summary}");
        return error is ChatGPTSignInException or ChatGPTVaultException ? error.Message : "Benson could not reach ChatGPT. Check your connection and try again.";
    }

    private async Task FinishAsync(string? problem)
    {
        await RefreshAccountAsync().ConfigureAwait(false);
        lock (_lock)
        {
            (_isBusy, _running, _signingIn) = (false, null, null);
            (IsWaiting, IsSigningOut, Problem) = (false, false, problem);
        }
        if (problem is null && state.TakeChatGPTWelcome()) ShowsWelcome = true;
        Changed?.Invoke();
    }

    /// <summary>The user has read what is used from now on.</summary>
    public void EndWelcome()
    {
        ShowsWelcome = false;
        Changed?.Invoke();
    }

    // ---------------- models ----------------

    public async Task LoadModelsAsync()
    {
        lock (_lock)
        {
            if (IsLoadingModels || !state.HasChatGPTSignIn) return;
            IsLoadingModels = true;
        }
        Changed?.Invoke();
        try
        {
            var found = await Task.Run(() => ChatGPTPlanCatalog.FetchAsync(state.ChatGPT, models)).ConfigureAwait(false);
            // Signed out in the meantime: the list belongs to nobody.
            if (state.HasChatGPTSignIn) state.TakeChatGPTModels(found);
            ModelsFailed = false;
        }
        catch { ModelsFailed = true; }
        IsLoadingModels = false;
        Changed?.Invoke();
    }
}
