using Benson.Core.Abstractions;
using Benson.Core.Audio.TalkOver;
using Benson.Core.Live;

namespace Benson.Linux.Platform.Audio;

/// <summary>
/// The voice of a live talk, as one unbroken stream (<see cref="ReplyOutput"/>) that stays open for a while after it. It knows
/// every sample it plays, so nothing has to be recorded to tell that voice from the user's.
/// </summary>
internal sealed unsafe class PulsePiecePlayer(IReplyListener listener, Action<string>? log = null) : IPiecePlayer
{
    private const int Frame = ReplyOutput.Rate / 50, BufferMs = 80;
    /// <summary>What the sound server adds on its way to the speakers is not told to anybody.</summary>
    private const int LatencyMs = BufferMs + 60;
    private const int KeepOpenMs = 20_000;

    private readonly object _lock = new();
    private readonly PiecesUnderway _underway = new(LatencyMs);
    private ReplyOutput? _output;
    private long _neededUntil;
    private bool _disposed, _cannotPlay;

    public bool Add(float[] samples, Action heard)
    {
        lock (_lock)
        {
            if (_disposed || _cannotPlay) return false;
            _neededUntil = Environment.TickCount64 + KeepOpenMs;
            if (_output is null)
            {
                var output = _output = new ReplyOutput(listener);
                new Thread(() => Run(output)) { Name = "Benson.Live", IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            }
            _underway.Add(_output, samples, heard);
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _output?.Clear();
            _underway.Forget();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _underway.Forget();
        }
    }

    private bool IsNeeded(ReplyOutput output)
    {
        lock (_lock)
        {
            if (!_disposed && (!output.IsEmpty || Environment.TickCount64 < _neededUntil)) return true;
            // What comes from here on opens it anew.
            _output = null;
            return false;
        }
    }

    private void Run(ReplyOutput output)
    {
        IntPtr stream = IntPtr.Zero;
        try
        {
            var spec = new PulseSimple.SampleSpec { format = PulseSimple.SampleS16LE, rate = ReplyOutput.Rate, channels = 1 };
            var attr = new PulseSimple.BufferAttr
            {
                maxlength = uint.MaxValue, tlength = ReplyOutput.Rate / 1_000 * BufferMs * 2, prebuf = uint.MaxValue, minreq = uint.MaxValue, fragsize = uint.MaxValue
            };
            stream = PulseSimple.pa_simple_new(null, "Benson", PulseSimple.StreamPlayback, null, "Benson live", ref spec, IntPtr.Zero, ref attr, out int error);
            if (stream == IntPtr.Zero)
            {
                log?.Invoke($"Live: no sound output, {PulseSimple.ErrorText(error)}");
                lock (_lock) _cannotPlay = true;
                return;
            }
            listener.OutputOpened();
            var samples = new float[Frame];
            var sound = new short[Frame];
            fixed (short* first = sound)
            {
                while (IsNeeded(output))
                {
                    output.Read(samples, IReplyListener.Clock);
                    for (int i = 0; i < Frame; i++) sound[i] = (short)(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
                    if (PulseSimple.pa_simple_write(stream, (byte*)first, Frame * sizeof(short), out _) < 0) return;
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            lock (_lock) _cannotPlay = true;
        }
        finally
        {
            if (stream != IntPtr.Zero) PulseSimple.pa_simple_free(stream);
            lock (_lock)
            {
                if (ReferenceEquals(_output, output))
                {
                    _output = null;
                    _underway.Lost();
                }
            }
        }
    }
}
