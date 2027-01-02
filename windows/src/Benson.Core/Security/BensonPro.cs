using System.Net.Http.Headers;
using System.Text.Json;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// Benson Pro: the same Benson with the AI included, so nobody needs a key of their own. The user signs in once in the browser,
/// and from then on Benson asks our own server. That one speaks like OpenRouter, chooses the model, and passes on what it gets
/// only to American companies that keep nothing. It keeps nothing of it either, only how many commands were used. The same as on
/// the Mac (BensonPro.swift).
/// </summary>
public static class BensonPro
{
    public const string Name = "Benson Pro";
    public const string Offer = "The AI is included: no API key, nothing to set up. $20 a month.";
    public const string Get = "Get Benson Pro\u2026", SignIn = "Sign in\u2026", GoOn = "Go on in your browser.", Account = "Account\u2026", GetMore = "Get more\u2026", UseIt = "Use it", SignOut = "Sign out", SignedIn = "You\u2019re signed in.";
    /// <summary>In Settings, where the button to sign in stands beside it.</summary>
    public const string SignedOutHere = "This computer was signed out. Sign in again to go on.";
    public const string GetHelp = "Opens your account in the browser. If you have a plan already, sign in there.";
    public const string SignOutHelp = "Only on this computer. Your plan goes on.";
    public const string GetMoreHelp = "Extra AI commands, on your account page.";
    public const string AccountHelp = "What you used, your computers, payment and invoices.";

    /// <summary>Nobody would see it if it could not be bought. A server on this computer shows it, to try it out.</summary>
    internal const bool IsOnSale = true;

    public static bool IsOffered(AppState state) => IsOnSale || state.HasPro || state.ProviderChoice == LLMProviderChoice.Pro || Where != Place.Real;

    // ---------------- where it is ----------------

    /// <summary>The server, and the page where people sign in, pay and see what they used.</summary>
    public sealed record Place(string Api, Uri AccountPage)
    {
        public static readonly Place Real = new("https://api.usebenson.com/v1", new Uri("https://usebenson.com/account/"));

        /// <summary>A server on this computer, to try it out. Nothing but this computer can be named here.</summary>
        public static Place? Here(string? port) => int.TryParse(port, out int number) && number is >= 1_024 and <= 65_535
            ? new($"http://localhost:{number}/v1", new Uri($"http://localhost:{number}/account/")) : null;
    }

    public static Place Where { get; } = Place.Here(Environment.GetEnvironmentVariable("BENSON_PRO_PRACTICE_PORT")) ?? Place.Real;

    public static bool IsServer(Uri? address)
    {
        if (address is not { IsAbsoluteUri: true }) return false;
        var own = new Uri(Where.Api);
        return address.Host.Equals(own.Host, StringComparison.OrdinalIgnoreCase) && address.Port == own.Port && address.Scheme.Equals(own.Scheme, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Its keys all begin like this. The key decides where a request goes (<see cref="OpenRouterCatalog.BaseUrlFor"/>), so
    /// one of these never reaches OpenRouter, and a key for OpenRouter never reaches our server.</summary>
    public static bool IsKey(string? key) => key?.StartsWith("kv_", StringComparison.Ordinal) == true;

    /// <summary>It is signed in to like OpenRouter.</summary>
    public static OpenRouterOAuth.Service Service => new(Name, Where.AccountPage.AbsoluteUri, new Uri(Where.AccountPage, "token").AbsoluteUri,
        [("app", "benson"), ("system", OperatingSystem.IsWindows() ? "windows" : "linux")]);

    // ---------------- what is counted ----------------

    /// <summary>One command of the user's is one, however many requests it takes: they all carry its name.</summary>
    public const string CommandHeader = "X-Command";
    /// <summary>An early try, or a check beside a command. It takes no command by itself.</summary>
    public const string BesideHeader = "X-Beside";
    /// <summary>Why a live talk was refused. Nobody can read what else stands in such an answer.</summary>
    internal const string WhyHeader = "X-Why";

    private static readonly AsyncLocal<string?> Together = new();

    public static string NewCommand() => Together.Value ?? Guid.NewGuid().ToString("D");

    /// <summary>What several requests are for together: all the looks of one watch, or all that one background task asks.</summary>
    public static async Task<T> AsOneAsync<T>(string command, Func<Task<T>> work)
    {
        Together.Value = command;
        return await work().ConfigureAwait(false);
    }

    internal static void Mark(HttpRequestMessage request, string? command, bool isBeside)
    {
        if (!IsServer(request.RequestUri)) return;
        if (command is not null) request.Headers.TryAddWithoutValidation(CommandHeader, command);
        if (isBeside) request.Headers.TryAddWithoutValidation(BesideHeader, "1");
    }

    private static readonly HttpClient Http = LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(15));

    /// <summary>The first answer to what was said was meant for Benson, so it is a command now. Nobody waits for this.</summary>
    internal static async Task CountAsync(string command, string key)
    {
        if (!IsKey(key)) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Where.Api}/command");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.TryAddWithoutValidation(CommandHeader, command);
            using var _ = await Http.SendAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
    }

    // ---------------- what is left ----------------

    public sealed record Share(int Used, int Of)
    {
        public double Part => Of > 0 ? Math.Clamp((double)Used / Of, 0, 1) : 0;
    }

    /// <param name="Extra">Bought on top. They stay until they are used.</param>
    /// <param name="Model">The model the server works with now.</param>
    /// <param name="Live">Seconds of Live.</param>
    /// <param name="Ends">When the next month starts, in milliseconds since 1970. An older server doesn't say it.</param>
    /// <param name="Leaves">Cancelled: it ends then, and nothing starts again.</param>
    public sealed record Plan(bool Active, Share Commands, Share Images, int Extra, string? Model = null, Share? Live = null, double? Ends = null, bool Leaves = false)
    {
        public string? UntilInWords => Ends is not (> 0 and < 32_503_680_000_000 and { } ends) ? null
            : (Leaves ? "Your plan ends on " : "Your next month starts on ") + DateTimeOffset.FromUnixTimeMilliseconds((long)ends).ToLocalTime().ToString("m", System.Globalization.CultureInfo.CurrentCulture) + ".";

        public string InWords => !Active ? "There is no active plan on this account."
            : $"{Commands.Used:N0} of {Commands.Of:N0} AI commands and {Images.Used} of {Images.Of} images used this month{(Extra > 0 ? $", and {Extra:N0} extra ones left" : string.Empty)}.";

        public static Plan? Read(string json)
        {
            try { return JsonSerializer.Deserialize<Plan>(json, JsonSerializerOptions.Web) is { Commands: not null, Images: not null } plan ? plan : null; }
            catch (JsonException) { return null; }
        }
    }

    internal static HttpRequestMessage? PlanRequest(string? key)
    {
        if (!IsKey(key)) return null;
        var request = new HttpRequestMessage(HttpMethod.Get, $"{Where.Api}/plan");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    public static async Task<Plan> PlanAsync(string key, HttpClient? http = null, CancellationToken ct = default)
    {
        using var request = PlanRequest(key) ?? throw LLMClientException.MissingApiKey();
        using var response = await (http ?? Http).SendAsync(request, ct).ConfigureAwait(false);
        string said = await LlmNetworking.ReadLimitedErrorBodyAsync(response.Content, 2_000, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw LLMClientException.HttpError((int)response.StatusCode, said);
        return Plan.Read(said) ?? throw new InvalidDataException("The plan has another form.");
    }

    // ---------------- what can go wrong ----------------

    public enum Problem { SignedOut, NoPlan, NoCommands, NoImages, NoLive, FairUse }

    internal static string Code(Problem problem) => problem switch
    {
        Problem.SignedOut => "signed_out",
        Problem.NoPlan => "no_plan",
        Problem.NoCommands => "no_commands",
        Problem.NoImages => "no_images",
        Problem.NoLive => "no_live",
        _ => "fair_use"
    };

    public static string Text(Problem problem) => problem switch
    {
        Problem.SignedOut => "This computer is signed out of Benson Pro. Sign in again in Settings.",
        Problem.NoPlan => "There is no active Benson Pro plan on this account.",
        Problem.NoCommands => "You\u2019ve used all AI commands of this month. You can add more on your account page. Basic commands still work.",
        Problem.NoImages => "You\u2019ve used all images of this month.",
        Problem.NoLive => $"You\u2019ve used all Live time of this month. \u201C{LiveModel.Silent.Name()}\u201D still works. You can pick it in Settings, under Live.",
        _ => "This account has used far more than a month holds. Please write to us: the address is on your account page."
    };

    internal static string Label(Problem problem) => problem switch { Problem.SignedOut => "Signed out", Problem.NoPlan => "No plan", _ => "Limit reached" };

    public static Problem? ProblemIn(Exception error) =>
        error is LLMClientException { Kind: LLMClientErrorKind.HttpError, StatusCode: 401 or 402 } told ? ProblemIn(told.Detail) : null;

    internal static Problem? ProblemIn(string? said)
    {
        foreach (var problem in Enum.GetValues<Problem>())
            if (said?.Contains(Code(problem), StringComparison.Ordinal) == true) return problem;
        return null;
    }
}

/// <summary>Signing in to Benson Pro and what is left of the month, for Settings and setup on Windows and Linux.</summary>
public sealed class BensonProAccount
{
    private readonly AppState _state;
    private readonly ISecretStore _secrets;
    private readonly Func<Uri, Task<bool>> _openBrowser;
    private readonly Func<HttpClient>? _makeClient;
    private readonly OpenRouterSignIn _signIn;
    private bool _isLooking;

    public BensonProAccount(AppState state, ISecretStore secrets, Func<Uri, Task<bool>> openBrowser, Func<HttpClient>? makeClient = null)
    {
        (_state, _secrets, _openBrowser, _makeClient) = (state, secrets, openBrowser, makeClient);
        _signIn = new OpenRouterSignIn(state, secrets, openBrowser, makeClient, isPro: true);
        _signIn.Changed += () => Changed?.Invoke();
    }

    /// <summary>Comes on the thread that asked, when that is the window's.</summary>
    public event Action? Changed;

    public BensonPro.Plan? Plan { get; private set; }
    public bool IsWaiting => _signIn.IsWaiting;
    private string? _trouble;
    public string? Trouble => _signIn.Problem ?? (_state.HasPro ? _trouble : null);
    private bool _isSignedOut;
    /// <summary>Nobody signed in here yet, or this computer was signed out on the account page.</summary>
    public bool NeedsSignIn => !_state.HasPro || _isSignedOut;

    public string Title => _state.UsesPro && !_isSignedOut ? SettingsCards.ProTitle(_state) : BensonPro.Name;

    /// <summary>What stands under its name.</summary>
    public string Note => Trouble ?? (IsWaiting ? BensonPro.GoOn : !_state.HasPro ? BensonPro.Offer : Plan?.InWords ?? BensonPro.SignedIn);

    /// <summary>On the Usage page, below what is used: what was bought on top, and when the next month starts.</summary>
    public CardText Extra => new(string.Empty,
        Plan is not { Active: true } plan ? "Your plan" : plan.Extra switch { <= 0 => "Need more?", 1 => "1 extra command left", _ => $"{plan.Extra:N0} extra commands left" },
        Trouble ?? (IsWaiting ? BensonPro.GoOn : Plan is null ? "Looking at what is left\u2026" : $"Extra commands stay until you\u2019ve used them. {Plan.UntilInWords}".TrimEnd()),
        IsProblem: Trouble is not null);

    public async Task<bool> SignInAsync()
    {
        if (!await _signIn.StartAsync()) return false;
        (_trouble, _isSignedOut) = (null, false);
        _state.ForgetKeyProblem();
        _ = RefreshAsync();
        return true;
    }

    public void Cancel() => _signIn.Cancel();

    /// <summary>Only this computer. The plan goes on, and the account page shows the computers that are signed in.</summary>
    public void SignOut()
    {
        _secrets.Delete(SecretAccount.Pro);
        (Plan, _trouble, _isSignedOut) = (null, null, false);
        _state.RefreshSecretStatus();
        Changed?.Invoke();
    }

    public void OpenAccount() => _ = _openBrowser(BensonPro.Where.AccountPage);

    public async Task RefreshAsync()
    {
        if (_isLooking || !_state.HasPro) return;
        _isLooking = true;
        try
        {
            string? key = await Task.Run(() => _secrets.Load(SecretAccount.Pro));
            if (key is null) return;
            using var own = _makeClient?.Invoke();
            var now = await BensonPro.PlanAsync(key, own);
            if (now.Model is { Length: > 0 } model) _state.ProModelId = model;
            (Plan, _trouble, _isSignedOut) = (now, now.Active ? null : BensonPro.Text(BensonPro.Problem.NoPlan), false);
        }
        catch (Exception ex)
        {
            var problem = BensonPro.ProblemIn(ex);
            _trouble = problem == BensonPro.Problem.SignedOut ? BensonPro.SignedOutHere : problem is { } known ? BensonPro.Text(known) : "Benson Pro isn\u2019t answering right now.";
            _isSignedOut = problem == BensonPro.Problem.SignedOut;
        }
        finally { _isLooking = false; }
        Changed?.Invoke();
    }
}
