using Benson.Core.Abstractions;

namespace Benson.Core.Audio;

/// <summary>One sentence read aloud for Voice ID: what to read, how loud it is, and the speech in what was recorded.</summary>
public static class VoiceIdRecording
{
    /// <summary>A recording ends when the person says so, or after this long.</summary>
    public const double LongestSeconds = 25;
    public const double ShortestSpeechSeconds = 1.2;
    private const int Frame = SpeechLoudness.Frame;
    /// <summary>The click on the button lands in the last moments.</summary>
    private const double ButtonSeconds = 0.1;

    /// <summary>The speech without the silence around it, null when there is too little of it.</summary>
    public static short[]? SpeechIn(ReadOnlySpan<short> recorded)
    {
        int length = Math.Max(0, recorded.Length - (int)(ButtonSeconds * 16_000));
        return VoiceIn(recorded[..length]) is { } found && found.Seconds >= ShortestSpeechSeconds ? recorded[found.From..found.To].ToArray() : null;
    }

    /// <summary>From the first sound of a voice to the last, and how much of it is speech. Null when no voice stands out.</summary>
    public static (int From, int To, double Seconds)? VoiceIn(ReadOnlySpan<short> samples)
    {
        int count = samples.Length / Frame;
        if (count == 0) return null;
        var levels = new double[count];
        for (int i = 0; i < count; i++) levels[i] = Rms(samples.Slice(i * Frame, Frame));
        double[] sorted = [.. levels.Order()];
        double loud = sorted[(int)((count - 1) * 0.95)], quiet = sorted[(int)((count - 1) * 0.05)];
        // Quieter than any voice near a computer, or a steady noise.
        if (loud <= 0.003 || loud <= quiet * 3) return null;
        double bar = Math.Max(loud * 0.1, quiet * 2);
        int first = -1, last = -1, voiced = 0, run = 0;
        // A sound shorter than 60 ms is a click, not a voice.
        void EndOfRun(int end)
        {
            if (run >= 3)
            {
                if (first < 0) first = end - run;
                last = end - 1;
                voiced += run;
            }
            run = 0;
        }
        for (int i = 0; i < count; i++)
            if (levels[i] > bar) run++;
            else EndOfRun(i);
        EndOfRun(count);
        return first < 0 ? null : (Math.Max(0, (first - 5) * Frame), Math.Min(samples.Length, (last + 6) * Frame), voiced * Frame / 16_000.0);
    }

    /// <summary>0 for silence, 1 for a loud voice.</summary>
    public static double Level(ReadOnlySpan<short> samples) =>
        samples.IsEmpty ? 0 : Math.Clamp((20 * Math.Log10(Math.Max(Rms(samples), 1e-6)) + 55) / 40, 0, 1);

    private static double Rms(ReadOnlySpan<short> samples)
    {
        double sum = 0;
        foreach (short s in samples) sum += (double)s * s;
        return Math.Sqrt(sum / Math.Max(1, samples.Length)) / 32_768;
    }

    /// <summary>Everyday sentences, long enough to hear a voice in.</summary>
    /// <param name="index">Counts from 0.</param>
    public static string Sentence(int index, string wakePhrase)
    {
        string[] sentences =
        [
            $"{wakePhrase}, open my calendar and show me what\u2019s on for Thursday.",
            "Find a quiet place to eat near the office, then text Maria the address.",
            "Turn the volume down a little and play something good for a long drive.",
            "Write a short note to my sister about dinner on Sunday evening.",
            "Look up the weather for tomorrow and tell me if I need a jacket.",
            "Close everything except the browser, then start a timer for ten minutes.",
            "Which of these flights gets me home before nine without a long stop?",
            "Move the blue folder to the desktop and give it a better name.",
            "Read me the last message from Jonah and help me answer it.",
            "Save this page for later, and remind me about it on Monday morning."
        ];
        return sentences[Math.Max(0, index) % sentences.Length];
    }

    /// <summary>The later recordings help most when they sound different from the first three.</summary>
    public static string Hint(int index)
    {
        string[] hints =
        [
            "Say this one a little quieter than usual.",
            "Sit back from your computer for this one.",
            "Say this one quickly.",
            "Look away from your computer while you say this one.",
            "Say this one as if you just woke up.",
            "Speak up for this one, as if the room is noisy.",
            "Stand a step away for this one."
        ];
        int extra = index - VoiceId.FewestToCompare;
        return extra >= 0 && extra < hints.Length ? hints[extra] : "Read this out loud in your normal voice. Take your time.";
    }
}
