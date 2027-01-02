using System.Diagnostics;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Images;

public enum ImageForm { Small, Large, Full }

/// <summary>One of the images Benson has made.</summary>
/// <param name="Asked">What it shows, in the words it was asked for.</param>
/// <param name="SavedAs">Where the user has it for good.</param>
public sealed record ImagePicture(Guid Id, string Asked, string File, string? SavedAs = null)
{
    /// <summary>The model that made it, and what that one wants to get back when it is changed.</summary>
    internal string? Maker { get; init; }
    internal string? Memory { get; init; }
}

/// <summary>What the user sees of the images now.</summary>
/// <param name="Picture">Not the one from before while a new one is made.</param>
/// <param name="Title">What it shows, or what is being made.</param>
/// <param name="Note">The line under the words box.</param>
/// <param name="Hint">What stands in the empty words box.</param>
public sealed record ImageScene(bool IsShowing, ImageForm Form, ImagePicture? Picture, bool IsMaking, string? Problem, bool CanGoBack, string Title, string Note, string Hint)
{
    public const string Close = "Close", Before = "The one before", Smaller = "Smaller", Bigger = "Bigger", FullScreen = "Full screen", Save = "Save to Downloads",
        ShowSaved = "Show in its folder", TryAgain = "Try again", Send = "Change it", CannotShow = "This image can\u2019t be shown.";
}

/// <summary>
/// The images Benson makes. One shows at a time: small under the bar, large, or over the whole screen. The same as on the Mac
/// (ImageDesk.swift). Everything here may be called from any thread.
/// </summary>
public sealed class ImageDesk : IDisposable
{
    /// <summary>One image that was asked for.</summary>
    /// <param name="IsChange">About the one before it, and not a new one.</param>
    /// <param name="IsFromWallpaper">It starts from the wallpaper they have now, and the words only say what should be different.</param>
    private sealed record Order(string Words, bool IsChange, bool IsFromWallpaper)
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    /// <summary>What the desk needs from outside, so that tests can stand in for it.</summary>
    internal sealed record Means
    {
        public required Func<ImageModel?> Model { get; init; }
        public required Func<string, ImageData?, ImageModel, CancellationToken, Task<ImageData>> Send { get; init; }
        public required Func<int> KeptMinutes { get; init; }
        public required string Folder { get; init; }
        public required string Downloads { get; init; }
        /// <summary>The desktop shows the file itself, so what became the wallpaper must not go with the other images.</summary>
        public required string Wallpapers { get; init; }
        public Func<CancellationToken, Task<byte[]?>> Wallpaper { get; init; } = static _ => Task.FromResult<byte[]?>(null);
        public Func<string, bool> PutOnDesktop { get; init; } = static _ => false;
        public Action<string> Log { get; init; } = static _ => { };
        public Func<DateTime> Now { get; init; } = static () => DateTime.UtcNow;
    }

    /// <summary>So that the ones that are due go soon after the computer was asleep too.</summary>
    private static readonly TimeSpan LongestRest = TimeSpan.FromMinutes(15);

    private readonly object _lock = new();
    private readonly Means _means;
    private readonly List<Order> _making = [];
    private readonly List<ImagePicture> _earlier = [];
    private Task _work = Task.CompletedTask;
    private CancellationTokenSource _stop = new();
    private Timer? _cleaning;
    private Order? _last;
    private ImagePicture? _picture;
    private ImageForm _form;
    private string? _problem;
    private bool _isShowing, _disposed;
    /// <summary>What is being made becomes the wallpaper when it is ready.</summary>
    private bool _isForDesktop;

    /// <summary>On whichever thread changed something.</summary>
    public event Action? Changed;

    internal ImageDesk(Means means) => _means = means;

    /// <param name="downloads">The user's folder for downloads.</param>
    public ImageDesk(AppState state, ISecretStore secrets, string downloads, IWallpaper wallpaper) : this(new Means
    {
        Model = () => ImageModels.InUse(state.ImageModel, state.ProviderChoice == LLMProviderChoice.OpenAI, state.HasOpenRouterKey, state.HasOpenAIKey, state.UsesPro),
        Send = (prompt, before, model, ct) => SendAsync(state, secrets, prompt, before, model, ct),
        KeptMinutes = () => state.ImagesKeptMinutes,
        Folder = BensonPaths.ImagesDirectory,
        Downloads = downloads,
        Wallpapers = BensonPaths.WallpapersDirectory,
        Wallpaper = wallpaper.NowAsync,
        PutOnDesktop = wallpaper.Put,
        Log = state.AppendLog
    })
    {
        // What the last run left behind.
        DeleteOld();
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(AppState.ImagesKeptMinutes)) return;
            DeleteOld();
            Tell();
        };
    }

    private static async Task<ImageData> SendAsync(AppState state, ISecretStore secrets, string prompt, ImageData? before, ImageModel model, CancellationToken ct)
    {
        bool isPro = model.Provider == ImageProvider.OpenRouter && state.UsesPro;
        if (secrets.Load(isPro ? SecretAccount.Pro : model.Provider == ImageProvider.OpenRouter ? SecretAccount.OpenRouter : SecretAccount.OpenAI) is not { Length: > 0 } key) throw new ImageException(ImageProblem.NoKey);
        if (SpendingGuard.IsOverDailyLimit(state.TodaySpendUsd, state.SpendLimitTodayUsd)) throw new ImageException(ImageProblem.DailyLimit);
        long began = Stopwatch.GetTimestamp();
        var (picture, usage) = await new ImageRequest(model, key, state.EnablePrivacyShield ? PrivacyRedactor.RedactText(prompt) : prompt, before, ImageQuality.Of(state.ImageQuality)).SendAsync(ct).ConfigureAwait(false);
        state.RecordUsage(usage.InputTokens, 0, usage.OutputTokens, usage.EstimatedUsd, isPro ? BensonPro.Name : model.Provider.ToString());
        state.AppendLog($"Image: {picture.Bytes.Length / 1_024} KB from {model.Name} in {Stopwatch.GetElapsedTime(began).TotalSeconds:0} s, {SpendingGuard.FormatUsd(usage.EstimatedUsd)}");
        return picture;
    }

    public bool IsMaking { get { lock (_lock) return _making.Count > 0; } }
    public bool IsShowing { get { lock (_lock) return _isShowing; } }
    /// <summary>The one that shows, or showed last.</summary>
    public ImagePicture? Picture { get { lock (_lock) return _picture; } }
    public ImageForm Form { get { lock (_lock) return _form; } }
    /// <summary>Null when there is no key for one.</summary>
    public ImageModel? Model => _means.Model();

    public ImageScene Scene
    {
        get
        {
            int minutes = _means.KeptMinutes();
            lock (_lock)
            {
                bool isMaking = _making.Count > 0;
                var fresh = _making.FindLast(static o => !o.IsChange);
                var visible = fresh is null ? _picture : null;
                string title = !isMaking ? _picture?.Asked ?? "Image" : visible is not null ? "Changing it" : fresh?.Words ?? "Image";
                return new ImageScene(
                    _isShowing, _form, visible, isMaking, isMaking ? null : _problem, _earlier.Count > 0,
                    isMaking && title.Length > 0 ? char.ToUpperInvariant(title[0]) + title[1..] : title,
                    visible is not null ? visible.SavedAs is null ? ImageKeeping.Note(minutes) : "Saved to Downloads" : isMaking ? "This can take half a minute" : string.Empty,
                    _picture is null && !isMaking ? "What should it show?" : "What should be different?");
            }
        }
    }

    // ---------------- making ----------------

    /// <summary>Has an image made, or the one that shows changed. Asked for several, it makes one after the other.</summary>
    public void Make(string words, bool isChange, bool fromWallpaper = false)
    {
        lock (_lock)
        {
            if (_disposed) return;
            _problem = null;
            _isShowing = true;
            var order = new Order(words, isChange && !fromWallpaper, fromWallpaper);
            var (before, stop) = (_work, _stop.Token);
            _making.Add(order);
            _work = Task.Run(async () =>
            {
                await before.ConfigureAwait(false);
                await MakeNowAsync(order, stop).ConfigureAwait(false);
            }, CancellationToken.None);
        }
        Tell();
    }

    /// <summary>Not one that was stopped, also when its answer still comes.</summary>
    private bool IsWanted(Order order) => _making.Contains(order);

    private async Task MakeNowAsync(Order order, CancellationToken stop)
    {
        ImagePicture? from;
        lock (_lock)
        {
            if (!IsWanted(order)) return;
            _last = order;
            from = order.IsChange ? _picture : null;
        }
        ImagePicture? made = null;
        string? problem = null;
        bool isForDesktop;
        try
        {
            var model = _means.Model() ?? throw new ImageException(ImageProblem.NoKey);
            var start = from is null ? null : AsItWasMade(from, model);
            string words = order.Words;
            if (order.IsFromWallpaper)
            {
                start = await _means.Wallpaper(stop).ConfigureAwait(false) is { } bytes && ImageData.KindOf(bytes) is { } kind ? new ImageData(bytes, kind) : throw new ImageException(ImageProblem.NoWallpaper);
                words = $"Change this picture and keep everything else in it as it is: {words}";
                lock (_lock) if (!IsWanted(order)) return;
            }
            var reply = await _means.Send(words, start, model, stop).ConfigureAwait(false);
            lock (_lock) if (!IsWanted(order)) return;
            made = Keep(reply, order.Words, from, model.Id) ?? throw new ImageException(ImageProblem.NotKept);
        }
        catch (Exception ex) { problem = ImageRequest.Explain(ex); }
        lock (_lock)
        {
            if (!IsWanted(order))
            {
                if (made is not null) Delete(made.File);
                return;
            }
            int place = _making.IndexOf(order);
            // What was to be different in one that failed goes with it.
            int gone = 1 + (problem is null || order.IsChange ? 0 : _making.Skip(place + 1).TakeWhile(static o => o.IsChange).Count());
            _making.RemoveRange(place, gone);
            _problem = problem;
            if (problem is not null) _isForDesktop = false;
            isForDesktop = _isForDesktop && _making.Count == 0;
            if (made is not null)
            {
                if (_picture is { } last) _earlier.Add(last);
                _picture = made;
            }
        }
        if (problem is not null) _means.Log($"Image: {problem}");
        if (isForDesktop) MakeWallpaper();
        DeleteOld();
        Tell();
    }

    private void DropOrders()
    {
        // First off the list: what is stopped can end right here, and is no failure.
        _making.Clear();
        _isForDesktop = false;
        _stop.Cancel();
        _stop.Dispose();
        _stop = new CancellationTokenSource();
        _work = Task.CompletedTask;
    }

    /// <summary>The image as its maker wants it back. Another model gets only the image.</summary>
    private static ImageData? AsItWasMade(ImagePicture picture, ImageModel to)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(picture.File);
            return ImageData.KindOf(bytes) is { } kind ? new ImageData(bytes, kind, picture.Maker == to.Id ? picture.Memory : null) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What the user wrote on its card.</summary>
    public void Change(string words)
    {
        if (words.Trim() is not { Length: > 0 } clean) return;
        bool isChange;
        lock (_lock) isChange = _picture is not null || _making.Count > 0;
        Make(clean, isChange);
    }

    public void TryAgain()
    {
        Order? last;
        lock (_lock) last = _making.Count == 0 ? _last : null;
        if (last is not null) Make(last.Words, last.IsChange, last.IsFromWallpaper);
    }

    /// <summary>Nothing more is made. The card goes when there is no image on it.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            if (_making.Count == 0) return;
            DropOrders();
            if (_picture is null) _isShowing = false;
        }
        Tell();
    }

    // ---------------- what the user sees ----------------

    public void Show(ImageForm form)
    {
        lock (_lock)
        {
            if (_picture is null || _isShowing && _form == form) return;
            _form = form;
            _isShowing = true;
        }
        Tell();
    }

    /// <summary>One size smaller, and away after the smallest.</summary>
    public void Shrink()
    {
        lock (_lock)
        {
            if (_picture is not null && _form > ImageForm.Small) _form--;
            else CloseLocked();
        }
        DeleteOld();
        Tell();
    }

    public void Close()
    {
        lock (_lock) CloseLocked();
        DeleteOld();
        Tell();
    }

    private void CloseLocked()
    {
        DropOrders();
        (_isShowing, _form, _problem) = (false, ImageForm.Small, null);
    }

    /// <summary>False when there is none before it.</summary>
    public bool Back()
    {
        lock (_lock)
        {
            if (_earlier.Count == 0) return false;
            _picture = _earlier[^1];
            _earlier.RemoveAt(_earlier.Count - 1);
        }
        Tell();
        return true;
    }

    /// <summary>Into Downloads, under a name one can read. Null when that does not work.</summary>
    public string? Save()
    {
        if (Picture is not { } shown) return null;
        if (shown.SavedAs is { } there && File.Exists(there)) return there;
        string file;
        try
        {
            Directory.CreateDirectory(_means.Downloads);
            file = Free(Path.GetFileNameWithoutExtension(shown.File), Path.GetExtension(shown.File), _means.Downloads);
            File.Copy(shown.File, file);
            // The one it is copied from is only for the user's own account. Like everything else in Downloads, this one isn't.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        lock (_lock) if (_picture?.Id == shown.Id) _picture = _picture with { SavedAs = file };
        Tell();
        return file;
    }

    public enum Wallpaper { Done, WhenReady, NoImage, Refused }

    private const int WallpapersKept = 10;

    /// <summary>On the desktop of every display. One that is still being made goes there when it is ready.</summary>
    public Wallpaper MakeWallpaper()
    {
        ImagePicture? shown;
        lock (_lock)
        {
            _isForDesktop = _making.Count > 0;
            if (_isForDesktop) return Wallpaper.WhenReady;
            shown = _picture;
        }
        if (shown is null) return Wallpaper.NoImage;
        string? file = null;
        bool isTaken = false;
        try
        {
            byte[] bytes = File.ReadAllBytes(shown.File);
            file = Free(Plain(Path.GetFileNameWithoutExtension(shown.File)), Path.GetExtension(shown.File), _means.Wallpapers);
            isTaken = PrivateFile.Write(file, stream => stream.Write(bytes)) && _means.PutOnDesktop(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (!isTaken)
        {
            if (file is not null) Delete(file);
            _means.Log("Image: not taken as the wallpaper");
            return Wallpaper.Refused;
        }
        // "Undo" in the system's own settings can still go back to one of the last few.
        try
        {
            foreach (string old in Directory.GetFiles(_means.Wallpapers).Where(f => f != file).OrderByDescending(File.GetLastWriteTimeUtc).Skip(WallpapersKept - 1)) Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _means.Log("Image: it is the wallpaper now");
        return Wallpaper.Done;
    }

    /// <summary>For the model, so that it knows what "make the sky pink" is about.</summary>
    /// <param name="isLast">Nothing else was done since, so that they mean this one with "it".</param>
    public string? Note(bool isLast = false)
    {
        lock (_lock)
        {
            if (!_isShowing) return null;
            if (_making.Count > 0) return $"IMAGE: the one you were asked for (\"{Short(_making[^1].Words)}\") is still being made and shows by itself when it is ready. `kind` `wallpaper` makes it their wallpaper, and can be said now: there is nothing to wait for.";
            return _picture is null ? null
                : $"IMAGE: the user sees the image you made (\"{Short(_picture.Asked)}\") in a card under Benson's bar, which your pictures of the screen leave out. What they say about it (how it should be, its size, full screen, saving or closing it) is an `image` step with its `kind`, never `arrange_window`; `wallpaper` makes it their wallpaper.{(isLast ? " It is what you two did last: \"it\" is this image, unless they name something else." : "")}";
        }

        static string Short(string words) => words.Length > 160 ? words[..160] : words;
    }

    /// <summary>Only while they talk about it, and also while no image shows.</summary>
    public string? WallpaperNote(string said) =>
        (said.Contains("wallpaper", StringComparison.OrdinalIgnoreCase) || said.Contains("desktop", StringComparison.OrdinalIgnoreCase)) && Model is not null
            ? "WALLPAPER: `image` with `kind` `new_wallpaper` makes one from its `text`, which becomes their wallpaper by itself when it is ready. For one like the wallpaper they have now, add `path` `wallpaper`: that starts from the real picture, and `text` says only what should be different. `kind` `wallpaper` takes the image that shows."
            : null;

    /// <summary>When an image last came, was changed or was looked at in another size.</summary>
    internal long DealtWithAt => Volatile.Read(ref _dealtWithAt);
    private long _dealtWithAt;

    private void Tell()
    {
        Volatile.Write(ref _dealtWithAt, Environment.TickCount64);
        Changed?.Invoke();
    }

    // ---------------- files ----------------

    private ImagePicture? Keep(ImageData made, string asked, ImagePicture? from, string maker)
    {
        // A change keeps the name of what was changed: "make the sky pink" says nothing about what it shows.
        string name = from is null ? NameFor(asked) : Plain(Path.GetFileNameWithoutExtension(from.File));
        string file = Free(name, $".{made.FileEnding}", _means.Folder);
        return PrivateFile.Write(file, stream => stream.Write(made.Bytes))
            ? new ImagePicture(Guid.NewGuid(), from is null ? asked : $"{from.Asked}. {asked}", file) { Maker = maker, Memory = made.Memory }
            : null;
    }

    /// <summary>The first words of what was asked for, as a file name.</summary>
    internal static string NameFor(string asked)
    {
        string clean = string.Concat(asked.Select(static c => char.IsLetterOrDigit(c) || c is '\'' or '-' ? c : ' ')), name = string.Empty;
        foreach (string word in clean.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.Length + word.Length >= 48) break;
            name += (name.Length == 0 ? string.Empty : " ") + word;
        }
        // Windows keeps some names for itself, with any ending.
        if (name.Length == 0 || FileTools.IsReservedName(name)) return $"Image {name}".TrimEnd();
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>Without the number that told it from others of that name.</summary>
    private static string Plain(string name) => name.LastIndexOf(' ') is > 0 and var space && int.TryParse(name.AsSpan(space + 1), out _) ? name[..space] : name;

    private static string Free(string name, string ending, string folder)
    {
        string file = Path.Combine(folder, name + ending);
        for (int number = 2; File.Exists(file); number++) file = Path.Combine(folder, $"{name} {number}{ending}");
        return file;
    }

    private static bool Delete(string file)
    {
        try { File.Delete(file); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Deletes the ones whose time is up, but none that the user is looking at, and comes back when the next one is due.</summary>
    public void DeleteOld()
    {
        int minutes = _means.KeptMinutes();
        bool isOneGone = false;
        lock (_lock)
        {
            _cleaning?.Dispose();
            _cleaning = null;
            if (_disposed || minutes <= 0 || !Directory.Exists(_means.Folder)) return;
            var now = _means.Now();
            TimeSpan? next = null;
            foreach (string file in Files())
            {
                var left = File.GetLastWriteTimeUtc(file) + TimeSpan.FromMinutes(minutes) - now;
                if (left <= TimeSpan.Zero && !(_isShowing && _picture?.File == file) && Delete(file))
                {
                    isOneGone = true;
                    _earlier.RemoveAll(p => p.File == file);
                    if (_picture?.File == file) _picture = null;
                }
                else if (left > TimeSpan.Zero && (next is null || left < next)) next = left;
            }
            if (next is { } wait) _cleaning = new Timer(_ => DeleteOld(), null, wait < LongestRest ? wait + TimeSpan.FromSeconds(1) : LongestRest, Timeout.InfiniteTimeSpan);
        }
        if (isOneGone) Tell();

        IReadOnlyList<string> Files()
        {
            try { return Directory.GetFiles(_means.Folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _cleaning?.Dispose();
            _making.Clear();
            _stop.Cancel();
        }
    }
}
