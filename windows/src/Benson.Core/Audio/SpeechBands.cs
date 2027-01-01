namespace Benson.Core.Audio;

/// <summary>
/// What the Parakeet network hears: how loud 128 bands of sound are, a hundred times a second. Made the way the network
/// was trained with it (NeMo): frames of 25 ms, a Hann window, 512 points, bands after Slaney, the logarithm, and each
/// band brought to the same average and spread over the whole clip.
/// </summary>
public static class SpeechBands
{
    public const int Rate = 16_000;
    private const int Frame = 400, Step = 160, Points = 512, Half = Points / 2;
    private const float Emphasis = 0.97f;

    private static readonly float[] Window = [.. Enumerable.Range(0, Frame).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Frame - 1))))];
    private static readonly (float[] Cos, float[] Sin) Turn = (
        [.. Enumerable.Range(0, Half).Select(i => (float)Math.Cos(2 * Math.PI * i / Points))],
        [.. Enumerable.Range(0, Half).Select(i => (float)Math.Sin(2 * Math.PI * i / Points))]);
    private static readonly int[] Order = MakeOrder();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (int First, float[] Weights)[]> Filters = new();

    public static int FramesIn(int samples) => (samples + Step / 2) / Step;

    /// <summary>Band after band, each with all its frames: the order in which the network takes them.</summary>
    public static float[] Of(ReadOnlySpan<float> samples, int bands)
    {
        int frames = FramesIn(samples.Length);
        var filters = Filters.GetOrAdd(bands, MakeFilters);
        var all = new float[bands * frames];
        Span<float> re = stackalloc float[Points], im = stackalloc float[Points], power = stackalloc float[Half + 1];
        for (int f = 0; f < frames; f++)
        {
            int start = f * Step + Step / 2 - Frame / 2;
            re.Clear();
            im.Clear();
            for (int i = 0; i < Frame; i++) re[i] = At(samples, start + i);
            for (int i = Frame - 1; i > 0; i--) re[i] -= Emphasis * re[i - 1];
            re[0] -= Emphasis * re[0];
            for (int i = 0; i < Frame; i++) re[i] *= Window[i];
            Transform(re, im);
            for (int i = 0; i <= Half; i++) power[i] = re[i] * re[i] + im[i] * im[i];
            for (int b = 0; b < bands; b++)
            {
                var (first, weights) = filters[b];
                float sum = 0;
                for (int i = 0; i < weights.Length; i++) sum += weights[i] * power[first + i];
                all[b * frames + f] = MathF.Log(Math.Max(sum, 1.1920929e-7f));
            }
        }
        for (int b = 0; b < bands; b++) Level(all.AsSpan(b * frames, frames));
        return all;
    }

    /// <summary>Before the start and after the end the sound is mirrored.</summary>
    private static float At(ReadOnlySpan<float> samples, int i)
    {
        while (i < 0 || i >= samples.Length) i = i < 0 ? -i - 1 : 2 * samples.Length - 1 - i;
        return samples[i];
    }

    private static void Level(Span<float> band)
    {
        double sum = 0, squares = 0;
        foreach (float v in band) { sum += v; squares += (double)v * v; }
        double mean = sum / band.Length, spread = Math.Sqrt(Math.Max(0, squares / band.Length - mean * mean)) + 1e-5;
        for (int i = 0; i < band.Length; i++) band[i] = (float)((band[i] - mean) / spread);
    }

    private static void Transform(Span<float> re, Span<float> im)
    {
        for (int i = 0; i < Points; i++)
            if (Order[i] > i) (re[i], re[Order[i]], im[i], im[Order[i]]) = (re[Order[i]], re[i], im[Order[i]], im[i]);
        for (int size = 2; size <= Points; size *= 2)
        {
            int half = size / 2, skip = Points / size;
            for (int at = 0; at < Points; at += size)
                for (int k = 0; k < half; k++)
                {
                    float c = Turn.Cos[k * skip], s = -Turn.Sin[k * skip];
                    int a = at + k, b = a + half;
                    float x = re[b] * c - im[b] * s, y = re[b] * s + im[b] * c;
                    (re[b], im[b]) = (re[a] - x, im[a] - y);
                    (re[a], im[a]) = (re[a] + x, im[a] + y);
                }
        }
    }

    private static int[] MakeOrder()
    {
        int bits = System.Numerics.BitOperations.Log2(Points);
        return [.. Enumerable.Range(0, Points).Select(i => { int r = 0; for (int b = 0; b < bits; b++) if ((i >> b & 1) != 0) r |= 1 << (bits - 1 - b); return r; })];
    }

    private static (int, float[])[] MakeFilters(int bands)
    {
        double top = Mel(Rate / 2.0);
        double[] edges = [.. Enumerable.Range(0, bands + 2).Select(i => Hertz(top * i / (bands + 1)))];
        return [.. Enumerable.Range(0, bands).Select(b =>
        {
            double left = edges[b], middle = edges[b + 1], right = edges[b + 2];
            float[] all = [.. Enumerable.Range(0, Half + 1).Select(i => (double)i * Rate / Points)
                .Select(hz => (float)(hz <= left || hz >= right ? 0 : (hz <= middle ? (hz - left) / (middle - left) : (right - hz) / (right - middle)) * 2 / (right - left)))];
            int first = Math.Max(0, Array.FindIndex(all, w => w > 0)), last = Array.FindLastIndex(all, w => w > 0);
            return (first, last < first ? [] : all[first..(last + 1)]);
        })];
    }

    private static double Mel(double hz) => hz < 1000 ? hz * 3 / 200 : 15 + Math.Log(hz / 1000) * 27 / Math.Log(6.4);
    private static double Hertz(double mel) => mel < 15 ? mel * 200 / 3 : 1000 * Math.Exp((mel - 15) * Math.Log(6.4) / 27);
}
