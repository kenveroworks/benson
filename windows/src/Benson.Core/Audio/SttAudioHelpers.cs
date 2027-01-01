namespace Benson.Core.Audio;

/// <summary>
/// Pure cross-platform speech-to-text audio conditioning helpers shared by Parakeet TDT,
/// Silero VAD, and unit tests.
/// </summary>
public static class SttAudioHelpers
{
    /// <summary>
    /// Tuned Silero VAD speech entry threshold (lowered from 0.40 to 0.32 so soft/quiet speech
    /// and trailing syllables are not clipped).
    /// </summary>
    public const float SileroDefaultThreshold = 0.32f;

    /// <summary>
    /// Hysteresis offset below <see cref="SileroDefaultThreshold"/> matching macOS Silero VAD
    /// (lowered from 0.17 to 0.15; exit threshold = 0.25).
    /// </summary>
    public const float SileroNegativeThresholdOffset = 0.15f;

    /// <summary>
    /// Effective Silero VAD speech exit threshold (<c>0.40 - 0.15 = 0.25</c>).
    /// Note: <c>sherpa-onnx</c> derives exit hysteresis internally from <c>Threshold</c>
    /// and does not expose separate negative/split threshold fields on <c>SileroVadModelConfig</c>.
    /// </summary>
    public const float SileroExitThreshold = SileroDefaultThreshold - SileroNegativeThresholdOffset;

    /// <summary>
    /// Split silence threshold matching macOS Silero VAD (lowered from 0.35 to 0.25).
    /// </summary>
    public const float SileroSplitSilenceThreshold = 0.25f;

    /// <summary>
    /// No silence has to pass before speech counts as over: the pause is counted afterwards, once. Not written as 0, which
    /// sherpa-onnx takes for "not set" and replaces with half a second.
    /// </summary>
    public const float SileroNoExtraSilence = 0.00001f;

    /// <summary>
    /// Gently normalizes quiet speech chunks before Silero VAD so soft/mumbled trailing consonants
    /// stay above the exit threshold without amplifying dead silence.
    /// Returns the original array instance when no boost is required.
    /// </summary>
    public static float[] NormalizeChunkForVad(float[] chunk)
    {
        if (chunk is null || chunk.Length == 0)
            return chunk ?? [];

        double sumSq = 0.0;
        float maxAbs = 0.0f;
        for (int i = 0; i < chunk.Length; i++)
        {
            float v = chunk[i];
            float a = MathF.Abs(v);
            if (a > maxAbs) maxAbs = a;
            sumSq += (double)v * v;
        }

        float rms = MathF.Sqrt((float)(sumSq / chunk.Length));
        if (rms <= 0.002f || rms >= 0.08f || maxAbs <= 0.002f)
            return chunk;

        float gain = MathF.Max(1.0f, MathF.Min(6.0f, MathF.Min(0.08f / rms, 0.90f / maxAbs)));
        if (gain <= 1.05f)
            return chunk;

        var output = new float[chunk.Length];
        for (int i = 0; i < chunk.Length; i++)
            output[i] = Math.Clamp(chunk[i] * gain, -1.0f, 1.0f);
        return output;
    }

    /// <summary>
    /// 16 kHz mono Int16 PCM as the <c>[-1, 1]</c> samples Parakeet hears, untouched: it evens out loudness itself, and
    /// the boost Benson used to apply made it write more words wrong. Ends with a moment of silence so the last syllable
    /// is written out, fills clips that are too short, and keeps the newest <paramref name="maxSampleCount"/> samples.
    /// </summary>
    public static float[] PrepareParakeetAudio(
        short[] samples,
        int minSampleCount = 18_400,
        int trailingSilenceSamples = 1_600,
        int maxSampleCount = 600_000)
    {
        if (samples is null || samples.Length == 0)
            return [];

        int trailing = Math.Max(0, trailingSilenceSamples);
        int maxCap = Math.Max(1, maxSampleCount);
        int usableMax = Math.Max(1, maxCap - trailing);
        int start = Math.Max(0, samples.Length - usableMax);
        int count = samples.Length - start;

        var output = new float[Math.Min(maxCap, Math.Max(Math.Max(1, minSampleCount), count + trailing))];
        for (int i = 0; i < count; i++)
            output[i] = samples[start + i] / 32768.0f;
        return output;
    }
}
