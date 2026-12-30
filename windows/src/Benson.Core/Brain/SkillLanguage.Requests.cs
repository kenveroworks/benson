using System.Globalization;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What one request asks for, once it is only the request.</summary>
public static partial class SkillLanguage
{
    private static SkillIntent? Parse(string raw, Part all, Part t, IReadOnlyList<string> names)
    {
        var found = FindName(t, names);
        if (SkillPosition(t) is { } s)
        {
            if (Help(all, t) is { } help) return help;
            if (Cue(t, s + 1) is null && Automatic(t, found, hasSkillWord: true) is { } automatic) return automatic;
            if ((RenamePassively(raw, t, found, s) ?? RenameAfterwards(raw, t, found, s)) is { } renamed) return renamed;
            // A request to make one comes first: its name may look like anything.
            bool asksToRun = found is { Match.Exact: true } && t.Any(static w => w is "run" or "start" or "launch" or "use" or "trigger" or "execute") && !t.Any(MakeVerbs.Contains);
            if (!asksToRun && Save(raw, t, s, names) is { } save) return save;
            return Automatic(t, found, hasSkillWord: true)
                ?? Rename(raw, t, found, s)
                ?? Delete(t, found, s)
                ?? Edit(t, found)
                ?? List(t, found)
                ?? Describe(t, found)
                ?? Run(t, found, hasSkillWord: true)
                ?? Which(t, found)
                ?? Unknown(raw, t, found, s, names);
        }
        // Without the word "skill", only a saved skill's own name can make it a request about skills.
        if (found is null) return null;
        return Automatic(t, found, hasSkillWord: false)
            ?? RenamePassively(raw, t, found, null)
            ?? RenameAfterwards(raw, t, found, null)
            ?? Rename(raw, t, found, null)
            ?? Delete(t, found, null)
            ?? Describe(t, found)
            ?? Run(t, found, hasSkillWord: false);
    }

    private static List<string> Rest(Part t, FoundName? found) => [.. t.Places.Where(i => found?.Holds(i) != true).Select(i => t[i].Word)];

    private static SkillIntent? Help(Part all, Part t)
    {
        var words = t.Words;
        string first = words[0];
        string? second = words.ElementAtOrDefault(1);
        bool isNamed = all.Any(static w => w is "called" or "named");
        bool asks = first is "how" or "explain" or "help" or "where" || (first == "teach" && words.Contains("how")) || (first == "is" && words.Contains("possible"))
            || (first is "what" or "whats" && second is "is" or "are" or "a" or "do" or "does" or "can" && !words.Contains("have") && !words.Contains("my"))
            || (first == "tell" && words.Contains("about"))
            || (all.First is "is" or "would" && all.Any(static w => w is "possible" or "way") && !words.Contains("called") && !words.Contains("named")
                && !words.Exists(static w => w is "this" or "that" or "it" or "these" or "those"))
            || (all.First == "can" && all.At(all.From + 1) == "i" && !words.Contains("called") && !words.Contains("named"));
        if (!asks || !words.TrueForAll(HelpFill.Contains)) return null;
        // "What skills can I use" asks for the list.
        return first is "what" or "whats" && second is not null && IsSkillWord(second) ? null : new SkillIntent.Help();
    }

    // ---------------- making one ----------------

    /// <summary>Where the words are that announce a name: "called", "and let's call it", "the name should be", "under the name".</summary>
    private static (int From, int To)? Cue(Part t, int from)
    {
        for (int i = Math.Max(from, t.From); i < t.To; i++)
        {
            if (CueEnd(t, i) is not { } end) continue;
            // The words that lead up to it belong to it, back to the last thing that does not.
            int start = i;
            while (start > from && CueLeads.Contains(t[start - 1].Word) && !(t[start - 1].Word == "it" && start - 2 >= from && t[start - 2].Word != "give")) start--;
            while (end + 1 < t.To && t[end].Word is "like" or "just" or "maybe" or "something") end++;
            return (start, end);
        }
        return null;
    }

    private static int? CueEnd(Part t, int i)
    {
        switch (t[i].Word)
        {
            case "called" or "named" or "titled" or "labelled" or "labeled" or "entitled": return i + 1;
            case "known": return t.At(i + 1) == "as" ? i + 2 : null;
            case "call" or "name" or "title" or "label":
                if (t.At(i + 1) is "it" or "this" or "that" or "them")
                    return t.At(i + 1) is "this" or "that" && t.At(i + 2) is "one" or "thing" && i + 3 < t.To ? i + 3 : i + 2;
                if (t.At(i + 1) == "the" && t.At(i + 2) is "skill" or "skills" or "thing") return i + 3;
                if (t[i].Word is not ("name" or "title")) return null;
                int k = i + 1;
                while (t.At(k) is "is" or "should" or "will" or "would" or "can" or "could" or "might" or "be" or "being" or "of" or "as" or "to" or "it" or "just" or "put" or "use") k++;
                // "… as a skill, name budget"
                bool isAnnounced = i > t.From && t[i - 1].Word is "the" or "a" or "with" or "by";
                return k > i + 1 || t[i].AfterPause || isAnnounced || (k < t.To && t[k].AfterPause) ? k : null;
            default: return null;
        }
    }

    private static bool IsMaking(string word) => MakeVerbs.Contains(word) || WeakMakeVerbs.Contains(word);

    private static SkillIntent? Save(string raw, Part t, int s, IReadOnlyList<string> names)
    {
        string first = t.First;
        bool asksFor = first == "have" && t.At(t.From + 1) is { } second && (ObjectWords.Contains(second) || second == "a");
        if (QuestionStarts.Contains(first) && !asksFor) return null;

        // Split into what comes before "skill", the name, and what comes after.
        (int From, int To)? name = null;
        Part before = t.Before(s), after = t.Onward(s + 1);
        bool isDescribed = false, cueWasUsed = false;

        if (first is "call" or "name" && s == t.From + 2 && ObjectWords.Contains(t[t.From + 1].Word) && !after.IsEmpty)
        {
            // "Call this skill budget".
            name = (after.From, after.To);
            after = after.Nothing;
            cueWasUsed = true;
        }
        else if (Cue(t, s + 1) is { } cue)
        {
            var between = t.Between(s + 1, cue.From);
            if (!between.IsEmpty)
            {
                if (CompoundNouns.Contains(between.First)) return null;
                // "a skill for my mornings called …", "a skill and call it …", "a skill from that called …"
                isDescribed = !between.All(Closed);
                if (isDescribed && between.First is not ("for" or "that" or "which" or "to" or "so" or "about" or "of" or "with" or "from" or "out")) return null;
            }
            name = (cue.To, t.To);
            after = between;
            cueWasUsed = true;
        }
        else if (after.Count >= 2 && after.First is "as" or "under")
        {
            // "Save this skill as budget", "add that to my skills as budget".
            name = (after.From + 1, after.To);
            after = after.Nothing;
            cueWasUsed = true;
        }
        else if (Cue(t.Before(s), t.From) is { } early)
        {
            // "Call it budget and save it as a skill": the name ends where the next verb starts.
            int end = early.To;
            while (end < s && (end == early.To || !(t[end].Word is "and" or "as" || MakeVerbs.Contains(t[end].Word)))) end++;
            end = Math.Min(end, s);
            name = (early.To, end);
            var linking = t.Between(end, s);
            if (!linking.All(static w => Closed(w) || IsMaking(w))) return null;
            before = t.Before(early.From);
            if (before.IsEmpty) before = linking;
            cueWasUsed = true;
        }

        if (t[s].Word == "skills")
        {
            // "Add this to my skills", never "save this as skills".
            var lead = before.Words;
            if (lead.Count > 0 && lead[^1] is "my" or "your" or "the" or "our") lead.RemoveAt(lead.Count - 1);
            else if (lead.LastOrDefault() != "under") return null;
            if (!after.IsEmpty || lead.LastOrDefault() is not ("to" or "in" or "into" or "with" or "among" or "under" or "of")) return null;
        }

        var beforeWords = before.Words;
        bool pointsAtWork = beforeWords.Exists(ObjectWords.Contains) || PointsAtPast(beforeWords);

        // No cue: the name may stand next to "skill".
        if (name is null)
        {
            if (!after.IsEmpty)
            {
                var next = after[after.From];
                if (CompoundNouns.Contains(next.Word)) return null;
                bool hasArticle = before.Last is "a" or "an" or "my" or "new" or "another";
                var scopeAfter = after.Words;
                if (scopeAfter.TrueForAll(Closed) && (PointsAtPast(scopeAfter) || scopeAfter.Exists(ObjectWords.Contains) || scopeAfter.Count <= 2))
                {
                    // "a skill from what we just did"
                }
                else if (next.Word is "so" or "that" or "which" or "for" or "to" or "because" or "where" or "who" or "whenever" or "when" or "if" or "with" or "using" or "from" or "and" or "in" or "on" or "of" or "at")
                {
                    isDescribed = true;
                }
                else if (next.AfterPause && StatementStarts.Contains(next.Word))
                {
                    after = after.Nothing;
                }
                else if (next.AfterPause || (hasArticle && pointsAtWork && before.Any(static w => w is "as" or "into")) || NamesTheNewOne(before, after))
                {
                    name = (after.From, after.To);
                    after = after.Nothing;
                }
                else
                {
                    return null;
                }
            }
            if (name is null)
            {
                // "Save this as the morning setup skill", "save morning setup as a skill".
                List<int> odd = [.. before.Places.Where(i => !Closed(t[i].Word) && !IsMaking(t[i].Word))];
                if (odd.Count > 0)
                {
                    int from = odd[0], to = odd[^1];
                    // "As the evening wrap up skill": all of it is the name, small words too.
                    if (from - 2 >= before.From && t[from - 1].Word is "the" or "my" or "our" && t[from - 2].Word is "as" or "into" or "to" or "in" &&
                        !before.Onward(to).Any(static w => w is "as" or "into")) to = before.To - 1;
                    List<string> lead = before.Before(from).Words, trail = before.Onward(to + 1).Words;
                    bool isLinked = trail.Contains("as") || trail.Contains("into");
                    if (isLinked && lead.Count > 0 && MakeVerbs.Contains(lead[0]) && (PointsAtPast(lead) || lead.Exists(static w => ObjectWords.Contains(w) || TaskNouns.Contains(w))))
                    {
                        // "Save what you just did with the spreadsheet as a skill": says which work, not what to call it.
                        if (odd.Count > 6 || odd.Exists(i => CommandVerbs.Contains(t[i].Word))) return null;
                        beforeWords = [.. lead, .. trail];
                    }
                    else if (lead.LastOrDefault() is { } previous && (ObjectWords.Contains(previous) || TaskNouns.Contains(previous) || previous == "last"))
                    {
                        // "Save this design as a skill": says what it is, not what to call it.
                        if (to - from > 2 || !(isLinked || trail.Contains("a"))) return null;
                    }
                    else
                    {
                        bool becomes = PointsAtPast(lead) && lead.Contains("be") && lead.LastOrDefault() is "my" or "the" or "a";
                        // "Add it to my resume as a skill" puts it in the resume.
                        if (isLinked && lead.Exists(static w => w is "to" or "in" or "into" or "on")) return null;
                        if (lead.Count == 0 || !(becomes || IsMaking(lead[0]))) return null;
                        name = (from, to + 1);
                        beforeWords = [.. lead, .. trail];
                    }
                }
            }
        }

        // Everything that is not the name must be words for making a skill.
        bool hasStrong = beforeWords.Exists(MakeVerbs.Contains);
        List<string> strange = [.. beforeWords.Where(static w => !Closed(w) && !IsMaking(w))];
        // "Save the thing with the calendar as a skill called …" describes the work.
        bool asksForSomethingElse = Enumerable.Range(0, beforeWords.Count).Any(i => CommandVerbs.Contains(beforeWords[i]) && !Closed(beforeWords[i]) && !IsMaking(beforeWords[i]) &&
            !(i > 0 && beforeWords[i - 1] is "the" or "a" or "an" or "my" or "that" or "this" or "your"));
        bool describesWork = hasStrong && MakeVerbs.Contains(beforeWords[0]) && strange.Count <= 6 && SaysThatAsASkill(beforeWords) && !asksForSomethingElse &&
            beforeWords.Exists(static w => TaskNouns.Contains(w) || ObjectWords.Contains(w));
        // "Hang on to that as a skill called …": whatever the verb, "that as a skill" says enough.
        if (!(strange.Count == 0 || describesWork || (strange.Count <= 2 && !hasStrong && after.All(Closed) && SaysThatAsASkill(beforeWords) &&
            strange.TrueForAll(static w => !WordsAgainstRunning.Contains(w) && w is not ("dictate" or "note" or "text" or "say" or "list" or "post"))))) return null;
        if (beforeWords.Exists(Negations.Contains)) return null;
        if (!hasStrong && beforeWords.Exists(static w => RunVerbs.Contains(w) && !WeakMakeVerbs.Contains(w) && w is not ("go" or "start"))) return null;

        bool refersToWork = beforeWords.Exists(ObjectWords.Contains) || PointsAtPast(beforeWords)
            || (!isDescribed && (after.Any(ObjectWords.Contains) || PointsAtPast(after.Words)))
            || (name is { } n && ScopeCut(t, n.From, n.To) is not null)
            || (cueWasUsed && beforeWords.Contains("new") && beforeWords.Exists(static w => w is "add" or "do" or "get" or "have"));
        bool isPlainNoun = beforeWords.TrueForAll(static w => w is "a" or "an" or "new" or "my" or "the" or "another");

        string? called = null;
        if (name is { } range)
        {
            called = CleanName(raw, t, range.From, range.To);
            if (called is null && !cueWasUsed) return null;
        }

        if (!(hasStrong || refersToWork || (isPlainNoun && (called is not null || isDescribed || beforeWords.Contains("new"))))) return null;
        // "I need a new skill" is about the user.
        if (isPlainNoun && called is null && !refersToWork && !isDescribed && Tokens(raw).Take(6).Any(static w => w.Word is "need" or "want" or "learn" or "get")) return null;
        // "The skill called morning setup" asks for it; "a skill called morning setup" makes it.
        if (isPlainNoun && !beforeWords.Contains("new") && called is not null && SavedName(called, names) is not null) return null;
        if (isPlainNoun && beforeWords.FirstOrDefault() is null or "the" or "my" && !beforeWords.Contains("new") && !refersToWork) return null;
        // "Take/use/do/get/have a skill" is not making one.
        if (!hasStrong && !refersToWork && !isPlainNoun) return null;

        string? verb = beforeWords.Find(MakeVerbs.Contains);
        // Only a description of what it should do: Benson learns by being shown.
        if (isDescribed && !refersToWork)
        {
            if (!isPlainNoun && verb is not ("make" or "create" or "build" or "record" or "learn" or "define" or "generate" or "save" or "remember")) return null;
            // "Learn a skill to impress my boss": a skill of the user's own.
            if (verb == "learn" || (called is null && isPlainNoun && !after.Any(static w => w is "opens" or "open" or "that" or "which" or "called"))) return null;
            return new SkillIntent.DoItFirst();
        }
        // Without pointing at anything done, a bare "learn a new skill" is about the user.
        if (!refersToWork && called is null && verb is not (null or "save" or "make" or "create" or "record" or "build")) return null;

        // "Add this to the morning setup skill".
        if (name is { } place && !cueWasUsed && called is not null && beforeWords.FirstOrDefault() is "add" or "put" && place.From > t.From &&
            t.Before(place.From).Any(static w => w is "to" or "into" or "in") && SavedName(called, names) is { } saved) return new SkillIntent.Add(saved);
        if (!refersToWork)
        {
            // "A skill called tea break, you open Spotify": where the name ends is for the model to say.
            if (name is { } said && (said.To - said.From > 4 || Enumerable.Range(said.From + 1, Math.Max(0, said.To - said.From - 1)).Any(i => t[i].AfterPause))) return new SkillIntent.DoItFirst();
            // "Make a skill called morning setup": nothing says that what was just done should be in it.
            if (!beforeWords.Exists(KeepVerbs.Contains)) return new SkillIntent.Start(called);
        }
        List<string> scopeWords = [.. t.Places.Where(i => name is not { } own || i < own.From || i >= own.To).Select(i => t[i].Word)];
        // The scope words that ended up at the end of a spoken name ("… called budget from the last two steps").
        if (name is { } full && ScopeCut(t, full.From, full.To) is { } cut) scopeWords.AddRange(t.Between(cut, full.To).Words);
        return new SkillIntent.Save(called, ScopeOf(scopeWords));
    }

    /// <summary>"Create the skill stream setup from this". "Make the skill faster" says something else.</summary>
    private static bool NamesTheNewOne(Part before, Part after)
    {
        if (before.IsEmpty || !before.Without(1).All(Determiners.Contains)) return false;
        return before.First is "create" or "define" or "register" ||
            (before.First is "save" or "record" or "build" or "make" or "add" or "store" && ScopeCut(after, after.From, after.To) is not null);
    }

    /// <summary>"Bundle up the last five steps into a …", "package that up as a …".</summary>
    private static bool SaysThatAsASkill(List<string> before)
    {
        int link = before.FindLastIndex(static w => w is "as" or "into");
        if (link <= 0) return false;
        var work = before[..link];
        return (work.Exists(static w => ObjectWords.Contains(w) || TaskNouns.Contains(w)) || PointsAtPast(work)) &&
            before[(link + 1)..].TrueForAll(static w => w is "a" or "an" or "my" or "one" or "new" or "another" or "the");
    }

    private static bool Closed(string word) =>
        Glue.Contains(word) || ObjectWords.Contains(word) || TaskNouns.Contains(word) || DoneWords.Contains(word) || NumberOf(word) is not null || IsSkillWord(word) || Courtesy.Contains(word);

    private static int? NumberOf(string word) =>
        int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int digits) ? digits : Numbers.TryGetValue(word, out int said) ? said : null;

    /// <summary>"What we just did", "the last two things", "all of it".</summary>
    private static bool PointsAtPast(List<string> words)
    {
        if (words.Exists(static w => w is "did" or "done" or "doing") && words.Exists(static w => w is "we" or "i" or "you" or "ive" or "weve" or "youve" or "just" or "what")) return true;
        if (words.Exists(static w => w is "last" or "previous" or "recent" or "latest" or "past")) return true;
        if (words.Exists(static w => w is "steps" or "commands" or "actions" or "sequence" or "workflow" or "routine") && words.Exists(static w => w is "the" or "those" or "these" or "all" or "my")) return true;
        return (words.Contains("had") && words.Contains("do")) || words.Exists(static w => w is "asked" or "told" or "happened");
    }

    /// <summary>Where words about what was done begin inside a name.</summary>
    private static int? ScopeCut(Part t, int from, int to)
    {
        for (int i = from + 1; i < to; i++)
        {
            string word = t[i].Word;
            var tail = t.Between(i, to).Words;
            if (word is "that" or "from" or "made" or "using" or "out" or "with" or "based" or "of" or "for" && tail.Count >= 2 && tail.TrueForAll(Closed) &&
                (tail.Exists(ObjectWords.Contains) || PointsAtPast(tail))) return i;
            if (tail.Count < 3) continue;
            // "… and save it", "… and keep it for later"
            if (word == "and" && IsMaking(tail[1]) && ObjectWords.Contains(tail[2])) return i;
            // "… so I can use it tomorrow"
            if (word == "so" && tail[1] is "i" or "we" or "that" or "you" or "it" or "next") return i;
        }
        return null;
    }

    private static readonly char[] AroundNames = [' ', ',', '.', '!', '?', ';', ':', '"', '\'', '\u201C', '\u201D'];

    private static string? CleanName(string raw, Part t, int from, int to)
    {
        int low = from, high = ScopeCut(t, from, to) ?? to;
        for (int i = low + 1; i < high; i++) if (t[i].AfterStop) high = i;
        // "called, um, budget", "called the budget one"
        while (high - low > 1 && t[low].Word is "um" or "uh" or "er" or "like" or "just") low++;
        while (high > low && Courtesy.Contains(t[high - 1].Word)) high--;
        while (high - low > 2 && t[high - 2].Word == "for" && t[high - 1].Word == "me") high -= 2;
        while (high - low > 2 && t[high - 2].Word == "thank" && t[high - 1].Word == "you") high -= 2;
        // "… called budget and save it", "… called morning setup skill"
        while (high - low > 1 && IsSkillWord(t[high - 1].Word)) high--;
        if (low >= high) return null;
        string name = string.Join(' ', raw[t[low].From..t[high - 1].To].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(AroundNames);
        return name.Length == 0 ? null : name;
    }

    private static SkillScope ScopeOf(List<string> words)
    {
        int at = words.FindIndex(static w => w is "last" or "previous" or "past" or "latest");
        if (at >= 0)
        {
            List<string> next = [.. words.Skip(at + 1).Take(3)];
            if (next.Exists(static w => w is "minute" or "minutes" or "hour" or "while" or "bit")) return SkillScope.Recent;
            foreach (string word in next)
            {
                if (NumberOf(word) is > 0 and var count && (word != "one" || next[0] != "one")) return new(count);
                if (word is "thing" or "step" or "command" or "task" or "action" or "one" or "bit" or "request" or "part") return new(1);
            }
        }
        for (int i = 0; i + 2 < words.Count; i++)
            if (words[i + 1] is "last" or "previous" && NumberOf(words[i]) is > 0 and var count) return new(count);
        bool isAll = words.Exists(static w => w is "everything" or "all" or "whole");
        return isAll && (words.Exists(static w => w is "session" or "today" or "far" or "beginning") || (words.Contains("everything") && words.Contains("did") && !words.Contains("just")))
            ? SkillScope.Everything : SkillScope.Recent;
    }

    /// <summary>
    /// Reads "what we just did" or "the last two things", said when Benson asked what a skill should do. Null when the words say
    /// anything else.
    /// </summary>
    public static SkillScope? WorkPointedAt(string raw, string wakeWord = "benson")
    {
        string said = WakeWordMatcher.TrimWhitespaceAndPunctuation(WakeWordMatcher.StripLeadingWakeWord(raw, wakeWord) ?? raw);
        List<string> words = [.. Tokens(said).Select(static w => w.Word)];
        // "My morning routine" names some work, it does not point at it.
        bool saysDone = words.Exists(static w => w is "did" or "done" or "doing");
        if (!saysDone && !(words.Exists(static w => ObjectWords.Contains(w) || w is "last" or "previous") && words.TrueForAll(static w => Closed(w) || IsMaking(w)))) return null;
        return Parse($"save {said} as a skill", [], wakeWord) is SkillIntent.Save { Name: null, Scope: var scope } ? scope : null;
    }

    private static readonly string[][] AnswerLeads =
    [
        ["how", "about"], ["what", "about"], ["it", "should", "be"], ["it", "is"], ["its"], ["the", "name", "is"], ["name", "it"], ["call", "it"], ["make", "it"], ["use"], ["with"]
    ];

    /// <summary>Reads the answer to "What should I call it?".</summary>
    public static string? NameAnswer(string raw, string wakeWord = "benson")
    {
        var t = Trimmed(Tokens(raw), wakeWord, endsInName: true);
        if (t.IsEmpty) return null;
        if (Cue(t, t.From) is { } cue && cue.From == t.From && cue.To < t.To) return CleanName(raw, t, cue.To, t.To);
        foreach (string[] lead in AnswerLeads)
            if (t.Count > lead.Length && t.StartsWith(lead)) return CleanName(raw, t, t.From + lead.Length, t.To);
        var bare = Trimmed(Tokens(raw), wakeWord, isName: true);
        return CleanName(raw, bare, bare.From, bare.To);
    }

    // ---------------- using, changing, deleting ----------------

    private static SkillIntent? Run(Part t, FoundName? found, bool hasSkillWord)
    {
        if (found is null) return null;
        var words = Rest(t, found);
        void Drop(int count) => words.RemoveRange(Math.Max(0, words.Count - count), Math.Min(count, words.Count));
        var after = t.Onward(found.To);
        if (hasSkillWord && RunVerbs.Contains(t.First))
        {
            List<string> tail = [.. after.Words.SkipWhile(IsSkillWord)];
            if (tail.Count >= 3 && tail[0] is "to" or "so" && tail.TrueForAll(PurposeFill.Contains)) Drop(tail.Count);
        }
        bool maySwitch = hasSkillWord && !words.Contains("off");
        if (after.Index(static w => w == "while") is { } during && t.At(during + 1) is "i" or "we" or "im" or "were" && t.To - during <= 7 &&
            IsPlainRunVerb(t.First) && found.Match.Exact)
        {
            Drop(t.To - during);
        }
        else if (hasSkillWord && after.Places.Cast<int?>().FirstOrDefault(i => t[i!.Value].Word == "and" && t.At(i.Value + 1) is "tell" or "let" && t.At(i.Value + 2) == "me") is { } and &&
            t.Last is "done" or "finished" or "ready" or "over" or "know")
        {
            // "… and tell me when it's finished": Benson makes a sound when it is.
            Drop(t.To - and);
        }
        // "Run the standup skill before my ten o'clock": when, not what.
        if (hasSkillWord && after.Index(static w => w is "before" or "because" or "since") is { } when && t.To - when <= 7 &&
            !t.Onward(when).Any(static w => CommandVerbs.Contains(w) || IsSkillWord(w))) Drop(t.To - when);
        if (!words.TrueForAll(w => RunVerbs.Contains(w) || RunFill.Contains(w) || (maySwitch && w is "put" or "turn" or "switch" or "on" or "in" or "enter" or "bring" or "pull"))) return null;
        // "Run a weekly report" wants a new one.
        if (!hasSkillWord && t.Before(found.From).Last is "a" or "an") return null;
        // "Open budget" and "play focus mode" are more likely about a file and a song.
        if (!hasSkillWord && words.Exists(VagueRunVerbs.Contains) && !words.Exists(IsPlainRunVerb)) return null;
        return new SkillIntent.Run(found.Match.Name);
    }

    private static SkillIntent? Which(Part t, FoundName? found) =>
        found is null && t.Any(RunVerbs.Contains) && t.All(static w => RunVerbs.Contains(w) || RunFill.Contains(w) || w is "one" or "of" or "some" or "any") ? new SkillIntent.Which() : null;

    /// <summary>They asked for a skill by a name that is not there. Only in wordings that can't mean anything else.</summary>
    private static SkillIntent? Unknown(string raw, Part t, FoundName? found, int s, IReadOnlyList<string> names)
    {
        if (found is not null || t[s].Word != "skill") return null;
        bool isRun = RunVerbs.Contains(t.First), isDelete = DeleteVerbs.Contains(t.First), isRename = t.First == "rename";
        if (!(isRun || isDelete || isRename || s <= t.From + 1)) return null;
        if (Cue(t, s + 1) is { } cue && cue.From == s + 1 && cue.To < t.To)
        {
            int end = isRename ? t.Onward(cue.To).Index(static w => w == "to") ?? t.To : t.To;
            return end > cue.To && CleanName(raw, t, cue.To, end) is { } called ? new SkillIntent.Unknown(called) : null;
        }
        if (names.Count == 0 || !(isRun || isDelete)) return null;
        static bool IsPreposition(string w) => w is "on" or "in" or "to" or "at" or "for" or "from" or "of" or "with" or "and" or "by" or "into" or "about";
        Part after = t.Onward(s + 1), between = t.Between(Math.Min(t.From + 1, s), s);
        if (!after.IsEmpty && !VagueRunVerbs.Contains(t.First) && between.All(Determiners.Contains) && after.Count <= 5 && !CompoundNouns.Contains(after.First) &&
            !after.Any(IsPreposition) && CleanName(raw, t, after.From, after.To) is { } behind) return new SkillIntent.Unknown(behind);
        if (isRun && after.IsEmpty && between.Count is >= 2 and <= 5 && between.First is "the" or "my" &&
            !between.Any(IsPreposition) && CleanName(raw, t, between.From + 1, s) is { } inFront) return new SkillIntent.Unknown(inFront);
        return null;
    }

    private static SkillIntent? List(Part t, FoundName? found)
    {
        if (found is not null || t.Count < 2) return null;
        var words = t.Words;
        if (!words.TrueForAll(static w => ShowWords.Contains(w) || ShowFill.Contains(w))) return null;
        bool asks = words.Exists(ShowWords.Contains) || (words.Contains("skills") && words.Exists(static w => w is "names" or "name" or "put"));
        bool isMine = words.Contains("skills") && words.Exists(static w => w is "my" or "all" or "saved");
        return asks || (isMine && !words.Contains("run") && !words.Contains("use")) ? new SkillIntent.List() : null;
    }

    private static SkillIntent? Describe(Part t, FoundName? found)
    {
        if (found is null) return null;
        var words = Rest(t, found);
        if (!words.Exists(static w => w is "what" or "whats" or "how" or "show" or "explain" or "describe" or "tell" or "view" or "see" or "read" or "steps" or "inside" or "list" or "look" or
                "walk" or "break" or "remind") ||
            (words.Exists(static w => w is "run" or "start" or "launch") && !words.Exists(static w => w is "what" or "how" or "happens")) ||
            !words.TrueForAll(DescribeFill.Contains)) return null;
        // "Show me the weekly report" and "what's in the budget" ask for the thing itself.
        bool isAboutDoing = words.Exists(static w => w is "do" or "does" or "steps" or "step" or "happens" or "walk" or "work" or "works" or "consist");
        return isAboutDoing || words.Exists(IsSkillWord) ? new SkillIntent.Describe(found.Match.Name) : null;
    }

    private static SkillIntent? Delete(Part t, FoundName? found, int? skill)
    {
        var words = Rest(t, found);
        bool deletes = words.Exists(DeleteVerbs.Contains) ||
            (skill is not null && words.Exists(static w => w is "take" or "get" or "pull" or "cut") && words.Exists(static w => w is "off" or "out" or "away"));
        // "I don't need the morning setup skill anymore."
        bool isDone = words.Exists(static w => w is "dont" or "no") && words.Exists(static w => w is "need" or "want" or "use") && words.Exists(static w => w is "anymore" or "longer" or "more");
        if (!deletes && !isDone) return null;
        if (!words.TrueForAll(w => DeleteVerbs.Contains(w) || ChangeFill.Contains(w) ||
            (isDone && w is "dont" or "no" or "longer" or "use" or "need" or "want" or "anymore" or "more"))) return null;
        if (found is not null) return new SkillIntent.Delete(found.Match.Name, skill is not null && found.Match.Exact && deletes);
        if (skill is not { } at || !deletes) return null;
        if ((t[at].Word == "skills" && words.Exists(DeleteVerbs.Contains)) || words.Contains("all") || words.Contains("every")) return new SkillIntent.DeleteAll();
        return words.Exists(static w => w is "this" or "that" or "it" or "last") ? new SkillIntent.Delete(null, false) : null;
    }

    private static SkillIntent? Automatic(Part t, FoundName? found, bool hasSkillWord)
    {
        var words = Rest(t, found);
        bool isItself = words.Contains("itself") || (words.Contains("its") && words.Contains("own"));
        bool onlyWhenAsked = words.Contains("only") && words.Exists(static w => w is "ask" or "say" or "tell");
        if (!(words.Exists(AutomaticWords.Contains) || isItself || onlyWhenAsked) || (found is null && !hasSkillWord)) return null;
        if (!words.TrueForAll(static w => AutomaticWords.Contains(w) || RunVerbs.Contains(w) || RunFill.Contains(w) ||
            w is "turn" or "on" or "off" or "enable" or "disable" or "make" or "let" or "stop" or "allow" or "set" or "switch" or "mode" or "by" or "itself" or "its" or "own" or
                "dont" or "never" or "not" or "always" or "be" or "when" or "say" or "ask" or "using" or "matching" or "triggering" or "launching" or "of" or "in" or "is" or
                "should" or "it" or "keep" or "from" or "no" or "longer" or "anymore" or "have" or "use" or "more" or "whenever" or "only" or "tell" or "fits" or "match" or "matches" or "feature")) return null;
        // "To go off automatically" means to run.
        int off = words.IndexOf("off");
        if (off > 0 && words[off - 1] is "go" or "goes") words.RemoveAt(off);
        bool isOff = onlyWhenAsked || words.Exists(static w => w is "off" or "disable" or "stop" or "dont" or "never" or "not" or "no");
        return new SkillIntent.Automatic(found?.Match.Name, !isOff);
    }

    private static SkillIntent? Edit(Part t, FoundName? found)
    {
        if (found is null || !EditVerbs.Contains(t.First)) return null;
        var words = Rest(t, found);
        // "Change the morning setup skill to open Spotify too": the new behaviour is free text.
        int skill = words.FindIndex(IsSkillWord);
        return skill >= 0 && words.Take(skill).Skip(1).All(ChangeFill.Contains) ? new SkillIntent.Edit(found.Match.Name) : null;
    }

    private static SkillIntent? Rename(string raw, Part t, FoundName? found, int? skill)
    {
        string first = t.First;
        bool saysName = t.Words.Take(9).Any(static w => w is "name" or "title" or "called");
        bool isRename = first == "rename" || (saysName && first is "change" or "update" or "switch" or "set" or "edit" or "give");
        bool isCall = first is "call" or "name";
        if (!isRename && !isCall) return null;
        // The old name: the saved skill named first in the sentence.
        if (found is null) return skill is null ? null : RenameLast(raw, t, skill);
        var between = t.Between(Math.Min(t.From + 1, found.From), found.From);
        // "Rename that skill to morning setup": the saved name is the new one.
        if (isRename && !between.All(static w => w is "the" or "my" or "what" or "of" or "name" or "title" or "skill" or "skills" or "called" or "named" or "that" or "this" or "it" or "last" or
            "saved" or "our" or "a" or "new" or "from" or "for")) return RenameLast(raw, t, skill);
        // The name was found after "to": it is the new name of the last skill.
        if (between.Any(static w => w == "to")) return RenameLast(raw, t, skill);
        if (!(skill is not null || found.Match.Exact || (first == "rename" && Tokens(found.Match.Name).Count > 1))) return null;
        string old = found.Match.Name;
        int i = found.To;
        // "Rename the budget file to …" is about a file.
        if (skill is null && i < t.To && !isCall && t[i].Word is not ("to" or "as" or "into" or "called" or "name" or "title" or "should" or "be")) return null;
        while (t.At(i) is "skill" or "skills" or "s" or "a" or "new" or "name" or "title" or "is" or "should" or "be" or "from") i++;
        while (t.At(i) is "to" or "as" or "into" or "called" or "named" or "be") i++;
        if (first == "give" && i + 2 < t.To && t[i].Word == "the" && t[i + 1].Word == "name") i += 2;
        int end = t.To;
        while (end > i && t[end - 1].Word is "instead" or "on" or "now" or "from") end--;
        if (i >= end) return isRename ? new SkillIntent.Rename(old, null) : null;
        // "Call morning setup" might be about a person; "call the morning setup skill work start" is not.
        if (isCall && skill is null && t.Last != "instead") return null;
        return new SkillIntent.Rename(old, CleanName(raw, t, i, end));
    }

    /// <summary>"The standup skill should be called team check in", "I want morning setup to be named wake up".</summary>
    private static SkillIntent? RenamePassively(string raw, Part t, FoundName? found, int? skill)
    {
        if (found is null || !(skill is not null || found.Match.Exact) ||
            !t.Before(found.From).All(static w => Determiners.Contains(w) || w is "skill" or "have" or "make" or "change" or "called" or "named" or "get" or "like")) return null;
        int i = found.To;
        if (i < t.To && IsSkillWord(t[i].Word)) i++;
        bool saysBe = false;
        while (t.At(i) is "to" or "should" or "will" or "is" or "was" or "were" or "be" or "needs" or "now" or "can" or "could" or "from" or "on" or "just" or "get" or "gets" or "rather")
        {
            saysBe |= t[i].Word is "be" or "is" or "was" or "were" or "get" or "gets";
            i++;
        }
        if (!saysBe || i + 1 >= t.To || t[i].Word is not ("called" or "named" or "renamed" or "titled")) return null;
        i++;
        while (i + 1 < t.To && t[i].Word is "to" or "as") i++;
        // "Standup should be called off".
        if (skill is null && t[i].Word is "off" or "back" or "in" or "out" or "by" or "at" or "for" or "on") return null;
        return CleanName(raw, t, i, WithoutInstead(t, i)) is { } called ? new SkillIntent.Rename(found.Match.Name, called) : null;
    }

    private static int WithoutInstead(Part t, int from)
    {
        int end = t.To;
        while (end - 1 > from && t[end - 1].Word is "instead" or "now") end--;
        return end;
    }

    /// <summary>"I don't like the name invoice Anna, rename it to Anna billing", "instead of morning setup call that skill sunrise".</summary>
    private static SkillIntent? RenameAfterwards(string raw, Part t, FoundName? found, int? skill)
    {
        if (found is null) return null;
        int verb = -1;
        for (int k = found.To; k + 1 < t.To && verb < 0; k++)
            if (t[k].Word is "rename" or "call" or "name" or "change" && t[k + 1].Word is "it" or "that" or "this" or "the") verb = k;
        if (verb < 0 || !(verb > found.To || skill is not null || t.Before(found.From).Any(static w => w is "instead" or "name"))) return null;
        List<string> before = [.. t.Before(verb).Places.Where(k => !found.Holds(k)).Select(k => t[k].Word)];
        bool complains = skill is not null && t[verb].Word == "rename" && before.Count > 0 && !CommandVerbs.Contains(before[0]);
        if (!complains && !before.TrueForAll(static w => w is "i" or "dont" or "do" or "not" or "like" or "love" or "hate" or "the" or "my" or "a" or "name" or "title" or "instead" or "of" or "skill" or
            "is" or "isnt" or "too" or "long" or "bad" or "wrong" or "old" or "want" or "to" or "change" or "anymore" or "lets" or "so" or "and" or "please" or "just" or "can" or "you" or "we" or
            "should" or "for" or "called" or "named")) return null;
        if (!(t[verb].Word == "rename" || skill is not null || before.Contains("name") || before.Contains("instead"))) return null;
        int i = verb + 2;
        while (t.At(i) is "skill" or "skills" or "to" or "as" or "into" or "one") i++;
        if (i >= t.To) return null;
        return CleanName(raw, t, i, WithoutInstead(t, i)) is { } called ? new SkillIntent.Rename(found.Match.Name, called) : null;
    }

    /// <summary>"Rename that skill to budget", "rename it budget" (with the word "skill" somewhere).</summary>
    private static SkillIntent? RenameLast(string raw, Part t, int? skill)
    {
        if (skill is not { } at || t[at].Word != "skill" || !(t.First == "rename" || t.Any(static w => w == "name"))) return null;
        var between = t.Between(Math.Min(t.From + 1, at), at);
        if (!between.All(static w => w is "the" or "my" or "that" or "this" or "last" or "name" or "of" or "it" or "new") || !between.Any(static w => w is "that" or "this" or "last" or "it")) return null;
        int i = at + 1;
        while (t.At(i) is "to" or "as" or "into" or "called" or "s" or "name") i++;
        if (i >= t.To) return new SkillIntent.Rename(null, null);
        return CleanName(raw, t, i, t.To) is { } called ? new SkillIntent.Rename(null, called) : null;
    }
}
