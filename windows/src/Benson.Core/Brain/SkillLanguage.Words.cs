namespace Benson.Core.Brain;

/// <summary>The words that requests about skills are made of. The same ones as on the Mac.</summary>
public static partial class SkillLanguage
{
    private static readonly HashSet<string> MakeVerbs =
    [
        "save", "make", "create", "turn", "convert", "remember", "store", "record", "build", "learn", "memorize", "memorise", "capture", "register",
        "generate", "transform", "define", "bookmark", "preserve"
    ];

    /// <summary>These keep something that is there already. The others can also begin a new skill.</summary>
    private static readonly HashSet<string> KeepVerbs =
    [
        "save", "store", "remember", "record", "memorize", "memorise", "capture", "preserve", "bookmark"
    ];

    /// <summary>These make a skill only when they point at what was just done ("add that as a skill").</summary>
    private static readonly HashSet<string> WeakMakeVerbs =
    [
        "add", "put", "set", "keep", "take", "have", "be", "get", "write", "do", "call", "name", "use", "become", "needs", "need", "commit"
    ];

    private static readonly HashSet<string> ObjectWords =
    [
        "this", "that", "it", "these", "those", "them", "everything"
    ];

    private static readonly HashSet<string> TaskNouns =
    [
        "thing", "things", "step", "steps", "command", "commands", "task", "tasks", "action", "actions", "stuff", "sequence", "workflow", "routine",
        "process", "part", "bit", "one", "ones", "work", "job", "bunch", "flow", "session", "request", "requests"
    ];

    private static readonly HashSet<string> DoneWords =
    [
        "what", "which", "we", "i", "you", "ive", "weve", "youve", "just", "did", "done", "have", "has", "been", "doing", "was", "were", "had",
        "went", "through", "how", "made", "built", "shall", "going", "memory", "every", "single", "time", "again", "exactly", "minute", "minutes",
        "hour", "while", "happened", "happen", "should", "would", "could", "can", "asked", "told", "last", "previous", "recent", "latest", "past",
        "first", "whole", "entire", "full", "all", "both", "of", "the", "so", "far", "today", "now", "here", "there", "does", "above", "before",
        "same", "exact", "couple", "few", "together", "since", "start", "beginning", "session", "do"
    ];

    private static readonly HashSet<string> Glue =
    [
        "as", "into", "to", "in", "a", "an", "the", "my", "our", "your", "new", "for", "me", "us", "up", "out", "from", "with", "and", "then",
        "under", "own", "reusable", "saved", "using", "based", "on", "another", "is", "are", "be", "it", "its", "also", "one", "little", "quick",
        "nice", "personal", "custom", "called", "named", "please", "thanks", "ok", "okay", "at", "by", "off", "some", "just", "kind", "sort",
        "benson", "bensons"
    ];

    private static readonly HashSet<string> RunVerbs =
    [
        "run", "use", "do", "start", "launch", "play", "execute", "trigger", "fire", "perform", "begin", "activate", "kick", "open", "load", "hit",
        "repeat", "redo", "try", "go", "apply", "invoke", "running", "doing", "initiate"
    ];

    /// <summary>These open files, pages and music too, so they run a skill only next to the word "skill".</summary>
    private static readonly HashSet<string> VagueRunVerbs =
    [
        "open", "play", "go", "try", "apply", "use"
    ];

    /// <summary>"Use my morning setup skill to get me started": why, not what.</summary>
    private static readonly HashSet<string> PurposeFill =
    [
        "to", "so", "that", "i", "we", "can", "get", "me", "us", "my", "our", "the", "started", "going", "ready", "set", "up", "day", "morning",
        "work", "everything", "things", "begin", "start", "kick", "off", "moving", "rolling", "prepared", "help", "today", "for"
    ];

    private static readonly HashSet<string> DeleteVerbs =
    [
        "delete", "remove", "erase", "forget", "trash", "scrap", "ditch", "drop", "discard", "bin", "clear", "wipe", "toss", "rid", "throw", "lose",
        "unsave", "dump", "kill", "nuke", "retire", "gone", "unlearn"
    ];

    private static readonly HashSet<string> EditVerbs =
    [
        "change", "edit", "update", "modify", "fix", "adjust", "tweak"
    ];

    private static readonly HashSet<string> AutomaticWords =
    [
        "automatic", "automatically", "auto", "autorun"
    ];

    private static readonly HashSet<string> ShowWords =
    [
        "list", "show", "what", "whats", "which", "see", "hear", "view", "read", "tell", "display", "many", "any", "have", "got", "whatre"
    ];

    private static readonly HashSet<string> Negations =
    [
        "dont", "not", "never", "no", "stop", "cancel", "without", "except", "nor", "quit", "cant", "shouldnt", "wont", "avoid", "skip", "neither",
        "didnt", "isnt", "wasnt", "abort"
    ];

    private static readonly HashSet<string> QuestionStarts =
    [
        "did", "is", "was", "are", "were", "has", "have", "does", "do", "why", "when", "where", "who", "how", "should"
    ];

    /// <summary>"Skill" in front of one of these describes something else ("a skill matrix", "the skills folder").</summary>
    private static readonly HashSet<string> CompoundNouns =
    [
        "matrix", "list", "lists", "set", "sets", "tree", "gap", "gaps", "level", "levels", "test", "tests", "sheet", "map", "chart", "inventory",
        "assessment", "section", "page", "folder", "file", "files", "document", "doc", "report", "template", "tab", "builder", "development",
        "training", "plan", "based", "check", "category", "categories", "table", "graph", "course", "courses", "session", "workshop", "summary",
        "share", "shares", "area", "areas", "requirement", "requirements", "badge", "badges", "score", "app", "website", "site", "issue", "issues",
        "point", "points", "video", "spreadsheet", "slide", "deck", "post", "column", "row", "filter", "needed", "required"
    ];

    private static readonly HashSet<string> Courtesy =
    [
        "please", "thanks", "ok", "okay", "cheers"
    ];

    private static readonly HashSet<string> Determiners =
    [
        "the", "my", "a", "an", "our", "that", "this", "your", "new"
    ];

    /// <summary>What may stand around a skill's name when it is run.</summary>
    private static readonly HashSet<string> RunFill =
    [
        "the", "my", "our", "a", "an", "this", "that", "please", "for", "me", "us", "now", "again", "up", "off", "with", "through", "ahead", "and",
        "then", "just", "called", "named", "saved", "skill", "skills", "one", "more", "time", "once", "quickly", "right", "away", "it", "ok", "okay",
        "thanks", "to", "go", "benson", "real", "quick", "will", "you", "from", "can", "could", "would", "want", "i", "get", "going", "give",
        "started", "today", "thing", "routine", "its", "lets", "we", "is", "like", "let", "of", "mine", "day"
    ];

    private static readonly HashSet<string> ChangeFill =
    [
        "the", "my", "our", "a", "an", "this", "that", "please", "for", "me", "now", "of", "out", "away", "get", "from", "called", "named", "saved",
        "skill", "skills", "one", "it", "up", "ok", "okay", "thanks", "benson", "completely", "entirely", "just", "all", "every", "list", "last",
        "old", "i", "you", "can", "to", "want", "anymore", "need", "more", "any", "too", "altogether", "permanently", "we", "take", "pull", "cut",
        "off", "and", "go", "ahead", "forever", "good", "about", "thing"
    ];

    private static readonly HashSet<string> ShowFill =
    [
        "me", "my", "the", "all", "every", "are", "is", "do", "does", "i", "we", "you", "have", "got", "saved", "of", "a", "an", "can", "there",
        "your", "so", "far", "now", "available", "name", "names", "up", "out", "please", "for", "skill", "skills", "in", "to", "run", "use", "say",
        "call", "ask", "how", "current", "currently", "made", "ive", "just", "give", "list", "right", "and", "it", "that", "us", "been", "about",
        "ones", "know", "existing", "again", "remind", "go", "through", "over", "exactly", "today", "could", "would", "taught", "teach", "stored",
        "created", "yet", "if", "put", "called", "everything", "under", "on", "screen", "any", "were", "youve", "learned", "learnt", "picked",
        "they", "them", "these", "those", "open", "hear", "let", "check", "with", "already", "here", "at", "look", "take", "pull", "bring"
    ];

    private static readonly HashSet<string> DescribeFill =
    [
        "what", "whats", "how", "show", "explain", "describe", "tell", "view", "see", "read", "steps", "step", "inside", "in", "does", "do", "is",
        "are", "the", "my", "of", "me", "out", "skill", "skills", "called", "named", "contain", "work", "works", "about", "for", "a", "exactly",
        "actually", "again", "it", "list", "to", "please", "thats", "that", "this", "our", "saved", "just", "go", "over", "through", "happens",
        "when", "if", "i", "run", "say", "look", "at", "walk", "break", "down", "remind", "made", "up", "stored", "whole", "all", "will", "would",
        "you", "and", "consist", "going", "can", "use", "start", "cant", "remember", "forgot", "forget", "know", "dont", "not", "sure", "wonder",
        "wondering"
    ];

    private static readonly HashSet<string> HelpFill =
    [
        "how", "what", "whats", "is", "are", "a", "an", "do", "does", "can", "could", "would", "i", "you", "we", "to", "make", "create", "save",
        "use", "run", "skill", "skills", "work", "works", "the", "my", "own", "explain", "tell", "me", "about", "help", "with", "possible", "it",
        "in", "benson", "new", "this", "that", "these", "as", "delete", "rename", "remove", "set", "up", "build", "and", "for", "please", "your",
        "teach", "way", "best", "should", "edit", "change", "something", "things", "exactly", "one", "get", "started", "mean", "of", "find", "where"
    ];

    private static readonly HashSet<string> Fillers =
    [
        "um", "umm", "uh", "uhh", "er", "erm", "hmm", "hm"
    ];

    /// <summary>Words that start a comment, not a name.</summary>
    private static readonly HashSet<string> StatementStarts =
    [
        "i", "im", "ill", "ive", "id", "that", "thats", "this", "it", "its", "we", "weve", "you", "youre", "youve", "because", "so", "thanks",
        "great", "perfect", "nice", "good", "awesome", "love", "cool", "thank", "no", "yes"
    ];

    /// <summary>A clause that starts with one of these is a command of its own, never just a remark.</summary>
    private static readonly HashSet<string> CommandVerbs =
    [
        "open", "close", "quit", "go", "click", "press", "tap", "type", "write", "dictate", "send", "email", "mail", "text", "message", "reply",
        "post", "search", "google", "find", "look", "play", "pause", "stop", "scroll", "copy", "paste", "cut", "move", "drag", "drop", "delete",
        "remove", "rename", "create", "make", "add", "save", "download", "upload", "install", "schedule", "remind", "set", "turn", "switch", "show",
        "read", "summarize", "summarise", "translate", "call", "book", "buy", "order", "print", "export", "import", "share", "tell", "ask", "say",
        "note", "start", "launch", "run", "take", "put", "insert", "replace", "fix", "edit", "change", "update", "draw", "select", "check",
        "uncheck", "submit", "fill", "enter", "use", "do", "give", "list", "log", "sign", "compare", "calculate", "convert", "draft", "define"
    ];

    /// <summary>"He said save that as a skill" and "type run standup" only quote a request.</summary>
    private static readonly HashSet<string> Quoting =
    [
        "said", "says", "saying", "say", "told", "tells", "type", "typed", "write", "wrote", "writes", "dictate", "quote", "text", "message",
        "email", "reply", "titled", "sentence", "phrase", "word", "words"
    ];

    private static readonly HashSet<string> QuestionOpeners =
    [
        "how", "hows", "what", "whats", "why", "when", "whens", "where", "wheres", "who", "whos", "which", "are", "is", "do", "does", "did", "have",
        "has"
    ];

    /// <summary>Leads that a name may start with just as well: "good morning", "first draft", "time for tea".</summary>
    private static readonly HashSet<string> StartsNames =
    [
        "good", "great", "perfect", "cool", "nice", "awesome", "sweet", "right", "first", "next", "now", "just", "well", "time", "its", "wait"
    ];

    private static readonly HashSet<string> CueLeads =
    [
        "and", "lets", "let", "us", "you", "can", "we", "should", "ill", "please", "just", "then", "give", "it", "well", "for", "with", "by",
        "under", "using", "the", "a", "going", "to", "im", "id", "like", "want"
    ];

    private static readonly string[][] Leads = Phrases(
    [
        "could you please", "can you please", "would you please", "will you please", "could you", "can you", "would you", "will you",
        "i would like you to", "i would like to", "i would like", "id like you to", "id like to", "id like", "i want you to", "i want to", "i want",
        "i need you to", "i need to", "i need", "we should", "you should", "you can", "i think we should", "lets", "let us", "go ahead and",
        "go ahead", "hey", "hi", "ok", "okay", "so", "um", "uh", "er", "well", "now", "then", "and", "also", "alright", "right", "great", "perfect",
        "cool", "nice", "good", "awesome", "yes", "yeah", "yep", "please", "just", "actually", "kindly", "maybe", "can we", "could we", "shall we",
        "can i", "could i", "may i", "would you mind", "do you mind", "how about", "what about", "why dont you", "why dont we", "is it possible to",
        "is it possible for you to", "would it be possible to", "would it be possible for you to", "do you think you could", "do you think you can",
        "any chance you could", "any chance you can", "is there a way to", "id love", "i would love", "i could use", "when youre done with that",
        "when youre done", "once youre done", "when thats done", "do me a favor and", "do me a favour and", "do me a favor", "do me a favour",
        "if you could", "if you can", "if you would", "if youd", "i mean", "wait", "you know what", "before i forget", "lets see", "from today",
        "from now on", "as of now", "as of today", "going forward", "id prefer if", "id prefer it if", "id like it if", "i would prefer if",
        "id prefer", "yo", "alrighty", "sweet", "i wanna", "id rather", "i would rather", "i would love to", "id love to", "im going to", "im gonna",
        "id want", "please can you", "please could you", "oh", "good job", "well done", "thats it", "time to", "its time to", "its time for",
        "time for", "i said", "try to", "next"
    ]);

    private static readonly string[][] Tails = Phrases(
    [
        "when youre ready", "when you are ready", "when you get a chance", "when you can", "whenever youre ready", "right about now", "about now",
        "shall we", "if you would", "if you dont mind", "if thats ok", "if thats okay", "first", "yeah", "today", "this morning", "real fast",
        "as well", "too", "please", "thanks", "thank you", "for me", "right now", "now", "ok", "okay", "will you", "would you", "can you",
        "could you", "if you can", "if you could", "if possible", "from now on", "going forward", "from here on", "moving forward", "real quick",
        "quickly", "then", "right away", "cheers", "one more time"
    ]);

    /// <summary>A command that has one of these next to a skill's name asks for something other than running it.</summary>
    internal static readonly HashSet<string> WordsAgainstRunning =
    [
        .. Negations, .. DeleteVerbs, .. EditVerbs,
        "don't", "can't", "shouldn't", "won't", "didn't", "rename", "how", "what", "what's", "whats", "why", "when", "if", "unless", "until",
        "about", "tell", "send", "write", "type", "search", "email", "add", "schedule", "remind", "after", "before", "instead"
    ];

    private static readonly Dictionary<string, int> Numbers = new(StringComparer.Ordinal)
    {
        ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10,
        ["couple"] = 2, ["few"] = 3
    };

    /// <summary>The longest first, so that nothing of a phrase is left over.</summary>
    private static string[][] Phrases(string[] spoken) => [.. spoken.Select(static p => p.Split(' ')).OrderByDescending(static p => p.Length)];
}
