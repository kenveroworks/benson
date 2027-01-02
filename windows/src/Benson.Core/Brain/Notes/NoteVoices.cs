using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>
/// Who of the others in a call said which line, told by their voices alone. A name on the wrong line does harm and a missing
/// one does not, so a line is only somebody's where that is clear. In made-up calls out of 12 free meeting recordings, about
/// three of four lines get a person, and 97 to 98 of 100 of those the right one. One other person was never taken for two.
/// </summary>
internal static class NoteVoices
{
    /// <summary>Voices that differ less than this on average are one person's. 0: the same, 1: nothing in common.</summary>
    internal const float OnePerson = 0.55f;
    /// <summary>Whoever spoke less than this, in seconds or of everything the others said, is not told from the rest.</summary>
    internal const double FewestSeconds = 10, SmallestShare = 0.05;
    /// <summary>By how much more a line has to be like one person than like the next.</summary>
    internal const double Clear = 0.25;
    /// <summary>A very long call is put into groups by its longest lines. The others only join them.</summary>
    internal const int Most = 1_500;

    /// <summary>
    /// The person of each line, counted from 0 in the order in which they first speak, or -1 where it is not clear. With only
    /// one other person there is nobody to tell apart, and every line is -1.
    /// </summary>
    public static int[] People(IReadOnlyList<CallerVoice.Heard?> lines)
    {
        var people = new int[lines.Count];
        Array.Fill(people, -1);
        float[]?[] voices = [.. lines.Select(static line => line is null ? null : Unit(line.Voice))];
        int[] told = [.. Enumerable.Range(0, lines.Count).Where(i => voices[i] is not null && lines[i]!.IsEnough)
            .OrderByDescending(i => lines[i]!.Seconds).Take(Most).Order()];
        if (told.Length < 2) return people;

        int[] groups = Groups([.. told.Select(i => voices[i]!)]);
        double fewest = Math.Max(FewestSeconds, SmallestShare * lines.Sum(static line => line?.Seconds ?? 0));
        float[] middle(IEnumerable<int> of) => Unit(Sum(of.Select(i => (voices[i]!, lines[i]!.Seconds))))!;
        float[][] middles = [.. told.Zip(groups).GroupBy(static x => x.Second, static x => x.First)
            .Where(group => group.Sum(i => lines[i]!.Seconds) >= fewest).Select(middle)];
        if (middles.Length < 2) return people;

        // Everybody's clear lines once more, by whose voice they are nearest to, so that a poor start does no harm.
        for (int turn = 0; turn < 2; turn++)
        {
            var nearest = told.ToLookup(i => Nearest(voices[i]!, middles) is var (person, by) && by >= Clear ? person : -1);
            middles = [.. middles.Select((old, person) => nearest[person].Any() ? middle(nearest[person]) : old)];
        }
        for (int i = 0; i < people.Length; i++)
        {
            if (voices[i] is { } voice && Nearest(voice, middles) is var (person, by) && by >= Clear) people[i] = person;
        }
        List<int> order = [.. people.Where(static person => person >= 0).Distinct()];
        return [.. people.Select(person => order.Count < 2 ? -1 : order.IndexOf(person))];
    }

    private static (int Person, double By) Nearest(float[] voice, float[][] middles)
    {
        int person = -1;
        double best = double.NegativeInfinity, next = double.NegativeInfinity;
        for (int i = 0; i < middles.Length; i++)
        {
            double like = Likeness(voice, middles[i]);
            if (like > best) (person, best, next) = (i, like, best);
            else if (like > next) next = like;
        }
        return (person, best - next);
    }

    /// <summary>Puts together the two groups that are most alike, again and again, while they are near enough on average.</summary>
    private static int[] Groups(float[][] voices)
    {
        int count = voices.Length;
        var apart = new float[count, count];
        for (int i = 0; i < count; i++)
            for (int k = 0; k < i; k++) apart[i, k] = apart[k, i] = 1 - (float)Likeness(voices[i], voices[k]);
        int[] group = [.. Enumerable.Range(0, count)], size = [.. Enumerable.Repeat(1, count)];
        bool[] isLeft = [.. Enumerable.Repeat(true, count)];
        // From one group to its nearest, and on from there, until two are each other's nearest. Those two belong together,
        // whatever happens to the rest, so this finds the same groups as looking at all pairs every time.
        List<int> way = [];
        for (int left = count; left > 1;)
        {
            if (way.Count == 0) way.Add(Array.IndexOf(isLeft, true));
            int at = way[^1], before = way.Count > 1 ? way[^2] : -1, next = before;
            float near = before < 0 ? float.PositiveInfinity : apart[at, before];
            for (int k = 0; k < count; k++)
                if (isLeft[k] && k != at && apart[at, k] < near) (next, near) = (k, apart[at, k]);
            if (next != before)
            {
                way.Add(next);
                continue;
            }
            way.RemoveRange(way.Count - 2, 2);
            if (near <= OnePerson)
            {
                int old = group[before];
                for (int k = 0; k < count; k++) if (group[k] == old) group[k] = group[at];
            }
            for (int k = 0; k < count; k++)
                apart[at, k] = apart[k, at] = (size[at] * apart[at, k] + size[before] * apart[before, k]) / (size[at] + size[before]);
            (size[at], isLeft[before]) = (size[at] + size[before], false);
            left--;
        }
        return group;
    }

    private static double Likeness(float[] a, float[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length && i < b.Length; i++) sum += a[i] * (double)b[i];
        return sum;
    }

    private static float[] Sum(IEnumerable<(float[] Voice, double Weight)> all)
    {
        float[] sum = [];
        foreach (var (voice, weight) in all)
        {
            if (sum.Length == 0) sum = new float[voice.Length];
            for (int i = 0; i < sum.Length && i < voice.Length; i++) sum[i] += (float)(voice[i] * weight);
        }
        return sum;
    }

    private static float[]? Unit(float[] voice)
    {
        double length = Math.Sqrt(Likeness(voice, voice));
        return length > 1e-6 ? [.. voice.Select(x => (float)(x / length))] : null;
    }
}
