using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using SherpaOnnx;

namespace Benson.Windows.Audio;

/// <summary>
/// Offline Sherpa-ONNX Parakeet TDT 0.6B v3 (int8) speech-to-text engine:
/// - Deduplicated lazy load so concurrent warm-loads and transcriptions share one model allocation.
/// - Deferred unload while <c>_activeTranscriptions &gt; 0</c> so inference never tears down mid-decode.
/// - 99.5th-percentile AGC + soft clipping, minimum padding (18,400 samples), 1,600 trailing silence, and 240,000-sample cap.
/// - Explicit download via <see cref="DownloadModelAsync"/> (never downloads silently).
/// </summary>
public sealed class SherpaParakeetStt : IParakeetStt
{
    private readonly record struct ModelSpec(ParakeetModelChoice Choice, int FeatureDim, string ShortName);

    private static ModelSpec GetSpec(ParakeetModelChoice choice) => choice == ParakeetModelChoice.EnglishV2
        ? new(ParakeetModelChoice.EnglishV2, 128, "Parakeet v2")
        : new(ParakeetModelChoice.MultilingualV3, 128, "Parakeet v3");

    private const int MinInputSamples = 3_200;
    private const int MinPaddedSamples = 18_400;
    private const int TrailingSilenceSamples = 1_600;
    /// <summary>Longer than the recording kept, so a long command is heard whole.</summary>
    private const int MaxSamples = 600_000;

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly Action<string>? _log;

    private ParakeetModelChoice _activeChoice = ParakeetModelChoice.EnglishV2;
    private ParakeetModelChoice? _loadedChoice;
    private ParakeetModelChoice? _activeLoadChoice;
    private OfflineRecognizer? _recognizer;
    private Task<OfflineRecognizer?>? _activeLoadTask;
    private ulong _loadGeneration;
    private int _activeTranscriptions;
    private bool _pendingUnload;
    private readonly Dictionary<ParakeetModelChoice, bool> _downloadedCache = [];
    private string? _lastLoggedError;
    private bool _disposed;

    public SherpaParakeetStt(Action<string>? log = null)
    {
        _log = log;
    }

    public ParakeetModelChoice ActiveModelChoice
    {
        get { lock (_stateLock) return _activeChoice; }
    }

    public void SetActiveModelChoice(ParakeetModelChoice choice)
    {
        OfflineRecognizer? toDispose = null;
        lock (_stateLock)
        {
            if (_disposed || _activeChoice == choice) return;
            _activeChoice = choice;
            _downloadedCache.Remove(choice);
            if (_activeLoadChoice != choice)
            {
                _loadGeneration++;
                _activeLoadTask = null;
                _activeLoadChoice = null;
            }
            if (_recognizer is not null && _loadedChoice != choice)
            {
                if (_activeTranscriptions > 0)
                {
                    _pendingUnload = true;
                }
                else
                {
                    _pendingUnload = false;
                    toDispose = _recognizer;
                    _recognizer = null;
                    _loadedChoice = null;
                }
            }
        }
        if (toDispose is not null)
        {
            try { toDispose.Dispose(); } catch { }
        }
    }

    public bool IsModelChoiceDownloaded(ParakeetModelChoice choice)
    {
        lock (_stateLock)
        {
            if (_downloadedCache.TryGetValue(choice, out bool cached)) return cached;
        }
        bool exists = CheckModelsExistOnDisk(choice);
        lock (_stateLock)
        {
            _downloadedCache[choice] = exists;
        }
        return exists;
    }

    public bool IsModelDownloaded => IsModelChoiceDownloaded(ActiveModelChoice);

    public bool IsLoadedInRam
    {
        get
        {
            lock (_stateLock) return _recognizer is not null && _loadedChoice == _activeChoice && !_pendingUnload && !_disposed;
        }
    }

    public async Task<bool> WarmLoadIfInstalledAsync(CancellationToken ct = default)
    {
        if (!IsModelDownloaded) return false;
        var rec = await EnsureLoadedAsync(ct).ConfigureAwait(false);
        return rec is not null;
    }

    public async Task<bool> DownloadModelAsync(IProgress<string>? status = null, CancellationToken ct = default)
    {
        try
        {
            await _downloadGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            status?.Report("Parakeet download cancelled.");
            return false;
        }

        ModelSpec spec = GetSpec(ActiveModelChoice);
        string modelsDir = BensonPaths.ModelsDirectory;
        string stagingDir = Path.Combine(modelsDir, $".staging-{Guid.NewGuid():N}");
        try
        {
            if (_disposed) return false;
            if (CheckModelsExistOnDisk(spec.Choice))
            {
                lock (_stateLock) _downloadedCache[spec.Choice] = true;
                status?.Report($"{spec.ShortName} already installed.");
                return true;
            }

            Directory.CreateDirectory(stagingDir);
            status?.Report($"Downloading {spec.ShortName} int8 ({spec.Choice.ApproxDownloadLabel()})...");
            var files = VoicePackFiles.For(spec.Choice);
            long all = files.Sum(f => f.Bytes), before = 0, reportedAt = Environment.TickCount64;
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler);
            foreach (var file in files)
            {
                await file.FetchAsync(http, Path.Combine(stagingDir, file.Name), arrived =>
                {
                    if (Environment.TickCount64 - reportedAt < 350) return;
                    reportedAt = Environment.TickCount64;
                    status?.Report(string.Format(
                        CultureInfo.InvariantCulture, "Downloading Parakeet... {0}% ({1:F0}/{2:F0} MB)",
                        (before + arrived) * 100 / all, (before + arrived) / 1048576.0, all / 1048576.0));
                }, ct).ConfigureAwait(false);
                before += file.Bytes;
            }

            string targetDir = BensonPaths.ParakeetModelDirectoryFor(spec.Choice);
            string? backupDir = null;
            if (Directory.Exists(targetDir))
            {
                backupDir = Path.Combine(modelsDir, $".backup-{Guid.NewGuid():N}");
                Directory.Move(targetDir, backupDir);
            }
            try
            {
                Directory.Move(stagingDir, targetDir);
            }
            catch
            {
                if (backupDir is not null && Directory.Exists(backupDir) && !Directory.Exists(targetDir))
                {
                    try { Directory.Move(backupDir, targetDir); } catch { }
                }
                throw;
            }
            finally
            {
                if (backupDir is not null && Directory.Exists(backupDir))
                {
                    try { Directory.Delete(backupDir, recursive: true); } catch { }
                }
            }

            bool ok = CheckModelsExistOnDisk(spec.Choice);
            lock (_stateLock) _downloadedCache[spec.Choice] = ok;
            status?.Report(ok
                ? $"{spec.ShortName} ready."
                : $"{spec.ShortName} download failed.");
            return ok;
        }
        catch (OperationCanceledException)
        {
            status?.Report($"{spec.ShortName} download cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            bool exists = CheckModelsExistOnDisk(spec.Choice);
            lock (_stateLock) _downloadedCache[spec.Choice] = exists;
            status?.Report($"{spec.ShortName} download failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
            try { _downloadGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public Task UnloadFromMemoryAsync()
    {
        OfflineRecognizer? toDispose = null;
        lock (_stateLock)
        {
            _loadGeneration++;
            _activeLoadTask = null;
            _activeLoadChoice = null;
            if (_activeTranscriptions > 0)
            {
                _pendingUnload = true;
                return Task.CompletedTask;
            }
            _pendingUnload = false;
            toDispose = _recognizer;
            _recognizer = null;
            _loadedChoice = null;
        }

        if (toDispose is not null)
        {
            try { toDispose.Dispose(); } catch { }
        }
        return Task.CompletedTask;
    }

    public void RemoveDownloadedModel()
    {
        ParakeetModelChoice choice = ActiveModelChoice;
        _ = UnloadFromMemoryAsync();
        try
        {
            string dir = BensonPaths.ParakeetModelDirectoryFor(choice);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
        }
        lock (_stateLock)
        {
            _downloadedCache[choice] = CheckModelsExistOnDisk(choice);
        }
    }

    public async Task<string> TranscribePcm16Async(short[] pcm16k, string wakeWord = "benson", CancellationToken ct = default) =>
        CloudSttClient.CleanCloudTranscript((await TranscribeWordsAsync(pcm16k, ct).ConfigureAwait(false)).Text, wakeWord);

    public async Task<HeardSpeech> TranscribeWordsAsync(short[] pcm16k, CancellationToken ct = default)
    {
        if (pcm16k is null || pcm16k.Length < MinInputSamples || !IsModelDownloaded)
        {
            return HeardSpeech.Nothing;
        }

        var recognizer = await AcquireForTranscriptionAsync(ct).ConfigureAwait(false);
        if (recognizer is null)
        {
            return HeardSpeech.Nothing;
        }

        try
        {
            float[] prepared = PrepareAudioForParakeet(pcm16k);
            if (prepared.Length == 0) return HeardSpeech.Nothing;

            var heard = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                using var stream = recognizer.CreateStream();
                stream.AcceptWaveform(16000, prepared);
                recognizer.Decode(stream);
                var result = stream.Result;
                return new HeardSpeech(
                    CloudSttClient.CleanCloudTranscript(result.Text ?? string.Empty, string.Empty),
                    RecognizedWord.FromTokens(result.Tokens, result.Timestamps, RecognizedWord.LengthsFromJson(ResultJson(stream))));
            }, ct).ConfigureAwait(false);

            if (heard.Text.Length > 0)
            {
                lock (_stateLock) _lastLoggedError = null;
            }
            return heard;
        }
        catch (OperationCanceledException)
        {
            return HeardSpeech.Nothing;
        }
        catch (Exception ex)
        {
            LogErrorOnce("Parakeet decode failed (falling back)", ex);
            return HeardSpeech.Nothing;
        }
        finally
        {
            ReleaseAfterTranscription();
        }
    }

    /// <summary>
    /// The result as the library writes it. The package's own Durations (1.12.20) reads the wrong place in memory and gives
    /// nonsense; here they are right.
    /// </summary>
    private static string? ResultJson(OfflineStream stream)
    {
        IntPtr json = SherpaOnnxGetOfflineStreamResultAsJson(stream.Handle);
        if (json == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(json); }
        finally { SherpaOnnxDestroyOfflineStreamResultJson(json); }
    }

    [DllImport("sherpa-onnx-c-api")]
    private static extern IntPtr SherpaOnnxGetOfflineStreamResultAsJson(IntPtr stream);

    [DllImport("sherpa-onnx-c-api")]
    private static extern void SherpaOnnxDestroyOfflineStreamResultJson(IntPtr json);

    private async Task<OfflineRecognizer?> AcquireForTranscriptionAsync(CancellationToken ct)
    {
        while (true)
        {
            lock (_stateLock)
            {
                if (_disposed) return null;
                if (_recognizer is not null && _loadedChoice == _activeChoice)
                {
                    _pendingUnload = false;
                    _activeTranscriptions++;
                    return _recognizer;
                }
            }

            var loaded = await EnsureLoadedAsync(ct).ConfigureAwait(false);
            if (loaded is null) return null;
        }
    }

    private void ReleaseAfterTranscription()
    {
        OfflineRecognizer? toDispose = null;
        lock (_stateLock)
        {
            _activeTranscriptions = Math.Max(0, _activeTranscriptions - 1);
            if ((_pendingUnload || _disposed) && _activeTranscriptions == 0)
            {
                _pendingUnload = false;
                toDispose = _recognizer;
                _recognizer = null;
                _loadedChoice = null;
            }
        }
        if (toDispose is not null)
        {
            try { toDispose.Dispose(); } catch { }
        }
    }

    private async Task<OfflineRecognizer?> EnsureLoadedAsync(CancellationToken ct)
    {
        OfflineRecognizer? toDispose = null;
        Task<OfflineRecognizer?>? loadTask = null;
        while (loadTask is null)
        {
            lock (_stateLock)
            {
                if (_disposed) return null;
                ModelSpec spec = GetSpec(_activeChoice);
                _pendingUnload = false;
                if (_recognizer is not null && _loadedChoice == spec.Choice) return _recognizer;
                if (_recognizer is not null && _loadedChoice != spec.Choice)
                {
                    if (_activeTranscriptions > 0)
                    {
                        _pendingUnload = true;
                    }
                    else
                    {
                        toDispose = _recognizer;
                        _recognizer = null;
                        _loadedChoice = null;
                    }
                }
                if (_recognizer is null)
                {
                    if (_activeLoadTask is not null && _activeLoadChoice == spec.Choice)
                    {
                        loadTask = _activeLoadTask;
                    }
                    else
                    {
                        _loadGeneration++;
                        ulong gen = _loadGeneration;
                        _activeLoadChoice = spec.Choice;
                        loadTask = Task.Run(() => CreateRecognizer(gen, spec));
                        _activeLoadTask = loadTask;
                    }
                }
            }
            if (loadTask is null)
                await Task.Delay(25, ct).ConfigureAwait(false);
        }
        if (toDispose is not null)
        {
            try { toDispose.Dispose(); } catch { }
        }

        try
        {
            return await loadTask.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private OfflineRecognizer? CreateRecognizer(ulong expectedGeneration, ModelSpec spec)
    {
        OfflineRecognizer? created = null;
        try
        {
            string dir = BensonPaths.ParakeetModelDirectoryFor(spec.Choice);
            if (!CheckModelsExistOnDisk(spec.Choice))
            {
                lock (_stateLock)
                {
                    _downloadedCache[spec.Choice] = false;
                    if (_loadGeneration == expectedGeneration)
                    {
                        _activeLoadTask = null;
                        _activeLoadChoice = null;
                    }
                }
                return null;
            }

            var cfg = new OfflineRecognizerConfig();
            cfg.FeatConfig.SampleRate = 16000;
            // Both parakeet-tdt-0.6b-v2 and v3 FastConformer expect 128 log-mel filterbank bins.
            cfg.FeatConfig.FeatureDim = spec.FeatureDim;
            cfg.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder.int8.onnx");
            cfg.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder.int8.onnx");
            cfg.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner.int8.onnx");
            cfg.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
            cfg.ModelConfig.ModelType = "nemo_transducer";
            cfg.ModelConfig.NumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            cfg.ModelConfig.Provider = "cpu";
            cfg.ModelConfig.Debug = 0;
            cfg.DecodingMethod = "greedy_search";

            created = SherpaLibrary.Recognizer(cfg);
            bool keep;
            OfflineRecognizer? displaced = null;
            lock (_stateLock)
            {
                keep = !_disposed && _loadGeneration == expectedGeneration && _activeChoice == spec.Choice;
                if (keep)
                {
                    if (_recognizer is not null && _activeTranscriptions == 0)
                        displaced = _recognizer;
                    _recognizer = created;
                    _loadedChoice = spec.Choice;
                    _activeLoadTask = null;
                    _activeLoadChoice = null;
                    _lastLoggedError = null;
                }
            }
            if (displaced is not null)
            {
                try { displaced.Dispose(); } catch { }
            }

            if (!keep)
            {
                created.Dispose();
                return null;
            }
            return created;
        }
        catch (Exception ex)
        {
            LogErrorOnce($"{spec.ShortName} load failed (falling back)", ex);
            try { created?.Dispose(); } catch { }
            lock (_stateLock)
            {
                if (_loadGeneration == expectedGeneration)
                {
                    _activeLoadTask = null;
                    _activeLoadChoice = null;
                }
            }
            return null;
        }
    }

    private void LogErrorOnce(string prefix, Exception ex)
    {
        if (_log is null) return;
        string msg = $"{prefix}: {ex.Message}";
        bool shouldEmit;
        lock (_stateLock)
        {
            shouldEmit = !string.Equals(_lastLoggedError, msg, StringComparison.Ordinal);
            if (shouldEmit) _lastLoggedError = msg;
        }
        if (shouldEmit)
        {
            try { _log(msg); } catch { }
        }
    }

    private static float[] PrepareAudioForParakeet(short[] pcm16k) =>
        SttAudioHelpers.PrepareParakeetAudio(pcm16k, MinPaddedSamples, TrailingSilenceSamples, MaxSamples);

    private static bool CheckModelsExistOnDisk(ParakeetModelChoice choice) =>
        BensonPaths.IsParakeetModelInstalled(choice);

    public void Dispose()
    {
        OfflineRecognizer? toDispose = null;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _loadGeneration++;
            _activeLoadTask = null;
            _activeLoadChoice = null;
            if (_activeTranscriptions == 0)
            {
                toDispose = _recognizer;
                _recognizer = null;
                _loadedChoice = null;
            }
            else
            {
                _pendingUnload = true;
            }
        }
        try { toDispose?.Dispose(); } catch { }
        _downloadGate.Dispose();
    }
}
