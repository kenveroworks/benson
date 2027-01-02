using System.Globalization;

namespace Benson.Core.Audio;

/// <summary>
/// What Voice ID makes of something that was said. It goes by how much speech there was: how long the recording is says
/// little, because it always begins a second or two before the words. The same rules as <c>VoiceCheck</c> on the Mac.
/// </summary>
/// <param name="Score">How like the voice that was set up, from -1 to 1. Null when it could not be compared.</param>
/// <param name="Seconds">Of speech.</param>
public readonly record struct VoiceIdCheck(VoiceIdCheck.Answer Is, float? Score, double Seconds)
{
    public enum Answer
    {
        /// <summary>The voice that was set up.</summary>
        Yes,
        /// <summary>Someone else.</summary>
        No,
        /// <summary>Too few words to tell, and nothing speaks against it: "yes", "the second one".</summary>
        Unsure,
        /// <summary>The model did not run.</summary>
        Failed
    }

    public const float Limit = 0.52f;
    /// <summary>Shorter than this, a voice is less like itself, and the limit is lower.</summary>
    public const double FullSeconds = 1.2;
    private const float LowerWhenShort = 0.07f;
    /// <summary>Speech that is enough to know a voice by.</summary>
    public const double EnoughSeconds = 0.7;
    /// <summary>With this much speech and a score well above the limit, there is something to learn from it.</summary>
    public const double LearningSeconds = 1.5;
    public const float LearningScore = 0.60f;
    /// <summary>Below this, even a single word is not the voice that was set up.</summary>
    public const float SurelyNot = 0.25f;
    /// <summary>A word or two count for this long after the voice was last known for certain.</summary>
    public const double KnownForSeconds = 20;
    /// <summary>Longer than for commands: the question comes a while after the command it is about.</summary>
    public const double KnownForAnswersSeconds = 60;

    public static VoiceIdCheck Judge(float? score, double seconds)
    {
        if (score is not { } s || !float.IsFinite(s)) return new(Answer.Failed, null, seconds);
        float limit = seconds < FullSeconds ? Limit - LowerWhenShort : Limit;
        return new(s >= limit ? Answer.Yes : seconds < EnoughSeconds && s >= SurelyNot ? Answer.Unsure : Answer.No, s, seconds);
    }

    /// <summary>Whether a command may go ahead.</summary>
    /// <param name="known">How long ago the voice was last known for certain, in seconds.</param>
    public bool AllowsCommand(double? known) => Is == Answer.Yes || Is == Answer.Unsure && known <= KnownForSeconds;

    /// <summary>
    /// A quick "yes" is too short to know a voice by. For a question about something that is easy to take back it counts all
    /// the same, when the voice was known for certain a moment ago and nobody else was heard since.
    /// </summary>
    public bool AllowsApproval(bool isMinor, double? known, bool others) =>
        Is == Answer.Yes || Is == Answer.Unsure && isMinor && !others && known <= KnownForAnswersSeconds;

    public bool IsWorthLearning => Is == Answer.Yes && Score >= LearningScore && Seconds >= LearningSeconds;

    /// <summary>False for a voice that is plainly another one.</summary>
    public bool MayHaveBeenTheUser => Is != Answer.No || (Score ?? 1) >= SurelyNot;

    /// <summary>For the log. Numbers only, never words.</summary>
    public string Summary
    {
        get
        {
            string result = Is switch
            {
                Answer.Yes => "your voice",
                Answer.No => "not your voice",
                Answer.Unsure => "too few words to tell",
                _ => "could not check"
            };
            return "Voice ID: " + result + (Score is { } s ? string.Create(CultureInfo.InvariantCulture, $", score {s:0.00}") : "") +
                   string.Create(CultureInfo.InvariantCulture, $", {Seconds:0.0} s of speech");
        }
    }

    /// <summary>What the bar says when words were let go.</summary>
    public string Note => Is switch
    {
        Answer.Failed => "Voice ID can\u2019t check voices",
        Answer.Unsure => "Voice ID: say a bit more",
        _ => "Voice ID: not you?"
    };
}
