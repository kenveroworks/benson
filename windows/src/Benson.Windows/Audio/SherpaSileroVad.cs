using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using SherpaOnnx;

namespace Benson.Windows.Audio;

/// <summary>
/// Off-callback Sherpa-ONNX Silero neural VAD wrapper:
/// - Strictly loads ONLY from already-cached local <c>silero_vad.onnx</c> on <see cref="WarmLoadIfCached"/> (zero silent downloads).
/// - Offers explicit download via <see cref="DownloadAndLoadAsync"/> with atomic temp-file replacement.
/// - Feeds 512-sample (32 ms) 16 kHz float chunks into a bounded <see cref="Channel{T}"/> (<see cref="BoundedChannelFullMode.DropOldest"/>, capacity 8)
///   so the real-time audio capture callback never blocks.
/// - Publishes timestamps in monotonic seconds (<c>Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency</c>).
/// </summary>
public sealed class SherpaSileroVad : ISileroVad, IAsyncDisposable
{
    private const int ChunkSize = 512;
    private const int MaxAccumulatorSamples = 4096;

    private readonly object _lock = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly List<float> _accumulator = new(1024);
    private readonly Action<string>? _log;

    private bool _enabled = true;
    private bool _isReady;
    private bool _isVoiceActive;
    private float _probability;
    private double _updatedAtSeconds;
    private bool _loading;
    private bool _disposed;
    private int _resetPending;

    private VoiceActivityDetector? _vad;
    private Channel<float[]>? _channel;
    private CancellationTokenSource? _workerCts;
    private Task? _workerTask;

    public SherpaSileroVad(Action<string>? log = null)
    {
        _log = log;
    }

    public bool IsModelCachedOnDisk
    {
        get
        {
            try
            {
                var info = new FileInfo(BensonPaths.SileroVadModelPath);
                return info.Exists && info.Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsReadyForAudioTap
    {
        get
        {
            lock (_lock) return _enabled && _isReady && !_disposed;
        }
    }

    public VadSnapshot LatestSnapshot
    {
        get
        {
            lock (_lock)
            {
                return new VadSnapshot(
                    _enabled && _isReady && !_disposed,
                    _isVoiceActive,
                    _probability,
                    _updatedAtSeconds);
            }
        }
    }

    public void SetEnabled(bool enabled)
    {
        bool shouldWarm = false;
        bool shouldStop = false;

        lock (_lock)
        {
            if (_disposed) return;
            _enabled = enabled;
            if (!enabled)
            {
                _isVoiceActive = false;
                _probability = 0f;
                _accumulator.Clear();
                shouldStop = _isReady;
            }
            else if (!_isReady)
            {
                shouldWarm = true;
            }
        }

        if (shouldWarm)
        {
            WarmLoadIfCached();
        }
        else if (shouldStop)
        {
            _ = Task.Run(UnloadWorkerAsync);
        }
    }

    public void WarmLoadIfCached()
    {
        lock (_lock)
        {
            if (_disposed || !_enabled || _isReady || _loading) return;
            if (!IsModelCachedOnDisk) return;
            _loading = true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await LoadFromDiskAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                lock (_lock) _loading = false;
            }
        });
    }

    public async Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed)) return false;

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
            status?.Report("Silero VAD download cancelled.");
            return false;
        }

        try
        {
            if (Volatile.Read(ref _disposed)) return false;

            string targetPath = BensonPaths.SileroVadModelPath;
            if (!IsModelCachedOnDisk)
            {
                try
                {
                    status?.Report("Downloading Silero VAD (~1 MB)...");
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    using var handler = new HttpClientHandler { AllowAutoRedirect = false };
                    using var http = new HttpClient(handler);
                    await VoicePackFiles.SpeechDetection.FetchAsync(http, targetPath, progress: null, ct).ConfigureAwait(false);
                    status?.Report("Loading Silero VAD...");
                }
                catch (OperationCanceledException)
                {
                    status?.Report("Silero VAD download cancelled.");
                    return false;
                }
                catch (Exception ex)
                {
                    status?.Report($"Silero VAD download failed: {ex.Message}");
                    return false;
                }
            }

            lock (_lock)
            {
                if (_disposed) return false;
                _enabled = true;
            }
            bool loaded = await LoadFromDiskAsync(ct).ConfigureAwait(false);
            status?.Report(loaded ? "Silero VAD ready." : "Silero VAD failed to initialize.");
            return loaded;
        }
        finally
        {
            try { _downloadGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    public void PushAudioFloat16k(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return;

        ChannelWriter<float[]>? writer;
        List<float[]>? readyChunks = null;

        lock (_lock)
        {
            if (_disposed || !_enabled || !_isReady || _channel is null) return;
            writer = _channel.Writer;

            for (int i = 0; i < samples.Length; i++)
            {
                _accumulator.Add(samples[i]);
            }

            if (_accumulator.Count > MaxAccumulatorSamples)
            {
                int drop = _accumulator.Count - ChunkSize;
                _accumulator.RemoveRange(0, drop);
            }

            while (_accumulator.Count >= ChunkSize)
            {
                var chunk = new float[ChunkSize];
                _accumulator.CopyTo(0, chunk, 0, ChunkSize);
                _accumulator.RemoveRange(0, ChunkSize);
                readyChunks ??= new List<float[]>(2);
                readyChunks.Add(chunk);
            }
        }

        if (readyChunks is null || writer is null) return;
        for (int i = 0; i < readyChunks.Count; i++)
        {
            writer.TryWrite(readyChunks[i]);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _isVoiceActive = false;
            _probability = 0f;
            _accumulator.Clear();
        }
        Interlocked.Exchange(ref _resetPending, 1);
    }

    private async Task<bool> LoadFromDiskAsync(CancellationToken ct)
    {
        try
        {
            await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        try
        {
            lock (_lock)
            {
                if (_disposed || !_enabled) return false;
                if (_vad is not null && _isReady) return true;
            }

            string modelPath = BensonPaths.SileroVadModelPath;
            if (!File.Exists(modelPath)) return false;

            VoiceActivityDetector? created = null;
            try
            {
                var cfg = new VadModelConfig();
                cfg.SileroVad.Model = modelPath;
                // Lowered from 0.55 to 0.40 so quiet speech and trailing syllables stay active.
                // sherpa-onnx derives exit hysteresis internally (threshold - 0.15 = 0.25) and does not
                // expose separate negativeThresholdOffset or silenceThresholdForSplit config fields.
                cfg.SileroVad.Threshold = SttAudioHelpers.SileroDefaultThreshold;
                cfg.SileroVad.MinSilenceDuration = 0.0f;
                cfg.SileroVad.MinSpeechDuration = 0.08f;
                cfg.SileroVad.MaxSpeechDuration = 30.0f;
                cfg.SileroVad.WindowSize = ChunkSize;
                cfg.SampleRate = 16000;
                cfg.NumThreads = 1;
                cfg.Provider = "cpu";
                cfg.Debug = 0;

                created = new VoiceActivityDetector(cfg, 30.0f);
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Silero VAD load failed (using RMS fallback): {ex.Message}");
                created?.Dispose();
                return false;
            }

            await StopWorkerUnlockedAsync().ConfigureAwait(false);

            bool shouldAbort;
            lock (_lock)
            {
                shouldAbort = _disposed || !_enabled || ct.IsCancellationRequested;
            }
            if (shouldAbort)
            {
                created.Dispose();
                return false;
            }

            var channel = Channel.CreateBounded<float[]>(new BoundedChannelOptions(8)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
            var cts = new CancellationTokenSource();
            var workerToken = cts.Token;

            lock (_lock)
            {
                if (_disposed || !_enabled || ct.IsCancellationRequested)
                {
                    shouldAbort = true;
                }
                else
                {
                    _vad = created;
                    _channel = channel;
                    _workerCts = cts;
                    _workerTask = Task.Run(() => ConsumeLoopAsync(created, channel.Reader, workerToken), CancellationToken.None);
                    _accumulator.Clear();
                    _isVoiceActive = false;
                    _probability = 0f;
                    _updatedAtSeconds = NowSeconds();
                    _isReady = true;
                }
            }
            if (shouldAbort)
            {
                try { cts.Dispose(); } catch { }
                try { created.Dispose(); } catch { }
                return false;
            }

            return true;
        }
        finally
        {
            try { _lifecycleGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task ConsumeLoopAsync(VoiceActivityDetector vad, ChannelReader<float[]> reader, CancellationToken ct)
    {
        try
        {
            await foreach (var chunk in reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                if (ct.IsCancellationRequested) break;

                if (Interlocked.Exchange(ref _resetPending, 0) == 1)
                {
                    try { vad.Reset(); } catch { }
                }

                try
                {
                    // Pass raw high-pass-filtered 16 kHz samples so Silero sees natural amplitude
                    // rather than per-chunk gain that amplifies quiet room hiss up to 6x.
                    vad.AcceptWaveform(chunk);
                    bool detected = vad.IsSpeechDetected();
                    while (!vad.IsEmpty())
                    {
                        vad.Pop();
                    }

                    double now = NowSeconds();
                    lock (_lock)
                    {
                        if (_enabled && !_disposed)
                        {
                            _isVoiceActive = detected;
                            _probability = detected ? 0.85f : 0.05f;
                            _updatedAtSeconds = now;
                        }
                    }
                }
                catch
                {
                    // Ignore transient inference errors on individual frames.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task UnloadWorkerAsync()
    {
        try
        {
            await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            await StopWorkerUnlockedAsync().ConfigureAwait(false);
        }
        finally
        {
            try { _lifecycleGate.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task StopWorkerUnlockedAsync()
    {
        Channel<float[]>? oldChannel;
        CancellationTokenSource? oldCts;
        Task? oldTask;
        VoiceActivityDetector? oldVad;

        lock (_lock)
        {
            _isReady = false;
            _isVoiceActive = false;
            _probability = 0f;
            _accumulator.Clear();
            oldChannel = _channel;
            oldCts = _workerCts;
            oldTask = _workerTask;
            oldVad = _vad;
            _channel = null;
            _workerCts = null;
            _workerTask = null;
            _vad = null;
        }

        oldChannel?.Writer.TryComplete();
        if (oldCts is not null)
        {
            try { oldCts.Cancel(); } catch { }
        }
        if (oldTask is not null)
        {
            try { await oldTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        try { oldCts?.Dispose(); } catch { }
        try { oldVad?.Dispose(); } catch { }
    }

    private static double NowSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private bool TryMarkDisposed(out Channel<float[]>? channelToComplete, out CancellationTokenSource? ctsToCancel)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                channelToComplete = null;
                ctsToCancel = null;
                return false;
            }
            _disposed = true;
            _enabled = false;
            _isReady = false;
            _isVoiceActive = false;
            _probability = 0f;
            _accumulator.Clear();
            channelToComplete = _channel;
            ctsToCancel = _workerCts;
            return true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!TryMarkDisposed(out var channel, out var cts)) return;
        channel?.Writer.TryComplete();
        try { cts?.Cancel(); } catch { }

        try
        {
            await UnloadWorkerAsync().ConfigureAwait(false);
        }
        catch
        {
        }
        DisposeGatesSafe();
    }

    public void Dispose()
    {
        if (!TryMarkDisposed(out var channel, out var cts)) return;
        channel?.Writer.TryComplete();
        try { cts?.Cancel(); } catch { }

        if (SynchronizationContext.Current is not null)
        {
            // Avoid sync-over-async deadlock when Dispose is called on a UI thread; prefer DisposeAsync().
            _ = Task.Run(async () =>
            {
                try { await UnloadWorkerAsync().ConfigureAwait(false); } catch { }
                DisposeGatesSafe();
            });
            return;
        }

        try
        {
            Task.Run(UnloadWorkerAsync).Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
        }
        DisposeGatesSafe();
    }

    private void DisposeGatesSafe()
    {
        try { _lifecycleGate.Dispose(); } catch { }
        try { _downloadGate.Dispose(); } catch { }
    }
}
