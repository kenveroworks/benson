using System.Runtime.InteropServices;

namespace Benson.Core.Audio.TalkOver;

internal enum TalkOverEventKind
{
    /// <summary>Somebody is speaking, not yet known to whom: speak much more softly, so that they are heard.</summary>
    Lower,
    /// <summary>It was not for Benson: carry on as before.</summary>
    Raise,
    /// <summary>Stop speaking now. With IsStop: a plain "stop", which also ends a running task.</summary>
    Hush,
    /// <summary>Nothing more was asked than to be quiet.</summary>
    Quiet,
    /// <summary>The person has the floor. Their speech, from its first word, is in <see cref="TalkOverSession.TakeFloor"/>.</summary>
    TakeOver,
    /// <summary>Speech that was not for Benson has ended.</summary>
    Ignored
}

internal readonly record struct TalkOverEvent(TalkOverEventKind Kind, bool IsStop = false, string Text = "");

/// <summary>
/// Follows Benson's replies: hears somebody start to speak over one, has their words recognized, and says when Benson
/// should give way. Works on samples alone, so the tests run the very same code on files. The same as the Mac app's
/// TalkOverSession.swift.
/// </summary>
internal sealed class TalkOverSession(TalkOverDetector.Weights weights, Func<EarlybirdStream?> makeStream)
{
    private const int Block = TalkOverListener.Block;
    /// <summary>Score from which somebody may be speaking, and below which they have stopped.</summary>
    private const float Suspicion = 2;
    private const float Silence = 0.5f;
    /// <summary>Score from which it is so clearly a person that Benson lowers its voice at once.</summary>
    private const float Sure = 4;
    /// <summary>Blocks Benson stays soft while nothing says that the words are for it, and at most.</summary>
    private const int ShortSoft = 75, LongSoft = 250;
    /// <summary>Speech this many dB below the user's usual level is somebody further away: no reason to speak softly.</summary>
    private const float FarBelow = 9;
    /// <summary>Audio before that moment that belongs to the first word: 0.64 s.</summary>
    private const int Before = 40;
    /// <summary>
    /// Blocks without speech after which a sentence so far is judged as whole, and after which it is over. The detector
    /// itself holds on for a sixth of a second after a word.
    /// </summary>
    private const int Pause = 5, End = 32;
    private const int Step = EarlybirdModel.StepSamples;
    private const int Longest = 20 * 16_000;

    private sealed class Speech
    {
        public required int From;
        public required int Fed;
        /// <summary>Null while there is no recognizer: somebody speaks, and nobody knows what.</summary>
        public required EarlybirdStream? Stream;
        public required bool IsEarly;
        public float Scores;
        public int Loud, Quiet;
        public bool IsFlushed, Hushed, WasSoft;
        public IReadOnlyList<EarlybirdWord> Words = [];
        /// <summary>The loudest tenth of a second.</summary>
        public float Power;
    }

    private readonly TalkOverListener _listener = new(weights);
    // The microphone without Benson's voice, and the position of its first sample.
    private readonly List<float> _clean = [];
    private int _cleanFrom, _blocks;
    private Speech? _speech;
    /// <summary>Benson speaks softly since this block.</summary>
    private int? _softSince;
    /// <summary>How often it did so for nothing, one time after the other. Each one makes it slower to do it again.</summary>
    private int _misses;
    private readonly Queue<float> _powers = new();
    /// <summary>Where the person's words begin that have not been taken yet, once they have the floor.</summary>
    private int? _floorFrom;

    public TalkOverContext Context { get; set; } = new();
    /// <summary>Somebody seems to be speaking, and nothing is decided yet.</summary>
    public bool HearsSpeech => _speech is not null;
    public bool HasFloor => _floorFrom is not null;
    /// <summary>The echo itself was found in the microphone.</summary>
    public bool HearsItself => _listener.HearsItself;

    private TalkOverHeard? Heard => _speech is { } s
        ? new(s.Words, s.Scores / Math.Max(1, s.Loud), s.IsFlushed, s.IsEarly, Decibels(s.Power))
        : null;

    private static float Decibels(float power) => 10 * MathF.Log10(power + 1e-12f);

    /// <summary>How loud a command was, measured the same way: its loudest tenth of a second, in dB below full scale.</summary>
    public static float Level(ReadOnlySpan<short> samples)
    {
        int blocks = samples.Length / Block;
        if (blocks < 6) return -120;
        var powers = new float[blocks];
        for (int b = 0; b < blocks; b++)
        {
            foreach (short s in samples.Slice(b * Block, Block)) powers[b] += s / 32_768f * (s / 32_768f);
            powers[b] /= Block;
        }
        float top = 0;
        for (int b = 0; b + 6 <= blocks; b++) top = Math.Max(top, powers.AsSpan(b, 6).ToArray().Average());
        return Decibels(top);
    }

    public void Doubt() => _listener.Doubt();

    /// <summary>Benson has finished speaking while somebody was: they have the floor, whatever they say.</summary>
    public void GiveFloor()
    {
        if (_speech is not { } s) return;
        _floorFrom = s.From;
        _speech = null;
        _softSince = null;
        _misses = 0;
    }

    /// <summary>The person's speech since the last call, without Benson's voice.</summary>
    public float[] TakeFloor()
    {
        if (_floorFrom is not { } from) return [];
        float[] all = _clean.Skip(Math.Max(0, from - _cleanFrom)).ToArray();
        _floorFrom = _cleanFrom + _clean.Count;
        return all;
    }

    /// <summary>Back to listening for the next reply. Returns what is still on its way through the filter, as the microphone heard it.</summary>
    public float[] EndFloor()
    {
        float[] last = _floorFrom is null ? [] : [.. TakeFloor(), .. _listener.Rest];
        Forget();
        return last;
    }

    /// <summary>Benson starts to speak: what kept it from speaking softly for nothing counts a little less each time.</summary>
    public void BeginReply() => _misses = Math.Max(0, _misses - 1);

    /// <summary>Whatever was said is done with.</summary>
    public void Forget()
    {
        _speech = null;
        _softSince = null;
        _floorFrom = null;
        _cleanFrom += _clean.Count;
        _clean.Clear();
    }

    public List<TalkOverEvent> Process(ReadOnlySpan<float> mic, ReadOnlySpan<float> played)
    {
        var output = _listener.Process(mic, played);
        _clean.AddRange(output.Clean);
        var events = new List<TalkOverEvent>();
        foreach (float score in output.Scores)
        {
            _blocks++;
            _powers.Enqueue(PowerBefore(_blocks));
            if (_powers.Count > 6) _powers.Dequeue();
            if (_floorFrom is not null) continue;
            if (score > (_speech is null ? Suspicion : Silence))
            {
                if (_speech is null)
                {
                    int from = Math.Max(_cleanFrom, (_blocks - Before) * Block);
                    _speech = new Speech { From = from, Fed = from, Stream = makeStream(), IsEarly = _listener.IsNew };
                }
                if (_speech is { } s)
                {
                    s.Quiet = 0;
                    s.IsFlushed = false;
                    s.Scores += score;
                    s.Loud++;
                    s.Power = Math.Max(s.Power, _powers.Average());
                }
            }
            else if (_speech is not null)
            {
                _speech.Quiet++;
            }
            if (_speech is null) continue;
            Soften(score, events);
            Follow(events);
        }
        int extra = _clean.Count - (_speech is null && _floorFrom is null ? Before * Block : Longest);
        if (extra > 0)
        {
            _clean.RemoveRange(0, extra);
            _cleanFrom += extra;
        }
        return events;
    }

    /// <summary>
    /// Speaking more softly takes a moment and is undone as quickly, so it needs less than going quiet does: only that a
    /// person speaks, close by.
    /// </summary>
    private void Soften(float score, List<TalkOverEvent> events)
    {
        if (_speech is not { Hushed: false } s) return;
        bool isFar = Context.UsualLevel is { } usual && Decibels(s.Power) < usual - FarBelow;
        if (_softSince is { } since)
        {
            bool mayBeForBenson = !isFar && OpenMicAddressee.Assess(Heard?.Text ?? "") != OpenMicAddressee.Verdict.SideChatter;
            if (_blocks - since <= (mayBeForBenson ? LongSoft : ShortSoft)) return;
            Raise(events);
            return;
        }
        if (s.WasSoft || s.IsEarly || isFar || score <= Sure + Math.Min(_misses, 3)) return;
        _softSince = _blocks;
        s.WasSoft = true;
        events.Add(new(TalkOverEventKind.Lower));
    }

    private void Raise(List<TalkOverEvent> events)
    {
        _softSince = null;
        _misses++;
        events.Add(new(TalkOverEventKind.Raise));
    }

    /// <summary>Of the cleaned block that ends at block <paramref name="n"/>.</summary>
    private float PowerBefore(int n)
    {
        int to = n * Block - _cleanFrom, from = to - Block;
        if (from < 0 || to > _clean.Count) return 0;
        float sum = 0;
        foreach (float v in CollectionsMarshal.AsSpan(_clean)[from..to]) sum += v * v;
        return sum / Block;
    }

    /// <summary>Recognizes what has come in, and judges it.</summary>
    private void Follow(List<TalkOverEvent> events)
    {
        if (_speech is not { } s) return;
        int now = Math.Min(_blocks * Block, _cleanFrom + _clean.Count);
        bool changed = false;
        while (s.Fed + Step <= now)
        {
            var updates = s.Stream?.Feed(CollectionsMarshal.AsSpan(_clean).Slice(s.Fed - _cleanFrom, Step), includeGuess: false);
            if (updates is { Count: > 0 } && !updates[^1].Words.SequenceEqual(s.Words))
            {
                s.Words = updates[^1].Words;
                changed = true;
            }
            s.Fed += Step;
        }
        if (s.Quiet == Pause && !s.IsFlushed)
        {
            // The recognizer looks 0.4 s ahead: silence brings the last word out at once.
            s.IsFlushed = true;
            changed = true;
            var updates = s.Stream?.Feed(new float[5 * Step], includeGuess: false);
            if (updates is { Count: > 0 }) s.Words = updates[^1].Words;
        }
        bool isEnd = s.Quiet >= End || now - s.From > Longest - 2 * 16_000;
        if ((!changed && !isEnd) || Heard is not { } heard) return;
        switch (TalkOverPolicy.Judge(heard, Context))
        {
            case TalkOverVerdict.TakeOver:
                GiveFloor();
                events.Add(new(TalkOverEventKind.TakeOver));
                return;
            case TalkOverVerdict.Hush or TalkOverVerdict.Quiet:
                if (!s.Hushed) events.Add(new(TalkOverEventKind.Hush, VoiceTurnPolicy.IsExplicitStopIntent(heard.Text, Context.WakeWord)));
                s.Hushed = true;
                _softSince = null;
                // More may follow "stop": it is over once they have been silent for a while.
                if (!isEnd) return;
                Forget();
                events.Add(new(TalkOverEventKind.Quiet));
                return;
            default:
                if (!isEnd) return;
                // They asked for quiet and then said more: that is for Benson too.
                if (s.Hushed)
                {
                    GiveFloor();
                    events.Add(new(TalkOverEventKind.TakeOver));
                    return;
                }
                _speech = null;
                if (_softSince is not null) Raise(events);
                events.Add(new(TalkOverEventKind.Ignored, Text: heard.Text));
                return;
        }
    }
}
