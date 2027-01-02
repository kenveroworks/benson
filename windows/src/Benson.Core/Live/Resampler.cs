namespace Benson.Core.Live;

/// <summary>Mono samples from one rate to another, one piece after the other, without a seam between them.</summary>
public sealed class Resampler
{
    /// <summary>How many of the old samples each new one is made from.</summary>
    private const int Taps = 32;

    private readonly int _up, _down;
    private readonly float[] _filter;
    private readonly float[] _tail = new float[Taps - 1];
    /// <summary>Where the next sample is, counted in steps of the old rate times <see cref="_up"/>.</summary>
    private int _next;

    public Resampler(int from, int to)
    {
        int shared = (int)System.Numerics.BigInteger.GreatestCommonDivisor(from, to);
        (_up, _down) = (to / shared, from / shared);
        _filter = MakeFilter(_up, Math.Max(_up, _down));
    }

    public float[] Samples(ReadOnlySpan<float> samples)
    {
        var all = new float[_tail.Length + samples.Length];
        _tail.CopyTo(all, 0);
        samples.CopyTo(all.AsSpan(_tail.Length));
        var made = new List<float>(samples.Length * _up / _down + 1);
        for (; _next / _up < samples.Length; _next += _down)
        {
            int newest = _tail.Length + _next / _up, branch = _next % _up;
            float sum = 0;
            for (int i = 0; i < Taps; i++) sum += _filter[branch + i * _up] * all[newest - i];
            made.Add(sum);
        }
        _next -= samples.Length * _up;
        all.AsSpan(samples.Length).CopyTo(_tail);
        return [.. made];
    }

    /// <summary>A low-pass just below half of the lower rate.</summary>
    private static float[] MakeFilter(int up, int widest)
    {
        int length = Taps * up;
        double cut = 0.46 / widest;
        var h = new float[length];
        for (int i = 0; i < length; i++)
        {
            double t = i - (length - 1) / 2.0;
            double window = 0.54 - 0.46 * Math.Cos(2 * Math.PI * i / (length - 1));
            h[i] = (float)((t == 0 ? 2 * cut : Math.Sin(2 * Math.PI * cut * t) / (Math.PI * t)) * window);
        }
        float sum = h.Sum() / up;
        for (int i = 0; i < length; i++) h[i] /= sum;
        return h;
    }
}
