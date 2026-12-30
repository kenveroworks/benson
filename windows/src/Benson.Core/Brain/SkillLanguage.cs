using System.Globalization;
using System.Text;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What the user wants to do with their saved skills.</summary>
public abstract record SkillIntent
{
    private SkillIntent() { }

    /// <summary>Make a skill from what was just done. No name means they did not give one.</summary>
    public sealed record Save(string? Name, SkillScope Scope) : SkillIntent;
    /// <summary>Add what was just done to the end of a saved skill.</summary>
    public sealed record Add(string To) : SkillIntent;
    public sealed record Run(string Name) : SkillIntent;
    /// <summary>They clearly asked for a skill, but there is none with that name.</summary>
    public sealed record Unknown(string Name) : SkillIntent;
    /// <summary>"Run a skill", without saying which.</summary>
    public sealed record Which : SkillIntent;
    public sealed record List : SkillIntent;
    public sealed record Describe(string Name) : SkillIntent;
    /// <summary>No old name means the skill used last; no new name means they did not give one.</summary>
    public sealed record Rename(string? Old, string? To) : SkillIntent;
    /// <summary><paramref name="Sure"/> is false when the wording left some doubt, so Benson asks first.</summary>
    public sealed record Delete(string? Name, bool Sure) : SkillIntent;
    public sealed record DeleteAll : SkillIntent;
    public sealed record Automatic(string? Name, bool Enabled) : SkillIntent;
    /// <summary>They want to change what a skill does.</summary>
    public sealed record Edit(string Name) : SkillIntent;
    public sealed record Help : SkillIntent;
    /// <summary>They described a new skill instead of showing it.</summary>
    public sealed record DoItFirst : SkillIntent;
    /// <summary>They want a new skill and have not said what it does. No name means they did not give one.</summary>
    public sealed record Start(string? Name) : SkillIntent;
}

/// <summary>Which of the recent commands a new skill is made from.</summary>
/// <param name="Last">So many of the last commands. Zero for the commands that belong together (<see cref="SkillRecorder"/>).</param>
/// <param name="IsEverything">Everything since the session began.</param>
public readonly record struct SkillScope(int Last = 0, bool IsEverything = false)
{
    /// <summary>What was just done.</summary>
    public static readonly SkillScope Recent = new();
    public static readonly SkillScope Everything = new(IsEverything: true);
}

/// <summary>
/// Understands requests about skills in the user's own words.
/// <para>
/// There is no list of sentences here. A request is taken apart into what it is made of (a saved skill's name, the word
/// "skill", a verb, words that point at what was just done, small filler words) and it counts only when nothing is left
/// over. "Get rid of the morning setup one" has nothing left over; "cancel my morning setup meeting" has "cancel" and
/// "meeting", so it is an ordinary command.
/// </para>
/// Making a skill always needs the word "skill": "save this as budget" saves a file.
/// </summary>
public static partial class SkillLanguage
{
    // ---------------- the words of a sentence ----------------

    /// <param name="AfterPause">Punctuation that reads as a pause came right before it.</param>
    /// <param name="AfterStop">A sentence ended right before it.</param>
    internal readonly record struct Token(string Word, int From, int To, bool AfterPause, bool AfterStop = false);

    /// <summary>A stretch of the words that were said. A place in it is its place in the whole list, so it stays the same in every stretch.</summary>
    private readonly struct Part(IReadOnlyList<Token> all, int from, int to)
    {
        public Part(IReadOnlyList<Token> all) : this(all, 0, all.Count) { }

        public int From => from;
        public int To => to;
        public int Count => to - from;
        public bool IsEmpty => to <= from;
        public Token this[int at] => all[at];
        public string First => all[from].Word;
        public string? Last => IsEmpty ? null : all[to - 1].Word;
        /// <summary>The word there. Null past the end.</summary>
        public string? At(int at) => at < to ? all[at].Word : null;
        public Part Between(int a, int b) => new(all, a, b);
        public Part Before(int at) => new(all, from, at);
        /// <summary>From that place on.</summary>
        public Part Onward(int at) => new(all, at, to);
        public Part Without(int first) => new(all, from + first, to);
        public Part Nothing => new(all, to, to);
        public Part End(int count) => new(all, to - count, to);
        public IEnumerable<int> Places => Enumerable.Range(from, Math.Max(0, to - from));
        public List<string> Words { get { var part = this; return [.. Places.Select(i => part[i].Word)]; } }
        public List<Token> ToList() { var part = this; return [.. Places.Select(i => part[i])]; }
        public bool Any(Func<string, bool> test) => Index(test) is not null;
        public bool All(Func<string, bool> test) => Index(w => !test(w)) is null;
        public int? Index(Func<string, bool> test)
        {
            for (int i = from; i < to; i++) if (test(all[i].Word)) return i;
            return null;
        }
        public bool StartsWith(params ReadOnlySpan<string> words)
        {
            if (Count < words.Length) return false;
            for (int i = 0; i < words.Length; i++) if (all[from + i].Word != words[i]) return false;
            return true;
        }
    }

    internal static List<Token> Tokens(string text)
    {
        var found = new List<Token>();
        int start = -1;
        bool paused = false, stopped = false;
        void Flush(int end)
        {
            if (start < 0) return;
            string word = text[start..end].ToLowerInvariant().Replace("'", string.Empty, StringComparison.Ordinal).Replace("\u2019", string.Empty, StringComparison.Ordinal);
            if (word.Length > 0) found.Add(new(word, start, end, paused, stopped && found.Count > 0));
            start = -1;
            paused = stopped = false;
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (IsInWord(c))
            {
                if (start < 0) start = i;
                continue;
            }
            Flush(i);
            bool isMark = c is '.' or '!' or '?', ends = i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]);
            // The dot in "standup.py" is no pause.
            if (c is ',' or ':' or ';' or '\u2014' or '\u2013' or '"' or '\u201C' || (isMark && ends)) paused = true;
            if (isMark && ends) stopped = true;
        }
        Flush(text.Length);
        return found;
    }

    private static bool IsInWord(char c) => SkillText.IsInWord(c) || c is '\'' or '\u2019';

    /// <summary>Without the sounds people make while they think ("make, um, like a skill").</summary>
    private static List<Token> WithoutFillers(List<Token> all)
    {
        var kept = new List<Token>();
        bool stopped = false;
        for (int i = 0; i < all.Count; i++)
        {
            bool isLike = all[i].Word == "like" && i > 0 && i + 1 < all.Count && all[i + 1].Word is "a" or "an" or "the" or "my" &&
                all[i - 1].Word is not ("id" or "would" or "i" or "you" or "look" or "looks" or "feel" or "sounds" or "something");
            if (Fillers.Contains(all[i].Word) || isLike)
            {
                stopped |= all[i].AfterStop;
                continue;
            }
            // "Um. Save that": the sentence still starts here.
            kept.Add(all[i] with { AfterStop = all[i].AfterStop || (stopped && kept.Count > 0) });
            stopped = false;
        }
        return kept.Count == 0 ? all : kept;
    }

    /// <summary>"Would you mind turning that into …": the verb, whatever its form.</summary>
    private static string PlainVerb(string word)
    {
        if (word.Length <= 4 || !word.EndsWith("ing", StringComparison.Ordinal)) return word;
        string stem = word[..^3];
        foreach (string candidate in (ReadOnlySpan<string>)[stem, stem + "e", stem[..^1]])
        {
            if (MakeVerbs.Contains(candidate) || WeakMakeVerbs.Contains(candidate) || RunVerbs.Contains(candidate) || DeleteVerbs.Contains(candidate) ||
                EditVerbs.Contains(candidate) || candidate is "rename" or "show" or "list" or "tell") return candidate;
        }
        return word;
    }

    /// <summary>Whether a clause only comments, so leaving it out loses nothing the user asked for.</summary>
    private static bool IsRemark(Part clause, string wakeWord)
    {
        var t = Trimmed(clause.ToList(), wakeWord);
        if (t.IsEmpty) return true;
        if (t.Count <= 3 && t.All(static w => w is "tell" or "show" or "remind" or "do" or "me" or "it" or "that" or "us" or "again")) return true;
        return !CommandVerbs.Contains(t.First) && !clause.Any(Quoting.Contains);
    }

    /// <summary>
    /// The request without what people say around it. Words that are part of a saved name at either end stay: "good morning"
    /// is only "good" and "morning" until a skill is called that. Where the words are a name themselves, "good" in front and
    /// "today" at the end go only with a pause ("good, standup"): <paramref name="endsInName"/>, and <paramref name="isName"/>
    /// when the name is all there is.
    /// </summary>
    private static Part Trimmed(List<Token> all, string wakeWord, IReadOnlyList<string>? names = null, bool endsInName = false, bool isName = false)
    {
        string[] wake = [.. Tokens(wakeWord).Select(static w => w.Word)];
        List<List<string>> saved = [.. (names ?? []).Select(static n => Canonical(Tokens(n).Select(static w => w.Word))).Where(static n => n.Count > 0)];
        bool IsSaved(Func<int, Part> piece, int most) => saved.Exists(n => n.Count <= most && Canonical(piece(n.Count).Words).SequenceEqual(n));

        var t = new Part(all);
        bool changed = true;
        while (changed && !t.IsEmpty)
        {
            changed = false;
            if (wake.Length > 0 && t.Count > wake.Length && t.StartsWith(wake)) { t = t.Without(wake.Length); changed = true; continue; }
            var here = t;
            if (IsSaved(n => here.Before(here.From + n), here.Count)) break;
            if (Leads.FirstOrDefault(lead => here.Count > lead.Length && here.StartsWith(lead) &&
                (!isName || !StartsNames.Contains(lead[0]) || here[here.From + lead.Length].AfterPause)) is { } found) { t = t.Without(found.Length); changed = true; continue; }
            // "Morning, Benson": only a greeting when a pause follows, since it may start a skill's name.
            if (t.Count > 1 && t.First is "morning" or "afternoon" or "evening" or "first" && t[t.From + 1].AfterPause) { t = t.Without(1); changed = true; }
        }
        changed = true;
        while (changed && !t.IsEmpty)
        {
            changed = false;
            if (wake.Length > 0 && t.Count > wake.Length && t.End(wake.Length).StartsWith(wake)) { t = t.Before(t.To - wake.Length); changed = true; continue; }
            var here = t;
            if (IsSaved(here.End, here.Count)) break;
            if (Tails.FirstOrDefault(tail => here.Count > tail.Length && here.End(tail.Length).StartsWith(tail) &&
                (!(isName || endsInName) || tail[0] is "please" or "thanks" or "thank" or "cheers" or "ok" or "okay" || here[here.To - tail.Length].AfterPause)) is { } found) { t = t.Before(t.To - found.Length); changed = true; }
        }
        if (!t.IsEmpty && PlainVerb(t.First) is var verb && verb != t.First)
        {
            var plain = t.ToList();
            plain[0] = plain[0] with { Word = verb, AfterStop = false };
            return new Part(plain);
        }
        return t;
    }

    // ---------------- names ----------------

    /// <summary>
    /// The saved skill that was said, allowing for small mishearings ("morning set up", "mourning setup"). Null when none is
    /// close, or when two are equally close.
    /// </summary>
    public static string? SavedName(string spoken, IReadOnlyList<string> names)
    {
        List<string> words = [.. Tokens(spoken).Select(static w => w.Word)];
        while (words.Count > 1 && Determiners.Contains(words[0])) words.RemoveAt(0);
        return BestName(words, names)?.Name;
    }

    /// <param name="Exact">Same letters, however they were split into words.</param>
    private sealed record NameMatch(string Name, bool Exact, int Distance);

    private sealed record FoundName(NameMatch Match, int From, int To)
    {
        public bool Holds(int at) => at >= From && at < To;
    }

    private static List<string> Canonical(IEnumerable<string> words) =>
        [.. words.Select(static w => w is not ("couple" or "few") && Numbers.TryGetValue(w, out int n) ? n.ToString(CultureInfo.InvariantCulture) : w)];

    private static NameMatch? Compare(IEnumerable<string> spoken, string name)
    {
        List<string> said = Canonical(spoken), want = Canonical(Tokens(name).Select(static w => w.Word));
        string a = string.Concat(said), b = string.Concat(want);
        if (a.Length == 0 || b.Length == 0) return null;
        // "Standup's name" is still about "standup".
        if (a == b || a == b + "s") return new(name, true, a == b ? 0 : 1);
        int distance = WakeWordMatcher.DamerauLevenshtein(a, b);
        int allowed = b.Length switch { < 5 => 0, < 9 => 1, < 15 => 2, _ => 3 };
        if (distance <= allowed) return new(name, false, distance);
        // Sounds the same word by word ("mourning" for "morning", "there" for "their").
        bool soundsTheSame = said.Count == want.Count && b.Length >= 5 && distance * 10 <= b.Length * 4 &&
            said.Zip(want).All(static p => p.First == p.Second || (!char.IsDigit(p.First[0]) && WakeWordMatcher.PhoneticCode(p.First) == WakeWordMatcher.PhoneticCode(p.Second)));
        return soundsTheSame ? new(name, false, distance) : null;
    }

    private static NameMatch? BestName(IReadOnlyList<string> words, IReadOnlyList<string> names)
    {
        List<NameMatch> hits = [.. names.Select(n => Compare(words, n)).OfType<NameMatch>().OrderBy(static h => h.Exact ? 0 : 1).ThenBy(static h => h.Distance)];
        if (hits.Count == 0 || (hits.Count > 1 && hits[1].Exact == hits[0].Exact && hits[1].Distance == hits[0].Distance)) return null;
        return hits[0];
    }

    /// <summary>Where in a sentence a saved skill is named.</summary>
    private static FoundName? FindName(Part t, IReadOnlyList<string> names)
    {
        FoundName? best = null;
        bool tied = false;
        foreach (string name in names)
        {
            var own = Tokens(name);
            if (own.Count == 0) continue;
            bool hasSkillWord = own.Exists(static w => IsSkillWord(w.Word));
            for (int length = Math.Max(1, own.Count - 1); length <= own.Count + 2 && length <= t.Count; length++)
            {
                for (int start = t.From; start <= t.To - length; start++)
                {
                    var window = t.Between(start, start + length);
                    // The word "skill" belongs to the sentence unless the name itself has it.
                    if (!hasSkillWord && window.Any(IsSkillWord)) continue;
                    if (Compare(window.Words, name) is not { } hit) continue;
                    bool better = true;
                    if (best is { } b)
                    {
                        int order = (hit.Exact ? 0 : 1, hit.Distance, -length).CompareTo((b.Match.Exact ? 0 : 1, b.Match.Distance, b.From - b.To));
                        better = order < 0;
                        if (order == 0 && hit.Name != b.Match.Name) tied = true;
                    }
                    if (better) (best, tied) = (new(hit, start, start + length), false);
                }
            }
        }
        return tied ? null : best;
    }

    // ---------------- the word "skill" ----------------

    internal static bool IsSkillWord(string word) => word is "skill" or "skills";

    internal static bool SaysSkill(string raw)
    {
        var word = new StringBuilder();
        foreach (char c in raw.ToLowerInvariant() + " ")
        {
            if (char.IsLetter(c)) word.Append(c);
            else
            {
                if (IsSkillWord(word.ToString())) return true;
                word.Clear();
            }
        }
        return false;
    }

    /// <summary>
    /// Where the word "skill" is. "Save this as a scale called budget" counts too: only a word that sounds like "skill", in a
    /// sentence where nothing else would fit.
    /// </summary>
    private static int? SkillPosition(Part t)
    {
        if (t.Index(IsSkillWord) is { } at) return at;
        for (int i = t.From + 1; i + 1 < t.To; i++)
        {
            if (t[i - 1].Word is not ("a" or "an" or "my" or "new" or "the") || t[i + 1].Word is not ("called" or "named")) continue;
            string word = t[i].Word;
            if (word.Length > 7 || (WakeWordMatcher.PhoneticCode(word) != WakeWordMatcher.PhoneticCode("skill") && WakeWordMatcher.DamerauLevenshtein(word, "skill") > 1)) continue;
            var before = t.Before(i);
            if (before.Any(static w => w is "as" or "into") || MakeVerbs.Contains(before.First)) return i;
        }
        return null;
    }

    // ---------------- reading a request ----------------

    /// <summary>What the user asks for, or null when it is an ordinary command.</summary>
    /// <param name="names">The saved skills.</param>
    public static SkillIntent? Parse(string raw, IReadOnlyList<string> names, string wakeWord = "benson")
    {
        if (raw.Length > 300 || Read(raw, names, wakeWord) is not { } intent) return null;
        return intent is SkillIntent.List or SkillIntent.Describe or SkillIntent.Help || !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(raw) ? intent : null;
    }

    private static SkillIntent? Read(string raw, IReadOnlyList<string> names, string wakeWord)
    {
        var all = WithoutFillers(Tokens(raw));
        if (all.Count is 0 or > 60) return null;
        List<List<Token>> sentences = [[]];
        for (int i = 0; i < all.Count; i++)
        {
            // "Save that. As a skill, I mean." is one request with a pause in it.
            bool goesOn = all[i].Word is "as" or "into" && all.Skip(i + 1).Take(3).Any(static w => IsSkillWord(w.Word));
            if (all[i].AfterStop && !goesOn) sentences.Add([]);
            sentences[^1].Add(all[i]);
        }
        sentences.RemoveAll(static s => s.Count == 0);
        return sentences.Count > 1 ? ReadSeveral(raw, sentences, names, wakeWord) : ReadSentence(raw, all, names, wakeWord);
    }

    /// <summary>One sentence: the request itself, or the request with a remark before or after it.</summary>
    private static SkillIntent? ReadSentence(string raw, List<Token> all, IReadOnlyList<string> names, string wakeWord)
    {
        var t = Trimmed(all, wakeWord, names);
        if (t.IsEmpty) return null;
        if (Parse(raw, new Part(all), t, names) is { } whole) return whole;
        bool hasSkillWord = t.Any(IsSkillWord);
        // "That was great, keep it as a skill", "Anna needs her bill, so run the invoice Anna skill".
        for (int cut = t.From + 1; cut < t.To; cut++)
        {
            if (!t[cut].AfterPause && t[cut].Word is not ("so" or "and" or "if")) continue;
            if (t.To - cut < 2 || !(IsRemark(t.Before(cut), wakeWord) || (t[cut].Word == "so" && !CommandVerbs.Contains(t.First)))) continue;
            var rest = Trimmed(t.Onward(cut).ToList(), wakeWord, names);
            if (rest.IsEmpty || Parse(raw, rest, rest, names) is not { } intent) continue;
            // Without the word "skill" it has to be a plain request: a verb and the exact name.
            if (!hasSkillWord)
            {
                bool isChange = intent is SkillIntent.Rename or SkillIntent.Automatic;
                if (FindName(rest, names) is not { Match.Exact: true } || !(isChange || IsPlainRunVerb(rest.First) || rest.First is "what" or "how")) continue;
            }
            return intent;
        }
        // "Drop the weekly report skill, I never use it".
        for (int cut = t.From + 2; cut < t.To; cut++)
        {
            if (!(t[cut].AfterPause || t[cut].Word is "because" or "cause" or "since" or "so") || !IsRemark(t.Onward(cut), wakeWord)) continue;
            var start = Trimmed(t.Before(cut).ToList(), wakeWord, names);
            if (start.IsEmpty) continue;
            switch (Parse(raw, start, start, names))
            {
                // "Good morning, how are you?" wants an answer, whatever a skill is called.
                case SkillIntent.Run when !hasSkillWord && QuestionOpeners.Contains(t[cut].Word): return null;
                case { } intent and (SkillIntent.Delete or SkillIntent.Automatic or SkillIntent.Run or SkillIntent.List or SkillIntent.Describe): return intent;
                // "New skill please, save this one."
                case SkillIntent.Save { Name: null } save when t.Onward(cut).All(static w => MakeVerbs.Contains(w) || Closed(w)): return save;
            }
        }
        // "Morning setup, run it".
        List<List<Token>> clauses = [[]];
        foreach (var token in t.ToList())
        {
            if (token.AfterPause && clauses[^1].Count > 0) clauses.Add([]);
            clauses[^1].Add(token);
        }
        return clauses.Count > 1 ? ReadAcross(raw, clauses, new SkillIntent?[clauses.Count], names, wakeWord) : null;
    }

    private static bool IsPlainRunVerb(string word) => RunVerbs.Contains(word) && !VagueRunVerbs.Contains(word);

    /// <summary>Several sentences: one holds the request, another may hold the name or only comment.</summary>
    private static SkillIntent? ReadSeveral(string raw, List<List<Token>> sentences, IReadOnlyList<string> names, string wakeWord)
    {
        SkillIntent?[] intents = [.. sentences.Select(s => ReadSentence(raw, s, names, wakeWord))];
        bool hasSkillWord = sentences.Exists(static s => s.Exists(static w => IsSkillWord(w.Word)));
        var others = Enumerable.Range(0, sentences.Count);
        bool OthersQuote(int own) => others.Any(k => k != own && sentences[k].Exists(static w => w.Word != "say" && Quoting.Contains(w.Word)));
        string? NameIn(int k, int own) => NameGiven(raw, Trimmed(sentences[k], wakeWord), rightAfter: k == own + 1);

        if (Array.FindLastIndex(intents, static i => i is SkillIntent.Save) is >= 0 and var at && intents[at] is SkillIntent.Save save)
        {
            if (OthersQuote(at)) return null;
            string? name = save.Name;
            for (int k = at + 1; k < sentences.Count && name is null; k++) name = NameIn(k, at);
            for (int k = at - 1; k >= 0 && name is null; k--) name = NameIn(k, at);
            return save with { Name = name };
        }
        if (Array.FindIndex(intents, static i => i is SkillIntent.Start) is >= 0 and var begins && intents[begins] is SkillIntent.Start start)
        {
            if (OthersQuote(begins)) return null;
            string? name = start.Name;
            // What comes before may be a remark. What comes after it says what the skill is.
            List<int> left = [.. others.Where(k => k != begins && !(k < begins ? IsRemark(new Part(sentences[k]), wakeWord) : Trimmed(sentences[k], wakeWord).IsEmpty))];
            if (name is null && left.FindIndex(k => NameIn(k, begins) is not null) is >= 0 and var given)
            {
                name = NameIn(left[given], begins);
                left.RemoveAt(given);
            }
            // "Create a skill called tea break. Use what we just did."
            if (left.Count == 1 && WorkPointedAt(string.Join(' ', sentences[left[0]].Select(static w => w.Word)), wakeWord) is { } scope) return new SkillIntent.Save(name, scope);
            // Anything else says what it should do.
            return left.Count == 0 ? new SkillIntent.Start(name) : new SkillIntent.DoItFirst();
        }
        if (Array.FindIndex(intents, static i => i is SkillIntent.Rename { To: null }) is >= 0 and var renames && intents[renames] is SkillIntent.Rename rename &&
            others.Where(k => k != renames).Select(k => NameIn(k, renames)).FirstOrDefault(static n => n is not null) is { } newName) return rename with { To = newName };
        if (ReadAcross(raw, sentences, intents, names, wakeWord) is { } across) return across;
        // "Focus mode came on by itself again. Turn off automatic for that skill."
        if (hasSkillWord && sentences.Select(s => FindName(new Part(s), names)).FirstOrDefault(static f => f is not null)?.Match.Name is { } named)
        {
            foreach (var intent in intents)
            {
                switch (intent)
                {
                    case SkillIntent.Automatic { Name: null } automatic: return automatic with { Name = named };
                    case SkillIntent.Delete { Name: null }: return new SkillIntent.Delete(named, false);
                    case SkillIntent.Rename { Old: null } last: return last with { Old = named };
                }
            }
        }
        int only = Array.FindIndex(intents, static i => i is not null);
        if (only < 0 || !others.All(k => k == only || IsRemark(new Part(sentences[k]), wakeWord) || intents[k] == intents[only]))
        {
            // "Skills. What have I got?"
            var whole = Trimmed([.. sentences.SelectMany(static s => s)], wakeWord);
            return hasSkillWord && !whole.IsEmpty ? List(whole, FindName(whole, names)) : null;
        }
        if (intents[only] is SkillIntent.Run run && !hasSkillWord && sentences[only].Count > Tokens(run.Name).Count + 4) return null;
        return intents[only];
    }

    /// <summary>The name in one clause, what to do with it in another: "I never use the budget skill. Just wipe it."</summary>
    private static SkillIntent? ReadAcross(string raw, List<List<Token>> clauses, SkillIntent?[] intents, IReadOnlyList<string> names, string wakeWord)
    {
        bool hasSkillWord = clauses.Exists(static c => c.Exists(static w => IsSkillWord(w.Word)));
        for (int k = 0; k < clauses.Count; k++)
        {
            if (intents[k] is not (null or SkillIntent.Run)) continue;
            if (FindName(new Part(clauses[k]), names) is not { } found || !(found.Match.Exact || hasSkillWord) ||
                !(hasSkillWord || clauses[k].Count - (found.To - found.From) <= 2)) continue;
            for (int j = 0; j < clauses.Count; j++)
            {
                if (j == k) continue;
                var t = Trimmed(clauses[j], wakeWord);
                if (FindName(t, names) is not null ||
                    ReadPronoun(raw, t, found.Match.Name, [.. clauses[k].Select(static w => w.Word)], hasSkillWord) is not { } intent ||
                    !Enumerable.Range(0, clauses.Count).All(i => i == j || i == k || IsRemark(new Part(clauses[i]), wakeWord))) continue;
                return intent;
            }
        }
        return null;
    }

    /// <summary>"Run it", "just wipe it", "stop it running automatically", "make it money check": the skill was named before.</summary>
    private static SkillIntent? ReadPronoun(string raw, Part t, string name, List<string> complaint, bool hasSkillWord)
    {
        if (t.IsEmpty) return null;
        if (complaint.Contains("name") && hasSkillWord && t.Count > 2 && t.First is "make" or "call" or "name" or "rename" or "change" &&
            t[t.From + 1].Word is "it" or "that" or "this")
        {
            int i = t.From + 2;
            while (i + 1 < t.To && t[i].Word is "to" or "as" or "into") i++;
            return CleanName(raw, t, i, t.To) is { } called ? new SkillIntent.Rename(name, called) : null;
        }
        // Without the word "skill" only "run it" is clear: "weekly report. Open it" is about a file.
        if (!hasSkillWord && !IsPlainRunVerb(t.First)) return null;
        if (t.Places.Cast<int?>().FirstOrDefault(i => t[i!.Value].Word is "it" or "that" or "this" || (IsSkillWord(t[i.Value].Word) && i > t.From)) is not { } it) return null;
        int from = IsSkillWord(t[it].Word) && Determiners.Contains(t[it - 1].Word) ? it - 1 : it;
        List<string> own = [.. Tokens(name).Select(static w => w.Word)];
        List<string> said = [.. t.Before(from).Words, "the", .. own, "skill", .. t.Onward(it + 1).Words];
        return Parse(string.Join(' ', said), [name]) switch
        {
            SkillIntent.Run when hasSkillWord || said.Count <= own.Count + 6 => new SkillIntent.Run(name),
            SkillIntent.Delete delete when hasSkillWord => delete with { Name = name },
            SkillIntent.Automatic automatic => automatic with { Name = name },
            SkillIntent.Describe => new SkillIntent.Describe(name),
            _ => null
        };
    }

    private static readonly string[][] NameLeads =
        [["lets", "say"], ["say"], ["lets", "go", "with"], ["go", "with"], ["going", "with"], ["how", "about"], ["what", "about"], ["maybe"], ["something", "like"], ["its"]];

    /// <summary>The name given in a sentence of its own: "Call it X", "X would be a good name", "Let's say X", "X, that's the name", "X".</summary>
    private static string? NameGiven(string raw, Part t, bool rightAfter)
    {
        string? Named(int from, int to)
        {
            while (to - from > 1 && t[from].Word is "the" or "name" or "just" or "maybe" or "something" or "like" or "it" or "with") from++;
            bool isName = from < to && to - from <= 8 && t.Between(from, to).Any(static w => !Closed(w) && w is not ("no" or "name" or "yet" or "call" or "idea" or "sure"));
            return isName ? CleanName(raw, t, from, to) : null;
        }
        if (t.IsEmpty) return null;
        if (Cue(t, t.From) is { } cue && t.Before(cue.From).All(static w => Closed(w) || CueLeads.Contains(w)) && cue.To < t.To) return Named(cue.To, t.To);
        static bool IsNaming(string w) => w is "name" or "call" or "called" or "title" or "named";
        for (int link = t.From + 1; link < t.To; link++)
        {
            if (t[link].Word is not ("is" or "would" or "thats" or "that" or "sounds" or "could" or "should" or "will" or "might" or "as")) continue;
            if (t.Onward(link).Any(IsNaming) && !t.Before(link).Any(IsNaming)) return Named(t.From, link);
            break;
        }
        foreach (string[] lead in NameLeads)
            if (t.Count > lead.Length && t.StartsWith(lead)) return Named(t.From + lead.Length, t.To);
        if (!rightAfter || t.Count > 5 || CommandVerbs.Contains(t.First) || StatementStarts.Contains(t.First) || QuestionStarts.Contains(t.First) ||
            t.First is "what" or "which" or "can" or "could" or "would" or "will") return null;
        return Named(t.From, t.To);
    }
}
