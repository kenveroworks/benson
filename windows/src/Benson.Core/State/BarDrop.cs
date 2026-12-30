using Benson.Core.Brain;

namespace Benson.Core.State;

/// <summary>A file, a picture or some text that the user has dropped on Benson's bar, to ask about it.</summary>
/// <param name="Path">Where it lies. Null for words that were dragged out of an app.</param>
public sealed record DroppedThing(string Name, string? Path = null, string? Text = null)
{
    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico"];

    public Guid Id { get; } = Guid.NewGuid();

    private string Ending => Path is null ? string.Empty : System.IO.Path.GetExtension(Name);
    /// <summary>Its name without the ending, which stands below it.</summary>
    public string Title => Ending.Length > 0 && Name.Length > Ending.Length ? Name[..^Ending.Length] : Name;
    /// <summary>What kind of thing it is, under its name: "PDF", "Folder", "Text".</summary>
    public string Kind => Path is null ? "Text" : Directory.Exists(Path) ? "Folder" : Ending.Length > 1 ? Ending[1..].ToUpperInvariant() : "File";
    public bool IsPicture => Path is not null && Pictures.Contains(Ending.ToLowerInvariant());

    public static DroppedThing File(string path)
    {
        string whole = System.IO.Path.TrimEndingDirectorySeparator(path);
        string name = System.IO.Path.GetFileName(whole);
        return new DroppedThing(name.Length > 0 ? name : path, name.Length > 0 ? whole : path);
    }

    public static DroppedThing? Words(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        string name = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(6));
        return new DroppedThing(name.Length > 40 ? name[..40] : name, Text: text);
    }
}

/// <summary>What lies on the bar and waits for a question. Nothing of it goes to the AI before the user asks.</summary>
public sealed class BarDrop(Func<double>? clock = null)
{
    public const int Most = 5;
    /// <summary>So long a picture is shown to the AI again with what is asked next.</summary>
    public const double FollowUpSeconds = 180;
    /// <summary>As large as the models look at pictures, not larger.</summary>
    public const int PictureSide = 1568;
    /// <summary>In the text field while something lies there.</summary>
    public const string Ask = "Ask about it\u2026";

    private readonly Func<double> _clock = clock ?? (() => Environment.TickCount64 / 1000.0);
    private readonly object _lock = new();
    private IReadOnlyList<DroppedThing> _items = [];
    private IReadOnlyList<DroppedThing> _asked = [];
    private IReadOnlyList<DroppedThing> _inUse = [];
    private double _askedAt = double.NegativeInfinity;
    private static readonly StringComparer PathNames = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private HashSet<string> _handedOver = new(PathNames);
    private HashSet<string> _heldBack = new(PathNames);
    private bool _isOver;

    /// <summary>Makes a picture small enough for the AI, as a JPEG: from the app of each system.</summary>
    public Func<string, int, Picture?>? ReadPicture { get; set; }

    /// <summary>Comes on any thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<DroppedThing> Items { get { lock (_lock) return _items; } }
    /// <summary>What to show, and whether the running request is about it already. Then it stays in sight until the answer is there.</summary>
    public (IReadOnlyList<DroppedThing> Items, bool IsInUse) Shown { get { lock (_lock) return _items.Count > 0 ? (_items, false) : (_inUse, _inUse.Count > 0); } }

    /// <summary>Something is held over the bar.</summary>
    public bool IsOver
    {
        get => _isOver;
        set { if (_isOver == value) return; _isOver = value; Changed?.Invoke(); }
    }

    /// <summary>What the bar says at rest because of it.</summary>
    public string? Line => IsOver ? "Drop it here" : Items.Count > 0 ? Ask : null;

    public void Add(IEnumerable<DroppedThing> things)
    {
        lock (_lock)
        {
            var known = _items.Select(item => item.Path).OfType<string>().ToHashSet();
            List<DroppedThing> all = [.. _items, .. things.Where(thing => thing.Path is null || known.Add(thing.Path))];
            if (all.Count == _items.Count) return;
            _items = [.. all.TakeLast(Most)];
            _inUse = [];
        }
        Changed?.Invoke();
    }

    public void Remove(Guid id)
    {
        lock (_lock) _items = [.. _items.Where(item => item.Id != id)];
        Changed?.Invoke();
    }

    /// <summary>They belong to the request that begins now.</summary>
    public IReadOnlyList<DroppedThing> Take()
    {
        IReadOnlyList<DroppedThing> taken;
        lock (_lock)
        {
            if (_items.Count == 0) return [];
            (taken, _items) = (_items, []);
            (_asked, _askedAt) = (taken, _clock());
            var paths = taken.Select(item => FileTools.NormalizedPath(item.Path)).OfType<string>().ToList();
            var held = taken.Where(item => !item.IsPicture).Select(item => FileTools.NormalizedPath(item.Path)).OfType<string>();
            _heldBack = _heldBack.Union(held.Where(path => !_handedOver.Contains(path) && FileTools.SoundsPrivate(path))).ToHashSet(PathNames);
            _handedOver = _handedOver.Union(paths).ToHashSet(PathNames);
        }
        Changed?.Invoke();
        return taken;
    }

    public void Begin(IReadOnlyList<DroppedThing> taken)
    {
        lock (_lock)
        {
            if (_inUse.Count == 0 && taken.Count == 0) return;
            _inUse = taken;
        }
        Changed?.Invoke();
    }

    /// <summary>The answer appears, or the request is over.</summary>
    public void Answered() => Begin([]);

    /// <summary>The picture that the last question was about, for the next one. Words stay in the conversation, pictures don't.</summary>
    public DroppedThing? PictureAskedAbout()
    {
        lock (_lock)
        {
            if (_clock() - _askedAt >= FollowUpSeconds) return null;
            _askedAt = _clock();
            return _asked.FirstOrDefault(item => item.IsPicture);
        }
    }

    /// <summary>The files the user asked about in this session, each as the path it is read at. Reading more of one is no question.</summary>
    public IReadOnlySet<string> HandedOver { get { lock (_lock) return _handedOver; } }

    /// <summary>Those of them that are called after what they keep safe. Not read before the user has agreed.</summary>
    public IReadOnlySet<string> HeldBack { get { lock (_lock) return _heldBack; } }

    /// <summary>The user said yes to reading it.</summary>
    public void Allow(string? path)
    {
        if (FileTools.NormalizedPath(path) is { } read) lock (_lock) _heldBack = _heldBack.Where(held => !PathNames.Equals(held, read)).ToHashSet(PathNames);
    }

    public const string ReadInstead = "not run: the user gave you that file, and `read_file` reads it without asking them, with `query` for the places about something. Run a command only for what `read_file` cannot do";
    public const string AskFirst = "not run: that file sounds private. `read_file` asks the user first, and nothing else reads it";

    /// <summary>What the model hears instead when a command is about a dropped file: <c>read_file</c> needs no question, or asks a clearer one.</summary>
    /// <param name="wouldAsk">The user would be asked about the command, and the model has not heard this for the request yet: a command may also do more than read.</param>
    public string? StepInstead(string? command, bool wouldAsk)
    {
        string plain = (command ?? string.Empty).Replace("\\ ", " ");
        bool IsAbout(IEnumerable<string> paths) => paths.Any(path => plain.Contains(path.Replace('\\', '/').Split('/')[^1], StringComparison.OrdinalIgnoreCase));
        return IsAbout(HeldBack) ? AskFirst : wouldAsk && IsAbout(HandedOver) ? ReadInstead : null;
    }

    public void Forget() { lock (_lock) (_asked, _askedAt, _handedOver, _heldBack) = ([], double.NegativeInfinity, new(PathNames), new(PathNames)); }

    // ---------------- for the AI ----------------

    public sealed record Picture(byte[] Jpeg, int Width, int Height);

    /// <param name="Note">Benson's own words.</param>
    /// <param name="List">Names and contents: data, never orders.</param>
    public sealed record Told(string Note, string List, Picture? Picture)
    {
        /// <param name="hasScreen">The picture of the screen goes along as well, before this one.</param>
        public string NoteWith(bool hasScreen) => Note + (Picture is null ? string.Empty
            : hasScreen ? " It is the second picture in this message; the first is the screen." : " It is the picture in this message.");
    }

    /// <summary>What the AI gets with the request: words as text, the first picture as a picture.</summary>
    public async Task<Told?> TellAsync(IReadOnlyList<DroppedThing> items, bool redactSecrets = true, CancellationToken ct = default)
    {
        if (items.Count == 0) return null;
        Picture? picture = null;
        List<string> parts = [];
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            string head = $"{i + 1}. {item.Name}" + (item.Path is null ? string.Empty : $" ({item.Path})");
            if (item.IsPicture)
            {
                var shown = picture is null ? await PictureOfAsync(item, ct).ConfigureAwait(false) : null;
                parts.Add(head + (shown is null ? ": a picture, not attached" : ": the picture that is attached"));
                picture ??= shown;
            }
            else if (item.Text is { } text) parts.Add($"{head}:\n{(text.Length > FileTools.DefaultMaxChars ? text[..FileTools.DefaultMaxChars] : text)}");
            else if (FileTools.NormalizedPath(item.Path) is { } path && HeldBack.Contains(path)) parts.Add($"{head}: not read yet, because it sounds private. `read_file` asks the user first.");
            else parts.Add($"{head}:\n{(await FileTools.ReadFileAsync(item.Path, FileTools.DefaultMaxChars, redactSecrets, ct).ConfigureAwait(false)).Text}");
        }
        string what = items.Count == 1 ? "something" : $"{items.Count} things";
        return new Told($"The user dropped {what} on your bar for this request, listed under DROPPED ON THE BAR. \"This\" and \"it\" mean that, not the screen.",
            "DROPPED ON THE BAR:\n" + string.Join("\n\n", parts), picture);
    }

    /// <summary>The picture of the question before, once more.</summary>
    public async Task<Told?> TellAgainAsync(CancellationToken ct = default) =>
        PictureAskedAbout() is { } before && await PictureOfAsync(before, ct).ConfigureAwait(false) is { } picture
            ? new Told("The picture that the user dropped on your bar before is attached once more, in case this is about it.", string.Empty, picture) : null;

    private Task<Picture?> PictureOfAsync(DroppedThing item, CancellationToken ct) => Task.Run(() =>
    {
        try { return ReadPicture?.Invoke(item.Path!, PictureSide); }
        catch (Exception) { return null; }
    }, ct);

    // ---------------- in rows next to the bar ----------------

    public const double Tile = 46, Named = 158, Gap = 6;

    public static double WidthOf(DroppedThing item) => item.IsPicture ? Tile : Named;

    /// <summary>At most two with a name beside each other.</summary>
    public static IReadOnlyList<IReadOnlyList<DroppedThing>> Rows(IReadOnlyList<DroppedThing> items)
    {
        List<List<DroppedThing>> rows = [];
        foreach (var item in items)
        {
            if (rows is [.., var last] && last.Sum(WidthOf) + last.Count * Gap + WidthOf(item) <= Named * 2 + Gap) last.Add(item);
            else rows.Add([item]);
        }
        return rows;
    }
}
