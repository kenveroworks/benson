using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What the user tells Benson while it takes notes. Everything else they say then is part of the notes.</summary>
public enum NoteOrder { Done, Drop }

/// <summary>Understands "ramble mode" and "take notes while I talk", and what ends them.</summary>
/// <remarks>
/// An order is one word that says it with nothing left over: "ramble mode off" ends it, "I should turn the heating off" is a
/// note. Whoever thinks aloud says "I'm done" about many things, so that one counts only with Benson's name.
/// </remarks>
public static class NoteOrders
{
    /// <summary>The kinds of `remember` that are about notes: to begin them, and what becomes of the card.</summary>
    internal const string Ramble = "ramble", Card = "notes";

    internal static bool IsKind(string? kind) => kind?.Trim().ToLowerInvariant() is Ramble or Card;

    private static readonly HashSet<string> Small =
    [
        "hey", "hi", "ok", "okay", "so", "and", "now", "then", "please", "can", "could", "would", "will", "you", "i", "i'm", "im", "i'd", "i'll", "want", "need", "like", "to", "let",
        "let's", "lets", "me", "my", "the", "a", "an", "just", "for", "some", "bit", "while", "minute", "moment", "second", "sec", "thanks", "thank", "that's", "thats", "that", "it", "this",
        "here", "well", "right", "alright", "yes", "yeah", "gonna", "going", "with", "of", "am", "we", "we're", "all", "everything", "benson"
    ];
    private static readonly HashSet<string> Begins = ["ramble", "rambling", "mode", "on", "start", "turn", "switch", "begin", "enter", "go", "into", "in", "activate", "enable", "take", "taking",
        "notes", "as", "talk", "talking", "speak", "speaking", "think", "thinking", "out", "loud", "aloud", "listen"];
    private static readonly HashSet<string> Ends = ["done", "finished", "finish", "stop", "end", "off", "enough", "exit", "quit", "leave"];
    private static readonly HashSet<string> Drops = ["cancel", "discard", "forget", "delete", "throw"];
    private static readonly HashSet<string> Closes = [.. Ends, .. Drops, "ramble", "rambling", "mode", "take", "taking", "notes", "turn", "switch", "away"];

    /// <summary>The words clearly ask Benson to listen and take notes from now on.</summary>
    public static bool Starts(string said, string wakeWord = "benson")
    {
        var words = Words(said, wakeWord, out _);
        if (words.Count is 0 or > 14 || !words.TrueForAll(static w => Small.Contains(w) || Begins.Contains(w))) return false;
        return words.Exists(static w => w is "ramble" or "rambling") || TakesNotes(words);
    }

    /// <summary>
    /// The words may ask for it in another way ("I need to think this through out loud"). The model is told then how to start
    /// it; it knows better than any list.
    /// </summary>
    public static bool MayStart(string said, string wakeWord = "benson")
    {
        var words = Words(said, wakeWord, out _);
        return words.Exists(static w => w is "ramble" or "rambling" or "notes" or "aloud" or "loud" or "listen" or "brainstorm" or "brainstorming" or "think" or "thinking" or "thoughts" or
                   "dump" or "vent" or "talk" or "talking" or "dictate" or "meeting" or "call") &&
               words.Exists(static w => w is "me" or "i" or "i'm" or "im" or "i'll" or "i'd" or "my" or "we" or "we're" or "our" or "this");
    }

    /// <summary>What these words tell Benson while it takes notes, or null when they belong in the notes.</summary>
    /// <param name="isToBenson">It was said to Benson, whose name may be gone from the words by now.</param>
    public static NoteOrder? Read(string said, string wakeWord = "benson", bool isToBenson = false)
    {
        var words = Words(said, wakeWord, out bool isNamed);
        isNamed |= isToBenson;
        if (words.Count is 0 or > 12 || !words.TrueForAll(static w => Small.Contains(w) || Closes.Contains(w))) return null;
        bool isAboutNotes = words.Exists(static w => w is "ramble" or "rambling" or "notes");
        if ((isNamed || isAboutNotes) && words.Exists(Drops.Contains)) return NoteOrder.Drop;
        if ((isNamed || isAboutNotes) && words.Exists(Ends.Contains)) return NoteOrder.Done;
        // A plain "stop" stops whatever Benson does, here as everywhere.
        return words.FindAll(static w => w is not ("ok" or "okay" or "please" or "now" or "thanks")) is ["stop"] ? NoteOrder.Done : null;
    }

    private static bool TakesNotes(List<string> words)
    {
        int at = words.FindIndex(static w => w is "take" or "taking");
        return at >= 0 && words.Skip(at + 1).SkipWhile(static w => w is "some" or "a" or "the").FirstOrDefault() == "notes";
    }

    private static List<string> Words(string said, string wakeWord, out bool isNamed)
    {
        string? after = WakeWordMatcher.StripLeadingWakeWord(said, wakeWord);
        var words = DesktopCommand.Split((after ?? said).Replace('\u2019', '\''));
        isNamed = after is not null || words.Contains(wakeWord.ToLowerInvariant());
        return words;
    }
}
