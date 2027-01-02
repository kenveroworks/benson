using Benson.Core.Audio.TalkOver;

namespace Benson.Core.Live;

/// <summary>
/// What the live model gets to hear. While it speaks, the microphone hears its voice too, and it would stop for itself: that
/// is taken out (<see cref="TalkOverListener"/>), and only what is a person's goes through.
/// </summary>
internal sealed class LiveEar(TalkOverDetector.Weights weights)
{
    public const int Block = TalkOverListener.Block;
    /// <summary>Score from which somebody may be speaking, and below which they have stopped. As in <see cref="TalkOverSession"/>.</summary>
    private const float Speaks = 2, IsSilent = 0.5f;
    /// <summary>Blocks in a row until it counts, longer while Benson still learns what the speakers sound like: 80 and 190 ms.</summary>
    private const int Fewest = 5, FewestAtFirst = 12;
    /// <summary>Blocks of silence until it is over: 0.5 s.</summary>
    private const int End = 32;
    /// <summary>Goes along from before that, for the first word: 0.5 s.</summary>
    private const int Before = 32;
    /// <summary>The room still holds some of the voice after it ends.</summary>
    private const int EchoEnds = 8_000;

    private readonly TalkOverListener _listener = new(weights);
    private readonly List<float> _kept = [];
    private int _sincePlayed = int.MaxValue / 2;
    private bool _isFiltering;
    private int _loud, _quiet;

    public bool IsOpen { get; private set; }

    /// <summary>Both of the same stretch of time, 16 kHz.</summary>
    public float[] Hear(float[] mic, float[] played)
    {
        bool isPlaying = Array.Exists(played, static v => Math.Abs(v) > 1e-4f);
        _sincePlayed = isPlaying ? 0 : Math.Min(_sincePlayed, int.MaxValue / 2) + mic.Length;
        if (!isPlaying && _sincePlayed >= EchoEnds)
        {
            float[] whole = _isFiltering && IsOpen ? [.. _listener.Rest, .. mic] : mic;
            (_isFiltering, IsOpen, _loud, _quiet) = (false, false, 0, 0);
            _kept.Clear();
            return whole;
        }
        _isFiltering = true;
        var heard = _listener.Process(mic, played);
        var sound = new List<float>(heard.Clean.Count);
        for (int i = 0; i < heard.Scores.Count; i++)
        {
            float score = heard.Scores[i];
            var block = heard.Clean.GetRange(i * Block, Block);
            if (IsOpen)
            {
                sound.AddRange(block);
                _quiet = score > IsSilent ? 0 : _quiet + 1;
                if (_quiet >= End) (IsOpen, _loud) = (false, 0);
                continue;
            }
            if (_kept.Count > (Before - 1) * Block) _kept.RemoveRange(0, _kept.Count - (Before - 1) * Block);
            _kept.AddRange(block);
            _loud = score > Speaks ? _loud + 1 : 0;
            if (_loud >= (_listener.IsNew ? FewestAtFirst : Fewest))
            {
                (IsOpen, _quiet) = (true, 0);
                sound.AddRange(_kept);
                _kept.Clear();
            }
            else
            {
                sound.AddRange(new float[Block]);
            }
        }
        return [.. sound];
    }
}

/// <summary>Brings the microphone and what Live plays together, and hands on what the model gets to hear: 16-bit samples, 24 kHz.</summary>
internal sealed class LiveHearing
{
    /// <summary>
    /// Without the played samples for this long, nothing was played. Longer before the first ones of an answer: the sound
    /// output may only just be opening.
    /// </summary>
    private const double Patience = 0.35, PatienceAtFirst = 1.0;

    private readonly object _lock = new(), _working = new();
    private readonly Action<byte[]> _out;

    // Under _lock.
    private readonly Queue<(float[] Samples, long Position)> _inbox = new();
    private long _newest;
    private readonly ReplyReference _reference = new();
    private bool _isDeaf, _hasEcho = true;
    private long _speaksUntil;
    /// <summary>Since when its voice has been coming out of the speakers. Null: it is silent.</summary>
    private long? _speaksSince;
    private long _silence;

    // Only under _working.
    private readonly LiveEar? _ear;
    private long? _micAt;
    private readonly Resampler _faster = new(16_000, LiveMessage.Rate);

    public LiveHearing(Action<byte[]> heard) : this(TalkOverDetector.Weights.Bundled, heard) { }

    public LiveHearing(TalkOverDetector.Weights? weights, Action<byte[]> heard)
    {
        _ear = weights is null ? null : new LiveEar(weights);
        _out = heard;
    }

    /// <summary>Muted, or a question is open: the model hears silence.</summary>
    public void SetDeaf(bool isDeaf) { lock (_lock) _isDeaf = isDeaf; }

    /// <summary>With headphones the microphone does not hear what is played, so there is nothing to take out.</summary>
    public void SetHasEcho(bool hasEcho) { lock (_lock) _hasEcho = hasEcho; }

    /// <summary>
    /// Its voice begins, or is over. What is played at a moment is known a little later than what the microphone heard then. So
    /// while it speaks the microphone waits for that, or the model would hear its own first word and stop for itself.
    /// </summary>
    public void SetSpeaks(bool speaks, double seconds)
    {
        long now = ReplyReference.Position(seconds);
        lock (_lock)
        {
            if (!speaks && _speaksSince is not null) _speaksUntil = Math.Max(_speaksUntil, now);
            _speaksSince = speaks ? _speaksSince ?? now : null;
        }
    }

    /// <summary>For so many seconds the model has been given nothing but silence.</summary>
    public double SilentFor { get { lock (_lock) return _silence / 16_000.0; } }

    public void Played(float[] samples, double seconds)
    {
        lock (_lock)
        {
            if (!_hasEcho) return;
            _reference.Write(samples, ReplyReference.Position(seconds));
            if (Array.Exists(samples, static v => Math.Abs(v) > 1e-4f)) _speaksUntil = _reference.End;
        }
    }

    public void Hear(float[] samples, double seconds)
    {
        if (samples.Length == 0) return;
        lock (_lock)
        {
            long position = ReplyReference.Position(seconds);
            _inbox.Enqueue((samples, position));
            _newest = position + samples.Length;
        }
        ThreadPool.UnsafeQueueUserWorkItem(static hearing => hearing.Work(), this, preferLocal: false);
    }

    /// <summary>For tests: everything given so far has been worked through, also what waits for the played samples if this is the end.</summary>
    internal void FinishWork(bool isLast = true) => Work(isLast);

    private void Work(bool isLast = false)
    {
        lock (_working)
        {
            while (Next(isLast) is { } next)
            {
                float[] heard = _ear?.Hear(next.Mic, next.Played) ?? next.Mic;
                bool isSilent = next.IsDeaf || !Array.Exists(heard, static v => v != 0);
                lock (_lock) _silence = isSilent ? _silence + next.Mic.Length : 0;
                float[] sound = _faster.Samples(next.IsDeaf ? new float[heard.Length] : heard);
                if (sound.Length > 0) _out(Bytes(sound));
            }
        }
    }

    private (float[] Mic, float[] Played, bool IsDeaf)? Next(bool isLast)
    {
        lock (_lock)
        {
            if (!_inbox.TryPeek(out var first)) return null;
            double waited = (_newest - first.Position) / 16_000.0;
            long expected = _micAt ?? first.Position;
            // A gap in the microphone's time means it stopped; a little is only when the buffer came in.
            long from = Math.Abs(first.Position - expected) <= ReplyReference.Jitter ? expected : first.Position;
            long end = from + first.Samples.Length;
            // While it speaks, what it plays at this moment may still be on its way here.
            bool mayPlay = _hasEcho && (_speaksSince is not null || from - _speaksUntil < 16_000);
            double patience = _speaksSince > _reference.End ? PatienceAtFirst : Patience;
            if (!isLast && mayPlay && _reference.End < end && waited < patience) return null;
            _inbox.Dequeue();
            _micAt = end;
            return (first.Samples, _reference.Read(from, first.Samples.Length), _isDeaf);
        }
    }

    internal static byte[] Bytes(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), (short)(Math.Clamp(samples[i], -1f, 1f) * 32_767));
        return bytes;
    }
}
