namespace Benson.Core.Audio.TalkOver;

/// <summary>
/// How far the microphone runs behind what the computer plays: the speaker's own latency (up to a quarter of a second
/// over Bluetooth), the air, and whatever the two streams' clocks disagree about. By the phase of the two signals, over
/// a second or two of sound, so volume and room matter little. The same as the Mac app's EchoDelayFinder.swift.
/// </summary>
internal static class EchoDelayFinder
{
    /// <summary>Lag in samples at 16 kHz; sharpness is the peak against the average of the rest (by chance below about 8).</summary>
    public readonly record struct Found(int Lag, float Sharpness);

    /// <summary>The most samples it uses of each signal: two seconds.</summary>
    public const int Window = 32_768;
    private const int Size = 65_536;
    private const int MaxLag = 6_400;
    private static readonly Lazy<RealFourier> Fourier = new(() => new RealFourier(Size));

    /// <summary>Both cover the same stretch of time.</summary>
    public static Found? Find(ReadOnlySpan<float> mic, ReadOnlySpan<float> played)
    {
        if (mic.Length < 8_000 || mic.Length != played.Length) return null;
        var (mr, mi) = Spectrum(mic);
        var (pr, pi) = Spectrum(played);
        var re = new float[Size / 2];
        var im = new float[Size / 2];
        // 200 Hz to 6 kHz: a laptop speaker plays little below, and there is little speech above.
        for (int i = (int)(200L * Size / 16_000); i < (int)(6_000L * Size / 16_000); i++)
        {
            float r = mr[i] * pr[i] + mi[i] * pi[i], q = mi[i] * pr[i] - mr[i] * pi[i];
            // Mostly the phase, a little of the level.
            float w = MathF.Pow(r * r + q * q, 0.4f) + 1e-12f;
            re[i] = r / w;
            im[i] = q / w;
        }
        var time = new float[Size];
        Fourier.Value.Inverse(re, im, time);
        float top = 0, sum = 0;
        int at = 0;
        for (int i = 0; i < MaxLag; i++)
        {
            float a = Math.Abs(time[i]);
            sum += a;
            if (a <= top) continue;
            top = a;
            at = i;
        }
        return sum > 0 ? new Found(at, top / (sum / MaxLag)) : null;
    }

    private static (float[] Re, float[] Im) Spectrum(ReadOnlySpan<float> x)
    {
        var padded = new float[Size];
        x[Math.Max(0, x.Length - Window)..].CopyTo(padded);
        var re = new float[Size / 2];
        var im = new float[Size / 2];
        Fourier.Value.Forward(padded, re, im);
        return (re, im);
    }
}
