using System.Text.Json;
using Benson.Core.Updates;

namespace Benson.Core.State;

/// <summary>The pages of Settings, in the order of the sidebar. About opens from the version below them.</summary>
public enum SettingsTab { General, Features, Model, Voice, Privacy, Usage, About }

/// <summary>What Benson can do. Each has a card on the Features page, and a page of its own behind it.</summary>
public enum SettingsFeature { Phone, CallNotes, Live, VoiceId, Memory, ToDo, Ramble, Skills, Schedule, Images, MiniApps, Guide, Background }

/// <summary>
/// The pages, the feature cards, the colours and the icons of Settings. <c>Resources/Shared/settings.json</c> holds them for
/// every system, so all three look alike. Every icon is drawn on a square of 24 units, with Benson's rings behind it.
/// </summary>
public sealed class SettingsLook
{
    /// <param name="Say">What to say to use it. Empty for a feature with a switch.</param>
    /// <param name="Advanced">What is behind the Advanced card of a page. Empty where there is none.</param>
    public sealed record Words(string Id, string Title, string Summary, string Say, string Advanced);

    /// <param name="Color"><c>paper</c>, <c>ink</c>, <c>tone</c> or <c>tint</c>.</param>
    /// <param name="Width">Of the line. Null for a shape that is filled.</param>
    public sealed record Layer(string Color, double? Width, string Path);

    public sealed record Icon(string Tone, IReadOnlyList<Layer> Layers);

    /// <summary>The rings behind every sign: how large, which colour of the tone, and how strong.</summary>
    public static readonly IReadOnlyList<(double Radius, int Color, double Opacity)> Rings = [(21.25, 1, 1), (14.6, 2, 1), (8.45, 3, 0.55)];
    /// <summary>The middle of the rings, from the left and from the top.</summary>
    public const double RingsAt = 7.4;
    /// <summary>The side of the square that everything is drawn on.</summary>
    public const double Side = 24;
    /// <summary>The sign takes this much of the tile.</summary>
    public const double Share = 0.76;
    /// <summary>How round the corners of the tile are, as a share of its side.</summary>
    public const double Corner = 0.27;
    /// <summary>The width of a line that names none.</summary>
    public const double UsualLine = 1.5;

    private const string FileName = "settings.json";
    private static readonly Lazy<SettingsLook> Embedded = new(static () =>
    {
        using var stream = typeof(SettingsLook).Assembly.GetManifestResourceStream("Benson.Shared." + FileName);
        if (stream is null) return new SettingsLook();
        using var doc = JsonDocument.Parse(stream);
        return Read(doc.RootElement);
    });

    public static SettingsLook Shared => Embedded.Value;

    /// <summary>From dark to light, and the ink for eyes and signs last. As <c>#RRGGBB</c>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Tones { get; private init; } = new Dictionary<string, IReadOnlyList<string>>();
    public IReadOnlyList<Words> Pages { get; private init; } = [];
    public IReadOnlyList<Words> Features { get; private init; } = [];
    public IReadOnlyDictionary<string, Icon> Icons { get; private init; } = new Dictionary<string, Icon>();

    /// <summary>The colour of a layer.</summary>
    public string ColorOf(Icon icon, Layer layer) => layer.Color switch
    {
        "ink" => Tones[icon.Tone][4],
        "tone" => Tones[icon.Tone][1],
        "tint" => Tones[icon.Tone][3],
        _ => "#FFFFFF"
    };

    private static SettingsLook Read(JsonElement root) => new()
    {
        Tones = root.GetProperty("tones").EnumerateObject().ToDictionary(static t => t.Name, static t => (IReadOnlyList<string>)[.. t.Value.EnumerateArray().Select(static c => "#" + c.GetString())]),
        Pages = [.. root.GetProperty("pages").EnumerateArray().Select(ReadWords)],
        Features = [.. root.GetProperty("features").EnumerateArray().Select(ReadWords)],
        Icons = root.GetProperty("icons").EnumerateObject().ToDictionary(static i => i.Name, static i => new Icon(
            i.Value.GetProperty("tone").GetString()!, [.. i.Value.GetProperty("layers").EnumerateArray().Select(ReadLayer)]))
    };

    private static Words ReadWords(JsonElement one) => new(one.GetProperty("id").GetString()!, one.GetProperty("title").GetString()!, one.GetProperty("summary").GetString()!,
        one.TryGetProperty("say", out var say) ? say.GetString()! : string.Empty, one.TryGetProperty("advanced", out var more) ? more.GetString()! : string.Empty);

    private static Layer ReadLayer(JsonElement layer)
    {
        bool isLine = layer.TryGetProperty("line", out var line);
        double? width = !isLine ? null : layer.TryGetProperty("w", out var w) ? w.GetDouble() : UsualLine;
        return new Layer((isLine ? line : layer.GetProperty("fill")).GetString()!, width, layer.GetProperty("d").GetString()!);
    }
}

/// <summary>The words of the pages and the feature cards of Settings.</summary>
public static class SettingsText
{
    public static readonly IReadOnlyList<SettingsTab> InSidebar = [.. Enum.GetValues<SettingsTab>().Where(static p => p != SettingsTab.About)];

    /// <summary>Its name in <c>settings.json</c>, for the words and the icon.</summary>
    public static string Id(this SettingsTab page) => page.ToString().ToLowerInvariant();

    public static string Id(this SettingsFeature feature)
    {
        if (feature == SettingsFeature.VoiceId) return "voiceID";
        string name = feature.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static string Title(this SettingsTab page) => WordsOf(page)?.Title ?? page.ToString();
    /// <summary>One plain line under the title.</summary>
    public static string Summary(this SettingsTab page) => page == SettingsTab.About ? "Version, links, credits and licences." : Said(WordsOf(page)?.Summary);
    public static string Title(this SettingsFeature feature) => WordsOf(feature)?.Title ?? feature.ToString();
    public static string Summary(this SettingsFeature feature) => Said(WordsOf(feature)?.Summary);

    /// <summary>What a card says about a feature without a switch: the words that start it.</summary>
    public static string Say(this SettingsFeature feature) => WordsOf(feature) is { Say.Length: > 0 } words ? Quoted(words.Say) : string.Empty;

    public static string Quoted(string words) => $"\u201C{words}\u201D";

    public const string On = "On";
    public const string Off = "Off";
    public const string SayIt = "Say it";
    /// <summary>At the bottom of a feature card.</summary>
    public const string HowItWorks = "How it works";
    public const string AdvancedTitle = "Advanced";

    /// <summary>What is behind the Advanced card of a page: what is rarely needed. Null where there is none.</summary>
    public static string? Advanced(this SettingsTab page) => page switch
    {
        // Here speech is always written down on this computer, and nothing has to be done about echo.
        SettingsTab.Voice => "Listening, speech recognition, the voice pack",
        SettingsTab.Privacy => HostPlatform.IsLinux ? "What works on this computer" : null,
        _ => WordsOf(page) is { Advanced.Length: > 0 } words ? Said(words.Advanced) : null
    };

    /// <summary>The line below the pages: the version, and whether there is a newer one. Nothing about that before the first look.</summary>
    public static string VersionLine(string version, string? available, UpdateState state, bool wasChecked)
    {
        string? news = available is not null ? "Update available" : state switch
        {
            UpdateState.Downloading => "Updating\u2026",
            UpdateState.Ready => "Update ready",
            UpdateState.Installing => "Restarting\u2026",
            UpdateState.Refused => "Update refused",
            _ => wasChecked ? "Up to date" : null
        };
        return $"Benson {version}" + (news is null ? string.Empty : $" \u00B7 {news}");
    }

    /// <summary>What a card says about the phone.</summary>
    public static string OfPhones(bool isOn, int phones) => !isOn ? Off : phones == 0 ? "On, no phone yet" : phones == 1 ? "1 phone" : $"{phones} phones";

    /// <summary>What to say, one line for each thing. Empty where the page of the feature has its own.</summary>
    public static IReadOnlyList<(string Title, string Words)> Lines(this SettingsFeature feature) => feature switch
    {
        SettingsFeature.Live => [("Start", "live mode"), ("End", "live mode off")],
        SettingsFeature.ToDo => [("Add", "add invoices to my list"), ("Tick off", "the invoices are done"), ("See it", "show my to-do list")],
        SettingsFeature.Ramble => [("Start", "ramble mode"), ("End", "ramble mode off")],
        SettingsFeature.Guide => [("Be shown", "guide me through this"), ("Learn a task", "show me how to make a chart here")],
        SettingsFeature.Background => [("Hand it over", "in the background, find a cheap flight to London")],
        _ => []
    };

    /// <summary>One more line below what to say.</summary>
    public static string? Footer(this SettingsFeature feature) => feature switch
    {
        SettingsFeature.Live => "It ends by itself when nobody has talked for a while, and doesn\u2019t start in a call.",
        SettingsFeature.Memory => "Kept on your computer. While memory is on, it goes to your AI model with each request.",
        SettingsFeature.ToDo => "Kept on your computer. It goes to your AI model with each request.",
        SettingsFeature.Ramble => $"{AssistantName.Current} only listens until you end it. Then you get a short summary, what to do and what is still open.",
        SettingsFeature.Guide => $"{AssistantName.Current} points at one step at a time. You do the clicking.",
        SettingsFeature.Background => "It works in a small window in the corner, in a browser of its own, while you carry on.",
        _ => null
    };

    private static SettingsLook.Words? WordsOf(SettingsTab page) => SettingsLook.Shared.Pages.FirstOrDefault(p => p.Id == page.Id());
    private static SettingsLook.Words? WordsOf(SettingsFeature feature) => SettingsLook.Shared.Features.FirstOrDefault(f => f.Id == feature.Id());
    /// <summary>With the name the user gave it.</summary>
    private static string Said(string? words) => words?.Replace(AssistantName.Standard, AssistantName.Current, StringComparison.Ordinal) ?? string.Empty;
}
