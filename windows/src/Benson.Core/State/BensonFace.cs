namespace Benson.Core.State;

/// <summary>
/// Benson's mascot: a white head that looks over the lower edge of the mark's circle, with the rings of the logo behind it.
/// What it does with its eyes and how far it rises says what Benson is doing. Drawn on the square of <see cref="BensonMark"/>,
/// the same as on the Mac (BensonFace.swift).
/// </summary>
public static class BensonFace
{
    public enum Mood
    {
        Ready,
        Listening,
        /// <summary>It looks up, first to one side, then to the other.</summary>
        Thinking,
        /// <summary>It follows the work with its eyes.</summary>
        Working,
        /// <summary>It waits for an answer, with a small hop.</summary>
        Asking,
        /// <summary>Something went well.</summary>
        Happy,
        /// <summary>The microphone is off, or the task is paused.</summary>
        Resting
    }

    public enum Eyes { Open, Closed, Smiling }

    /// <param name="Lift">How far the head goes down. Below zero it rises.</param>
    /// <param name="LookX">How far the eyes go to the right, and <paramref name="LookY"/> down.</param>
    /// <param name="Open">The height of open eyes, 1 at rest.</param>
    public readonly record struct Pose(Eyes Eyes, double Lift, double LookX, double LookY, double Open)
    {
        /// <summary>On the way from this pose to another, from 0 to 1. The eyes have their new form at once.</summary>
        public Pose Toward(Pose next, double part)
        {
            double p = Math.Clamp(part, 0, 1), k = p * p * (3 - 2 * p);
            double Between(double a, double b) => a + (b - a) * k;
            return new(next.Eyes, Between(Lift, next.Lift), Between(LookX, next.LookX), Between(LookY, next.LookY), Between(Open, next.Open));
        }
    }

    /// <summary>How long it takes from one pose to the next.</summary>
    public const double ChangeSeconds = 0.25;

    public const string HeadPath = "M 2.2,30 V 16.2 C 2.2,9 7,5 13,5 C 19,5 23.8,9 23.8,16.2 V 30 Z";
    /// <summary>The middle of the left and the right eye, at rest.</summary>
    public const double LeftEye = 9.2, RightEye = 16.8, EyeLine = 14.6;
    public const double EyeWidth = 3.2, EyeHeight = 7.2;
    /// <summary>One eye around (0, 0), drawn as a line with round ends.</summary>
    public const string SmilingEye = "M -2.304,1.296 Q 0,-4.464 2.304,1.296", ClosedEye = "M -2.24,-0.144 Q 0,2.448 2.24,-0.144";
    public const double SmilingLine = 1.856, ClosedLine = 1.664;

    /// <summary>The color of the eyes, a dark one of the circle's own.</summary>
    public static string Ink(BensonMark.Palette palette) => palette switch
    {
        BensonMark.Palette.Amber => "#6B3300",
        BensonMark.Palette.Red => "#5A0D08",
        BensonMark.Palette.SoftBlue => "#0C2350",
        _ => "#0A2A6B"
    };

    public static Mood MoodOf(BensonMark.Palette palette, BensonMark.Motion motion) => motion switch
    {
        BensonMark.Motion.Voice => Mood.Listening,
        // A recording runs: it watches.
        BensonMark.Motion.Breathing => palette == BensonMark.Palette.Red ? Mood.Ready : Mood.Thinking,
        BensonMark.Motion.Tapping => Mood.Working,
        BensonMark.Motion.Pulsing => Mood.Asking,
        BensonMark.Motion.Happy => Mood.Happy,
        _ => palette is BensonMark.Palette.SoftBlue or BensonMark.Palette.Amber ? Mood.Resting : Mood.Ready
    };

    /// <param name="seconds">Time since the mood began. A ready, happy or resting face keeps still. With 0 it is the face for who asked for less movement.</param>
    /// <param name="level">The voice level from 0 to 1.</param>
    public static Pose At(Mood mood, double seconds, double level = 0)
    {
        double v = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        return mood switch
        {
            Mood.Listening => new(Eyes.Open, -1 - 0.8 * v, 0, -0.26, 1.12),
            Mood.Thinking => new(Eyes.Open, -0.4, 2.1 * Side(seconds, 2.2), -1.95, 0.92 * Lids(seconds)),
            Mood.Working => new(Eyes.Open, 0, -1.95 * Side(seconds, 1.4), 1.3, 0.85 * Lids(seconds)),
            Mood.Asking => new(Eyes.Open, -1.2 - 1.3 * Hop(seconds), 0, 0, 1.15 * Lids(seconds)),
            Mood.Happy => new(Eyes.Smiling, -0.8, 0, 0, 1),
            Mood.Resting => new(Eyes.Closed, 2.6, 0, 0, 1),
            _ => new(Eyes.Open, 0, 0, 0, 1)
        };
    }

    /// <summary>1 and -1 by turns, each for <paramref name="stay"/> seconds, with a quick glance from one to the other.</summary>
    private static double Side(double seconds, double stay)
    {
        const double glance = 0.3;
        double t = Math.Max(0, seconds) % (2 * stay);
        double way = t < stay ? Ease(t, stay - glance, stay) : 1 - Ease(t, 2 * stay - glance, 2 * stay);
        return 1 - 2 * way;
    }

    /// <summary>A blink now and then.</summary>
    private static double Lids(double seconds)
    {
        const double every = 3.6, takes = 0.2;
        double t = Math.Max(0, seconds) % every - (every - takes);
        return t <= 0 ? 1 : 1 - 0.9 * Math.Sin(Math.PI * t / takes);
    }

    private static double Hop(double seconds)
    {
        const double every = 2.4, takes = 0.5;
        double t = Math.Max(0, seconds) % every - 0.6;
        return t is <= 0 or >= takes ? 0 : Math.Sin(Math.PI * t / takes);
    }

    private static double Ease(double t, double from, double to)
    {
        double x = Math.Clamp((t - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// <summary>How wide and high an open eye is. Its ends are round.</summary>
    public static (double Width, double Height) EyeSize(double open) => (EyeWidth * (open > 1 ? 1.06 : 1), Math.Max(EyeHeight * open, 0.7));
}

/// <summary>The mascot's switch in Settings. The same words as on the Mac.</summary>
public static class MascotText
{
    public const string Title = "Show the mascot";
    public const string Detail = "Its face in the bar shows what it is doing. Off shows the pointer instead.";
}
