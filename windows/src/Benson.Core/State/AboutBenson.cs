using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.State;

/// <summary>What Settings says about Benson itself: links, and the work of others that is in it with its licence.</summary>
public static class AboutBenson
{
    public const string Tagline = "Hands-free voice control for your computer. Local speech, your own API key.";

    private const string Repository = "https://github.com/kenveroworks/benson";

    /// <param name="Form">The form on that page that Benson fills in. Only what the form shows goes along: the user sees it before
    /// anything is sent, and nothing of what they said to Benson is in it.</param>
    public sealed record Link(string Title, string Detail, string Url, string? Form = null)
    {
        public Uri Address(string computer) => new(Form is null ? Url : $"{Url}?template={Form}&system={Uri.EscapeDataString(computer)}");
    }

    public static Link Bug { get; } = new("Report a bug", "Opens a form on GitHub. Copy Diagnostics helps a lot.", $"{Repository}/issues/new", "bug.yml");
    /// <summary>Where people leave their address to hear of big updates, and take it off again. Benson itself passes nothing on.</summary>
    public static Link News { get; } = new("Get news by email", "When a big update comes out. Leave any time.", "https://usebenson.com/#email-list");
    public static Link Feedback { get; } = new("Send feedback", "An idea, a wish, or what you think of Benson.", $"{Repository}/issues/new", "feedback.yml");

    public static string WhatIsNew(string version) => $"What\u2019s new in {version}";
    public const string WhatIsNewDetail = "The card that shows after an update.";

    public static IReadOnlyList<Link> Links { get; } =
    [
        new("Source code", "Benson is open source on GitHub, under the MIT licence.", Repository),
        new("Releases", "Release notes and downloads.", UpdateChecker.ReleasesPageUrl),
        News,
        Bug,
        Feedback
    ];

    /// <summary>What the forms say about this computer. The name of a model of the user's own can say something about them.</summary>
    public static string Computer(string version, string system, LLMProviderChoice provider, string openRouterModelId) =>
        $"Benson {version}, {system}, " + provider switch
        {
            LLMProviderChoice.OpenRouter => $"{OpenRouterCatalog.DisplayName(openRouterModelId)} on OpenRouter",
            LLMProviderChoice.ChatGPT => "ChatGPT plan",
            LLMProviderChoice.Custom => "local or custom model",
            LLMProviderChoice.Auto => LLMProviderChoice.Anthropic.DisplayName(),
            _ => provider.DisplayName()
        };

    /// <summary>Windows 11 still calls itself 10.0.</summary>
    public static string WindowsName(Version version) => $"Windows {(version.Build >= 22000 ? 11 : 10)} build {version.Build}";

    /// <param name="File">The licence text that ships with Benson. Null for what is only downloaded.</param>
    public sealed record Credit(string Name, string Detail, string Licence, string? File);

    /// <summary>What is in Benson on this kind of computer.</summary>
    public static IReadOnlyList<Credit> Credits(bool isLinux) =>
    [
        new("Earlybird", "Speech model that hears the wake phrase, fine-tuned from Moonshine Tiny.", "MIT", "EARLYBIRD-LICENSE.txt"),
        new("Parakeet", "Speech model by NVIDIA, downloaded as the voice pack.", "CC BY 4.0", null),
        new("Silero VAD", "Speech detection, downloaded with the voice pack.", "MIT", null),
        new("TinyASR", "Understands the language you pick in Settings.", "Apache 2.0", "TINYASR-LICENSE.txt"),
        new("sherpa-onnx", "Runs the speech models on this computer.", "Apache 2.0", "SHERPA-ONNX-LICENSE.txt"),
        new("ONNX Runtime", "Runs the reply voices on this computer.", "MIT", "ONNXRUNTIME-LICENSE.txt"),
        new("Paradee", "Spoken reply voices, distilled from Kokoro.", "Apache 2.0", "PARADEE-LICENSE.txt"),
        .. isLinux ? LinuxCredits : WindowsCredits,
        new("PdfPig", "Reads the text of PDF files.", "Apache 2.0", "PDFPIG-LICENSE.txt"),
        new("Bouncy Castle", "Checks that an update is genuine.", "MIT", "BOUNCYCASTLE-LICENSE.txt")
    ];

    private static readonly Credit[] WindowsCredits =
    [
        new("Darian voices", "Spoken reply voices.", "MIT", "DARIAN-LICENSE.txt"),
        new("NAudio", "Records and plays sound.", "MIT", "NAUDIO-LICENSE.txt"),
        new("WebView2 library", "Talks to the web view of Windows, for the background browser.", "BSD 3-Clause", "WEBVIEW2-LICENSE.txt")
    ];

    private static readonly Credit[] LinuxCredits =
    [
        new("Avalonia", "Benson's windows.", "MIT", "AVALONIA-LICENSE.txt"),
        new("SkiaSharp", "Draws them.", "MIT", "SKIASHARP-LICENSE.txt"),
        new("HarfBuzz", "Shapes the letters.", "MIT", "HARFBUZZ-LICENSE.txt"),
        new("Tmds.DBus", "Talks to the desktop.", "MIT", "TMDS-DBUS-LICENSE.txt")
    ];

    /// <summary>Where the text of a licence is, or null when it does not ship with this build.</summary>
    public static string? LicencePath(Credit credit, string? folder = null)
    {
        if (credit.File is not { } name) return null;
        string path = Path.Combine(folder ?? Path.Combine(AppContext.BaseDirectory, "Resources", "LICENSES"), name);
        return File.Exists(path) ? path : null;
    }
}
