using System.Threading.Channels;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>
/// Listens and writes down what is said, from the start of the notes to their end. The sound stays in memory only until its
/// words are written down, and nothing is said or done about them meanwhile, however long the user pauses.
/// </summary>
internal sealed class NoteTaking
{
    internal const string Unclear = "(something I couldn\u2019t make out)";

    private readonly record struct Saying(string Who, short[] Sound, TimeSpan From, TimeSpan To);

    private readonly Channel<Saying> _toWrite = Channel.CreateUnbounded<Saying>(new() { SingleReader = true });
    private readonly Func<short[], CancellationToken, Task<string>> _write;
    private readonly Func<short[], CallerVoice.Heard?>? _voiceOf;
    private readonly Func<TimeSpan> _clock;
    private readonly string _wakeWord;
    private readonly Action<NoteOrder> _ordered;
    private NoteEar[] _ears = [];
    private readonly Task _writing;
    private readonly Timer _tick;

    public NoteBook Book { get; } = new();
    public bool IsCall { get; }

    /// <param name="write">Speech recognition on the computer.</param>
    /// <param name="clock">How long the notes have been going on.</param>
    /// <param name="ordered">The user has said that it ends. Called from the writing, so it must not wait for the end.</param>
    /// <param name="voiceOf">Whose voice it is, to tell the others in a call apart.</param>
    public NoteTaking(Func<short[], CancellationToken, Task<string>> write, Func<TimeSpan> clock, string wakeWord, Action<NoteOrder> ordered, bool isCall = false,
        Func<short[], CallerVoice.Heard?>? voiceOf = null)
    {
        (_write, _clock, _wakeWord, _ordered, IsCall, _voiceOf) = (write, clock, wakeWord, ordered, isCall, voiceOf);
        _writing = Task.Run(WriteAsync);
        // Where nothing is played no sound comes in at all, and a saying would stay open until the next one.
        _tick = new(_ => { foreach (var ear in Volatile.Read(ref _ears)) ear.Tick(); }, null, 250, 250);
    }

    /// <summary>An ear for one source of sound: the microphone, or what the computer plays.</summary>
    public NoteEar Ear(string who)
    {
        var ear = new NoteEar(_clock, (sound, from, to) => _toWrite.Writer.TryWrite(new(who, sound, from, to)));
        Volatile.Write(ref _ears, [.. _ears, ear]);
        return ear;
    }

    /// <summary>Hears no more, and comes back once everything that was said until now is written down.</summary>
    public async Task<NoteBook> EndAsync()
    {
        await _tick.DisposeAsync().ConfigureAwait(false);
        foreach (var ear in _ears) ear.End();
        _toWrite.Writer.TryComplete();
        await _writing.ConfigureAwait(false);
        Book.TellOthersApart();
        return Book;
    }

    private async Task WriteAsync()
    {
        await foreach (var saying in _toWrite.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            string text = await TextOfAsync(saying.Sound).ConfigureAwait(false);
            // Only the user gives orders: somebody in the call who says "stop" does not end the notes.
            if (saying.Who == NoteBook.You)
            {
                bool isToBenson = WakeWordMatcher.StripLeadingWakeWord(text, _wakeWord) is not null;
                // In a call "stop" is said to the others, or it is one of them through the loudspeaker.
                if ((isToBenson || !IsCall) && NoteOrders.Read(text, _wakeWord) is { } order)
                {
                    _ordered(order);
                    continue;
                }
                // Said to Benson, which answers it as always. It is no part of what the user thinks aloud.
                if (isToBenson) continue;
            }
            var voice = saying.Who == NoteBook.Others ? _voiceOf?.Invoke(saying.Sound) : null;
            Book.Add(saying.Who, text, saying.From, saying.To, voice);
        }
    }

    private async Task<string> TextOfAsync(short[] sound)
    {
        for (int turn = 0; turn < 2; turn++)
        {
            try { return (await _write(sound, CancellationToken.None).ConfigureAwait(false) ?? string.Empty).Trim(); }
            catch (Exception e) when (e is not OutOfMemoryException) { /* Once more. A gap in the notes has to be seen, so it is named below. */ }
        }
        return Unclear;
    }
}

/// <summary>Cuts sound into sayings, at the pauses.</summary>
internal sealed class NoteEar(Func<TimeSpan> clock, Action<short[], TimeSpan, TimeSpan> said)
{
    private const int Rate = 16_000;
    /// <summary>Quiet that ends a saying.</summary>
    internal const double Pause = 0.7;
    /// <summary>One that has gone on for this long ends at the next breath, and at <see cref="Longest"/> in any case: recognition gets worse with more.</summary>
    internal const double Long = 12, Breath = 0.25, Longest = 18;
    /// <summary>What was heard just before the first loud moment belongs to it.</summary>
    private const double Before = 0.3;
    /// <summary>Less than this is a click or a cough.</summary>
    private const double Shortest = 0.16;

    private readonly Lock _lock = new();
    private readonly RmsHysteresisVad _speech = new();
    private readonly List<short> _sound = [];
    private bool _isSaying, _hasEnded;
    private double _spokeAt, _spoke, _heardAt;

    /// <summary>The next piece of sound, mono at 16 kHz.</summary>
    public void Hear(ReadOnlySpan<short> sound)
    {
        lock (_lock)
        {
            if (_hasEnded || sound.IsEmpty) return;
            double now = clock().TotalSeconds;
            _heardAt = now;
            _speech.Update(Loudness(sound), silero: null, now);
            _sound.AddRange(sound);
            if (_speech.IsFrameSpeech)
            {
                (_isSaying, _spokeAt) = (true, now);
                _spoke += sound.Length / (double)Rate;
            }
            if (!_isSaying)
            {
                int most = (int)(Before * Rate);
                if (_sound.Count > most) _sound.RemoveRange(0, _sound.Count - most);
                return;
            }
            double length = _sound.Count / (double)Rate, quiet = now - _spokeAt;
            if (quiet >= Pause || (length >= Long && quiet >= Breath) || length >= Longest) Cut(now);
        }
    }

    /// <summary>Time goes by without sound.</summary>
    public void Tick()
    {
        lock (_lock)
        {
            double now = clock().TotalSeconds;
            if (_isSaying && !_hasEnded && now - _heardAt >= Pause) Cut(_heardAt);
        }
    }

    /// <summary>What is being said at this moment is a saying too.</summary>
    public void End()
    {
        lock (_lock)
        {
            if (_hasEnded) return;
            if (_isSaying) Cut(clock().TotalSeconds);
            _hasEnded = true;
            _sound.Clear();
        }
    }

    private void Cut(double now)
    {
        if (_spoke >= Shortest) said([.. _sound], TimeSpan.FromSeconds(Math.Max(0, now - _sound.Count / (double)Rate)), TimeSpan.FromSeconds(now));
        _sound.Clear();
        (_isSaying, _spoke) = (false, 0);
    }

    private static float Loudness(ReadOnlySpan<short> sound)
    {
        double sum = 0;
        foreach (short s in sound) sum += (double)s * s;
        return (float)(Math.Sqrt(sum / sound.Length) / 32_768);
    }
}
