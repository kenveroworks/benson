using System.Globalization;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.Headless;

/// <summary>Options for <c>Benson --run "&lt;instruction&gt;"</c>, a one-shot run with no UI.</summary>
public sealed record HeadlessRunOptions(
    string Instruction,
    int? MaxTurns = null,
    bool Json = false,
    int TimeoutSeconds = HeadlessRunArgs.DefaultTimeoutSeconds,
    bool Trace = false);

public static class HeadlessRunArgs
{
    public const string RunFlag = "--run";
    public const int DefaultTimeoutSeconds = 1800;
    public const int MaxTimeoutSeconds = 6 * 60 * 60;

    public const string Usage =
        "Usage: Benson --run \"<instruction>\" [--max-turns N] [--json] [--timeout SECONDS] [--trace]\n" +
        "  Runs one instruction with the normal agent loop on the current desktop, then exits.\n" +
        "  Environment: BENSON_API_KEY (required except for a local custom endpoint),\n" +
        "               BENSON_PROVIDER (anthropic, openai, openrouter, deepseek, gemini or custom; default anthropic),\n" +
        "               BENSON_MODEL (optional model ID), BENSON_BASE_URL (custom endpoint URL),\n" +
        "               BENSON_EFFORT (fast, balanced or thorough; default balanced),\n" +
        "               BENSON_STRONGER_MODEL (takes long and stubborn requests, whatever the effort is).\n" +
        "  Steps that need a confirmation are declined. Exit code 0 means the task completed.\n" +
        "  --trace writes each look, reply and step with its time to trace.log, next to the log of the run.";

    public static bool IsRunInvocation(IReadOnlyList<string> args)
    {
        if (args is null) return false;
        foreach (var a in args)
        {
            if (a == RunFlag || (a?.StartsWith(RunFlag + "=", StringComparison.Ordinal) ?? false))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Parses the run arguments. Unknown flags are errors so a typo never silently changes a benchmark run.
    /// Flags that select other modes (for example <c>--mcp</c>) are rejected too.
    /// </summary>
    public static bool TryParse(IReadOnlyList<string> args, out HeadlessRunOptions? options, out string? error)
    {
        options = null;
        error = null;
        string? instruction = null;
        int? maxTurns = null;
        bool json = false;
        int timeout = DefaultTimeoutSeconds;
        bool trace = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i] ?? string.Empty;
            string name = arg;
            string? inlineValue = null;
            int eq = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = arg[..eq];
                inlineValue = arg[(eq + 1)..];
            }

            bool TakeValue(out string value)
            {
                if (inlineValue is not null)
                {
                    value = inlineValue;
                    return true;
                }
                if (i + 1 < args.Count)
                {
                    value = args[++i] ?? string.Empty;
                    return true;
                }
                value = string.Empty;
                return false;
            }

            switch (name)
            {
                case RunFlag:
                    if (instruction is not null) { error = "--run was given more than once."; return false; }
                    if (!TakeValue(out var text)) { error = "--run needs an instruction."; return false; }
                    instruction = text;
                    break;
                case "--max-turns":
                    if (!TakeValue(out var turnsText) ||
                        !int.TryParse(turnsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int turns) ||
                        turns < 1 || turns > TurnBudgetPolicy.MaxOverrideTurns)
                    {
                        error = $"--max-turns needs a whole number from 1 to {TurnBudgetPolicy.MaxOverrideTurns}.";
                        return false;
                    }
                    maxTurns = turns;
                    break;
                case "--timeout":
                    if (!TakeValue(out var timeoutText) ||
                        !int.TryParse(timeoutText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) ||
                        seconds < 10 || seconds > MaxTimeoutSeconds)
                    {
                        error = $"--timeout needs a number of seconds from 10 to {MaxTimeoutSeconds}.";
                        return false;
                    }
                    timeout = seconds;
                    break;
                case "--json":
                    if (inlineValue is not null) { error = "--json takes no value."; return false; }
                    json = true;
                    break;
                case "--trace":
                    if (inlineValue is not null) { error = "--trace takes no value."; return false; }
                    trace = true;
                    break;
                default:
                    error = $"Unknown argument for --run: {name}";
                    return false;
            }
        }

        if (instruction is null)
        {
            error = "--run needs an instruction.";
            return false;
        }
        instruction = instruction.Trim();
        if (instruction.Length == 0)
        {
            error = "The instruction is empty.";
            return false;
        }
        if (instruction.Length > 8000 || instruction.Contains('\0'))
        {
            error = "The instruction is too long or contains a NUL character.";
            return false;
        }

        options = new HeadlessRunOptions(instruction, maxTurns, json, timeout, trace);
        return true;
    }
}

/// <summary>Model provider for a headless run, read from the environment. The key is never logged.</summary>
public sealed record HeadlessProviderConfig(LLMProviderChoice Provider, string ApiKey, string? Model, string? BaseUrl)
{
    /// <summary>How much the model thinks first. Null: as in the settings of someone who never chose.</summary>
    public SimpleEffortLevel? Effort { get; init; }

    public SecretAccount Account => Provider switch
    {
        LLMProviderChoice.OpenAI => SecretAccount.OpenAI,
        LLMProviderChoice.OpenRouter => SecretAccount.OpenRouter,
        LLMProviderChoice.DeepSeek => SecretAccount.DeepSeek,
        LLMProviderChoice.Gemini => SecretAccount.Gemini,
        LLMProviderChoice.Custom => SecretAccount.Custom,
        _ => SecretAccount.Anthropic
    };

    // Records print every property by default; keep the key out of logs and exception messages.
    public override string ToString() =>
        $"HeadlessProviderConfig {{ Provider = {Provider.ToWireValue()}, Model = {Model ?? "(default)"}, BaseUrl = {BaseUrl ?? "(none)"}, ApiKey = {(ApiKey.Length > 0 ? "(set)" : "(empty)")} }}";
}

public static class HeadlessEnvironment
{
    public const string ApiKeyVar = "BENSON_API_KEY";
    public const string ProviderVar = "BENSON_PROVIDER";
    public const string ModelVar = "BENSON_MODEL";
    public const string BaseUrlVar = "BENSON_BASE_URL";
    public const string EffortVar = "BENSON_EFFORT";

    /// Consume the one-shot key before starting any apps or helpers that inherit our environment.
    public static bool TryReadAndClearProcessKey(out HeadlessProviderConfig? config, out string? error)
    {
        if (!TryRead(Environment.GetEnvironmentVariable, out config, out error)) return false;
        Environment.SetEnvironmentVariable(ApiKeyVar, null);
        return true;
    }

    public static bool TryRead(Func<string, string?> getEnv, out HeadlessProviderConfig? config, out string? error)
    {
        config = null;
        error = null;
        string providerText = (getEnv(ProviderVar) ?? string.Empty).Trim();
        LLMProviderChoice provider = LLMProviderChoice.Anthropic;
        if (providerText.Length > 0)
        {
            var parsed = CoreEnumExtensions.FromWireValue(providerText);
            // A ChatGPT plan and Benson Pro are signed in to with a browser and have no key.
            if (parsed is null or LLMProviderChoice.Auto or LLMProviderChoice.ChatGPT or LLMProviderChoice.Pro)
            {
                error = $"{ProviderVar} must be anthropic, openai, openrouter, deepseek, gemini or custom.";
                return false;
            }
            provider = parsed.Value;
        }

        string key = (getEnv(ApiKeyVar) ?? string.Empty).Trim();
        string? model = NullIfBlank(getEnv(ModelVar));
        string? baseUrl = NullIfBlank(getEnv(BaseUrlVar));

        if (model is not null && (model.Length > 200 || model.Any(char.IsControl)))
        {
            error = $"{ModelVar} is not a valid model ID.";
            return false;
        }

        if (provider == LLMProviderChoice.Custom)
        {
            if (baseUrl is null)
            {
                error = $"{BaseUrlVar} is required when {ProviderVar}=custom.";
                return false;
            }
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                error = $"{BaseUrlVar} must be an http or https URL.";
                return false;
            }
            if (model is null)
            {
                error = $"{ModelVar} is required when {ProviderVar}=custom.";
                return false;
            }
            if (key.Length == 0 && !uri.IsLoopback)
            {
                error = $"{ApiKeyVar} is required for a non-local custom endpoint.";
                return false;
            }
        }
        else if (key.Length == 0)
        {
            error = $"{ApiKeyVar} is not set.";
            return false;
        }

        SimpleEffortLevel? effort = null;
        if (NullIfBlank(getEnv(EffortVar)) is { } wanted)
        {
            if (!Enum.GetNames<SimpleEffortLevel>().Contains(wanted, StringComparer.OrdinalIgnoreCase))
            {
                error = $"{EffortVar} must be fast, balanced or thorough.";
                return false;
            }
            effort = Enum.Parse<SimpleEffortLevel>(wanted, ignoreCase: true);
        }

        config = new HeadlessProviderConfig(provider, key, model, baseUrl) { Effort = effort };
        return true;
    }

    private static string? NullIfBlank(string? value)
    {
        var t = (value ?? string.Empty).Trim();
        return t.Length == 0 ? null : t;
    }
}
