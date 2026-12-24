using System.Diagnostics;
using Benson.Core.Abstractions;

namespace Benson.Linux.Platform.Audio;

/// <summary>
/// What the computer plays, while Benson speaks. The desktop's speech service plays past Benson, but PulseAudio and
/// PipeWire offer the sound on its way to the speakers as a recording source of its own, without any permission. It is
/// compared with the microphone and forgotten: nothing is stored. Stays open for a while after a reply, because every
/// newly opened stream runs against the microphone with another delay.
/// </summary>
internal sealed unsafe class PlayedSoundMonitor : IDisposable
{
    private const string Source = "@DEFAULT_MONITOR@";
    private const int FrameSamples = 512;
    /// <summary>Said to be this much earlier than it came in, so that it is never later than the microphone's echo of it.</summary>
    private const double Lead = 0.05;
    private const int KeepOpenMs = 20_000;

    private readonly object _lock = new();
    private readonly Func<IReplyListener?> _listener;
    private TaskCompletionSource<bool>? _opened;
    private long _neededUntil;
    private volatile bool _disposed;

    public PlayedSoundMonitor(Func<IReplyListener?> listener) => _listener = listener;

    /// <summary>Opens it, or keeps it open. False: the sound server does not offer it.</summary>
    public Task<bool> UseAsync()
    {
        lock (_lock)
        {
            _neededUntil = Environment.TickCount64 + KeepOpenMs;
            if (_disposed) return Task.FromResult(false);
            if (_opened is not null) return _opened.Task;
            _opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var opened = _opened;
            new Thread(() => Run(opened)) { Name = "Benson.PlayedSound", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            return opened.Task;
        }
    }

    private void Run(TaskCompletionSource<bool> opened)
    {
        IntPtr stream = IntPtr.Zero;
        try
        {
            var spec = new PulseSimple.SampleSpec { format = PulseSimple.SampleS16LE, rate = 16_000, channels = 1 };
            var attr = new PulseSimple.BufferAttr
            {
                maxlength = uint.MaxValue, tlength = uint.MaxValue, prebuf = uint.MaxValue, minreq = uint.MaxValue, fragsize = FrameSamples * 2
            };
            stream = PulseSimple.pa_simple_new(null, "Benson", PulseSimple.StreamRecord, Source, "Telling Benson's voice from yours", ref spec, IntPtr.Zero, ref attr, out _);
            if (stream == IntPtr.Zero) return;
            _listener()?.OutputOpened();
            opened.TrySetResult(true);
            var bytes = new byte[FrameSamples * 2];
            var samples = new float[FrameSamples];
            fixed (byte* p = bytes)
            {
                while (!_disposed && Environment.TickCount64 < Volatile.Read(ref _neededUntil))
                {
                    if (PulseSimple.pa_simple_read(stream, p, (nuint)bytes.Length, out _) < 0) break;
                    double now = IReplyListener.Clock;
                    for (int i = 0; i < FrameSamples; i++) samples[i] = (short)(p[2 * i] | p[2 * i + 1] << 8) / 32_768f;
                    _listener()?.Played(samples, now - (double)FrameSamples / 16_000 - Lead);
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            Debug.WriteLine(e);
        }
        finally
        {
            if (stream != IntPtr.Zero) PulseSimple.pa_simple_free(stream);
            lock (_lock) _opened = null;
            opened.TrySetResult(false);
        }
    }

    public void Dispose() => _disposed = true;
}
