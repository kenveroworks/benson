using System.Globalization;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// The words on the confirmation card: a plain question and what will happen after a yes. <see cref="SafetyGate"/>
/// writes its summaries and reasons for the log; this turns them into words anyone can read, the same ones as on the
/// Mac. A command or a script is not shown: the card says what it does (<see cref="PlainWords"/>), and says so when
/// Benson cannot tell. Only after reading a page it is there to see, because a page can tell the model what to say about
/// it. A reason it does not know is shown as it is, so a new warning is never hidden.
/// </summary>
/// <param name="Detail">The text of a message, or what a dialog says. After reading a page also a command or a script.</param>
/// <param name="DetailIsCode">Commands and scripts are shown in a fixed-width font, messages in the normal one.</param>
public sealed record ConfirmCopy(string Title, string Message, string Detail, bool DetailIsCode)
{
    /// <summary>Holds none of the words that send a message: the microphone may hear it.</summary>
    internal const string MessageQuestion = "How does that look?";

    /// <summary>What Benson says out loud.</summary>
    public string Spoken { get; private init; } = Title;
    /// <summary>"Allow" on its own is easily heard as "hello", so the button has the words that are always heard. Both count.</summary>
    public const string UsualYes = "Go ahead";
    public string Allow { get; private init; } = UsualYes;
    public string Deny { get; private init; } = "Deny";
    /// <summary>A message that is typed and waits: any answer will do.</summary>
    public bool IsMessage { get; private init; }
    /// <summary>An app's own question: the names of its buttons, as they are said.</summary>
    private (string Goes, string Stays)? Said { get; init; }
    /// <summary>Nothing on the card is folded away: a command is there to see, or the card does not have it.</summary>
    public string? ShowDetail => null;

    private const int LongestPurpose = 120;

    /// <summary>What the model says with a message it is about to send, when that is one short question about it.</summary>
    public static string? OwnQuestion(string? say)
    {
        string text = OneLine(say);
        return text.EndsWith('?') && text.Length <= LongestPurpose ? text : null;
    }

    /// <summary>The model's words for what a command does, on one line, without secrets. Null when they are of no use.</summary>
    public static string? PurposeOf(string? label)
    {
        string text = PrivacyRedactor.RedactText(OneLine(label)).TrimEnd('.', '?', '!', ' ');
        // One word is a name and not an explanation, and a long text would be cut.
        return text.Contains(' ') && text.Length <= LongestPurpose && !CommandFacts.LooksLikeCode(text) ? char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..] : null;
    }

    private static string OneLine(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A label that is a piece of the command, or has all of it in it, is the command and no words for it.</summary>
    private static bool RepeatsTheCommand(string purpose, string command)
    {
        string line = OneLine(command);
        return line.Contains(purpose, StringComparison.OrdinalIgnoreCase) || (line.Contains(' ') && purpose.Contains(line, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// What can be said instead of a click. <paramref name="name"/>: a yes only counts after Benson's name.
    /// </summary>
    public string SpokenAnswers(string? name = null) =>
        Said is { } said ? OrAsk($"Say \u201C{Called(name)}{said.Goes}\u201D or \u201C{said.Stays}\u201D")
        : !IsMessage ? "Say \u201Cgo ahead\u201D or \u201Callow\u201D, or ask me about it."
        : $"Say \u201C{Called(name)}{Allow.ToLowerInvariant()}\u201D, or keep talking{(string.IsNullOrWhiteSpace(name) ? " to add to it" : string.Empty)}.";

    private static string Called(string? name) =>
        string.IsNullOrWhiteSpace(name) ? string.Empty : $"{CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Trim())}, ";

    /// <summary>It has one line.</summary>
    private static string OrAsk(string hint) => hint + (hint.Length <= 27 ? ", or ask me about it." : ".");

    public static ConfirmCopy For(PendingConfirmation pending)
    {
        string preview = (pending.CommandPreview ?? string.Empty).Trim();
        if (pending.IsMessage) return ForMessage((pending.Summary ?? string.Empty).Trim(), preview, pending);
        string summary = (pending.Summary ?? string.Empty).Trim();
        if (pending is { Leaves: { } goes, Stays: { } stays }) return ForApp(summary, preview, goes, stays);
        if (pending is { Goes: { } yes, Stays: { } no })
            return new ConfirmCopy(summary, pending.Reason ?? string.Empty, preview, DetailIsCode: false) { Allow = yes, Deny = no, Said = (yes.ToLowerInvariant(), no.ToLowerInvariant()) };
        var (title, isCode, names) = Question(summary, preview);
        string message = Explanation(pending.Reason ?? string.Empty);
        if (isCode)
        {
            string? purpose = pending.Purpose is { Length: > 0 } words ? words : null;
            // After reading a page, the model may be repeating what the page told it. Then its words are only quoted, after
            // what Benson reads in the command itself, and the command is there to see.
            if (IsAfterAPage(pending.Reason))
            {
                string?[] lines = [message, pending.Plain?.Explanation(), purpose is null ? null : $"It should do this: \u201C{purpose}\u201D."];
                return new ConfirmCopy(title, string.Join('\n', lines.Where(line => !string.IsNullOrEmpty(line))), preview, isCode);
            }
            if (purpose is not null && RepeatsTheCommand(purpose, preview)) purpose = null;
            // The command is not on the card. When nothing says what it does, the card says that.
            var plain = pending.Plain is { } read && (read.Effects.Count > 0 || purpose is not null) ? read : PlainWords.Unknown;
            // The first thing it does is only the question when there is nothing unknown behind it.
            string? first = plain.IsClear ? plain.Effects.FirstOrDefault() : null;
            string does = plain.Explanation(leavingOut: purpose is null ? first : null);
            // What it does says more than why Benson asks, except when Benson knows nothing of it or the command hides it.
            bool keepsReason = plain.Effects.Count == 0 || pending.Reason?.Contains("encoded", StringComparison.OrdinalIgnoreCase) == true;
            if (does.Length > 0) message = keepsReason ? $"{message} {does}".Trim() : does;
            if ((purpose ?? first) is { } asked) title = char.ToUpper(asked[0], CultureInfo.CurrentCulture) + asked[1..] + "?";
            return new ConfirmCopy(title, message, string.Empty, DetailIsCode: false);
        }
        // What Benson does later is in plain words. When it is a command after all, it is not shown either.
        bool isForLater = summary.StartsWith("schedule", StringComparison.OrdinalIgnoreCase) || summary.Equals("watch screen", StringComparison.OrdinalIgnoreCase);
        if (isForLater && !IsAfterAPage(pending.Reason) && CommandFacts.LooksLikeCode(preview))
            return new ConfirmCopy(title, $"{message} {PlainWords.Unknown.Explanation()}".Trim(), string.Empty, DetailIsCode: false);
        // The title already says it: no box repeating the same word.
        return new ConfirmCopy(title, message, names ? string.Empty : preview, DetailIsCode: false);
    }

    /// <summary>
    /// An app's own question, in its own words and with its own buttons. Out loud it is another one: the microphone may hear it,
    /// and the name of a button is an answer.
    /// </summary>
    private static ConfirmCopy ForApp(string question, string more, string goes, string stays)
    {
        // Longer names have no room on the buttons.
        bool fits = Math.Max(goes.Length, stays.Length) <= 17;
        string[] lines = [Curly(more), fits ? string.Empty : $"\u201C{UsualYes}\u201D presses \u201C{goes}\u201D."];
        var copy = new ConfirmCopy(question.Length == 0 ? "Go on?" : Curly(question), string.Join('\n', lines.Where(line => line.Length > 0)), string.Empty, DetailIsCode: false)
        {
            Spoken = DialogConsequencePolicy.AnnouncementIn($"{question}\n{more}") is { } told && told.Acts.HasFlag(DialogAct.Lose)
                ? "Something there may get lost. What should I do?" : "An app is asking something. What should I do?"
        };
        return fits ? copy with { Allow = goes, Deny = stays, Said = (InSpeech(goes), InSpeech(stays)) } : copy;
    }

    /// <summary>"leave", for "Leave Page".</summary>
    private static string InSpeech(string button)
    {
        string name = button.ToLowerInvariant();
        var shortName = DialogConsequencePolicy.WithoutPage([.. name.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        return shortName.Count == 0 ? name : string.Join(' ', shortName);
    }

    private static ConfirmCopy ForMessage(string summary, string text, PendingConfirmation pending)
    {
        bool isPost = summary.StartsWith("post", StringComparison.OrdinalIgnoreCase);
        // Where it goes. The usual reason says nothing the question does not.
        int at = new[] { " in ", " to " }.Select(word => summary.IndexOf(word, StringComparison.Ordinal)).Where(static i => i >= 0).DefaultIfEmpty(-1).Min();
        string place = at < 0 ? string.Empty : summary[(at + 4)..].Trim();
        // Why it asks is only said where there is a reason besides its being a message.
        string[] lines = [place, pending.IsSensitive ? Explanation(pending.Reason ?? string.Empty) : string.Empty];
        return new ConfirmCopy((pending.IsSensitive ? null : pending.Question) ?? (isPost ? "Post this?" : "Send this?"), string.Join('\n', lines.Where(line => line.Length > 0)), text, DetailIsCode: false)
        {
            Spoken = MessageQuestion,
            // What a yes does, and what can be said for it.
            Allow = isPost ? "Post" : "Send",
            IsMessage = true
        };
    }

    private static (string Text, bool IsCode, bool NamesPreview) Question(string summary, string preview)
    {
        string low = summary.ToLowerInvariant();
        bool hasPreview = preview.Length > 0;
        string? Rest(string prefix) =>
            low.StartsWith(prefix, StringComparison.Ordinal) && summary[prefix.Length..].Trim() is { Length: > 0 } tail ? tail : null;

        switch (low)
        {
            case "run automation script": return ("Run this script?", true, false);
            case "run browser script": return ("Run this script on the page?", true, false);
            case "watch screen": return ("Keep watching your screen?", false, false);
            case "schedule a reminder": return ("Set this reminder?", false, false);
        }
        // Code for a language, not a command: "Type into python3: total = 1 + 2".
        if (hasPreview && Rest("type into ") is { } typed && typed.Contains(':')) return ($"Let {AssistantName.Current} type into {typed.Split(':')[0]}?", true, false);
        if (hasPreview && Rest("run in ") is { } sent && sent.Contains(':')) return ($"Run what {AssistantName.Current} types in {sent.Split(':')[0]}?", true, false);
        if (hasPreview && Rest("run ") is { } run && run.Contains(':'))
            return (low.StartsWith("run script:", StringComparison.Ordinal) ? "Run this script?" : "Run this command?", true, false);
        if (hasPreview && Rest("open ") is { } opened && opened.IndexOf(" and run:", StringComparison.OrdinalIgnoreCase) is > 0 and var end)
            return ($"Open {opened[..end]} and start something there?", true, false);
        if (hasPreview && Rest("schedule:") is not null) return ("Do this later, by itself?", false, false);
        if ((Rest("open url on ") ?? Rest("open local url ")) is { } host) return ($"Open {host}?", false, false);
        if (Rest("fetch ") is { } page) return ($"Read {page}?", false, false);
        if (Rest("menu ") is { } item) return ($"Choose {Curly(item)}?", false, summary.Contains($"\"{preview}\"", StringComparison.Ordinal));
        if (Rest("press ") is { } press)
        {
            // "ctrl+d in File Explorer": the keys as they are printed on a keyboard, the app as it is.
            int keysEnd = press.IndexOf(' ');
            string keys = keysEnd < 0 ? press : press[..keysEnd];
            return ($"Press {string.Join('+', keys.Split('+').Select(KeyName))}{(keysEnd < 0 ? string.Empty : press[keysEnd..])}?", false, true);
        }
        if (summary.Length == 0) return ("Go ahead?", false, false);
        bool names = summary.Contains($"\"{preview}\"", StringComparison.Ordinal) || summary == $"Open {preview}";
        return (Curly(summary) + (summary[^1] is '?' or '!' ? string.Empty : "?"), false, names);
    }

    private static string KeyName(string key) => key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key[1..];

    /// <summary>Straight quotes around a name become curly ones.</summary>
    private static string Curly(string text)
    {
        bool open = false;
        return string.Concat(text.Select(c => c != '"' ? c : (open = !open) ? '\u201C' : '\u201D'));
    }

    /// <summary>The more serious a warning, the earlier it is matched.</summary>
    private static readonly string[] AfterAPage = ["after web", "web-tainted", "after viewing", "after reading web", "web or message content"];

    private static bool IsAfterAPage(string? reason) => AfterAPage.Any(m => reason?.Contains(m, StringComparison.OrdinalIgnoreCase) == true);

    private static (string[] Match, string Text)[] Explanations =>
    [
        (["submits a form"], "This sends the form. You may not be able to take it back."),
        (["agrees to a dialog"], "That is what the window says. You may not be able to take it back."),
        (["url data exfiltration"], "This link may carry your information to another site."),
        (["encoded-looking subdomain"], "This link looks suspicious, and you didn\u2019t ask for it."),
        (["encoded shell command"], "This command is written in a code that hides what it does."),
        (["unrequested", "did not ask for"], $"You didn\u2019t ask for this site. It came up while {AssistantName.Current} was reading a page."),
        (["cookies/storage"], "It can read or send information from this page."),
        (["private-network"], $"This address may be on your own network. It came up while {AssistantName.Current} was reading a page."),
        (AfterAPage,
            $"{AssistantName.Current} was just reading a page or message, so it\u2019s checking that this is really what you want."),
        (["irreversible delete"], "This can\u2019t be undone."),
        (["deleting file in explorer"], "You can usually get it back from the Recycle Bin."),
        (["run later by itself"], $"{AssistantName.Current} will run it later without asking again."),
        (["follow-up command"], $"When it sees what you described, {AssistantName.Current} will act on it."),
        (["watcher condition"], "What it would look for may be private."),
        (["ui action", "menu item"], "This might send, delete or pay for something."),
        (["data-exfiltrating"], "This can delete or change things on your computer, and it may not be possible to undo it."),
        (["outbound script"], "This can delete or change things on your computer, and it may not be possible to undo it."),
        (["destructive or privileged"], "This could delete or change something on your computer."),
        (["runs what is typed there"], $"This runs what is typed there. {PlainWords.Unknown.Explanation()}"),
        (["metacharacters", "non-read-only"], "This may change something on your computer.")
    ];

    private static string Explanation(string reason)
    {
        string low = reason.ToLowerInvariant();
        return Explanations.FirstOrDefault(e => e.Match.Any(m => low.Contains(m, StringComparison.Ordinal))).Text ?? reason.Trim();
    }
}
