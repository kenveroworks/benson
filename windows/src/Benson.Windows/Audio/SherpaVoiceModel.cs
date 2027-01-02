using System.IO;
using System.Net.Http;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using SherpaOnnx;

namespace Benson.Windows.Audio;

/// <summary>
/// WeSpeaker ResNet34 over sherpa-onnx: 256 numbers for a voice, about 30 ms for two seconds of speech on one core. It comes
/// with the voice pack. The Mac app uses the same model for Voice ID.
/// </summary>
public sealed class SherpaVoiceModel(Action<string>? log = null) : IVoiceModel
{
    private readonly object _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile SpeakerEmbeddingExtractor? _model;
    private bool _disposed;

    private static bool IsOnDisk => File.Exists(BensonPaths.VoiceModelPath);

    public bool IsInstalled => IsReady || IsOnDisk;

    /// <summary>Never waits for a voice that is being compared: the thread that takes in the sound asks this.</summary>
    public bool IsReady => _model is not null;

    public void WarmLoadIfCached()
    {
        if (IsOnDisk && !IsReady) _ = Task.Run(() => LoadAsync(CancellationToken.None));
    }

    public async Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default)
    {
        if (IsOnDisk) return await LoadAsync(ct).ConfigureAwait(false);
        try
        {
            status?.Report("Downloading voice model (~26 MB)...");
            Directory.CreateDirectory(Path.GetDirectoryName(BensonPaths.VoiceModelPath)!);
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler);
            await VoicePackFiles.VoiceModel.FetchAsync(http, BensonPaths.VoiceModelPath, progress: null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            status?.Report("Voice model download cancelled.");
            return false;
        }
        catch (Exception ex)
        {
            status?.Report($"Voice model download failed: {ex.Message}");
            return false;
        }
        return await LoadAsync(ct).ConfigureAwait(false);
    }

    private async Task<bool> LoadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsReady) return true;
            var config = new SpeakerEmbeddingExtractorConfig { Model = BensonPaths.VoiceModelPath, NumThreads = 1, Provider = "cpu", Debug = 0 };
            var loaded = SherpaLibrary.Voices(config);
            lock (_lock)
            {
                if (!_disposed && loaded.Dim > 0) { _model = loaded; return true; }
            }
            loaded.Dispose();
            return false;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Voice model did not load: {ex.Message}");
            return false;
        }
        finally { _gate.Release(); }
    }

    public float[]? VoiceOf(ReadOnlySpan<short> pcm16k)
    {
        var samples = new float[pcm16k.Length];
        for (int i = 0; i < samples.Length; i++) samples[i] = pcm16k[i] / 32_768f;
        lock (_lock)
        {
            if (_model is null) return null;
            try
            {
                using var stream = _model.CreateStream();
                stream.AcceptWaveform(16_000, samples);
                stream.InputFinished();
                return _model.IsReady(stream) ? _model.Compute(stream) : null;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Voice model failed: {ex.Message}");
                return null;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _model?.Dispose();
            _model = null;
        }
    }
}
