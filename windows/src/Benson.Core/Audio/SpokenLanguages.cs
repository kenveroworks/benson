using System.IO.Compression;
using System.Text.Json;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>A language of TinyASR, and the file it is in.</summary>
public sealed record SpokenLanguage(string Code, string Name, string File);

/// <summary>A file with languages: how it is downloaded, and how long it is unpacked.</summary>
public sealed record LanguageFile(string Name, PinnedFile Packed, long Size);

/// <summary>
/// The languages that can be picked when Benson does not understand one well (<c>Resources/Shared/spoken-languages.json</c>,
/// the same file on the Mac).
/// </summary>
public sealed class SpokenLanguages
{
    private static readonly Lazy<SpokenLanguages> Embedded = new(static () =>
    {
        using var stream = typeof(SpokenLanguages).Assembly.GetManifestResourceStream("Benson.Shared.spoken-languages.json")!;
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        string source = root.GetProperty("source").GetString()!;
        LanguageFile FileOf(JsonElement one)
        {
            string name = one.GetProperty("name").GetString()!;
            var packed = new PinnedFile(name + ".gz", one.GetProperty("download").GetInt64(), one.GetProperty("downloadSHA256").GetString()!, source + name + ".gz");
            return new(name, packed, one.GetProperty("size").GetInt64());
        }
        return new()
        {
            Detector = FileOf(root.GetProperty("detector")),
            Files = [.. root.GetProperty("files").EnumerateArray().Select(FileOf)],
            Languages = [.. root.GetProperty("languages").EnumerateArray()
                .Select(static l => new SpokenLanguage(l.GetProperty("code").GetString()!, l.GetProperty("name").GetString()!, l.GetProperty("file").GetString()!))]
        };
    });

    public static SpokenLanguages All => Embedded.Value;

    /// <summary>Finds the speech in the sound. Every language needs it.</summary>
    public required LanguageFile Detector { get; init; }
    public required IReadOnlyList<LanguageFile> Files { get; init; }
    public required IReadOnlyList<SpokenLanguage> Languages { get; init; }

    public SpokenLanguage? Find(string? code) => Languages.FirstOrDefault(l => l.Code == code);

    /// <summary>Everything that has to be on this computer for the language.</summary>
    public IReadOnlyList<LanguageFile> NeededFor(SpokenLanguage language) => [Detector, Files.First(f => f.Name == language.File)];

    public static bool IsThere(LanguageFile file, string folder)
    {
        try { return new FileInfo(Path.Combine(folder, file.Name)) is { Exists: true } found && found.Length == file.Size; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Unpacks a download that is the right one (<see cref="PinnedFile"/>) and puts the file in its place.</summary>
    internal static async Task UnpackAsync(string packed, LanguageFile file, string folder, CancellationToken ct)
    {
        string arriving = Path.Combine(folder, $"{file.Name}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var from = new GZipStream(File.OpenRead(packed), CompressionMode.Decompress))
            await using (var to = new FileStream(arriving, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131_072, useAsync: true))
                await from.CopyToAsync(to, ct).ConfigureAwait(false);
            if (new FileInfo(arriving).Length != file.Size) throw new InvalidDataException($"{file.Name} is not the file Benson expects.");
            File.Move(arriving, Path.Combine(folder, file.Name), overwrite: true);
        }
        finally
        {
            try { File.Delete(arriving); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Only the files that are in use stay.</summary>
    internal static void KeepOnly(IEnumerable<LanguageFile> files, string folder)
    {
        if (!Directory.Exists(folder)) return;
        var wanted = files.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (string path in Directory.GetFiles(folder).Where(p => !wanted.Contains(Path.GetFileName(p))))
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>The language picked in Settings, and its download. Until its file is here, everything stays as it was.</summary>
/// <param name="isHere">Whether the recognizer is in this build and works on this computer.</param>
public sealed class SpokenLanguageSetup(AppState state, string folder, Func<bool>? isHere = null, Func<HttpClient>? client = null)
{
    public const string Title = "Language you speak";
    public static string Detail => $"If {AssistantName.Current} doesn\u2019t understand your language well, pick it here. About 35 MB, and it stays on this computer.";
    public const string Failed = "It could not be downloaded.";
    public const string TryAgain = "Try again";

    private readonly object _lock = new();
    private CancellationTokenSource? _download;

    public bool IsOffered => isHere?.Invoke() ?? TinySpeech.IsHere;

    /// <summary>The choices: the computer's own language first, as an empty code.</summary>
    public static IEnumerable<(string Code, string Name)> Choices(SpeechLanguagePlan computer) =>
        SpokenLanguages.All.Languages.Select(static l => (l.Code, l.Name)).Prepend((string.Empty, $"Automatic ({computer.ComputerLanguageName})"));

    /// <summary>At the start: what was picked before is used, or its download goes on.</summary>
    public void Resume()
    {
        if (SpokenLanguages.All.Find(state.SpokenLanguage) is { } picked) Take(picked);
    }

    /// <summary>Shows the card when it is due, and that is once (<see cref="LanguageOffer"/>).</summary>
    public async Task OfferOnceAsync(TimeSpan? after = null, TimeSpan? shows = null)
    {
        if (!IsOffered) return;
        do await Task.Delay(after ?? LanguageOffer.After).ConfigureAwait(false);
        while (!state.HasCompletedOnboarding || state.NoteCard is not null || state.OffersNotes || !state.IsWakeListeningEnabled);
        if (state.SpokenLanguage.Length > 0 || LanguageOffer.For(state.SpeechPlan) is not { } language || state.LanguageAskedAbout == language.Code) return;
        state.LanguageAskedAbout = language.Code;
        state.OfferedLanguage = language;
        await Task.Delay(shows ?? LanguageOffer.Shows).ConfigureAwait(false);
        state.OfferedLanguage = null;
    }

    /// <summary>A button on the card.</summary>
    public async Task AnswerOfferAsync(bool isYes)
    {
        if (state.OfferedLanguage is not { } language) return;
        state.OfferedLanguage = null;
        if (!isYes) return;
        Pick(language.Code);
        await Fetching.ConfigureAwait(false);
        if (state.SpokenLanguage != language.Code) return;
        state.ShowReply(state.SpokenLanguageFailed ? LanguageOffer.NotAdded(language.Name) : LanguageOffer.Added(language.Name), 8, speak: false);
    }

    public void Pick(string code)
    {
        if (code == state.SpokenLanguage && !state.SpokenLanguageFailed) return;
        var picked = SpokenLanguages.All.Find(code);
        StopDownload();
        state.SpokenLanguage = picked?.Code ?? string.Empty;
        state.ShowSpokenLanguage(null, isFailed: false);
        state.SpokenLanguageInUse = null;
        if (picked is not null) Take(picked);
        else
        {
            TinySpeech.Shared.LetGo();
            SpokenLanguages.KeepOnly([], folder);
        }
    }

    private void StopDownload()
    {
        lock (_lock)
        {
            _download?.Cancel();
            _download = null;
        }
    }

    private void Take(SpokenLanguage language)
    {
        if (!IsOffered) return;
        var missing = SpokenLanguages.All.NeededFor(language).Where(f => !SpokenLanguages.IsThere(f, folder)).ToList();
        if (missing.Count == 0) { Use(language); return; }
        var download = new CancellationTokenSource();
        lock (_lock)
        {
            _download?.Cancel();
            _download = download;
        }
        Fetching = Task.Run(() => FetchAsync(language, missing, download.Token));
    }

    /// <summary>For tests: the download that is going on.</summary>
    internal Task Fetching { get; private set; } = Task.CompletedTask;

    private void Use(SpokenLanguage language)
    {
        SpokenLanguages.KeepOnly(SpokenLanguages.All.NeededFor(language), folder);
        state.SpokenLanguageInUse = language;
        state.ShowSpokenLanguage(null, isFailed: false);
        state.AppendLog($"Speech recognition: {TinySpeech.Name} writes {language.Name} commands");
    }

    private async Task FetchAsync(SpokenLanguage language, List<LanguageFile> missing, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var http = client?.Invoke() ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            long total = missing.Sum(static f => f.Packed.Bytes), before = 0;
            int shown = -1;
            foreach (var file in missing)
            {
                string packed = Path.Combine(folder, file.Packed.Name);
                long start = before;
                try
                {
                    await file.Packed.FetchAsync(http, packed, arrived =>
                    {
                        int percent = (int)(100 * (start + arrived) / total);
                        if (percent == shown || ct.IsCancellationRequested) return;
                        shown = percent;
                        state.ShowSpokenLanguage($"Downloading, {percent}%\u2026", isFailed: false);
                    }, ct).ConfigureAwait(false);
                    await SpokenLanguages.UnpackAsync(packed, file, folder, ct).ConfigureAwait(false);
                }
                finally
                {
                    try { File.Delete(packed); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                before += file.Packed.Bytes;
            }
            if (!ct.IsCancellationRequested) Use(language);
        }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return;
            state.AppendLog($"The speech file for {language.Name} could not be downloaded: {e.Message}");
            state.ShowSpokenLanguage(Failed, isFailed: true);
        }
    }
}
