using System.Globalization;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.MiniApps;

/// <summary>What the Mini Apps page of Settings says, the same on every system.</summary>
public static class MiniAppsText
{
    public const string Page = "Mini Apps", Title = "Your mini apps";
    public const string EmptyTitle = "No mini apps yet", EmptyDetail = "Click Keep in the window of one, and it stays here.";
    public const string Footer = "Small apps your AI writes for you. Each is sealed off: it can\u2019t use the internet, your files or your computer.";
    public const string Open = "Open", Rename = "Rename\u2026", Delete = "Delete";
    public const string RenameTitle = "Rename Mini App", RenameField = "Name", RenameHint = "Say this name to open it.", RenameButton = "Rename", Cancel = "Cancel";
    public const string SayItTitle = "Just say it";

    public static readonly IReadOnlyList<(string Title, string Example)> Examples =
    [
        ("Make one", "\u201CMake me a tip calculator.\u201D"),
        ("Change it", "\u201CMake the buttons in the tip calculator bigger.\u201D"),
        ("Open it", "\u201COpen my tip calculator.\u201D"),
        ("Delete it", "\u201CDelete my tip calculator.\u201D")
    ];

    public static string Changed(MiniApp app) => $"Changed {app.ChangedAt.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)}";
    public static string MoreFor(MiniApp app) => $"More for {app.Name}";
}

/// <summary>What the privacy page of Settings says about the browser that Benson has to itself.</summary>
public static class OwnBrowserText
{
    public static string Title => $"{AssistantName.Current}\u2019s own browser";
    public const string Detail = "For tasks in the background. It is signed in only where you signed in there.";
    public const string Clear = "Clear";
    public const string ClearHelp = "Signs it out everywhere and forgets its cookies. Your own browser is not touched.";

    /// <summary>What it needs of the system. Benson gets none of it by itself.</summary>
    public const string WebView2 = "Microsoft\u2019s WebView2", WebKitGtk = "WebKitGTK 4.1, version 2.40 or later (libwebkit2gtk-4.1-0)";
    /// <summary>In place of <see cref="Detail"/> where that is not there.</summary>
    public static string Missing(string needs) => $"For tasks in the background. It needs {needs}, which this computer does not have. Everything else works without it.";
    /// <summary>In place of <see cref="Detail"/> where it is there and does not work.</summary>
    public const string Broken = "For tasks in the background. It could not start on this computer. The log says why.";
}
