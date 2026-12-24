using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>The helper model: which one is in use, and the words Settings has for it on Windows and Linux.</summary>
public static class HelperModels
{
    public const string Title = "Helper model";

    private const string WhatItDoes =
        "A small, fast model that tells when you're talking to Benson and not about it, picks the right button and spots " +
        "web pages that try to trick Benson. Each check costs far less than a cent.";

    public static readonly HelperModelChoice[] All = [HelperModelChoice.Google, HelperModelChoice.Jev];

    /// <summary>The one the user picked. Before that, the one with a saved key, and Google's when both or neither have one.</summary>
    public static HelperModelChoice InUse(HelperModelChoice? picked, bool hasGoogleKey, bool hasJevKey) =>
        picked ?? (hasJevKey && !hasGoogleKey ? HelperModelChoice.Jev : HelperModelChoice.Google);

    public static SecretAccount Account(this HelperModelChoice helper) =>
        helper == HelperModelChoice.Jev ? SecretAccount.Jev : SecretAccount.GeminiDecision;

    public static string DisplayName(this HelperModelChoice helper) =>
        helper == HelperModelChoice.Jev ? "Jev" : "Google Decision 2";

    public static string KeyName(this HelperModelChoice helper) =>
        helper == HelperModelChoice.Jev ? "TypeSafe Jev key" : "Google AI Studio key";

    public static string Detail(LLMProviderChoice provider) => provider switch
    {
        LLMProviderChoice.OpenRouter =>
            "Optional. Your OpenRouter key already checks whether you're talking to Benson. A key here also helps it pick " +
            "the right button and spot web pages that try to trick it.",
        LLMProviderChoice.Custom => "Optional. " + WhatItDoes,
        _ => "Recommended. " + WhatItDoes
    };

    public static string Note(this HelperModelChoice helper) => helper == HelperModelChoice.Jev
        ? "Benson sends what it checks to TypeSafe, who make Jev. Jev also finds icons that have no label."
        : "Benson sends what it checks to Google. On Google's free plan, Google may use it to improve its products, and " +
          "people may read or hear it. With billing on, Google doesn't use it that way.";
}
