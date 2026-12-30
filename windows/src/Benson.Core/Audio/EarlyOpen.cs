using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Audio;

/// <summary>A site, app or window that is named in a sentence.</summary>
/// <param name="Name">As it is written, for the model.</param>
internal sealed record EarlyMention(string Name, SpeculativeTarget Target);

/// <summary>
/// Gets ready what a sentence needs while it is still being said: the site or app it begins with is opened, and an app
/// named further on is started in the background. No list of phrases decides that. Benson looks for a name it knows in
/// the words so far, and the user's own model says whether it is wanted now (<see cref="EarlyQuestion"/>).
/// </summary>
internal static class EarlyOpen
{
    /// <summary>Names of more than one word that are compared, "visual studio code".</summary>
    private const int LongestName = 4;

    /// <summary>
    /// The names in <paramref name="words"/>, in the order they were said. The last word may still be on its way ("google"
    /// of "google docs"), so a name counts once another word has begun.
    /// </summary>
    public static List<EarlyMention> Mentions(string words, IReadOnlyList<NamedThing> apps, IReadOnlyList<NamedThing> sites) => Mentions(words, () => Names(apps, sites));

    public static List<EarlyMention> Mentions(string words, Func<IReadOnlyDictionary<string, EarlyMention>> names)
    {
        var said = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(NameMatcher.Joined).Where(static w => w.Length > 0).ToList();
        if (said.Count < 2) return [];
        var known = names();
        var found = new List<EarlyMention>();
        for (int at = 0; at < said.Count - 1;)
        {
            int step = 1;
            for (int length = Math.Min(LongestName, said.Count - 1 - at); length >= 1; length--)
            {
                if (!known.TryGetValue(string.Concat(said.Skip(at).Take(length)), out var mention)) continue;
                if (!found.Any(f => f.Target == mention.Target)) found.Add(mention);
                step = length;
                break;
            }
            at += step;
        }
        return found;
    }

    /// <summary>
    /// Everything a name can be said as. A site Benson opens at once keeps its name, then the apps have theirs, then the
    /// other sites. An app the user works with also goes by the first or last word of its name when nothing else has that
    /// word: "word", "brave".
    /// </summary>
    public static Dictionary<string, EarlyMention> Names(IReadOnlyList<NamedThing> apps, IReadOnlyList<NamedThing> sites)
    {
        var names = new Dictionary<string, EarlyMention>(StringComparer.Ordinal);
        void Add(string spoken, EarlyMention mention)
        {
            string key = NameMatcher.Joined(spoken);
            if (key.Length > 0) names.TryAdd(key, mention);
        }
        static SpeculativeTarget App(string name) => new(SpeculativeTargetKind.App, name);

        foreach (string name in NameCatalog.InstantSites.Concat(VoiceCommandParsers.InstantApps))
        {
            if (VoiceCommandParsers.ResolveSiteOrAppTarget(name) is not { } target) continue;
            // An app that is not on this computer is not started.
            if (target.Kind == SpeculativeTargetKind.App && !apps.Any(a => a.Name == target.Value)) continue;
            Add(name, new(target.Kind == SpeculativeTargetKind.App ? target.Value : name, target));
        }
        foreach (var app in apps) Add(app.Name, new(app.Name, App(app.Name)));
        foreach (var site in sites)
        {
            // One letter or two are too easily something else, unless Benson opens them at once.
            if (site.Target.Kind != NamedTargetKind.Site || NameMatcher.Joined(site.Name).Length <= 2) continue;
            Add(site.Name, new(site.Name, new(SpeculativeTargetKind.Url, site.Target.Value)));
        }

        static string[] Words(string name) => [.. name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(NameMatcher.Joined)];
        var uses = apps.Concat(sites).SelectMany(static t => Words(t.Name).Distinct()).GroupBy(static w => w).ToDictionary(static g => g.Key, static g => g.Count());
        foreach (var app in apps)
        {
            var words = Words(app.Name);
            if (app.Habit <= 0 || words.Length < 2) continue;
            foreach (string word in new[] { words[^1], words[0] })
                if (word.Length > 2 && uses[word] == 1) Add(word, new(app.Name, App(app.Name)));
        }
        return names;
    }
}

/// <summary>Follows one sentence from its first word to its last. Its members may be called from any thread.</summary>
internal sealed class EarlyOpener
{
    /// <summary>Questions about one sentence. A long story full of names asks no more than this.</summary>
    public const int MostQuestions = 3;

    /// <summary>The names in the words so far. The apps are read from disk now and then, so it takes its time elsewhere.</summary>
    public required Func<string, Task<List<EarlyMention>>> Find { get; set; }
    public required Func<EarlyQuestion, EarlyMention, string, Task<bool>> Ask { get; set; }
    public required Func<string, bool> IsRunning { get; set; }
    public required Func<string, bool> IsInFront { get; set; }
    /// <summary>Its window is being put in its place, which opens it too.</summary>
    public Func<string, bool> IsMoved { get; set; } = static _ => false;
    /// <summary>Whose words they are may only be known by the time the answer is there.</summary>
    public Func<bool> IsForSomebodyElse { get; set; } = static () => false;
    /// <summary>Starts an app and leaves what is in front where it is.</summary>
    public required Action<string> Start { get; set; }
    /// <summary>The words so far and how many apps they name: a window may have to move.</summary>
    public Action<string, int> Named { get; set; } = static (_, _) => { };

    private readonly object _lock = new();
    private int _sentence;
    private readonly List<SpeculativeTarget> _asked = [];
    /// <summary>What was in front when it was named. It does not come back over what opens after it.</summary>
    private readonly List<SpeculativeTarget> _wasInFront = [];

    public void NewSentence()
    {
        lock (_lock)
        {
            _sentence++;
            _asked.Clear();
            _wasInFront.Clear();
        }
    }

    private bool IsStill(int sentence) { lock (_lock) return sentence == _sentence; }
    private bool IsSettledLocked(SpeculativeTarget target) => _asked.Contains(target) || _wasInFront.Contains(target);

    /// <param name="window">An open window the sentence begins with. Then only that one is asked about.</param>
    /// <param name="hasOpened">Something was opened for this sentence already, so the rest is only got ready.</param>
    /// <param name="open">It checks for itself whether the user is still talking: once the sentence is over, the command opens what it needs.</param>
    public async Task HeardAsync(string words, Func<bool> hasOpened, Action<SpeculativeTarget> open, EarlyMention? window = null)
    {
        int during;
        lock (_lock) during = _sentence;
        List<EarlyMention> mentions;
        if (window is not null) mentions = [window];
        else
        {
            mentions = await Find(words).ConfigureAwait(false);
            if (!IsStill(during)) return;
            Named(words, mentions.Count(static m => m.Target.Kind == SpeculativeTargetKind.App));
        }

        var questions = new List<Task>();
        for (int place = 0; place < mentions.Count; place++)
        {
            var mention = mentions[place];
            lock (_lock) if (IsSettledLocked(mention.Target)) continue;
            bool isFirst = place == 0 && !hasOpened();
            bool isWorthAsking = HasSomethingToGetReady(mention.Target, isFirst);
            lock (_lock)
            {
                if (during != _sentence || _asked.Count >= MostQuestions) break;
                if (IsSettledLocked(mention.Target)) continue;
                if (!isWorthAsking)
                {
                    if (isFirst) _wasInFront.Add(mention.Target);
                    continue;
                }
                _asked.Add(mention.Target);
            }
            questions.Add(AskAsync(mention, words, isFirst, during, open));
        }
        await Task.WhenAll(questions).ConfigureAwait(false);
    }

    private async Task AskAsync(EarlyMention mention, string words, bool isFirst, int during, Action<SpeculativeTarget> open)
    {
        if (!await Ask(isFirst ? EarlyQuestion.IsFirstStep : EarlyQuestion.IsNeeded, mention, words).ConfigureAwait(false) || !IsStill(during) || IsForSomebodyElse()) return;
        bool isApp = mention.Target.Kind == SpeculativeTargetKind.App;
        if (isFirst)
        {
            if (!isApp || !IsMoved(mention.Target.Value)) open(mention.Target.Kind == SpeculativeTargetKind.Url ? mention.Target with { Label = mention.Name } : mention.Target);
        }
        else if (isApp && !IsRunning(mention.Target.Value)) Start(mention.Target.Value);
    }

    /// <summary>
    /// An app that runs is ready, but the one the sentence begins with has to come to the front too. A site named further on
    /// is left: if it was not meant, its tab would stay behind.
    /// </summary>
    private bool HasSomethingToGetReady(SpeculativeTarget target, bool isFirst) =>
        target.Kind != SpeculativeTargetKind.App ? isFirst : isFirst ? !IsInFront(target.Value) : !IsRunning(target.Value);
}
