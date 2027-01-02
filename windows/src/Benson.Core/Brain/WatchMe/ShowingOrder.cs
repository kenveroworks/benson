using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What the user tells Benson while they show it a task. Everything else they say then is a remark about the task.</summary>
public enum ShowingOrder { Done, Pause, GoOn, Again, Drop }

/// <summary>Understands "watch me do this", and what ends or stops the watching.</summary>
/// <remarks>
/// No list of sentences: a request is somebody who watches and somebody who does it, and an order while Benson watches is one
/// word that says it with nothing left over. "I'm done" ends it, "I'm done with Anna's mail, now Tom's" is a remark.
/// </remarks>
public static class ShowingOrders
{
    // ---------------- starting ----------------

    private static readonly HashSet<string> LeadIn =
    [
        "hey", "hi", "ok", "okay", "so", "now", "well", "right", "alright", "please", "can", "could", "would", "will", "you", "just", "i", "want", "need", "to",
        "like", "i'd", "id", "and", "then", "go", "ahead", "first", "here", "let's", "lets", "yes", "yeah", "no", "actually"
    ];
    private static readonly HashSet<string> LookVerbs = ["watch", "observe", "see", "look", "learn", "study"];
    private static readonly HashSet<string> ShowVerbs = ["show", "teach", "demonstrate"];
    /// <summary>After "watch me": a film or a song goes on like this, a task does not.</summary>
    private static readonly HashSet<string> NoTask = ["by", "on", "in", "from", "movie", "song", "video", "trailer", "episode"];
    private static readonly HashSet<string> TaskWords = ["task", "skill", "routine", "workflow", "process", "steps", "job", "thing", "one", "way"];

    /// <summary>The words clearly ask Benson to watch the user do something.</summary>
    public static bool Starts(string said, string wakeWord = "benson")
    {
        var words = Words(said, wakeWord);
        // "Let me show you", "I'll teach you how I do my invoices": who shows comes before the verb.
        for (int i = 0; i + 1 < words.Count && i < 9; i++)
        {
            if (!ShowVerbs.Contains(words[i]) || words[i + 1] != "you") continue;
            var before = words.Take(i).ToList();
            bool isMe = before.Exists(static w => w is "me" or "i" or "i'll" or "ill" or "i'm" or "im" or "i'd" or "id" or "gonna");
            if (!isMe || before.Exists(static w => w is "don't" or "dont" or "not" or "never" or "did" or "didn't" or "didnt" or "already" or "if")) return false;
            var rest = words.Skip(i + 2).ToList();
            return rest.Count == 0 || IsHow(rest) || IsThisTask(rest);
        }
        int at = 0;
        while (at < words.Count - 1 && LeadIn.Contains(words[at])) at++;
        if (at >= words.Count || !LookVerbs.Contains(words[at])) return false;
        var after = words.Skip(at + 1).ToList();
        if (words[at] == "learn" && after is ["this"] or ["this", "from", "me"] or ["from", "me", ..] or ["by", "watching", ..]) return true;
        if (words[at] == "learn" && after is ["this", _] && TaskWords.Contains(after[1])) return true;
        if (IsHow(after)) return true;
        return words[at] is "watch" or "observe" && after is ["me", .. var doing] && !(doing.Count > 0 && NoTask.Contains(doing[0]));
    }

    /// <summary>"how I do my invoices", "what I do now".</summary>
    private static bool IsHow(List<string> rest) =>
        rest is ["how", ..] && rest.Take(6).Any(static w => w is "i" or "i'm" or "im" or "to" or "it's" or "its" or "this") ||
        rest is ["what", "i" or "i'm" or "im", ..];

    private static bool IsThisTask(List<string> rest) =>
        rest is ["this" or "it"] or ["this" or "it", "once" or "now" or "first"] || (rest.Count <= 8 && rest[0] is "a" or "my" or "the" or "this" && TaskWords.Contains(rest[^1]) && rest[^1] is not "thing" and not "way");

    /// <summary>
    /// The words may ask for it in another way ("remember what I'm about to do"). The model is told then how to start it; it knows
    /// better than any list.
    /// </summary>
    public static bool MayStart(string said, string wakeWord = "benson")
    {
        var words = Words(said, wakeWord);
        return words.Exists(static w => w is "watch" or "watching" or "observe" or "learn" or "show" or "teach" or "demonstrate" or "record" or "remember" or "memorize" or "memorise" or
                   "copy" or "follow" or "imitate" or "repeat" or "note") &&
               words.Exists(static w => w is "me" or "i" or "i'm" or "im" or "i'll" or "my" or "myself");
    }

    // ---------------- while it watches ----------------

    private static readonly HashSet<string> Small =
    [
        "ok", "okay", "so", "and", "now", "then", "i", "i'm", "im", "am", "we", "we're", "that", "that's", "thats", "was", "is", "it", "it's", "its", "this", "all", "right", "alright",
        "well", "yeah", "yes", "yep", "there", "you", "go", "can", "could", "please", "the", "a", "just", "for", "with", "me", "my", "here", "think", "great", "good", "cool", "perfect",
        "thanks", "thank", "watching", "recording", "showing", "noting", "learning", "task", "skill", "benson", "of", "at", "to", "be", "should", "about", "wraps", "up", "again", "on",
        "moment", "second", "sec", "minute", "bit", "one", "while", "quick", "quickly", "have", "i've", "ive", "we've", "everything", "let's", "lets", "don't", "dont", "no", "not"
    ];
    private static readonly HashSet<string> Ends = ["done", "finished", "finish", "stop", "end", "complete", "completed", "enough", "finito"];

    /// <summary>What these words tell Benson while it watches, or null when they are a remark about the task.</summary>
    public static ShowingOrder? Read(string said, string wakeWord = "benson")
    {
        var words = Words(said, wakeWord);
        if (words.Count is 0 or > 12) return null;
        bool Only(params string[] core) => words.TrueForAll(w => Small.Contains(w) || core.Contains(w));
        bool Has(string word) => words.Contains(word);
        string flat = $" {string.Join(' ', words)} ";
        bool Says(string phrase) => flat.Contains($" {phrase} ", StringComparison.Ordinal);

        if ((Has("cancel") && Only("cancel")) || (Says("never mind") && Only("never", "mind")) || (Has("nevermind") && Only("nevermind")) ||
            (Has("forget") && words.Count <= 6 && Only("forget")) || (Has("discard") && Only("discard")) || (Says("throw it away") || Says("throw that away") ? Only("throw", "away") : false)) return ShowingOrder.Drop;
        if ((Has("start") || Has("begin")) && (Has("over") || Has("again") || Has("fresh")) && Only("start", "begin", "over", "fresh", "beginning", "from", "scratch")) return ShowingOrder.Again;
        if (Says("from the beginning") && Only("from", "beginning", "again", "start")) return ShowingOrder.Again;
        if ((Has("pause") && Only("pause")) || (Has("wait") && Only("wait")) || (Has("hold") && Says("hold on") && Only("hold")) ||
            ((Says("don't watch") || Says("dont watch") || Says("stop watching") || Says("not watch")) && (Has("second") || Has("moment") || Has("minute") || Has("bit") || Has("sec") || Says("this") || Has("while")) && Only("watch", "stop"))) return ShowingOrder.Pause;
        if ((Has("continue") && Only("continue")) || (Has("resume") && Only("resume")) || (Says("go on") && Only()) || (Has("carry") && Says("carry on") && Only("carry")) ||
            (Has("keep") && Only("keep", "watch")) || (Says("watch again") && Only("watch"))) return ShowingOrder.GoOn;
        if (words.Exists(Ends.Contains) && Only([.. Ends])) return ShowingOrder.Done;
        bool points = words[0] is "that's" or "thats" || Says("that was") || Says("that is") || Says("that's") || Says("this is");
        string? last = words.FindLast(static w => w is not ("thanks" or "thank" or "you" or "then" or "now" or "for" or "please" or "okay" or "ok"));
        return points && Only() && last is "it" or "all" or "everything" ? ShowingOrder.Done : null;
    }

    private static List<string> Words(string said, string wakeWord) => DesktopCommand.Split((WakeWordMatcher.StripLeadingWakeWord(said, wakeWord) ?? said).Replace('\u2019', '\''));
}
