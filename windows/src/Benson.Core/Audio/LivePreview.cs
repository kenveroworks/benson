namespace Benson.Core.Audio;

// The words the bar shows while the user speaks a command. They come from the voice pack, the same model that writes the
// final text, run again on the audio so far a few times a second. Earlybird, which hears the wake word, is too small to
// be read. The Mac has the same rules (LivePreview.swift).

/// <summary>
/// When a preview pass may run. It must never be in the way of the final pass, so none starts once the speaker has
/// stopped, and a computer that takes long over one runs no more of them for that command.
/// </summary>
public static class LivePreviewPolicy
{
    /// <summary>Time between the starts of two passes, and until the first words show.</summary>
    public const int IntervalMs = 350;
    public const int FirstWordsIntervalMs = 200;
    /// <summary>No pass starts after this much silence.</summary>
    public const int MaxSilenceMs = 80;
    /// <summary>The first pass waits for this much speech; less rarely gives a whole word.</summary>
    public const int MinSpeechMs = 450;
    /// <summary>
    /// On Windows and Linux the voice pack runs on the processor. A sentence is taken after 460 ms of silence at the earliest
    /// (a short command sooner, but that needs no final pass): a pass up to this long, begun in time, is over by then.
    /// </summary>
    public const int LongestPassMs = 350;
    /// <summary>Longer audio is heard from a settled word on, so a pass stays short however long the command gets.</summary>
    public const double MaxWindowSeconds = 10;
    /// <summary>Words this close to the end of a long window are left in it.</summary>
    public const double KeptTailSeconds = 4;

    /// <param name="lastPassMs">Passes take at most a third of the time.</param>
    public static bool ShouldStart(double msSinceLastStart, bool showsWords, double silenceMs, double speechMs, bool isConstrained, double lastPassMs = 0) =>
        !isConstrained && msSinceLastStart >= Math.Max(showsWords ? IntervalMs : FirstWordsIntervalMs, lastPassMs * 3) &&
        silenceMs <= MaxSilenceMs && speechMs >= MinSpeechMs;
}

/// <summary>
/// Turns the passes over one command into what the bar shows: words two passes in a row agreed on, then the rest, which
/// may still change.
/// </summary>
public sealed class LivePreviewText
{
    public readonly record struct Display(string Confirmed, string Uncertain)
    {
        public static readonly Display Empty = new(string.Empty, string.Empty);
    }

    /// <summary>The bar has room for about this many words; the newest are shown.</summary>
    public const int MaxWords = 7;
    /// <summary>A word that reaches this close to the end of the audio is still being said.</summary>
    private const double CutOffSeconds = 0.16;

    /// <summary>Settled words of a long command, no longer in the window.</summary>
    private readonly List<string> _settled = [];
    private IReadOnlyList<RecognizedWord> _previous = [];
    private int _confirmed;

    /// <summary>
    /// All words heard so far that Benson may act on while the user is still talking, and not only what fits in the bar. This
    /// voice pack does not say how sure it is of a word, so a word counts once two passes agree on it.
    /// </summary>
    public string Said => string.Join(' ', _settled.Concat(_previous.Take(_confirmed).Select(w => w.Text)));

    private static string Key(string word) => string.Concat(word.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>Adds one pass over the window: its words, with times from the window's start, and the window's length.</summary>
    public Display Add(IReadOnlyList<RecognizedWord> words, double windowSeconds)
    {
        int agreed = 0;
        while (agreed < Math.Min(words.Count, _previous.Count) && Key(words[agreed].Text) == Key(_previous[agreed].Text)) agreed++;
        (_previous, _confirmed) = (words, agreed);
        // Nothing after a word that is still being said.
        var tail = words.Skip(agreed).TakeWhile(w => w.End <= windowSeconds - CutOffSeconds).Select(w => w.Text).ToList();
        List<string> confirmed = [.. _settled, .. words.Take(agreed).Select(w => w.Text)];

        // The model ends every clip like a sentence; the speaker has not.
        var last = tail.Count > 0 ? tail : confirmed;
        if (last.Count > 0) last[^1] = last[^1].TrimEnd('.', ',', '!', '?', ';', ':');
        int extra = Math.Max(0, confirmed.Count + tail.Count - MaxWords);
        int fromConfirmed = Math.Min(extra, confirmed.Count);
        return new(string.Join(' ', confirmed.Skip(fromConfirmed)), string.Join(' ', tail.Skip(extra - fromConfirmed)));
    }

    /// <summary>When the window has grown long, how much of its start can be dropped (seconds), keeping those words as settled.</summary>
    public double? Advance(double windowSeconds)
    {
        if (windowSeconds <= LivePreviewPolicy.MaxWindowSeconds) return null;
        int last = _confirmed - 1;
        while (last >= 0 && _previous[last].End > windowSeconds - LivePreviewPolicy.KeptTailSeconds) last--;
        // Without times there is nowhere to cut.
        if (last < 0 || _previous[last].End <= 0) return null;
        double cut = _previous[last].End;
        _settled.AddRange(_previous.Take(last + 1).Select(w => w.Text));
        _previous = [.. _previous.Skip(last + 1).Select(w => w with { Start = w.Start - cut, End = w.End - cut })];
        _confirmed -= last + 1;
        return cut;
    }
}
