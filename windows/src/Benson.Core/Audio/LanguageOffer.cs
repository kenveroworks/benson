using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>
/// Asks once whether Benson should learn the computer's own language, when neither the voice pack nor the system's speech
/// recognition knows it. Nobody else is ever asked, and it goes by the computer's language, never by a guess from what was said.
/// </summary>
public static class LanguageOffer
{
    /// <summary>After the start, so that it is not the first thing the user sees.</summary>
    internal static readonly TimeSpan After = TimeSpan.FromSeconds(20);
    /// <summary>The card goes by itself after this. It is not shown again: the language stays in Settings.</summary>
    internal static readonly TimeSpan Shows = TimeSpan.FromMinutes(2);

    public const string Yes = "Yes, add it", No = "No thanks";
    public static string Question(string language) => $"Want me to understand {language}?";
    public static string Detail(string language) =>
        $"Your computer is set to {language}, and I don\u2019t know it yet. It\u2019s about 35 MB, once, and your voice stays on this computer. You can change it in Settings, under Voice.";
    public static string Added(string language) => $"I understand {language} now. Just talk to me.";
    public static string NotAdded(string language) => $"I couldn\u2019t download {language}. You can try again in Settings, under Voice.";

    /// <summary>The language to ask about. Null when it is understood already, was picked, or cannot be added.</summary>
    public static SpokenLanguage? For(SpeechLanguagePlan plan) =>
        plan.Picked is not null || plan.ParakeetCoversPrimaryLanguage || plan.UsesSystemEngineForCommands ? null : Closest(plan.PrimaryLanguageTag);

    /// <summary>For a language as the system writes it: "bn-IN" is "bn", "zh-Hant-HK" and "zh-TW" are "zh-Hant".</summary>
    internal static SpokenLanguage? Closest(string tag)
    {
        var parts = tag.ToLowerInvariant().Split('-', '_', '.', '@');
        bool Has(params string[] marks) => parts.Skip(1).Any(marks.Contains);
        return SpokenLanguages.All.Find(parts[0] switch
        {
            "zh" => Has("hant", "tw", "hk", "mo") ? "zh-Hant" : "zh-Hans",
            "uz" => Has("cyrl", "cyrillic") ? "uz-Cyrl" : "uz-Latn",
            "sr" => Has("latn", "latin") ? "sr-Latn" : "sr",
            // Codes that systems use for a language that has another one here.
            "no" or "nb" => "no-Bokm\u00E5l",
            "nn" => "no-Nynorsk",
            "iw" => "he",
            "in" => "id",
            "ku" => "ku-Kurmanji",
            "ckb" => "ku-Sorani",
            var code => code
        });
    }
}
