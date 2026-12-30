using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Benson.Core.Brain;

/// <summary>
/// Notices, on this computer alone, that the user has Benson do the same thing again and again, so that it can ask once whether
/// that should be a skill. Off unless they turned it on. No words are kept, only marks that tell whether two tasks were alike.
/// The same as <c>SkillHabits</c> on the Mac.
/// </summary>
public sealed class SkillHabits(string file, Func<bool> isOn)
{
    public const int Times = 3;
    internal const int LastsDays = 30, Most = 100;
    /// <summary>Two tasks are the same thing when they share this much of their steps.</summary>
    internal const double Alike = 0.7;

    /// <param name="IsSettled">The user was asked, whatever they said.</param>
    internal sealed record Habit(HashSet<string> Marks, List<DateTimeOffset> Dates, bool IsSettled = false);

    private readonly object _lock = new();
    private List<Habit>? _kept;
    internal Func<DateTimeOffset> Now { get; set; } = static () => DateTimeOffset.Now;
    public bool IsOn => isOn();

    /// <summary>Notes what was just done. True when it was done often enough to ask about it, and never was asked about.</summary>
    internal bool Note(IReadOnlyList<SemanticStep> steps)
    {
        var marks = Marks(steps);
        if (!isOn() || marks.Count < 2) return false;
        lock (_lock)
        {
            var all = Habits();
            var old = Now().AddDays(-LastsDays);
            foreach (var habit in all) habit.Dates.RemoveAll(d => d < old);
            // One that was asked about stays, so that it is never asked about again.
            all.RemoveAll(static h => h.Dates.Count == 0 && !h.IsSettled);
            var same = Same(marks, all);
            if (same is null) all.Add(same = new(marks, []));
            same.Dates.Add(Now());
            if (all.Count > Most) all.RemoveRange(0, all.Count - Most);
            Save(all);
            return !same.IsSettled && same.Dates.Count >= Times;
        }
    }

    /// <summary>The user was asked about this.</summary>
    internal void Settle(IReadOnlyList<SemanticStep> steps)
    {
        lock (_lock)
        {
            var all = Habits();
            if (Same(Marks(steps), all) is not { } same) return;
            all[all.IndexOf(same)] = same with { IsSettled = true };
            Save(all);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _kept = null;
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    /// <summary>One mark for each kind of step: what is done, in which app, to what. What is typed says nothing about it and is left out.</summary>
    internal static HashSet<string> Marks(IReadOnlyList<SemanticStep> steps) =>
        [.. steps.Where(static s => s.Op is not ("look" or "secret" or "wait_for")).Select(static s =>
        {
            string site = Uri.TryCreate(s.Url, UriKind.Absolute, out var page) ? page.Host : "";
            string what = string.Join('|', s.Op, s.App, site, s.Label ?? s.Target, s.Layout, s.Key ?? string.Join('+', s.Keys ?? []));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(what.ToLowerInvariant())), 0, 8);
        })];

    private static Habit? Same(HashSet<string> marks, List<Habit> all)
    {
        double Shared(Habit habit) => (double)habit.Marks.Intersect(marks).Count() / Math.Max(1, habit.Marks.Union(marks).Count());
        return all.Where(h => Shared(h) >= Alike).MaxBy(Shared);
    }

    private List<Habit> Habits()
    {
        if (_kept is not null) return _kept;
        try { _kept = File.Exists(file) ? JsonSerializer.Deserialize<List<Habit>>(JarvisMemoryStore.ReadCappedUtf8(file)) : null; } catch { }
        return _kept ??= [];
    }

    private void Save(List<Habit> all)
    {
        _kept = all;
        // Readable by its owner only.
        try { JarvisMemoryStore.WriteAtomic(JsonSerializer.Serialize(all), file); } catch { }
    }
}
