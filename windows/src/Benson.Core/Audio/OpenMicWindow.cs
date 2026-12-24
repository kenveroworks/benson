namespace Benson.Core.Audio;

/// <summary>
/// How long Benson keeps listening after it was last used, before it waits for its name again.
///
/// Only what is said to Benson counts as use. Talk with someone else never keeps it listening, and once that is clearly
/// a conversation Benson stops listening sooner. Times are seconds on any clock that only moves forward.
/// The Mac has the same rules in <c>OpenMicWindow.swift</c>.
/// </summary>
public struct OpenMicWindow(double startedAt)
{
    /// <summary>What Settings offers, in minutes.</summary>
    public static readonly int[] Choices = [1, 2, 5, 10, 15, 30, 60];
    public const int DefaultMinutes = 5;

    /// <summary>
    /// This many sentences in a row for someone else make a conversation, once Benson has been left alone for
    /// <see cref="ConversationSeconds"/>.
    /// </summary>
    internal const int ConversationSentences = 3;
    internal const double ConversationSeconds = 60.0;

    public enum Ending { Silence, Conversation }

    private double _lastUse = startedAt;
    private int _sideTalk = 0;
    /// <summary>How things stood before the last use, for words that turn out not to have been for Benson.</summary>
    private (double LastUse, int SideTalk)? _beforeUse = null;

    /// <summary>The choice closest to a saved number.</summary>
    public static int ChoiceClosestTo(int minutes) => Choices.MinBy(choice => Math.Abs((long)choice - minutes));

    public static string Label(int minutes) => minutes switch
    {
        1 => "1 minute",
        60 => "1 hour",
        _ => $"{minutes} minutes"
    };

    /// <summary>Something was said to Benson, or a key or button started it.</summary>
    public void Used(double now)
    {
        _beforeUse = (_lastUse, _sideTalk);
        _lastUse = now;
        _sideTalk = 0;
    }

    /// <summary>Benson is still busy with that: working, asking, answering, or hearing the rest of it.</summary>
    public void StillInUse(double now) => _lastUse = Math.Max(_lastUse, now);

    /// <summary>A sentence for someone else.</summary>
    public void HeardSideTalk() => _sideTalk++;

    /// <summary>The last use was no use: those words were for someone else.</summary>
    public void TakeBackUse()
    {
        if (_beforeUse is { } before) (_lastUse, _sideTalk) = before;
        _beforeUse = null;
        HeardSideTalk();
    }

    /// <summary>Why Benson should stop listening now, or null to go on.</summary>
    public readonly Ending? EndingAt(double now, int minutes)
    {
        double unused = now - _lastUse;
        if (unused >= minutes * 60.0) return Ending.Silence;
        if (_sideTalk >= ConversationSentences && unused >= ConversationSeconds) return Ending.Conversation;
        return null;
    }
}
