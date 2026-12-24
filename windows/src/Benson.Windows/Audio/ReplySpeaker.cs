using System.IO;
using Benson.Core.Abstractions;
using Benson.Core.Audio.TalkOver;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Benson.Windows.Audio;

/// <summary>
/// Plays Benson's sentences through one sound output, which stays open for a while after a reply: see
/// <see cref="ReplyOutput"/>.
/// </summary>
internal sealed class ReplySpeaker : IDisposable
{
    /// <summary>From a sample being handed over to it being heard, at most.</summary>
    public const int LatencyMs = 80;
    private static readonly TimeSpan KeepOpen = TimeSpan.FromSeconds(20);

    private readonly object _lock = new();
    private readonly Func<IReplyListener?> _listener;
    private readonly float _volume;
    private readonly System.Threading.Timer _closing;
    private WaveOutEvent? _device;
    private ReplyOutput? _output;
    private TaskCompletionSource<bool>? _playing;
    private bool _isSoft, _disposed;

    public ReplySpeaker(Func<IReplyListener?> listener, float volume)
    {
        _listener = listener;
        _volume = volume;
        _closing = new System.Threading.Timer(_ => CloseIfIdle());
    }

    /// <summary>Plays one sentence, and is done once its last sample is on its way. False: it was cut off, or nothing can play.</summary>
    public Task<bool> PlayAsync(byte[] wav)
    {
        float[] samples = Samples(wav);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (samples.Length == 0) return Task.FromResult(false);
        lock (_lock)
        {
            if (_disposed) return Task.FromResult(false);
            _playing?.TrySetResult(false);
            _playing = done;
            Open().Add(samples, () => done.TrySetResult(true));
        }
        return done.Task;
    }

    /// <summary>Much more softly, or as before again.</summary>
    public void SpeakSoftly(bool soft)
    {
        lock (_lock)
        {
            _isSoft = soft;
            _output?.SpeakSoftly(soft);
        }
    }

    /// <summary>Silent at once.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _isSoft = false;
            _output?.Clear();
            _playing?.TrySetResult(false);
            _playing = null;
            _closing.Change(KeepOpen, Timeout.InfiniteTimeSpan);
        }
    }

    private ReplyOutput Open()
    {
        _closing.Change(KeepOpen, Timeout.InfiniteTimeSpan);
        if (_output is not null) return _output;
        var listener = _listener();
        listener?.OutputOpened();
        var output = new ReplyOutput(listener, _volume);
        output.SpeakSoftly(_isSoft);
        var device = new WaveOutEvent { DesiredLatency = LatencyMs, NumberOfBuffers = 2 };
        try
        {
            device.PlaybackStopped += (_, _) => Lost(device);
            device.Init(new Source(output));
            device.Play();
        }
        catch
        {
            device.Dispose();
            throw;
        }
        _device = device;
        return _output = output;
    }

    /// <summary>The output went away under a reply, as when headphones are unplugged.</summary>
    private void Lost(WaveOutEvent device)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_device, device)) return;
            Close();
        }
    }

    private void CloseIfIdle()
    {
        lock (_lock)
        {
            if (_output is { IsEmpty: false })
            {
                _closing.Change(KeepOpen, Timeout.InfiniteTimeSpan);
                return;
            }
            Close();
        }
    }

    private void Close()
    {
        var device = _device;
        _device = null;
        _output = null;
        _playing?.TrySetResult(false);
        _playing = null;
        // Not on the output's own thread, which would wait for itself.
        if (device is not null) _ = Task.Run(() => { try { device.Dispose(); } catch { } });
    }

    private static float[] Samples(byte[] wav)
    {
        using var reader = new WaveFileReader(new MemoryStream(wav, writable: false));
        ISampleProvider source = reader.ToSampleProvider();
        if (source.WaveFormat.Channels == 2) source = source.ToMono();
        if (source.WaveFormat.SampleRate != ReplyOutput.Rate) source = new WdlResamplingSampleProvider(source, ReplyOutput.Rate);
        var all = new List<float>();
        var buffer = new float[ReplyOutput.Rate / 2];
        for (int n; (n = source.Read(buffer, 0, buffer.Length)) > 0;) all.AddRange(buffer.AsSpan(0, n));
        return [.. all];
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
        _closing.Dispose();
    }

    private sealed class Source(ReplyOutput output) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(ReplyOutput.Rate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            output.Read(buffer.AsSpan(offset, count), IReplyListener.Clock);
            return count;
        }
    }
}
