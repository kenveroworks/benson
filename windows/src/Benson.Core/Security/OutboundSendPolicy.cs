using Benson.Core.Audio;

namespace Benson.Core.Security;

/// <summary>What the field with the keyboard is for, when someone writes a message.</summary>
public enum MessageField
{
    /// <summary>The message itself, or a field that does not say.</summary>
    Message,
    /// <summary>Finds a person, a chat or a page: Enter picks what was found.</summary>
    Search,
    /// <summary>Who the message goes to, or its subject: Enter moves on.</summary>
    Address
}

/// <summary>
/// Whose words a message is made of. Every message is typed where it goes, and then Benson asks whether to send it: a pause
/// in the middle of a sentence must not send half of it. Without a question goes only what the user said to send, and what
/// goes to a place they let it send to (<see cref="SendPlace"/>), and after someone else's words only their own: they named
/// the assistant and the text is what they said, or they asked to have something passed on and the text is that, reworded
/// (<see cref="IsUsersRequest"/>). The hard-block list is never affected. The same rules as <c>OutboundSendPolicy</c> on the Mac.
/// </summary>
public static class OutboundSendPolicy
{
    /// <summary>AI assistants, by what people call them, and their sites. A prompt sent there is not a message to a person.</summary>
    private static readonly (string Name, string[] Hosts)[] Assistants =
    [
        ("gemini", ["gemini.google.com"]), ("ai studio", ["aistudio.google.com"]), ("notebooklm", ["notebooklm.google.com"]),
        ("chatgpt", ["chatgpt.com", "chat.openai.com"]), ("claude", ["claude.ai"]), ("perplexity", ["perplexity.ai"]),
        ("copilot", ["copilot.microsoft.com", "copilot.cloud.microsoft"]), ("grok", ["grok.com"]), ("deepseek", ["chat.deepseek.com"]),
        ("poe", ["poe.com"]), ("le chat", ["chat.mistral.ai"]), ("mistral", ["chat.mistral.ai"]), ("meta ai", ["meta.ai"]),
        ("qwen", ["chat.qwen.ai"]), ("kimi", ["kimi.com", "kimi.ai"]), ("huggingchat", ["huggingface.co"]), ("phind", ["phind.com"]),
        ("duck.ai", ["duck.ai"])
    ];

    /// <summary>Two more whose names are everyday words, so only their address tells.</summary>
    private static readonly string[] OtherAssistantHosts = ["you.com", "pi.ai"];

    private static readonly HashSet<string> SearchLabels = new(StringComparer.Ordinal)
    {
        "search", "find", "filter", "jump", "suche", "suchen", "rechercher", "recherche", "buscar", "zoeken", "zoek", "cerca",
        "pesquisar"
    };

    private static readonly HashSet<string> AddressLabels = new(StringComparer.Ordinal)
    {
        "to", "cc", "bcc", "to recipients", "recipients", "add recipients", "subject", "add a subject", "an", "betreff",
        "a", "\u00E0", "para", "aan", "objet", "asunto", "onderwerp", "oggetto", "assunto"
    };

    /// <summary>Function words the model may add or drop when it types the user's words.</summary>
    private static readonly HashSet<string> IgnoredWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "but", "so", "to", "of", "in", "on", "at", "for", "with", "about", "from",
        "is", "are", "was", "were", "be", "been", "being", "am", "do", "does", "did", "what", "why", "how", "who",
        "when", "where", "which", "that", "this", "these", "those", "it", "its", "i", "you", "your", "me", "my",
        "we", "our", "they", "them", "their", "he", "she", "his", "her", "please", "can", "could", "would", "will",
        "should", "um", "uh", "hey", "hi", "ok", "okay", "yes", "no", "not", "also", "just", "some", "any",
        "there", "here", "if", "then", "than", "as", "by", "up", "out", "into", "doing", "done"
    };

    /// <summary>What the model is told when the user said something else before a message went.</summary>
    internal const string NotSentYetNote =
        "NOT SENT: the message is still typed there, and LIVE USER STEERING is what the user said before it could go. If they go on with it, type only what is new, at its end, then press Send. If they want it different, replace the whole text (in a terminal, ctrl+u clears the line), then press Send. If they are happy with it, or it was not said to you, press Send again. Benson asks them each time.";

    /// <summary>
    /// What the user wants after they changed a message on its card. Their words come as the result of a step, like all text that
    /// is no order.
    /// </summary>
    internal const string EditedOrder = "Change the message to what I wrote on your question, then send it.";
    internal const string EditedNote =
        "NOT SENT: the user rewrote your message on the question. What is typed there now is your old text, which they do not want. What they wrote is the text under NEW MESSAGE in LAST ACTION RESULTS. Replace all that is typed there with exactly that text (in a terminal, ctrl+u clears the line), word for word and with the same line breaks, then press Send. Change nothing in it.";
    internal static string NewMessage(string words) => $"NEW MESSAGE:\n{words}";

    /// <summary>The user went on talking while a message was being written.</summary>
    internal const string StillTypedNote =
        "STILL TYPED: what you wrote is in its field and not sent. If they go on with it, type only what is new, at its end. To change what is there, replace the whole text (in a terminal, ctrl+u clears the line). Never type it a second time behind itself.";

    /// <summary>Told by the field's own name, as a whole ("To:") or by its first word ("Search or start a new chat").</summary>
    public static MessageField Field(string? label, bool isSearchField)
    {
        var words = Words(label);
        if (isSearchField || (words.Count > 0 && SearchLabels.Contains(words[0]))) return MessageField.Search;
        return AddressLabels.Contains(string.Join(' ', words)) ? MessageField.Address : MessageField.Message;
    }

    /// <summary>
    /// True when this is the user's own prompt to an AI assistant they named, so it is sent without asking. A page's
    /// address says which assistant is in front, or else its title; for an app, its name. In a chat or mail app nobody is
    /// an assistant: people are called Claude too.
    /// </summary>
    /// <param name="anySite">Also on the sites that only <see cref="IsAssistantDestination"/> knows.</param>
    public static bool IsOwnPromptToAssistant(
        string? typed, string? userWords, string? app, string? windowTitle, string? browserUrl, bool anySite = false)
    {
        var said = Words(userWords);
        if (said.Count == 0 || !TextIsUserDictation(typed, userWords)) return false;
        string address = (browserUrl ?? string.Empty).Trim();
        if (address.Length > 0 && SafetyGate.IsBrowserApp(app))
        {
            return SafetyGate.TryNormalizeHttpUrl(address, out var page) && page is not null &&
                   (Assistants.Any(a => a.Hosts.Any(h => IsSite(page.Host, h) && (Names(said, a.Name) || Names(said, h)))) ||
                    (anySite && ((IsGrokOnX(windowTitle, page.Host) && Names(said, "grok")) || OtherAssistantHosts.Any(h => IsSite(page.Host, h) && Names(said, h)))));
        }
        if (SafetyGate.IsMessagingContext(app, windowTitle)) return false;
        var shown = Words(SafetyGate.IsBrowserApp(app) ? windowTitle : app);
        return Assistants.Any(a => Names(shown, a.Name) && Names(said, a.Name));
    }

    /// <summary>
    /// True when an AI assistant is in front: by the page's address when it is known, or else by its title; for an app, by
    /// its name. What is sent there leaves the computer as a message does.
    /// </summary>
    public static bool IsAssistantDestination(string? app, string? windowTitle, string? browserUrl)
    {
        bool isBrowser = SafetyGate.IsBrowserApp(app);
        string address = (browserUrl ?? string.Empty).Trim();
        if (address.Length > 0 && isBrowser)
        {
            return SafetyGate.TryNormalizeHttpUrl(address, out var page) && page is not null &&
                   (IsGrokOnX(windowTitle, page.Host) || Assistants.SelectMany(a => a.Hosts).Concat(OtherAssistantHosts).Any(h => IsSite(page.Host, h)));
        }
        var shown = Words(isBrowser ? windowTitle : app);
        return Assistants.Any(a => Names(shown, a.Name));
    }

    /// <summary>True for the page where people talk to Grok on X, known by its address.</summary>
    internal static bool IsGrokPage(string? windowTitle, string? browserUrl) =>
        SafetyGate.TryNormalizeHttpUrl((browserUrl ?? string.Empty).Trim(), out var page) && page is not null && IsGrokOnX(windowTitle, page.Host);

    /// <summary>Grok is a page of X's own site ("Grok / X"), where everything else that is sent is public.</summary>
    private static bool IsGrokOnX(string? windowTitle, string host) =>
        SafetyGate.CanonicalHost(host) is "x.com" or "twitter.com" && Words(windowTitle) is ["grok", "x", ..];

    /// <summary>
    /// True when <paramref name="typed"/> is made of the user's own words: every word in it that carries meaning was said
    /// (case, punctuation and simple word endings aside), and every number in it was said exactly.
    /// </summary>
    public static bool TextIsUserDictation(string? typed, string? dictated)
    {
        var said = Words(dictated).ToHashSet(StringComparer.Ordinal);
        if (said.Count == 0) return false;
        var stems = said.Select(Stem).ToHashSet(StringComparer.Ordinal);
        bool hasMeaning = false;
        foreach (string word in Words(typed))
        {
            bool hasDigit = word.Any(char.IsNumber);
            if (!hasDigit && IgnoredWords.Contains(word)) continue;
            if (!said.Contains(word) && (hasDigit || !stems.Contains(Stem(word)))) return false;
            hasMeaning = true;
        }
        return hasMeaning;
    }

    /// <summary>How many words with a meaning in a row the user need not have said.</summary>
    private const int NewWordsInARow = 3;

    private static readonly char[] SignsOfCode = [.. "/\\@$`|<>=_~{}[]#^"];

    /// <summary>
    /// True when <paramref name="typed"/> says what the user said, in other words: in every sentence most words with a
    /// meaning are theirs, and no longer stretch of it is new. Words that came from somewhere else show up as such a
    /// stretch, or as a link, a path, a piece of code or a number that nobody said.
    /// </summary>
    internal static bool IsUsersRequest(string typed, string? said)
    {
        var own = Words(said).ToHashSet(StringComparer.Ordinal);
        if (own.Count == 0) return false;
        var stems = own.Select(Stem).ToHashSet(StringComparer.Ordinal);
        foreach (string token in typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string core = token.Trim([.. token.Where(char.IsPunctuation)]);
            bool isCode = token.IndexOfAny(SignsOfCode) >= 0 || token.StartsWith("--", StringComparison.Ordinal) || token.Count(c => c == '%') > 1 ||
                          core.Contains('.') || core.Contains(':') || core.Count(char.IsNumber) > 2;
            if (isCode && (Words(token) is not { Count: > 0 } parts || !parts.All(own.Contains))) return false;
        }
        int ofUser = 0, news = 0;
        foreach (string sentence in typed.Split(['.', '!', '?', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            int ownHere = 0, newHere = 0, inARow = 0;
            foreach (string word in Words(sentence))
            {
                if (IgnoredWords.Contains(word)) continue;
                if (own.Contains(word) || stems.Contains(Stem(word))) (ownHere, inARow) = (ownHere + 1, 0);
                else (newHere, inARow) = (newHere + 1, inARow + 1);
                if (inARow > NewWordsInARow) return false;
            }
            if (newHere > Math.Max(1, ownHere)) return false;
            (ofUser, news) = (ofUser + ownHere, news + newHere);
        }
        return ofUser > 0 && ofUser >= news;
    }

    /// <summary>"Send it", "great, send", "okay you can send that now", said about a draft that is on screen.</summary>
    internal static bool SaysSend(string? command)
    {
        var words = Words(command);
        int at = words.FindIndex(w => w is "send" or "post");
        return words.Count <= 8 && at >= 0 && !SubmitPolicy.IsHeldBack(words, at) &&
               words.Skip(at + 1).All(w => w is "it" or "that" or "this" or "them" or "now" or "please" or "then" or "thanks" or "off" or "away" or "benson");
    }

    /// <summary>"Tell Claude that the tests pass. Send it.": the last sentence is the word to send what the others say.</summary>
    internal static bool EndsWithSend(string? command)
    {
        var sentences = (command ?? string.Empty).Split(['.', '!', '?'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return sentences.Length > 1 && Words(sentences[^1]) is [("send" or "post"), ..] && SaysSend(sentences[^1]);
    }

    /// <summary>
    /// True when the user's command is to pass words on ("tell Anna the build failed"), and they did not hold the sending
    /// back ("type it but don't send it"). Getting this wrong only means the full card.
    /// </summary>
    public static bool CommandAsksToSend(string? command)
    {
        var words = Words(command);
        bool sends = false;
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i] is not ("send" or "sends" or "sending")) continue;
            if (words.Take(i).TakeLast(5).Any(SubmitPolicy.HoldWords.Contains)) return false;
            sends = true;
        }
        return sends || (PassesWordsOn(words) && !words.Contains("type") && !words.Contains("write"));
    }

    /// <summary>"Tell Anna ...", "reply that ...", "let the chat know ...". It only decides what the card about a terminal says.</summary>
    private static bool PassesWordsOn(List<string> words)
    {
        if (words.Any(static w => w is "say" or "saying" or "tell" or "telling" or "ask" or "asking" or "writing" or "typing" or "reply" or "replying"
                or "respond" or "responding" or "dictate" or "post" or "tweet")) return true;
        int lets = words.IndexOf("let");
        return lets >= 0 && words.IndexOf("know", lets) >= 0;
    }

    /// <summary>The user named the app in front ("message Anna in Slack"). The name of a browser says nothing about its page.</summary>
    public static bool NamesApp(string? command, string? app) =>
        Words(app).Count > 0 && !SafetyGate.IsBrowserApp(app) && Names(Words(command), app!);

    /// <summary>
    /// False when the answer holds anything back ("wait", "not like that", "before you send it"). Otherwise the model may
    /// take it as a yes ("that's perfect") and send exactly the message that was asked about.
    /// </summary>
    public static bool MayMeanYes(string? answer)
    {
        var words = Words(answer);
        return words.Count > 0 && !words.Any(w => SubmitPolicy.HoldWords.Contains(w) || w is "no" or "nope" or "nah" or "stop" or "cancel");
    }

    private static bool IsSite(string host, string site)
    {
        string canonical = SafetyGate.CanonicalHost(host);
        return canonical == site || canonical.EndsWith("." + site, StringComparison.Ordinal);
    }

    /// <summary>True when the name is in the words, also when speech recognition split it: "chat GPT".</summary>
    private static bool Names(List<string> words, string name)
    {
        string joined = string.Concat(Words(name));
        for (int from = 0; from < words.Count; from++)
        {
            string run = string.Empty;
            for (int i = from; i < words.Count && run.Length < joined.Length; i++) run += words[i];
            if (run == joined) return true;
        }
        return false;
    }

    private static string Stem(string word)
    {
        foreach (string suffix in (ReadOnlySpan<string>)["ing", "ed", "es", "s", "ly"])
        {
            if (word.Length <= suffix.Length + 3 || !word.EndsWith(suffix, StringComparison.Ordinal)) continue;
            word = word[..^suffix.Length];
            break;
        }
        // "estimates" and "estimate"
        return word.Length > 4 && word[^1] == 'e' ? word[..^1] : word;
    }

    internal static List<string> Words(string? text) =>
        SubmitPolicy.Words((text ?? string.Empty).Replace("\u2019", "'").Replace("'", string.Empty), keepDigits: true);
}
