namespace Benson.Core.Audio;

/// <summary>
/// Whose voice was heard when, for Voice ID in a room where others talk too. The last second is looked at twice a second.
/// From that: which stretch of a command is the user's, that they have stopped although the talking goes on, and whether the
/// words that come in during a task are theirs at all. People talking at the very same time are not told apart.
/// </summary>
public sealed class RoomVoices
{
    /// <param name="Speech">Seconds of speech in it.</param>
    public readonly record struct Look(long Start, long End, float Score, double Speech = 1);

    public enum Voice { User, SomeoneElse }

    public const long Window = 16_000;
    public const int EveryMs = 500;
    /// <summary>A look with less speech in it than this says nothing about anybody.</summary>
    public const double LeastSpeech = 0.4;
    public const float IsUser = 0.40f;
    public const float IsSomeoneElse = 0.25f;
    /// <summary>Looks in a row that are someone else before the user has stopped: one can be a cough or a laugh.</summary>
    public const int ToBeSure = 2;
    private const long Margin = 1_600;
    private const int Kept = 120;

    private readonly List<Look> _looks = [];
    public IReadOnlyList<Look> Looks => _looks;

    public void Add(Look look)
    {
        _looks.Add(look);
        if (_looks.Count > Kept) _looks.RemoveRange(0, _looks.Count - Kept);
    }

    public void Forget() => _looks.Clear();

    private static Voice? Of(Look look) => look.Score >= IsUser ? Voice.User : look.Score < IsSomeoneElse ? Voice.SomeoneElse : null;

    private List<Look> Since(long start)
    {
        int first = _looks.FindIndex(l => l.End > start + Window / 2);
        return first < 0 ? [] : _looks[first..];
    }

    /// <summary>Who was heard last, if that was within a second of <paramref name="now"/>.</summary>
    public Voice? Talking(long now) => _looks.Count > 0 && now - _looks[^1].End <= Window ? Of(_looks[^1]) : null;

    /// <summary>The same, past a look or two that could be either.</summary>
    public Voice? TalkedLast(long now)
    {
        for (int i = _looks.Count - 1; i >= 0 && now - _looks[i].End <= 3 * Window; i--)
            if (Of(_looks[i]) is { } voice) return voice;
        return null;
    }

    public bool HeardSomeoneElse(long since, long until = long.MaxValue) => Since(since).Any(l => Of(l) == Voice.SomeoneElse && l.Start < until - Window / 2);

    /// <summary>
    /// Someone else was talking, and it was more than a word: the user's own "allow" can score below
    /// <see cref="IsSomeoneElse"/>.
    /// </summary>
    public bool HeardSomeoneElseTalking(long since) => Since(since).Any(l => Of(l) == Voice.SomeoneElse && l.Speech >= VoiceIdCheck.EnoughSeconds);

    /// <summary>The user said something since <paramref name="start"/>, and what goes on now is only other people.</summary>
    public bool UserHasStopped(long start)
    {
        var all = Since(start);
        return all.Any(l => Of(l) == Voice.User) && all.TakeLast(ToBeSure).Count(l => Of(l) == Voice.SomeoneElse) == ToBeSure;
    }

    /// <summary>The user's own stretch. Null when nobody else was heard in it, or the user was not.</summary>
    public (long From, long To)? UsersPart(long start, long end)
    {
        var all = Since(start);
        int first = all.FindIndex(l => Of(l) == Voice.User), last = all.FindLastIndex(l => Of(l) == Voice.User);
        if (first < 0) return null;
        bool isElseBefore = all.Take(first).Any(l => Of(l) == Voice.SomeoneElse), isElseAfter = all.Skip(last + 1).Any(l => Of(l) == Voice.SomeoneElse);
        if (!isElseBefore && !isElseAfter) return null;
        // A look that is only partly the user's scores lower by about as much.
        var scores = all.Where(l => Of(l) == Voice.User).Select(l => l.Score).Order().ToList();
        float usual = scores[scores.Count / 2];
        long Share(Look look) => (long)(Window * Math.Clamp(look.Score / usual, 0, 1));
        long from = start, to = end;
        if (isElseBefore) from = all[first].End - Share(all[first]) - Margin;
        if (isElseAfter)
        {
            to = all[last].Start + Share(all[last]);
            if (last + 1 < all.Count && all[last + 1].Start < all[last].End) to = Math.Max(to, all[last + 1].Start + Share(all[last + 1]));
            to += Margin;
        }
        (from, to) = (Math.Max(start, from), Math.Min(end, to));
        return to - from >= Window / 4 ? (from, to) : null;
    }

    private const long Edge = 6_400;
    private const int Quiet = 5;

    /// <summary>
    /// Looks a second long find where the voices change to about 0.3 s, which can be in the middle of a word. There is mostly
    /// a short pause, so each edge moves to the quietest tenth of a second within 0.4 s of it.
    /// </summary>
    public static (long From, long To) ToPauses((long From, long To) part, (long From, long To) command, Func<long, long, short[]> audio)
    {
        long Moved(long at)
        {
            const int frame = SpeechLoudness.Frame;
            long start = at - Edge;
            var samples = audio(start, at + Edge);
            if (samples.Length != 2 * Edge) return at;
            var levels = new int[samples.Length / frame];
            for (int i = 0; i < levels.Length; i++)
            {
                double power = 0;
                foreach (short s in samples.AsSpan(i * frame, frame)) power += (double)s * s;
                levels[i] = (int)(Math.Sqrt(power / frame) / 3);
            }
            (int Level, long Away, long At) best = (int.MaxValue, long.MaxValue, at);
            for (int i = 0; i <= levels.Length - Quiet; i++)
            {
                long spot = start + (2 * i + Quiet) * frame / 2, away = Math.Abs(spot - at);
                int level = levels.AsSpan(i, Quiet).ToArray().Max();
                if ((level, away).CompareTo((best.Level, best.Away)) < 0) best = (level, away, spot);
            }
            return best.At;
        }
        long from = part.From > command.From ? Math.Max(command.From, Moved(part.From)) : part.From;
        long to = part.To < command.To ? Math.Min(command.To, Moved(part.To)) : part.To;
        return to - from >= Window / 4 ? (from, to) : part;
    }
}
