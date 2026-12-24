using System.Runtime.InteropServices;

namespace Benson.Core.Audio.TalkOver;

/// <summary>
/// Hears a person over Benson's own voice. Fed the microphone and what Benson plays of the same stretch of time, 16
/// kHz: finds how far the microphone runs behind, takes Benson's voice out with <see cref="EchoPathFilter"/>, and lets
/// <see cref="TalkOverDetector"/> say when somebody speaks. The same as the Mac app's TalkOverListener.swift.
/// </summary>
internal sealed class TalkOverListener
{
    public const int Block = EchoPathFilter.Block;
    /// <summary>The filter starts this much before the delay found, for the sound that takes a shorter way.</summary>
    private const int Margin = 160;
    private const float SharpEnough = 12;
    /// <summary>This much of Benson's voice played and none of it in the microphone: headphones, or a speaker elsewhere.</summary>
    public const int NoEchoAfter = 40_000;
    private const int Keep = EchoDelayFinder.Window + 6_400;

    /// <summary>
    /// Clean: the microphone without Benson's voice, in whole blocks; comes late until the delay is known (up to 2.5 s the
    /// first time, never after). Scores: one per block.
    /// </summary>
    public sealed class Output
    {
        public readonly List<float> Clean = [];
        public readonly List<float> Scores = [];
    }

    private readonly TalkOverDetector.Weights _weights;
    private TalkOverDetector _detector;
    private EchoPathFilter _filter = new();
    private TalkOverMask _mask = new();
    /// <summary>Blocks out of the filter that wait for the network, which looks this far ahead.</summary>
    private Queue<float[]> _waiting;
    private readonly List<float> _mic = [], _played = [];
    private int _done, _sinceLook, _loudPlayed;
    private int? _otherLag;
    /// <summary>Sound of Benson's the filter has learned from.</summary>
    private int _learned;

    public TalkOverListener(TalkOverDetector.Weights weights)
    {
        _weights = weights;
        _detector = new TalkOverDetector(weights);
        _waiting = Silence();
    }

    /// <summary>Null until it is known.</summary>
    public int? Lag { get; private set; }
    /// <summary>The echo itself was heard, so <see cref="Lag"/> is more than a guess.</summary>
    public bool HearsItself { get; private set; }
    /// <summary>The filter has heard too little of Benson yet to take all of it out.</summary>
    public bool IsNew => _learned < 48_000;
    /// <summary>How far Clean runs behind the microphone, in blocks: the network's look ahead and the mask's overlap.</summary>
    private int Delay => _weights.Ahead + 1;

    private Queue<float[]> Silence() => new(Enumerable.Range(0, _weights.Ahead).Select(_ => new float[Block]));

    /// <summary>The two streams may run differently against each other from now on: what was learned is not to be relied on.</summary>
    public void Doubt() => _learned = 0;

    public Output Process(ReadOnlySpan<float> mic, ReadOnlySpan<float> played)
    {
        _mic.AddRange(mic);
        _played.AddRange(played);
        _sinceLook += mic.Length;
        float level = 0;
        foreach (float v in played) level += v * v;
        if (played.Length > 0 && level / played.Length > 1e-6f) _loudPlayed += played.Length;
        if (_sinceLook >= (HearsItself ? 16_000 : 4_000) && _mic.Count >= 12_000 && _loudPlayed >= 8_000)
        {
            _sinceLook = 0;
            Look();
        }
        if (Lag is null && _loudPlayed >= NoEchoAfter) Begin(0);
        // Nothing of Benson's to wait for.
        var output = Lag is null && _loudPlayed > 0 ? new Output() : Drain();
        int extra = Math.Min(_done, _mic.Count - Keep);
        if (extra > 0)
        {
            _mic.RemoveRange(0, extra);
            _played.RemoveRange(0, extra);
            _done -= extra;
        }
        return output;
    }

    /// <summary>
    /// What the microphone heard that is not in Clean yet, as it is: for going back to the microphone itself once Benson
    /// is silent, without losing or repeating anything.
    /// </summary>
    public float[] Rest => _mic.Skip(Math.Max(0, _done - Delay * Block)).ToArray();

    private Output Drain()
    {
        var output = new Output();
        var re = new float[EchoPathFilter.Bins];
        var im = new float[EchoPathFilter.Bins];
        var power = new float[EchoPathFilter.Bins];
        while (_done + Block <= _mic.Count)
        {
            var mic = CollectionsMarshal.AsSpan(_mic).Slice(_done, Block);
            float[] own = Piece(_done);
            var b = _filter.Process(mic, own);
            if (own.Any(v => Math.Abs(v) > 1e-3f)) _learned += Block;
            EchoPathFilter.ForwardOfBlock(mic, re, im);
            EchoPathFilter.Power(re, im, power);
            var r = _detector.Judge(power, b, _learned);
            output.Scores.Add(r.Score);
            _waiting.Enqueue(b.Clean);
            output.Clean.AddRange(_mask.Apply(r.Gains, _waiting.Dequeue()));
            _done += Block;
        }
        return output;
    }

    private float[] Piece(int start)
    {
        var piece = new float[Block];
        int from = start - (Lag ?? 0);
        for (int i = Math.Max(0, -from); i < Block; i++) piece[i] = _played[from + i];
        return piece;
    }

    private void Look()
    {
        int n = Math.Min(_mic.Count, EchoDelayFinder.Window);
        var found = EchoDelayFinder.Find(CollectionsMarshal.AsSpan(_mic)[^n..], CollectionsMarshal.AsSpan(_played)[^n..]);
        if (found is not { } f || f.Sharpness < SharpEnough) return;
        int lag = Math.Max(0, f.Lag - Margin);
        if (Lag is not { } old || !HearsItself)
        {
            HearsItself = true;
            Begin(lag);
            return;
        }
        // Within the filter's reach it follows by itself. Outside it, twice in a row: the output has changed.
        if (lag >= old - Margin / 2 && lag <= old + 1_600)
        {
            _otherLag = null;
            return;
        }
        if (_otherLag is { } other && Math.Abs(other - lag) < 160)
        {
            _otherLag = null;
            Begin(lag);
        }
        else
        {
            _otherLag = lag;
        }
    }

    /// <summary>
    /// A new filter, taught by the sound already heard. What was not given out yet is gone through again after that, so
    /// somebody who spoke before the delay was known is still heard.
    /// </summary>
    private void Begin(int lag)
    {
        Lag = lag;
        _filter = new EchoPathFilter();
        _mask = new TalkOverMask();
        _waiting = Silence();
        _detector = new TalkOverDetector(_weights);
        _learned = 0;
        int whole = _mic.Count / Block * Block;
        for (int i = _done % Block; i + Block <= whole; i += Block)
            _ = _filter.Process(CollectionsMarshal.AsSpan(_mic).Slice(i, Block), Piece(i));
    }
}
