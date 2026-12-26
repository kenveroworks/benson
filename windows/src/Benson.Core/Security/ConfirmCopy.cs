using System.Globalization;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// The words on the confirmation card: a plain question, one plain sentence on why Benson asks, and exactly what
/// will be sent or run. <see cref="SafetyGate"/> writes its summaries and reasons for the log; this turns them into
/// words anyone can read, the same ones as on the Mac. A reason it does not know is shown as it is, so a new
/// warning is never hidden.
/// </summary>
/// <param name="DetailIsCode">Commands and scripts are shown in a fixed-width font, messages in the normal one.</param>
public sealed record ConfirmCopy(string Title, string Message, string Detail, bool DetailIsCode)
{
    /// <summary>Holds none of the words that send a message: the microphone may hear it.</summary>
    internal const string MessageQuestion = "How does that look?";

    /// <summary>What Benson says out loud.</summary>
    public string Spoken { get; private init; } = Title;
    public string Allow { get; private init; } = "Allow";
    public string Deny { get; private init; } = "Deny";
    /// <summary>A message that is typed and waits: Benson asks in a sentence, and any answer will do.</summary>
    public bool IsMessage { get; private init; }
    /// <summary>
    /// What opens the box with the command: "Show the command". The question says already what it does, and the command
    /// itself frightens people who cannot read it. Null when the box is open from the start.
    /// </summary>
    public string? ShowDetail { get; private init; }
    public string? HideDetail => ShowDetail is null ? null : "Hide" + ShowDetail["Show".Length..];

    private const int LongestPurpose = 120;

    /// <summary>What the model says with a message it is about to send, when that is one short question about it.</summary>
    public static string? OwnQuestion(string? say)
    {
        string text = string.Join(' ', (say ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.EndsWith('?') && text.Length <= LongestPurpose ? text : null;
    }

    /// <summary>The model's words for what a command does, on one line, without secrets. Null when they are of no use.</summary>
    public static string? PurposeOf(string? label)
    {
        string text = PrivacyRedactor.RedactText(string.Join(' ', (label ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).TrimEnd('.', '?', '!', ' ');
        // One word is a name and not an explanation, and a long text would be cut.
        return text.Contains(' ') && text.Length <= LongestPurpose ? char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..] : null;
    }

    /// <summary>What can be said instead of a click. <paramref name="name"/>: a yes only counts after Benson's name.</summary>
    public string SpokenAnswers(string? name = null) =>
        !IsMessage ? "Or just say \u201Callow\u201D or \u201Cdeny\u201D."
        : string.IsNullOrWhiteSpace(name) ? "Say \u201Cyes\u201D, or tell me what to change."
        : $"Say \u201C{CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.Trim())}, yes\u201D, or tell me what to change.";

    public static ConfirmCopy For(PendingConfirmation pending)
    {
        string preview = (pending.CommandPreview ?? string.Empty).Trim();
        if (pending.IsMessage) return ForMessage((pending.Summary ?? string.Empty).Trim(), pending.Reason ?? string.Empty, preview, pending.Question);
        var (title, isCode, names) = Question((pending.Summary ?? string.Empty).Trim(), preview);
        string message = Explanation(pending.Reason ?? string.Empty);
        if (isCode && preview.Length > 0 && pending.Purpose is { Length: > 0 } purpose)
        {
            string kind = title.Contains("script", StringComparison.Ordinal) ? "script" : "command";
            // After reading a page, the model may be repeating what the page told it. Then its words are only quoted, and
            // the command is there to see.
            return IsAfterAPage(pending.Reason)
                ? new ConfirmCopy(title, $"{message}\nIt should do this: \u201C{purpose}\u201D.", preview, isCode)
                : new ConfirmCopy(purpose + "?", message, preview, isCode) { ShowDetail = $"Show the {kind}" };
        }
        // The title already says it: no box repeating the same word.
        return new ConfirmCopy(title, message, names ? string.Empty : preview, isCode);
    }

    private static ConfirmCopy ForMessage(string summary, string reason, string text, string? question)
    {
        bool isPost = summary.StartsWith("post", StringComparison.OrdinalIgnoreCase);
        // Where it goes. The usual reason says nothing the question does not; the warning after reading a page stays.
        int at = summary.IndexOf(" in ", StringComparison.Ordinal);
        string place = at < 0 ? string.Empty : summary[(at + 4)..].Trim();
        string warning = reason.Contains("web or message content", StringComparison.OrdinalIgnoreCase) ? Explanation(reason) : string.Empty;
        return new ConfirmCopy(
            // What everyone can read is always asked about in the same words.
            isPost ? "Shall I post this?" : question ?? "Shall I send this?",
            string.Join('\n', new[] { place, warning }.Where(line => line.Length > 0)),
            text,
            DetailIsCode: false)
        {
            Spoken = MessageQuestion,
            Allow = isPost ? "Post" : "Send",
            Deny = "Not now",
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
        if (hasPreview && Rest("run ") is { } run && run.Contains(':'))
            return (low.StartsWith("run script:", StringComparison.Ordinal) ? "Run this script?" : "Run this command?", true, false);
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

    private static readonly (string[] Match, string Text)[] Explanations =
    [
        (["submits a form"], "This sends the form. You may not be able to take it back."),
        (["agrees to a dialog"], "That is what the window says. You may not be able to take it back."),
        (["url data exfiltration"], "This link may carry your information to another site."),
        (["encoded-looking subdomain"], "This link looks suspicious, and you didn\u2019t ask for it."),
        (["encoded shell command"], "This command is written in a code that hides what it does."),
        (["unrequested", "did not ask for"], "You didn\u2019t ask for this site. It came up while Benson was reading a page."),
        (["cookies/storage"], "It can read or send information from this page."),
        (["private-network"], "This address may be on your own network. It came up while Benson was reading a page."),
        (AfterAPage,
            "Benson was just reading a page or message, so it\u2019s checking that this is really what you want."),
        (["irreversible delete"], "This can\u2019t be undone."),
        (["deleting file in explorer"], "You can usually get it back from the Recycle Bin."),
        (["run later by itself"], "Benson will run it later without asking again."),
        (["follow-up command"], "When it sees what you described, Benson will act on it."),
        (["watcher condition"], "What it would look for may be private."),
        (["ui action", "menu item"], "This might send, delete or pay for something."),
        (["data-exfiltrating"], "This can delete or change things on your computer, and it may not be possible to undo it."),
        (["outbound script"], "This can delete or change things on your computer, and it may not be possible to undo it."),
        (["metacharacters", "non-read-only"], "This may change something on your computer.")
    ];

    private static string Explanation(string reason)
    {
        string low = reason.ToLowerInvariant();
        return Explanations.FirstOrDefault(e => e.Match.Any(m => low.Contains(m, StringComparison.Ordinal))).Text ?? reason.Trim();
    }
}
