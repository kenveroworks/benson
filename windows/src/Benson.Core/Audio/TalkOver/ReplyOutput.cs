using Benson.Core.Abstractions;

namespace Benson.Core.Audio.TalkOver;

/// <summary>
/// What Benson says, as one unbroken stream to the speakers: sentence after sentence, with silence between them. One
/// stream, because every newly opened one starts with another delay, and Benson would have to learn anew what its own
/// voice sounds like in the microphone. Tells <see cref="IReplyListener"/> every sample at the volume it is played at.
/// 48 kHz mono.
/// </summary>
public sealed class ReplyOutput(IReplyListener? listener, float volume = 1)
{
    public const int Rate = 48_000;
    /// <summary>How loud Benson is while somebody speaks over it: 18 dB less, as on the Mac.</summary>
    public const float Softly = 0.125f;
    /// <summary>Volume changes take 10 ms, or they click.</summary>
    private const float Ramp = 1f / 480;

    private readonly object _lock = new();
    private readonly Queue<(float[] Samples, Action? Done)> _queue = new();
    private int _at;
    private float _gain = 1, _target = 1;
    private double? _start;
    private long _position;
    // For the 16 kHz copy: the last samples out, and where in every three the next one is.
    private readonly float[] _tail = new float[Filter.Length - 1];
    private int _phase;

    /// <summary>A low-pass at 7.2 kHz.</summary>
    private static readonly float[] Filter = MakeFilter(61);

    /// <summary>Nothing is waiting to be played.</summary>
    public bool IsEmpty { get { lock (_lock) return _queue.Count == 0; } }

    /// <summary><paramref name="done"/> is called once the last sample has been handed over.</summary>
    public void Add(float[] samples, Action? done = null)
    {
        lock (_lock) _queue.Enqueue((samples, done));
    }

    /// <summary>Speaks much more softly, or as before again, without missing a word.</summary>
    public void SpeakSoftly(bool soft)
    {
        lock (_lock) _target = soft ? Softly : 1;
    }

    /// <summary>Silent at once.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _queue.Clear();
            _at = 0;
            _gain = _target = 1;
        }
    }

    /// <summary>The next samples for the speakers, always as many as asked for. <paramref name="now"/> in seconds.</summary>
    public void Read(Span<float> output, double now)
    {
        List<Action>? done = null;
        double start;
        lock (_lock)
        {
            output.Clear();
            int written = 0;
            while (written < output.Length && _queue.TryPeek(out var item))
            {
                int count = Math.Min(output.Length - written, item.Samples.Length - _at);
                for (int i = 0; i < count; i++)
                {
                    if (_gain != _target) _gain = _gain < _target ? Math.Min(_target, _gain + Ramp) : Math.Max(_target, _gain - Ramp);
                    output[written + i] = item.Samples[_at + i] * _gain * volume;
                }
                written += count;
                _at += count;
                if (_at < item.Samples.Length) break;
                _queue.Dequeue();
                _at = 0;
                if (item.Done is not null) (done ??= []).Add(item.Done);
            }
            _start ??= now;
            start = _start.Value + (double)_position / Rate;
            _position += output.Length;
        }
        if (listener is not null) listener.Played(Lower(output), start);
        if (done is not null) foreach (var d in done) d();
    }

    /// <summary>The same at 16 kHz.</summary>
    private float[] Lower(ReadOnlySpan<float> x)
    {
        var all = new float[_tail.Length + x.Length];
        _tail.CopyTo(all, 0);
        x.CopyTo(all.AsSpan(_tail.Length));
        var y = new List<float>(x.Length / 3 + 1);
        int i = _phase;
        for (; i < x.Length; i += 3)
        {
            float sum = 0;
            for (int k = 0; k < Filter.Length; k++) sum += Filter[k] * all[i + k];
            y.Add(sum);
        }
        _phase = i - x.Length;
        all.AsSpan(x.Length).CopyTo(_tail);
        return [.. y];
    }

    private static float[] MakeFilter(int taps)
    {
        const double cut = 7_200.0 / Rate;
        var h = new float[taps];
        for (int i = 0; i < taps; i++)
        {
            double t = i - (taps - 1) / 2.0;
            double window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (taps - 1));
            h[i] = (float)((t == 0 ? 2 * cut : Math.Sin(2 * Math.PI * cut * t) / (Math.PI * t)) * window);
        }
        float sum = h.Sum();
        for (int i = 0; i < taps; i++) h[i] /= sum;
        return h;
    }
}
