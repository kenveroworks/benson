using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>The words Settings has for Jev, the helper model, on Windows and Linux.</summary>
public static class HelperModels
{
    public const string Title = "Helper model (Jev)";
    public const string KeyName = "TypeSafe Jev key";

    /// <summary>With OpenRouter the same small model is asked with the key that is there already, so nobody needs one more.
    /// A key that was saved stays in sight, so that it can be removed.</summary>
    public static bool IsOffered(LLMProviderChoice provider, bool hasKey) => hasKey || provider is not (LLMProviderChoice.OpenRouter or LLMProviderChoice.Pro);

    private static string WhatItDoes =>
        $"A small, fast model that tells when you're talking to {AssistantName.Current} and not about it, picks the right button and spots " +
        $"web pages that try to trick {AssistantName.Current}. Each check costs far less than a cent.";

    /// <summary>
    /// OpenRouter has Jev with its own key, and a server of the user's own is meant to stay by itself. With OpenAI and Claude
    /// it is worth a key.
    /// </summary>
    public static string Detail(LLMProviderChoice provider) => provider switch
    {
        LLMProviderChoice.OpenRouter =>
            $"Optional. Your OpenRouter key already checks whether you're talking to {AssistantName.Current}. A key here also helps it pick " +
            "the right button and spot web pages that try to trick it.",
        LLMProviderChoice.Custom => "Optional. " + WhatItDoes,
        _ => "Recommended. " + WhatItDoes
    };

    public static string Note =>
        $"{AssistantName.Current} sends what it checks to TypeSafe, who make Jev. The key is from typesafe.ai. Jev also finds icons that have no label.";
}
