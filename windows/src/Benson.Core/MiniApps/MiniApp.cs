using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Benson.Core.Brain;

namespace Benson.Core.MiniApps;

/// <summary>A small app that the user's AI wrote for them: one page in its own small window. It is sealed off (<see cref="MiniAppSeal"/>).</summary>
/// <param name="Saved">What the app keeps for itself, such as a list or a score.</param>
public sealed partial record MiniApp(Guid Id, string Name, string Html, string? Saved = null, int Width = 320, int Height = 420, DateTimeOffset ChangedAt = default)
{
    internal const int MaxPageBytes = 400_000;
    internal const int MaxSavedBytes = 200_000;
    private const int MaxNameLength = 40;

    [GeneratedRegex("(?is)<title[^>]*>(.*?)</title>")]
    private static partial Regex TitleTag { get; }

    [GeneratedRegex("""(?i)<meta\s+name=["']?size["']?\s+content=["']?([0-9]{2,4})\s*x\s*([0-9]{2,4})""")]
    private static partial Regex SizeTag { get; }

    /// <summary>The page in what the AI wrote, with or without words or a code fence around it.</summary>
    internal static MiniApp Read(string reply, bool wasCutOff, string? name)
    {
        int start = reply.IndexOf("<!doctype", StringComparison.OrdinalIgnoreCase);
        if (start < 0) start = reply.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        if (start < 0) throw new MiniAppException(MiniAppProblem.NoPage);
        const string endTag = "</html>";
        int end = reply.LastIndexOf(endTag, StringComparison.OrdinalIgnoreCase);
        if (end <= start || wasCutOff) throw new MiniAppException(MiniAppProblem.CutOff);
        string page = reply[start..(end + endTag.Length)];
        if (Encoding.UTF8.GetByteCount(page) > MaxPageBytes) throw new MiniAppException(MiniAppProblem.TooBig);
        var size = SizeTag.Match(page);
        int Side(int group, int usual) => size.Success ? int.Parse(size.Groups[group].ValueSpan, CultureInfo.InvariantCulture) : usual;
        return new MiniApp(Guid.NewGuid(), NameFrom(name) ?? NameFrom(TitleTag.Match(page).Groups[1].Value) ?? "Mini app", page,
            Width: Math.Clamp(Side(1, 320), 200, 900), Height: Math.Clamp(Side(2, 420), 140, 800), ChangedAt: DateTimeOffset.Now);
    }

    /// <summary>One line, not too long, and nothing when there is no letter or digit in it.</summary>
    internal static string? NameFrom(string? raw)
    {
        string line = SpokenWords.OneLine((raw ?? string.Empty).Replace("&amp;", "&", StringComparison.Ordinal));
        if (!line.EnumerateRunes().Any(SpokenWords.IsPartOfAWord)) return null;
        return char.ToUpper(line[0], CultureInfo.CurrentCulture) + SpokenWords.Start(line[1..], MaxNameLength - 1);
    }
}

public enum MiniAppProblem
{
    NoPage,
    CutOff,
    TooBig,
    DailyLimit
}

public sealed class MiniAppException(MiniAppProblem problem) : Exception(TextOf(problem))
{
    internal MiniAppProblem Problem => problem;

    /// <summary>For the window, in plain words.</summary>
    internal static string TextOf(MiniAppProblem problem) => problem switch
    {
        MiniAppProblem.NoPage => "The AI did not write an app.",
        MiniAppProblem.DailyLimit => "Today\u2019s spending limit is reached.",
        MiniAppProblem.CutOff => "The AI did not get the app finished. Try again, or ask for something smaller.",
        _ => "The app got too big. Ask for something smaller."
    };
}

/// <summary>The apps that the user keeps, one file each in the folder "Mini Apps" of Benson's own data. Only the user can read them.</summary>
public sealed class MiniAppStore(string folder)
{
    internal const int MaxKept = 100;
    private readonly object _lock = new();
    private Dictionary<Guid, MiniApp>? _kept;

    /// <summary>One was kept, changed or deleted. On any thread.</summary>
    public event Action? Changed;

    private Dictionary<Guid, MiniApp> Kept => _kept ??= Load();

    /// <summary>By name.</summary>
    public IReadOnlyList<MiniApp> All { get { lock (_lock) return [.. Kept.Values.OrderBy(static a => a.Name, StringComparer.CurrentCultureIgnoreCase)]; } }

    public bool IsKept(Guid id) { lock (_lock) return Kept.ContainsKey(id); }

    /// <summary>False when there is no room for one more, or it could not be written.</summary>
    internal bool Keep(MiniApp app)
    {
        lock (_lock)
        {
            if (!Kept.ContainsKey(app.Id) && Kept.Count >= MaxKept || !Write(app)) return false;
            Kept[app.Id] = app;
        }
        Changed?.Invoke();
        return true;
    }

    internal void Delete(Guid id)
    {
        lock (_lock)
        {
            if (!Kept.Remove(id)) return;
            try { File.Delete(FileOf(id)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke();
    }

    private string FileOf(Guid id) => Path.Combine(folder, $"{id:D}.json");

    private bool Write(MiniApp app) => PrivateFile.Write(FileOf(app.Id), stream => JsonSerializer.Serialize(stream, app));

    private Dictionary<Guid, MiniApp> Load()
    {
        var apps = new Dictionary<Guid, MiniApp>();
        try
        {
            if (!Directory.Exists(folder)) return apps;
            foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
            {
                // A broken file is no reason to lose the others.
                try
                {
                    using var stream = File.OpenRead(file);
                    if (JsonSerializer.Deserialize<MiniApp>(stream) is { Name: not null, Html: not null } app) apps.TryAdd(app.Id, app);
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return apps;
    }
}
