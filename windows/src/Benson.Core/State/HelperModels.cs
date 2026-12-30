using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>The helper model: which one is in use, and the words Settings has for it on Windows and Linux.</summary>
public static class HelperModels
{
    public const string Title = "Helper model";

    private static string WhatItDoes =>
        $"A small, fast model that tells when you're talking to {AssistantName.Current} and not about it, picks the right button and spots " +
        $"web pages that try to trick {AssistantName.Current}. Each check costs far less than a cent.";

    public static readonly HelperModelChoice[] All = [HelperModelChoice.Google, HelperModelChoice.Jev];

    /// <summary>
    /// OpenRouter has Jev with its own key, and a server of the user's own is meant to stay by itself. With OpenAI and Claude
    /// it is worth a key.
    /// </summary>
    public static bool RecommendsJev(LLMProviderChoice provider) => provider is not (LLMProviderChoice.OpenRouter or LLMProviderChoice.Custom);

    /// <summary>
    /// The one the user picked. Before that, the one with a saved key, and Google's when both have one. While neither has, it
    /// is the one that Settings shows a field for.
    /// </summary>
    public static HelperModelChoice InUse(HelperModelChoice? picked, bool hasGoogleKey, bool hasJevKey, LLMProviderChoice provider) =>
        picked ?? (!hasGoogleKey && (hasJevKey || RecommendsJev(provider)) ? HelperModelChoice.Jev : HelperModelChoice.Google);

    public static SecretAccount Account(this HelperModelChoice helper) =>
        helper == HelperModelChoice.Jev ? SecretAccount.Jev : SecretAccount.GeminiDecision;

    public static string DisplayName(this HelperModelChoice helper) =>
        helper == HelperModelChoice.Jev ? "Jev" : "Google Decision 2";

    public static string KeyName(this HelperModelChoice helper) =>
        helper == HelperModelChoice.Jev ? "TypeSafe Jev key" : "Google AI Studio key";

    public static string Detail(LLMProviderChoice provider) => provider switch
    {
        LLMProviderChoice.OpenRouter =>
            $"Optional. Your OpenRouter key already checks whether you're talking to {AssistantName.Current}. A key here also helps it pick " +
            "the right button and spot web pages that try to trick it.",
        LLMProviderChoice.Custom => "Optional. " + WhatItDoes,
        _ => "Recommended. " + WhatItDoes
    };

    public static string Note(this HelperModelChoice helper) => helper == HelperModelChoice.Jev
        ? $"{AssistantName.Current} sends what it checks to TypeSafe, who make Jev. The key is from typesafe.ai. Jev also finds icons that have no label."
        : $"{AssistantName.Current} sends what it checks to Google. On Google's free plan, Google may use it to improve its products, and " +
          "people may read or hear it. With billing on, Google doesn't use it that way.";
}
