using System.Text;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>
/// Tells general knowledge, advice and chat from what is to be done, by the words alone: a question form with no reference to
/// the screen and no request to act or to read the user's own data. What it cannot place is a task. The same lists and rules as
/// the Mac app's QuickAnswerPolicy.swift. Here only Live uses it.
/// </summary>
public static class QuickAnswerPolicy
{
    public enum Kind
    {
        /// <summary>General knowledge, advice or chat: answered from the model's own knowledge.</summary>
        Answer,
        /// <summary>A question about what is on screen, the selection, the clipboard or something just shown.</summary>
        ScreenQuestion,
        /// <summary>A request to do something, a question about the user's own data, or anything unclear.</summary>
        Task
    }

    private static readonly HashSet<string> Fillers =
    [
        "um", "umm", "uh", "uhh", "uhm", "er", "erm", "ah", "hmm", "hm", "so", "okay", "ok", "well", "oh",
        "alright", "yo", "benson", "jarvis", "please", "quick", "question"
    ];

    /// <summary>Leads that only soften a request; what follows decides.</summary>
    private static readonly string[][] PoliteLeads =
    [
        ["can", "you", "please"], ["could", "you", "please"], ["would", "you", "please"],
        ["can", "you"], ["could", "you"], ["would", "you"], ["will", "you"], ["can", "u"],
        ["i", "want", "you", "to"], ["i", "need", "you", "to"], ["i'd", "like", "you", "to"],
        ["go", "ahead", "and"], ["do", "you", "know"], ["i", "wonder"], ["i'm", "curious"], ["im", "curious"],
        ["i", "was", "wondering"], ["tell", "me", "quickly"]
    ];

    private static readonly HashSet<string> WhWords =
    [
        "what", "what's", "whats", "who", "who's", "whos", "whom", "whose", "when", "when's", "where", "where's",
        "why", "how", "how's", "hows", "which"
    ];

    private static readonly HashSet<string> Auxiliaries =
    [
        "is", "isn't", "isnt", "are", "aren't", "arent", "was", "wasn't", "were", "do", "does", "did", "don't",
        "dont", "doesn't", "doesnt", "didn't", "can", "can't", "cant", "could", "couldn't", "should", "shouldn't",
        "would", "wouldn't", "will", "won't", "shall", "may", "might", "must", "has", "have", "had", "am"
    ];

    /// <summary>Before "you", these ask about something that was done or left undone.</summary>
    private static readonly HashSet<string> DoneForms =
    [
        "did", "didn't", "didnt", "have", "haven't", "havent", "had", "hadn't", "hadnt", "were", "weren't", "werent"
    ];

    private static readonly HashSet<string> Subjects = ["i", "you", "he", "she", "it", "we", "they", "i'm", "you're", "i'd", "i've"];

    /// <summary>Leads that ask for an answer rather than an action.</summary>
    private static readonly HashSet<string> AnswerLeads =
    [
        "explain", "describe", "define", "list", "name", "suggest", "recommend", "compare", "summarize",
        "summarise", "translate", "convert", "calculate", "compute", "spell", "teach", "brainstorm", "rank"
    ];

    /// <summary>Leads that ask Benson to do something on the computer or the web.</summary>
    private static readonly HashSet<string> ActionLeads =
    [
        "open", "close", "quit", "exit", "launch", "start", "go", "goto", "take", "navigate", "visit", "switch",
        "pull", "bring", "click", "tap", "press", "hit", "select", "choose", "pick", "check", "uncheck", "type",
        "enter", "fill", "send", "text", "message", "email", "call", "dial", "facetime", "reply", "respond",
        "forward", "post", "tweet", "share", "upload", "download", "install", "uninstall", "update", "search",
        "find", "look", "google", "browse", "play", "pause", "resume", "stop", "skip", "next", "previous",
        "rewind", "mute", "unmute", "turn", "set", "change", "adjust", "increase", "decrease", "raise", "lower",
        "enable", "disable", "toggle", "remind", "schedule", "book", "reserve", "buy", "order", "add", "create",
        "make", "new", "delete", "remove", "erase", "clear", "move", "copy", "paste", "cut", "undo", "redo",
        "save", "rename", "print", "scroll", "zoom", "draw", "animate", "generate", "circle", "highlight", "underline", "annotate",
        "point", "show", "display", "read", "compose", "draft", "edit", "fix", "record", "capture", "screenshot",
        "watch", "listen", "subscribe", "like", "follow", "unfollow", "log", "sign", "lock", "sleep", "restart",
        "shut", "wake", "connect", "disconnect", "pair", "run", "execute", "dictate", "keep", "let", "put",
        "drag", "drop", "resize", "maximize", "minimize", "hide", "refresh", "reload", "pin", "unpin", "mark",
        "archive", "accept", "decline", "join", "leave", "invite", "use", "try", "get"
    ];

    /// <summary>Short things said to an assistant that are answered, not acted on.</summary>
    private static readonly string[] ChatPhrases =
    [
        "hi", "hello", "hey there", "good morning", "good afternoon", "good evening", "good night", "thanks",
        "thank you", "thank you so much", "thanks a lot", "you're welcome", "nice", "cool", "awesome", "great",
        "lol", "haha", "i love you", "you're awesome", "you are awesome", "good job", "well done", "i'm bored",
        "im bored", "i'm tired", "im tired", "i'm hungry", "tell me a joke", "who are you", "what are you",
        "what can you do", "are you there", "can you hear me"
    ];

    /// <summary>Things that point at the screen, the selection or the clipboard.</summary>
    private static readonly string[] ScreenPhrases =
    [
        "on my screen", "on the screen", "on screen", "my screen", "the screen", "in front of me", "looking at",
        "you see", "see here", "under my cursor", "under the cursor", "my cursor", "the cursor", "my mouse",
        "pointing at", "hovering", "selected", "selection", "highlighted", "clipboard", "copied", "the page",
        "the tab", "the window", "the error", "the code", "my code", "my project", "my app", "my website",
        "doing wrong", "i'm doing", "i am doing", "just happened", "just popped up", "popped up", "just now",
        "what happened", "flashed", "disappeared", "what changed", "just changed", "anything changed", "a second ago", "seconds ago",
        "last few seconds", "last 10 seconds", "last ten seconds", "moment ago", "what moved", "did it finish", "did that finish", "still loading", "what did it just"
    ];

    /// <summary>After "the": things on screen ("summarize the article", "what does the email say").</summary>
    private static readonly HashSet<string> DocumentNouns =
    [
        "article", "email", "page", "document", "doc", "pdf", "video", "post", "thread", "message", "paragraph",
        "chat", "conversation", "comments", "tweet", "screenshot", "image", "picture", "photo", "chart", "graph",
        "table", "spreadsheet", "slide", "slides", "form", "error", "code", "file", "window", "tab", "site",
        "website", "link", "button", "selection"
    ];

    /// <summary>After "this": time words, which do not point at the screen ("this weekend", "this year's").</summary>
    private static readonly HashSet<string> TimeWords =
    [
        "morning", "afternoon", "evening", "night", "week", "weekend", "month", "year", "year's", "week's",
        "season", "time", "summer", "winter", "spring", "fall", "autumn", "monday", "tuesday", "wednesday",
        "thursday", "friday", "saturday", "sunday", "century", "decade", "quarter"
    ];

    /// <summary>After "that": nouns that make it point at something ("that guy", "that button").</summary>
    private static readonly HashSet<string> DeicticNouns =
    [
        "one", "thing", "button", "link", "word", "page", "picture", "image", "photo", "video", "song", "guy",
        "girl", "man", "woman", "person", "email", "message", "error", "code", "text", "sentence", "paragraph",
        "tab", "window", "app", "icon", "chart", "graph", "number", "file", "site", "website", "show", "movie"
    ];

    /// <summary>The user's own data or the computer's state: answering needs a tool or the screen.</summary>
    private static readonly string[] PersonalPhrases =
    [
        "my calendar", "my schedule", "my agenda", "my meeting", "my email", "my mail", "my inbox", "my message",
        "my text", "my notification", "my file", "my download", "my desktop", "my document", "my photo",
        "my contact", "my reminder", "my note", "my task", "my todo", "my to do", "my battery", "my wifi",
        "my wi-fi", "my internet", "my ip", "my mac", "my computer", "my laptop", "my storage", "my disk",
        "my account", "my order", "my package", "my history", "my tab", "my bookmark", "my playlist",
        "my music", "my cart", "my password", "my settings", "this mac", "this pc", "this computer", "my pc", "ip address", "disk space",
        "do i have", "did i get", "did anyone", "has anyone", "who emailed", "who texted", "who messaged",
        "who called", "when is my", "where is my", "where's my", "where did i", "what did i", "what was i",
        "what's my", "whats my", "what is my", "how much battery", "screen time"
    ];

    /// <summary>Words for the computer's own state.</summary>
    private static readonly HashSet<string> DeviceWords =
    [
        "battery", "bluetooth", "wifi", "volume", "brightness", "unread", "notifications", "tabs", "downloads",
        "playing", "running", "airdrop", "hotspot", "vpn"
    ];

    /// <summary>Personal nouns that need a tool when paired with a cue like "last" or "new" ("his last email").</summary>
    private static readonly HashSet<string> PersonalNouns =
    [
        "email", "emails", "inbox", "message", "messages", "texts", "slack", "calendar", "meeting", "meetings",
        "notification", "notifications", "reminder", "reminders", "file", "files", "folder", "folders",
        "download", "document", "documents", "photos", "contacts"
    ];
    private static readonly HashSet<string> PersonalCues =
    [
        "my", "last", "latest", "recent", "new", "unread", "today's", "yesterday's", "his", "her", "their", "our"
    ];

    private static readonly HashSet<string> CreativeObjects =
    [
        "poem", "haiku", "joke", "limerick", "riddle", "rhyme", "pun", "sentence", "slogan", "tagline", "toast"
    ];
    private static readonly HashSet<string> ThinkingVerbs =
    [
        "understand", "learn", "remember", "decide", "think", "choose", "brainstorm", "plan", "figure", "come"
    ];

    private static readonly string[] PointerCues =
    [
        " under my cursor", " under the cursor", " under my mouse", " under the mouse",
        " where my cursor", " where my mouse", " at my cursor", " at the cursor",
        " pointing at", " hovering"
    ];
    private static readonly string[] WholeViewCues =
    [
        "this page", "this screen", "this window", "this tab", "this site", "this website",
        "this app", "this view", "this feed", "this email", "this document", "this doc",
        "this pdf", "this file", "this article", "this thread", "this chat", "this post",
        "this tweet", "this video", "this table", "this list", "this sheet", "this chart",
        "this graph", "this image", "this photo", "this screenshot", "this dashboard",
        "this whole", "all of this", "the page", "the screen", "the window", "the whole",
        "entire ", "going on here", "on here", "in here"
    ];
    private static readonly string[] CursorCues =
    [
        " right here", " click here", " tap here", " type here", " paste here",
        " scroll here", " zoom here", " zoom in here",
        " click this", " tap this", " press this", " double click this", " right click this",
        " what is this", " what's this", " whats this", " who is this", " who's this", " whos this",
        " circle this", " highlight this",
        " this button", " this link", " this icon", " this one",
        " that button", " that link", " that icon"
    ];

    internal static List<string> Tokens(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (char c in text.Replace('\u2019', '\'').ToLowerInvariant() + " ")
        {
            if (char.IsLetterOrDigit(c) || c is '\'' or '-')
            {
                word.Append(c);
                continue;
            }
            if (word.ToString().Trim('\'', '-') is { Length: > 0 } whole) words.Add(whole);
            word.Clear();
        }
        return words;
    }

    private static List<string> StrippedLead(List<string> words, string wakeWord)
    {
        List<string> ws = [.. words];
        var wake = Tokens(wakeWord).ToHashSet();
        // A trailing wake word or "please" ("thank you Benson", "what's 2 plus 2 please").
        while (ws.Count > 1 && (wake.Contains(ws[^1]) || ws[^1] is "benson" or "jarvis" or "please")) ws.RemoveAt(ws.Count - 1);
        while (ws.Count > 0)
        {
            if (Fillers.Contains(ws[0]) || wake.Contains(ws[0]) || ws[0] == "hey" && ws.Count > 1) ws.RemoveAt(0);
            else if (Array.Find(PoliteLeads, lead => ws.Count > lead.Length && ws.Take(lead.Length).SequenceEqual(lead)) is { } polite) ws.RemoveRange(0, polite.Length);
            else break;
        }
        return ws;
    }

    private static string Padded(IEnumerable<string> words) => $" {string.Join(' ', words)} ";

    private static bool Has(string padded, string phrase) => padded.Contains($" {phrase} ", StringComparison.Ordinal);

    internal static bool LooksLikeCursorThisCommand(string text)
    {
        string low = $" {text.Replace('\u2019', '\'').ToLowerInvariant()} ";
        bool hasAny(string[] cues) => Array.Exists(cues, cue => low.Contains(cue, StringComparison.Ordinal));
        return hasAny(PointerCues) || !hasAny(WholeViewCues) && hasAny(CursorCues);
    }

    /// <summary>True when the words point at the screen, the selection, the clipboard or something just shown.</summary>
    internal static bool RefersToScreen(List<string> words, string raw)
    {
        string padded = Padded(words);
        if (Array.Exists(ScreenPhrases, phrase => Has(padded, phrase)) || LooksLikeCursorThisCommand(raw) || OrchestratorHelpers.ShouldReadClipboardContext(raw)) return true;
        for (int i = 0; i < words.Count; i++)
        {
            string? next = i + 1 < words.Count ? words[i + 1] : null, before = i > 0 ? words[i - 1] : null;
            switch (words[i])
            {
                case "these" or "those" or "here":
                    return true;
                case "this":
                    if (next is null || !TimeWords.Contains(next)) return true;
                    break;
                case "that":
                    // "What that button does": it stands before the thing it points at.
                    if (next is null || before is not null && WhWords.Contains(before) || DeicticNouns.Contains(next)) return true;
                    if (before is "does" or "did" or "is" or "was" or "about" or "read" or "explain" or "translate" or "summarize" && next is "mean" or "say" or "says" or "said") return true;
                    break;
                case "the":
                    if (next is not null && DocumentNouns.Contains(next)) return true;
                    break;
                case "it":
                    // "what does it say", or a short question ending on "it" ("what is it", "how do I fix it"), but not the time
                    // or the weather ("what time is it", "how cold is it").
                    if (next is "say" or "says" or "mean" or "means") return true;
                    if (next is null && words.Count <= 7 && before is "is" or "fix" or "explain" or "read" or "translate"
                        && !(i >= 2 && words[i - 2] is "time" or "day" or "date" or "year" or "month" or "late" or "early" or "hot" or "cold" or "warm" or "outside")) return true;
                    break;
            }
        }
        return false;
    }

    /// <summary>True when answering needs the user's own data or the computer's state.</summary>
    internal static bool NeedsUserData(List<string> words)
    {
        string padded = Padded(words);
        return Array.Exists(PersonalPhrases, phrase => Has(padded, phrase)) || words.Exists(DeviceWords.Contains) || words.Exists(PersonalNouns.Contains) && words.Exists(PersonalCues.Contains);
    }

    /// <summary>True when a later clause asks for an action ("what's the capital and open its page").</summary>
    private static bool LaterClauseActs(List<string> words)
    {
        for (int i = 0; i + 1 < words.Count; i++)
        {
            if (words[i] is not ("and" or "then")) continue;
            int j = i + 1;
            if (words[j] == "then" && j + 1 < words.Count) j++;
            if (ActionLeads.Contains(words[j]) && words[j] is not ("make" or "like" or "use" or "try" or "get" or "keep" or "let")) return true;
        }
        return false;
    }

    /// <summary>
    /// "Benson, can you hear me all right?", "do you still understand me?": whether Benson hears the user at all.
    /// <see cref="StrippedLead"/> takes the "can you" off it, and what is left looks like something to do.
    /// </summary>
    private static bool AsksWhetherHeard(List<string> words)
    {
        if (words.Count > 10 || words.Exists(WhWords.Contains)) return false;
        int verb = words.FindIndex(static w => w is "hear" or "understand" or "hearing" or "understanding");
        if (verb < 1 || verb + 1 >= words.Count || words[verb + 1] != "me") return false;
        int you = words.LastIndexOf("you", verb - 1);
        if (you <= 0 || !Auxiliaries.Contains(words[you - 1]) || verb - you > 2) return false;
        // Something else to do in the same breath keeps the normal path.
        return !words[(verb + 2)..].Exists(static w => ActionLeads.Contains(w) || AnswerLeads.Contains(w));
    }

    public static Kind Classify(string command, string wakeWord = "")
    {
        string raw = command.Trim();
        if (raw.Length is 0 or > 400) return Kind.Task;
        var all = Tokens(raw);
        if (all.Count == 0 || WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(raw.ToLowerInvariant())) return Kind.Task;
        var words = StrippedLead(all, wakeWord);
        if (words.Count == 0) return Kind.Task;
        string first = words[0], second = words.Count > 1 ? words[1] : string.Empty;
        bool isAsked = raw.EndsWith('?');

        if (RefersToScreen(words, raw)) return Kind.ScreenQuestion;
        // "Where do I turn on dark mode?", "where's the export button?": what is asked for may be in front of the user.
        // "Where we left off was ..." tells something.
        if (first is "where" or "where's" or "wheres" && !NeedsUserData(words) && (!Subjects.Contains(second) || isAsked)) return Kind.ScreenQuestion;
        string padded = Padded(words), whole = Padded(all);
        if (Array.Exists(ChatPhrases, phrase => padded == $" {phrase} " || whole == $" {phrase} ")) return Kind.Answer;
        if (NeedsUserData(words) || LaterClauseActs(words)) return Kind.Task;
        if (AsksWhetherHeard(all)) return Kind.Answer;

        // "Could it be that I've used it all?", "Have I sent it?": about the user, and the answer may be on the screen.
        if (words.Contains("i've") || words.Contains("ive") || words.IndexOf("i") is > 0 and var i && DoneForms.Contains(words[i - 1])) return Kind.Task;
        // "Why haven't you written it?", "What did you click?": about what Benson did, not general knowledge. "Why" about Benson
        // itself ("why aren't you doing it?") always is.
        if (words.IndexOf("you") is > 0 and var you && (DoneForms.Contains(words[you - 1]) || first == "why" && you == 2)) return Kind.Task;

        switch (first)
        {
            case "tell" or "give":
                if (second is not ("me" or "us")) return Kind.Task;
                // "Tell me when the download is done": Benson has to see what it waits for.
                return first == "tell" && words.Count > 3 && words[2] is "when" or "once" or "if" or "as" ? Kind.ScreenQuestion : Kind.Answer;
            case "write":
                return words.Skip(1).FirstOrDefault(static w => w is not ("me" or "us" or "a" or "an" or "short" or "quick" or "funny" or "little")) is { } made
                    && CreativeObjects.Contains(made) ? Kind.Answer : Kind.Task;
            case "help":
                return second == "me" && words.Count > 2 && ThinkingVerbs.Contains(words[2]) ? Kind.Answer : Kind.Task;
            case "why" when words.Count >= 3 && second is "don't" or "dont" && words[2] == "you":
                return Kind.Task;
        }
        if (AnswerLeads.Contains(first)) return Kind.Answer;
        if (ActionLeads.Contains(first)) return Kind.Task;
        // In a question the verb comes before "I" or "you". "What I mean is the other window" tells Benson something.
        if (WhWords.Contains(first) && Subjects.Contains(second) && !isAsked) return Kind.Task;
        if (WhWords.Contains(first) || Auxiliaries.Contains(first)) return Kind.Answer;
        if (first is "i" or "i'm" or "im" && words.Count >= 3 && (words[Math.Min(3, words.Count - 1)] is "know" or "learn" or "understand" || second == "wonder")) return Kind.Answer;
        // It ends like a question but does not begin like one: often a request with something in front of it ("I missed that, can
        // you show me again?"). What can't be placed keeps the normal path.
        return Kind.Task;
    }
}
