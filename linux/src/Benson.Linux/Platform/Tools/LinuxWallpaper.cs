using System.Xml.Linq;
using Benson.Core.Images;
using Benson.Linux.Platform.Vision;
using SkiaSharp;

namespace Benson.Linux.Platform.Tools;

/// <summary>The picture on the desktop, where GNOME and its relatives, KDE Plasma and Xfce keep it.</summary>
internal sealed class LinuxWallpaper(string desktop) : IWallpaper
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private bool Is(string name) => desktop.Contains(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>GNOME has a second one for the dark look.</summary>
    private (string Schema, string[] Keys) Place => Is("CINNAMON") ? ("org.cinnamon.desktop.background", ["picture-uri"])
        : Is("MATE") ? ("org.mate.background", ["picture-filename"])
        : ("org.gnome.desktop.background", ["picture-uri", "picture-uri-dark"]);

    public async Task<byte[]?> NowAsync(CancellationToken ct)
    {
        string? file = Is("KDE") ? OfPlasma(Lines(PlasmaSettings))
            : Is("XFCE") ? (await XfcePlacesAsync(ct).ConfigureAwait(false)).FirstOrDefault() is { } place ? (await AskAsync("xfconf-query", ["-c", "xfce4-desktop", "-p", place], ct).ConfigureAwait(false))?.Trim() : null
            : await OfGnomeAsync(ct).ConfigureAwait(false);
        return file is null ? null : await Task.Run(() => Read(Shown(file)), ct).ConfigureAwait(false);
    }

    public bool Put(string file)
    {
        using var end = new CancellationTokenSource(Patience * 2);
        return PutAsync(file, end.Token).GetAwaiter().GetResult();
    }

    private async Task<bool> PutAsync(string file, CancellationToken ct)
    {
        if (Is("KDE")) return await AskAsync("plasma-apply-wallpaperimage", [file], ct).ConfigureAwait(false) is not null;
        if (Is("XFCE"))
        {
            var places = await XfcePlacesAsync(ct).ConfigureAwait(false);
            foreach (string place in places)
                if (await AskAsync("xfconf-query", ["-c", "xfce4-desktop", "-p", place, "-s", file], ct).ConfigureAwait(false) is null) return false;
            return places.Count > 0;
        }
        var (schema, keys) = Place;
        string value = keys[0] == "picture-filename" ? file : new Uri(file).AbsoluteUri;
        // Older ones know nothing of a dark look, so only the first key has to work.
        bool isTaken = await AskAsync("gsettings", ["set", schema, keys[0], value], ct).ConfigureAwait(false) is not null;
        if (!isTaken) return false;
        foreach (string key in keys[1..]) await AskAsync("gsettings", ["set", schema, key, value], ct).ConfigureAwait(false);
        await AskAsync("gsettings", ["set", schema, "picture-options", "zoom"], ct).ConfigureAwait(false);
        return true;
    }

    private async Task<string?> OfGnomeAsync(CancellationToken ct)
    {
        var (schema, keys) = Place;
        bool isDark = keys.Length > 1 && (await AskAsync("gsettings", ["get", "org.gnome.desktop.interface", "color-scheme"], ct).ConfigureAwait(false))?.Contains("dark", StringComparison.Ordinal) == true;
        foreach (string key in isDark ? keys.Reverse() : keys)
            if (await AskAsync("gsettings", ["get", schema, key], ct).ConfigureAwait(false) is { } answer && FileOf(answer) is { } file) return file;
        return null;
    }

    private static async Task<IReadOnlyList<string>> XfcePlacesAsync(CancellationToken ct) =>
        [.. (await AskAsync("xfconf-query", ["-c", "xfce4-desktop", "-l"], ct).ConfigureAwait(false) ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries).Where(static p => p.EndsWith("/last-image", StringComparison.Ordinal))];

    /// <summary>What the command said, null when it is missing or failed.</summary>
    private static async Task<string?> AskAsync(string command, string[] words, CancellationToken ct) =>
        ProcessRunner.FindOnPath(command) is { } there && await ProcessRunner.RunAsync(there, words, Patience, ct).ConfigureAwait(false) is { Started: true, ExitCode: 0 } said ? said.Stdout : null;

    private static string PlasmaSettings => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } own ? own : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "plasma-org.kde.plasma.desktop-appletsrc");

    private static string[] Lines(string file)
    {
        try { return File.ReadAllLines(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    // ---------------- reading what they say ----------------

    /// <summary>From an address or a path, in quotes as gsettings prints it. Null for none.</summary>
    internal static string? FileOf(string value)
    {
        string bare = value.Trim().Trim('\'', '"');
        if (bare.StartsWith('/')) return bare;
        return Uri.TryCreate(bare, UriKind.Absolute, out var address) && address.IsFile ? address.LocalPath : null;
    }

    /// <summary>The picture in Plasma's settings. A colour or a slide show has none there.</summary>
    internal static string? OfPlasma(IEnumerable<string> lines)
    {
        bool isPicture = false;
        string? found = null;
        foreach (string line in lines)
        {
            if (line.StartsWith('[')) isPicture = line.Contains("[Wallpaper][org.kde.image]", StringComparison.Ordinal);
            else if (isPicture && line.StartsWith("Image=", StringComparison.Ordinal)) found = FileOf(line["Image=".Length..]) ?? found;
        }
        return found;
    }

    /// <summary>The picture itself: Plasma's own ones are folders with every size, and one of GNOME's that changes with the hour is a list.</summary>
    internal static string? Shown(string file)
    {
        try
        {
            if (Directory.Exists(file)) return new DirectoryInfo(Path.Combine(file, "contents", "images")).GetFiles().MaxBy(static f => f.Length)?.FullName;
            if (!file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return file;
            return XDocument.Load(file).Descendants("file").FirstOrDefault() is { } first ? (first.Elements("size").LastOrDefault() ?? first).Value.Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return null; }
    }

    /// <summary>No larger than it has to be, and the right way up.</summary>
    internal static byte[]? Read(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try
        {
            using var codec = SKCodec.Create(file);
            if (codec is null || SKBitmap.Decode(codec) is not { } whole) return null;
            using (whole)
            {
                double scale = Math.Min(1, (double)IWallpaper.LongestSide / Math.Max(whole.Width, whole.Height));
                using var small = Imaging.Resize(whole, (int)Math.Round(whole.Width * scale), (int)Math.Round(whole.Height * scale));
                int turn = codec.EncodedOrigin switch { SKEncodedOrigin.RightTop => 90, SKEncodedOrigin.BottomRight => 180, SKEncodedOrigin.LeftBottom => 270, _ => 0 };
                if (turn == 0) return Imaging.EncodeJpeg(small, 90);
                using var upright = turn == 180 ? new SKBitmap(small.Width, small.Height) : new SKBitmap(small.Height, small.Width);
                using (var canvas = new SKCanvas(upright))
                {
                    canvas.Translate(upright.Width / 2f, upright.Height / 2f);
                    canvas.RotateDegrees(turn);
                    canvas.DrawBitmap(small, -small.Width / 2f, -small.Height / 2f);
                }
                return Imaging.EncodeJpeg(upright, 90);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
