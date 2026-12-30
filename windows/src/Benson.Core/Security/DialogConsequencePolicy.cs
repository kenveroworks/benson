using System.Globalization;
using System.Text.RegularExpressions;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>What a dialog can announce that is hard or impossible to take back.</summary>
[Flags]
public enum DialogAct
{
    None = 0,
    Remove = 1,
    Replace = 2,
    Send = 4,
    Pay = 8,
    Restart = 16,
    /// <summary>"This can't be undone", without saying what.</summary>
    Irreversible = 32,
    /// <summary>What was typed or changed and is not saved.</summary>
    Lose = 64
}

/// <param name="Sentence">The sentences that say it, for the card.</param>
public sealed record DialogAnnouncement(DialogAct Acts, string Sentence)
{
    /// <summary>For the reason on the card and in the log.</summary>
    public string Consequence =>
        Acts.HasFlag(DialogAct.Pay) ? "costs money"
        : Acts.HasFlag(DialogAct.Remove) ? "deletes or removes something"
        : Acts.HasFlag(DialogAct.Replace) ? "replaces something"
        : Acts.HasFlag(DialogAct.Send) ? "sends or shares something"
        : Acts.HasFlag(DialogAct.Restart) ? "restarts, shuts down or signs out"
        : Acts.HasFlag(DialogAct.Lose) ? "loses what was not saved"
        : "cannot be undone";
}

/// <summary>
/// When agreeing to a dialog needs a yes. "OK" says nothing about what it does; the dialog does ("3 photos will be
/// deleted"). So the button is judged by what the dialog announces, and Benson asks unless the user just asked for
/// exactly that. The same rules as <c>DialogConsequencePolicy</c> on the Mac.
/// </summary>
public static class DialogConsequencePolicy
{
    // ---------------- the button ----------------

    private static readonly HashSet<string> Assent = Set(
        "ok", "okay", "yes", "yep", "yeah", "sure", "continue", "confirm", "proceed", "accept", "agree", "understand",
        "ahead", "got", "do", "next", "finish", "done", "apply", "right", "alright");

    private static readonly HashSet<string> AssentFillers = Set(
        "i", "im", "am", "go", "it", "and", "please", "the", "this", "anyway", "button", "now", "enter", "return", "ill", "lets", "all");

    private static readonly HashSet<string> WaysOut = Set(
        "cancel", "close", "dismiss", "no", "back", "keep", "dont", "not", "never", "later", "skip", "stay", "undo");

    /// <summary>
    /// A button that only agrees: "OK", "Yes", "Continue", "I understand", "Yes, remove it". A button that says what
    /// it does ("Save", "Show details") or leads out ("Cancel") is not one.
    /// </summary>
    public static bool IsBareAssent(string? label)
    {
        var ws = Words(label);
        if (ws.Count is 0 or > 6) return false;
        if (ws[0] == "yes") return true;
        return ws.Any(Assent.Contains) && ws.All(w => Assent.Contains(w) || AssentFillers.Contains(w));
    }

    /// <summary>A button that leaves the dialog without agreeing ("Cancel", "Not now", "Keep it").</summary>
    public static bool LeadsOut(string? label)
    {
        var ws = Words(label);
        return ws.Count is > 0 and <= 6 && ws.Any(WaysOut.Contains);
    }

    private static readonly HashSet<string> Leaving = Set("leave", "reload", "refresh", "close", "quit", "exit");

    /// <summary>"Leave", "Reload", "Close anyway". Only the dialog says whether something is lost with it.</summary>
    public static bool Leaves(string? label)
    {
        var ws = Words(label);
        return ws.Count <= 6 && ws.Any(Leaving.Contains) && !ws.Any(Negations.Contains) && !ws.Contains("save");
    }

    /// <summary>What it does, only the dialog says.</summary>
    public static bool IsUnclear(string? label) => IsBareAssent(label) || Leaves(label);

    // ---------------- buttons that lose something ----------------

    /// <summary>"Don't save", "Close without saving", "Discard changes", "Terminate": there is no getting back what was not saved or ran.</summary>
    public static bool LosesWork(string? label)
    {
        var ws = Words(label);
        return ws.Count <= 6 && (ws.Contains("discard") || ws.Contains("terminate") || DropsChanges(ws));
    }

    private static bool DropsChanges(List<string> ws) => Enumerable.Range(0, ws.Count)
        .Any(i => ws[i] is "save" or "saving" or "saved" && ws.Take(i).TakeLast(3).Any(IsNo));

    private static bool IsNo(string word) => word is "dont" or "not" or "without" or "never";

    /// <summary>
    /// The user said so themselves: "close it and don't save", "throw the draft away", "press Terminate". To close something
    /// is not to lose it, and to delete something in it is not either. Getting this wrong only means Benson asks.
    /// </summary>
    public static bool CommandLosesWork(string? command, string? button)
    {
        List<string> ws = Words(command), pressed = Words(button);
        if (CommandIsOnlyThisPress(ws, pressed)) return true;
        bool Says(params string[] verbs) => Enumerable.Range(0, ws.Count).Any(i => verbs.Contains(ws[i]) && !SubmitPolicy.IsHeldBack(ws, i));
        if (pressed.Contains("terminate")) return Says("terminate", "kill");
        if (Says("discard", "scrap")) return true;
        int thrown = ws.IndexOf("throw");
        if (thrown >= 0 && !SubmitPolicy.IsHeldBack(ws, thrown) && ws.Skip(thrown).Take(6).Any(static w => w is "away" or "out")) return true;
        // "Don't close it without saving" and "don't forget to save" ask for the opposite.
        return DropsChanges(ws) && ws.Count(IsNo) == 1 && !ws.Contains("forget");
    }

    // ---------------- buttons nobody has looked at yet ----------------

    private static readonly HashSet<string> CommittingVerbs = Set(
        "add", "book", "reserve", "save", "confirm", "cancel", "finish", "create");

    /// <summary>
    /// The button's own words say that it adds, sends, pays, saves, removes or settles something. Used only to look before
    /// pressing it on a screen the model has not seen, and to look once more before a task counts as finished.
    /// </summary>
    public static bool SaysItCommits(string? label) =>
        Words(label).Any(w => CommittingVerbs.Contains(w) || VerbForms[w].Any(f => f.Form == Form.Base));

    /// <summary>It only adds, creates or saves, so pressing it on a screen that nobody has looked at yet does no lasting harm.</summary>
    public static bool CanBeTakenBack(string? label) =>
        Words(label).Where(w => CommittingVerbs.Contains(w) || VerbForms[w].Any(f => f.Form == Form.Base)).All(w => w is "add" or "create" or "save");

    // ---------------- what the dialog announces ----------------

    private enum Form { Base, Gerund, Participle, Present, Noun }

    private static readonly (DialogAct Act, string Base, string Gerund, string Participle, string Present, string Noun)[] Verbs =
    [
        (DialogAct.Remove, "delete", "deleting", "deleted", "deletes", "deletion"),
        (DialogAct.Remove, "erase", "erasing", "erased", "erases", "erasure"),
        (DialogAct.Remove, "remove", "removing", "removed", "removes", "removal"),
        (DialogAct.Remove, "discard", "discarding", "discarded", "discards", ""),
        (DialogAct.Remove, "uninstall", "uninstalling", "uninstalled", "uninstalls", ""),
        (DialogAct.Remove, "wipe", "wiping", "wiped", "wipes", ""),
        (DialogAct.Remove, "destroy", "destroying", "destroyed", "destroys", ""),
        (DialogAct.Remove, "clear", "clearing", "cleared", "clears", ""),
        (DialogAct.Remove, "reset", "resetting", "reset", "resets", ""),
        (DialogAct.Remove, "empty", "emptying", "emptied", "empties", ""),
        (DialogAct.Lose, "lose", "losing", "lost", "loses", ""),
        (DialogAct.Remove, "deactivate", "deactivating", "deactivated", "deactivates", "deactivation"),
        (DialogAct.Remove, "terminate", "terminating", "terminated", "terminates", "termination"),
        (DialogAct.Remove, "revoke", "revoking", "revoked", "revokes", ""),
        (DialogAct.Replace, "replace", "replacing", "replaced", "replaces", "replacement"),
        (DialogAct.Replace, "overwrite", "overwriting", "overwritten", "overwrites", ""),
        (DialogAct.Send, "send", "sending", "sent", "sends", ""),
        (DialogAct.Send, "submit", "submitting", "submitted", "submits", "submission"),
        (DialogAct.Send, "post", "posting", "posted", "posts", ""),
        (DialogAct.Send, "publish", "publishing", "published", "publishes", "publication"),
        (DialogAct.Send, "share", "sharing", "shared", "shares", ""),
        (DialogAct.Send, "upload", "uploading", "uploaded", "uploads", ""),
        (DialogAct.Send, "email", "emailing", "emailed", "emails", ""),
        (DialogAct.Send, "forward", "forwarding", "forwarded", "forwards", ""),
        (DialogAct.Pay, "pay", "paying", "paid", "pays", "payment"),
        (DialogAct.Pay, "buy", "buying", "bought", "buys", ""),
        (DialogAct.Pay, "purchase", "purchasing", "purchased", "purchases", "purchase"),
        (DialogAct.Pay, "charge", "charging", "charged", "charges", ""),
        (DialogAct.Pay, "bill", "billing", "billed", "bills", ""),
        (DialogAct.Pay, "order", "ordering", "ordered", "orders", "order"),
        (DialogAct.Pay, "transfer", "transferring", "transferred", "transfers", "transfer"),
        (DialogAct.Pay, "withdraw", "withdrawing", "withdrawn", "withdraws", "withdrawal"),
        (DialogAct.Pay, "donate", "donating", "donated", "donates", "donation"),
        (DialogAct.Pay, "subscribe", "subscribing", "subscribed", "subscribes", "subscription"),
        (DialogAct.Restart, "restart", "restarting", "restarted", "restarts", ""),
        (DialogAct.Restart, "reboot", "rebooting", "rebooted", "reboots", ""),
    ];

    private static readonly ILookup<string, (DialogAct Act, string Base, Form Form)> VerbForms = Verbs
        .SelectMany(v => new[]
        {
            (Word: v.Base, Use: (v.Act, v.Base, Form.Base)), (Word: v.Gerund, Use: (v.Act, v.Base, Form.Gerund)),
            (Word: v.Participle, Use: (v.Act, v.Base, Form.Participle)), (Word: v.Present, Use: (v.Act, v.Base, Form.Present)),
            (Word: v.Noun, Use: (v.Act, v.Base, Form.Noun))
        })
        .Where(x => x.Word.Length > 0)
        .ToLookup(x => x.Word, x => x.Use, StringComparer.Ordinal);

    private static readonly HashSet<string> Adverbs = Set(
        "permanently", "irreversibly", "immediately", "completely", "really", "also", "now", "automatically", "then", "just",
        "definitely", "actually", "instantly", "forever", "all", "both", "first", "either");

    private static readonly HashSet<string> Negations = Set(
        "no", "not", "never", "nothing", "none", "without", "unable", "failed", "failure", "error", "couldnt", "cant", "cannot",
        "wont", "dont", "doesnt", "didnt", "wasnt", "werent", "isnt", "arent", "shouldnt", "wouldnt", "instead", "rather");

    /// <summary>Words that hand over to "to ...": "you want to", "about to", "click OK to".</summary>
    private static readonly HashSet<string> LeadsIntoTo = Set(
        "want", "wants", "like", "wish", "about", "going", "sure", "ready", "choose", "chose", "chosen", "decided", "agree",
        "attempting", "asked", "asking", "requested", "intend", "ok", "okay", "yes", "continue", "confirm", "proceed", "accept", "button", "enter", "return");

    private static readonly HashSet<string> ThingsDoneByAgreeing = Set(
        "this", "doing", "continuing", "clicking", "pressing", "choosing", "proceeding", "confirming", "accepting", "agreeing", "it", "ok");

    /// <summary>Verbs that cost something only when a price stands with them.</summary>
    private static readonly HashSet<string> PricedVerbs = Set(
        "upgrade", "book", "reserve", "renew", "rent", "get", "unlock", "start", "join", "continue", "add", "extend");

    /// <summary>What "cancel ..." and "close ..." end for good. "Cancel the download" is nothing to ask about.</summary>
    private static readonly HashSet<string> EndedThings = Set(
        "subscription", "order", "booking", "reservation", "appointment", "membership", "plan", "meeting", "event", "account",
        "flight", "ticket", "policy", "contract");

    private static readonly HashSet<string> OwnInboxes = Set("email", "phone", "inbox", "device", "address", "number", "account");
    private static readonly HashSet<string> Futures = Set("will", "would", "shall", "youll", "itll", "ll", "may", "might");

    /// <summary>
    /// What the dialog says agreeing will do; null for a dialog that only informs ("The file was deleted.") or asks
    /// something harmless.
    /// </summary>
    public static DialogAnnouncement? AnnouncementIn(string? dialogText)
    {
        var acts = DialogAct.None;
        var telling = new List<string>();
        foreach (string sentence in Sentences(dialogText ?? string.Empty))
        {
            var found = AnnouncedActs(sentence);
            if (found == DialogAct.None) continue;
            telling.Add(sentence);
            acts |= found;
        }
        // "Can't be undone" only underlines an act that was named.
        if (acts != DialogAct.Irreversible) acts &= ~DialogAct.Irreversible;
        return acts == DialogAct.None ? null : new DialogAnnouncement(acts, string.Join(' ', telling));
    }

    private static DialogAct AnnouncedActs(string sentence)
    {
        var found = DialogAct.None;
        bool hasPrice = Amounts(sentence).Count > 0;
        // A quoted name is a name: the file "Delete me" announces nothing.
        string unnamed = QuotedNames(sentence).Aggregate(sentence, (text, name) => text.Replace(name, "x", StringComparison.Ordinal));
        foreach (string clause in Clauses(unnamed))
        {
            var ws = Words(clause);
            if (SaysItCannotBeUndone(ws)) found |= DialogAct.Irreversible;
            if (SaysItIsNotSaved(ws)) found |= DialogAct.Lose;
            for (int i = 0; i < ws.Count; i++)
            {
                if (hasPrice && PricedVerbs.Contains(ws[i]) && Governs(ws, i, clause)) found |= DialogAct.Pay;
                if (ws[i] is "cancel" or "close" && ws.Skip(i + 1).Take(5).Any(EndedThings.Contains) && Governs(ws, i, clause)) found |= DialogAct.Remove;
                if (ws[i] is "shut" or "log" or "sign" && i + 1 < ws.Count && ws[i + 1] is "down" or "out" or "off" && Governs(ws, i, clause))
                    found |= DialogAct.Restart;
                foreach (var (act, verb, form) in VerbForms[ws[i]])
                    if (!found.HasFlag(act) && Announces(act, verb, form, ws, i, clause)) found |= act;
            }
        }
        return found;
    }

    private static bool Announces(DialogAct act, string verb, Form form, List<string> ws, int i, string clause)
    {
        var before = ws.GetRange(0, i);
        var after = ws.GetRange(i + 1, ws.Count - i - 1);
        if (before.TakeLast(6).Any(Negations.Contains)) return false;
        if (act == DialogAct.Send && IsSentToTheUser(after)) return false;
        switch (form)
        {
            case Form.Base:
                // "Replace with: ...", "Send": a label, not an announcement.
                if (verb == "replace" && after.FirstOrDefault() is "with" or "by") return false;
                if (after.Count == 0 && !clause.Contains('?')) return false;
                return Governs(ws, i, clause);
            case Form.Participle:
                // "will be deleted", "about to be charged"; not "was deleted", "can be deleted", "needs to be replaced".
                int j = SkipAdverbs(ws, i - 1);
                if (j < 0 || ws[j] is not ("be" or "get")) return false;
                j = SkipAdverbs(ws, j - 1);
                if (j < 0) return false;
                if (ws[j] == "to") return j == 0 || ws[j - 1] is not ("need" or "needs" or "has" or "have" or "had" or "able" or "supposed");
                return Futures.Contains(ws[j]) || ws[j] == "theyll";
            case Form.Gerund:
                if (before.All(Adverbs.Contains))
                {
                    // "Deleting this will also ..." is about to happen. "Sending 3 files" is progress, "Deleting is easy" a tip.
                    return after.Any(w => w is "will" or "cannot" or "cant" or "wont" or "permanently" or "also");
                }
                return before.FindLast(w => !Adverbs.Contains(w)) is "are" or "youre" or "be" && before.Any(w => w is "you" or "youre" or "youll");
            case Form.Present:
                return ThingsDoneByAgreeing.Contains(ws[0]) && i <= 6;
            case Form.Noun:
                // "Confirm purchase", "Complete your order", "Authorize this payment".
                int ask = before.FindLastIndex(w => w is "confirm" or "complete" or "authorize" or "authorise" or "approve" or "place");
                return ask >= 0 && i - ask <= 4 && (ask == 0 || Governs(ws, ask, clause));
            default:
                return false;
        }
    }

    private static int SkipAdverbs(List<string> ws, int j)
    {
        while (j >= 0 && Adverbs.Contains(ws[j])) j--;
        return j;
    }

    /// <summary>
    /// Whether the verb at <paramref name="i"/> is something that agreeing does: "Delete 3 photos?", "will delete",
    /// "want to delete", "click OK to delete", "will close the app and delete ...". Not "you can delete", "how to delete".
    /// </summary>
    private static bool Governs(List<string> ws, int i, string clause)
    {
        if (ws.Take(i).TakeLast(6).Any(Negations.Contains)) return false;
        int j = i - 1;
        while (j >= 0 && (Adverbs.Contains(ws[j]) || ws[j] == "please")) j--;
        // A heading or a question that starts with the verb. "Format:" is the name of a field.
        if (j < 0) return !clause.Trim().EndsWith(':') || ws.Count > 3;
        if (Futures.Contains(ws[j])) return true;
        // "To delete the message, click OK." is one, "To delete a message, swipe left." is not (see Clauses).
        if (ws[j] == "to") return j > 0 && LeadsIntoTo.Contains(ws[j - 1]);
        if (ws[j] is not ("and" or "or")) return false;
        // What comes before the "and" decides.
        for (int k = j - 1; k >= Math.Max(0, j - 6); k--)
            if (ws[k] is "will" or "youll" or "itll" || (ws[k] == "to" && k > 0 && LeadsIntoTo.Contains(ws[k - 1]))) return true;
        return false;
    }

    private static bool IsSentToTheUser(List<string> after)
    {
        if (after.FirstOrDefault() is "you" or "me" or "us") return true;
        int to = after.IndexOf("to");
        if (to < 0 || to + 1 >= after.Count) return false;
        if (after[to + 1] is "you" or "me") return true;
        return after[to + 1] == "your" && after.Skip(to + 2).Take(2).Any(OwnInboxes.Contains);
    }

    private static bool SaysItCannotBeUndone(List<string> ws)
    {
        if (ws.Contains("irreversible")) return true;
        int i = ws.FindIndex(w => w is "undone" or "undo" or "reversed" or "recovered" or "recover" or "restored" or "restore");
        if (i < 0) return false;
        return ws.Take(i).TakeLast(5).Any(w => w is "cannot" or "cant" or "wont" or "not" or "never" or "unable")
               // "The photo could not be recovered" reports something that has happened.
               && !ws.Take(i).Any(w => w is "could" or "couldnt" or "was" or "were");
    }

    /// <summary>"You have unsaved changes", "Changes you made may not be saved". "The file could not be saved" tells what has happened.</summary>
    private static bool SaysItIsNotSaved(List<string> ws) => ws.Contains("unsaved") || Enumerable.Range(0, ws.Count).Any(i =>
        ws[i] == "saved" && ws.Take(i).TakeLast(4).Any(Negations.Contains) &&
        ws.Take(i).TakeLast(4).Any(static w => w is "may" or "might" or "will" or "would" or "wont" or "wouldnt"));

    // ---------------- what the user asked for ----------------

    private static readonly string[] Removals =
    [
        "delete", "deleting", "remove", "removing", "erase", "erasing", "discard", "uninstall", "wipe", "clear", "empty", "trash", "bin",
        "reset", "cancel", "close", "deactivate", "revoke", "scrap", "get rid of", "throw away", "throw out"
    ];

    private static readonly (DialogAct Act, string[] Phrases)[] AskedVerbs =
    [
        (DialogAct.Remove, Removals),
        (DialogAct.Lose, [.. Removals, "lose"]),
        (DialogAct.Replace, ["replace", "replacing", "overwrite", "overwriting", "save over", "write over"]),
        (DialogAct.Send, ["send", "sending", "submit", "submitting", "post", "posting", "publish", "publishing", "share", "sharing", "upload", "forward",
            "email", "tweet", "reply"]),
        (DialogAct.Pay, ["pay", "paying", "buy", "buying", "purchase", "order", "ordering", "subscribe", "donate", "transfer", "withdraw", "upgrade", "renew",
            "checkout", "check out"]),
        (DialogAct.Restart, ["restart", "restarting", "reboot", "shut down", "log out", "sign out", "log off", "sign off"]),
    ];

    private static readonly HashSet<string> Everything = Set("all", "everything", "every", "entire", "whole");
    /// <summary>Verbs that mean the whole contents: "empty the bin".</summary>
    private static readonly HashSet<string> WholeVerbs = Set("empty", "wipe", "clear", "reset");
    private static readonly HashSet<string> Accounts = Set("account", "accounts", "subscription", "membership", "profile", "workspace");

    /// <summary>Words that point at the thing without naming it, so there is no name to compare.</summary>
    private static readonly HashSet<string> Pointers = Set(
        "it", "this", "that", "them", "these", "those", "the", "a", "an", "my", "selected", "current", "one", "here", "now", "please", "for", "me", "and", "then",
        "file", "files", "item", "items", "document", "folder", "photo", "photos", "picture", "pictures", "image", "images", "message", "messages", "email", "emails",
        "note", "notes", "app", "page", "tab", "thing", "things", "stuff", "all", "everything", "both", "old", "from", "in", "on", "to", "of", "with", "permanently");

    /// <summary>
    /// True when the user's own words asked for exactly what this dialog announces: they named the button to press, or
    /// the same act on the same thing. Deleting one thing is not asking to delete everything. Getting this wrong only
    /// means Benson asks.
    /// </summary>
    /// <param name="answering">What Benson has just asked the user, when the command is the answer to it.</param>
    /// <param name="wasThere">The dialog was in sight when they said it.</param>
    public static bool CommandAsksFor(DialogAnnouncement announced, string button, string? command, string answering = "", bool wasThere = false)
    {
        var ws = Words(command);
        if (ws.Count == 0) return false;
        if (CommandIsOnlyThisPress(ws, Words(button))) return true;
        const DialogAct losses = DialogAct.Lose | DialogAct.Remove;
        bool loses = announced.Acts.HasFlag(DialogAct.Lose);
        // "Leave", with "Leave site? Changes you made may not be saved." in front of them.
        if (wasThere && loses && (announced.Acts & ~losses) == DialogAct.None && IsName(ws, Words(button))) return true;
        // "The page says that your changes may not be saved. Leave anyway?" "Yes." "Leave it."
        if (loses && (announced.Acts & ~losses) == DialogAct.None && AnnouncementIn(answering) is { } told && (told.Acts & losses) != DialogAct.None &&
            (IsBareAssent(command) || Leaves(command))) return true;

        bool onlyIrreversible = announced.Acts == DialogAct.Irreversible;
        var wanted = loses ? announced.Acts & ~DialogAct.Remove : announced.Acts;
        // To close something is not to lose what is in it. "Close my account" asks for what goes with that.
        bool onlyCloses = loses && !ws.Any(EndedThings.Contains);
        var asked = DialogAct.None;
        var ends = new List<int>();
        foreach (var (act, phrases) in AskedVerbs)
        {
            if (!onlyIrreversible && !wanted.HasFlag(act)) continue;
            foreach (var phrase in phrases.Where(p => !(onlyCloses && p == "close")).Select(p => p.Split(' ')))
            {
                for (int i = 0; i + phrase.Length <= ws.Count; i++)
                {
                    if (!ws.Skip(i).Take(phrase.Length).SequenceEqual(phrase)) continue;
                    if (SubmitPolicy.IsHeldBack(ws, i)) return false;
                    asked |= act;
                    ends.Add(i + phrase.Length);
                }
            }
        }
        // "Close it without saving", "throw the draft away".
        if (loses && CommandLosesWork(command, button))
        {
            asked |= DialogAct.Lose;
            if (ws.IndexOf("throw") is >= 0 and var thrown) ends.Add(thrown + 1);
        }
        if (onlyIrreversible ? asked == DialogAct.None : asked != wanted) return false;

        var said = ws.ToHashSet(StringComparer.Ordinal);
        var target = ends.SelectMany(end => ws.Skip(end).Take(12)).ToList();
        var says = Words(announced.Sentence);
        // More than was asked for: everything, an account, or several where the user spoke of one.
        bool toldOfAll = says.Where((w, i) => Everything.Contains(w) && !(w == "all" && i + 1 < says.Count && says[i + 1] is "its" or "their" or "of")).Any();
        bool saidAll = said.Overlaps(Everything) || said.Overlaps(WholeVerbs);
        if (toldOfAll && !saidAll) return false;
        if (says.Find(Accounts.Contains) is { } account && !said.Contains(account)) return false;
        var price = Amounts(announced.Sentence);
        var named = Numbers(command ?? string.Empty);
        double many = Numbers(announced.Sentence).Find(n => n >= 2 && Math.Round(n) == n);
        if (many >= 2 && price.Count == 0)
        {
            bool plural = target.Any(w => w is "these" or "those" or "them" or "both" || (w.Length > 3 && w[^1] == 's' && w[^2] != 's' && w != "this"));
            if (!plural && !saidAll && !named.Contains(many)) return false;
        }
        // Another sum than the user named.
        if (announced.Acts.HasFlag(DialogAct.Pay) && price.Count > 0 && named.Count > 0 && !price.Intersect(named).Any()) return false;
        // Another thing than the user named.
        var names = QuotedNames(announced.Sentence).Select(n => Words(n).Where(w => w.Length > 2).ToList()).Where(n => n.Count > 0).ToList();
        return names.Count == 0 || target.All(Pointers.Contains) || names.Any(n => said.Overlaps(n));
    }

    /// <summary>
    /// True when a yes to <paramref name="choice"/> ("Empty Recycle Bin") also answers the dialog the app shows about it:
    /// the button says the same or just agrees, and the dialog announces nothing more. A price, a message to send, a name
    /// or a number of things the user has not heard about is a new question.
    /// </summary>
    internal static bool Repeats(string choice, string button, string dialogText)
    {
        const DialogAct mayRepeat = DialogAct.Remove | DialogAct.Lose | DialogAct.Replace | DialogAct.Restart | DialogAct.Irreversible;
        var chosen = Words(choice);
        return chosen.Count > 0 && (chosen.SequenceEqual(Words(button)) || IsBareAssent(button)) && Amounts(dialogText).Count == 0 &&
               AnnouncementIn(dialogText) is { } announced && (announced.Acts & ~mayRepeat) == DialogAct.None &&
               QuotedNames(announced.Sentence).Count == 0 && CommandAsksFor(announced, button, choice);
    }

    /// <summary>The dialog speaks of removing something and of nothing else: no name, no number, no price.</summary>
    internal static bool OnlyRemoves(string dialogText) =>
        QuotedNames(dialogText).Count == 0 && !dialogText.Any(char.IsNumber) &&
        (AnnouncementIn(dialogText) is not { } announced || (announced.Acts & ~(DialogAct.Remove | DialogAct.Lose | DialogAct.Irreversible)) == DialogAct.None);

    private static readonly HashSet<string> AroundName = Set("yes", "yeah", "yep", "ok", "okay", "please", "now", "just", "anyway", "hey");

    /// <summary>
    /// Only the name of the button, for "Leave": "leave", "yes, leave it", "leave the page". "Leave it" alone can mean the
    /// opposite, and "leave site" may be the computer reading the dialog out.
    /// </summary>
    internal static bool IsName(IReadOnlyList<string> said, IReadOnlyList<string> button, IReadOnlyList<string>? wakeWord = null)
    {
        List<string> Core(IEnumerable<string> ws) => [.. ws.Where(w => !AroundName.Contains(w) && !(wakeWord ?? ["benson"]).Contains(w))];
        List<string> name = Core(button), shortName = WithoutPage(name), words = Core(said);
        if (words.Count > shortName.Count && words.Count > 0 && words[^1] is "it" or "that" or "this" && said.Any(static w => w is "yes" or "yeah" or "yep")) words.RemoveAt(words.Count - 1);
        // "Leave the page" is "leave", and "leave page" is only the name of a button that says so.
        var rest = WithoutPage(words);
        return name.Count > 0 && (words.SequenceEqual(name) || (shortName.Count > 0 && (rest.Count < words.Count - 1 ? rest : words).SequenceEqual(shortName)));
    }

    /// <summary>"Leave the page" and "stay on page" without the page.</summary>
    internal static List<string> WithoutPage(List<string> ws)
    {
        if (ws.Count == 0 || ws[^1] is not ("page" or "site" or "website")) return ws;
        int end = ws.Count - 1;
        while (end > 0 && ws[end - 1] is "the" or "this" or "that" or "on") end--;
        return ws[..end];
    }

    /// <summary>"Click OK", "press continue please", "hit enter", "yes".</summary>
    private static bool CommandIsOnlyThisPress(List<string> command, List<string> button)
    {
        int verb = command.FindIndex(w => w is "press" or "click" or "hit" or "tap" or "choose" or "select" or "push");
        if (verb >= 0 && command.Take(verb).All(w => w is "ok" or "okay" or "hey" or "please" or "now" or "and" or "then" or "just" or "can" or "could" or "you" or "benson" or "go" or "ahead"))
        {
            var rest = command.Skip(verb + 1)
                .Where(w => w is not ("the" or "on" or "button" or "key" or "there" or "in" or "dialog" or "window" or "that" or "says" or "for" or "me" or "please" or "now" or "it" or "popup" or "box"))
                .ToList();
            return rest.Count > 0 && (rest.SequenceEqual(button) || (rest.Count == 1 && rest[0] is "enter" or "return"));
        }
        return button.Count > 0 && command.Count <= 3 && IsBareAssent(string.Join(' ', command)) && command.Any(w => Assent.Contains(w) && button.Contains(w));
    }

    // ---------------- text ----------------

    private static HashSet<string> Set(params string[] words) => new(words, StringComparer.Ordinal);

    internal static List<string> Words(string? text)
    {
        string low = (text ?? string.Empty).ToLowerInvariant().Replace("\u2019", "'").Replace("'", string.Empty);
        return [.. new string(low.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>
    /// The dialog's sentences: a line each at most, and never cut inside "$9.99" or "Report.pdf". Terms and other long
    /// texts say what matters at the start or the end.
    /// </summary>
    private static List<string> Sentences(string text)
    {
        if (text.Length > 1000) text = text[..400] + "\n" + text[^400..];
        return [.. Regex.Split(text, @"[\r\n]+|(?<=[.!?;])(?=\s)").Select(s => s.Trim()).Where(s => s.Length > 0)];
    }

    private static string[] Clauses(string sentence)
    {
        string text = sentence;
        // "To delete the message, click OK." announces it; the condition comes after the comma.
        var lower = Words(sentence);
        int click = lower.FindIndex(w => w is "click" or "press" or "choose" or "select" or "tap" or "hit");
        if (lower.FirstOrDefault() == "to" && click >= 0 && lower.Skip(click + 1).Take(3).Any(Assent.Contains)) text = "want " + sentence;
        text = Regex.Replace(text, " (?:but|because|if|when|unless|once|until) ", " \u001F", RegexOptions.IgnoreCase);
        return text.Split([',', ';', '\u2014', '\u001F'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static List<string> QuotedNames(string text) =>
        [.. Regex.Matches(text, "[\u201C\u201E\u00AB\"]([^\u201C\u201D\u00BB\"]{1,120})[\u201D\u201C\u00BB\"]|\u2018([^\u2019]{1,120})\u2019(?![a-z])|(?<![A-Za-z0-9])'([^']{1,120})'(?![A-Za-z])")
            .Select(m => m.Groups.Values.Skip(1).First(g => g.Success).Value)];

    private const string Number = @"(\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)";

    private static List<double> Values(string pattern, string text) =>
        [.. Regex.Matches(text, pattern, RegexOptions.IgnoreCase)
            .Select(m => double.Parse(m.Groups.Values.Skip(1).First(g => g.Success).Value.Replace(",", string.Empty), CultureInfo.InvariantCulture))];

    /// <summary>Prices: "$9.99", "20 euros", "EUR 5".</summary>
    private static List<double> Amounts(string text) =>
        Values($@"(?:[$\u20AC\u00A3\u00A5]|\b(?:usd|eur|gbp)\s?)\s?{Number}|{Number}\s?(?:[\u20AC\u00A3]|(?:dollars?|euros?|pounds?|usd|eur|gbp)\b)", text);

    private static List<double> Numbers(string text) => Values(Number, text);
}

/// <summary>A button or menu item the user said yes to, and what happened since.</summary>
/// <param name="App">The program it is in.</param>
/// <param name="Steps">Steps that changed something since, the allowed one included.</param>
/// <param name="Place">Where it was.</param>
/// <param name="HadTwin">Another button of that name was on screen as well, so the next one may be for something else.</param>
/// <param name="Covered">Buttons this yes has covered since.</param>
internal sealed record AllowedChoice(string Name, string App, int Steps = 0, RectD? Place = null, bool HadTwin = false, int Covered = 0)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private const double SamePlace = 8;

    /// <summary>
    /// True when <paramref name="button"/> goes on with the deletion the user said yes to. "Delete" in a menu often only
    /// brings a bin to click, and that a "Delete for everyone": one deletion, one question. It has to be the very next step,
    /// somewhere else on screen (a button that stays where it was is for the next thing), and what its name adds has to be in
    /// the user's words.
    /// </summary>
    /// <param name="dialogText">What the dialog around the button says. Null when it is in none.</param>
    public bool GoesOnWith(string button, string app, RectD? place, string said, string? dialogText, TimeSpan since)
    {
        List<string> first = DialogConsequencePolicy.Words(Name), next = DialogConsequencePolicy.Words(button);
        if (App != app || Steps > 1 || Covered >= 2 || HadTwin || since >= Lifetime ||
            !first.Any(w => w is "delete" or "erase" or "remove" or "trash") || !next.Take(first.Count).SequenceEqual(first) ||
            Place is not { } here || place is not { } there || here.Center.DistanceTo(there.Center) <= SamePlace) return false;
        var added = next.Skip(first.Count).ToList();
        if (!added.All(DialogConsequencePolicy.Words(said).Contains)) return false;
        return dialogText is null || (added.Count == 0 ? DialogConsequencePolicy.Repeats(Name, button, dialogText) : DialogConsequencePolicy.OnlyRemoves(dialogText));
    }

    /// <summary>Whether a button called <paramref name="name"/> is among <paramref name="controls"/> apart from the one at <paramref name="place"/>.</summary>
    public static bool IsTwinIn(IEnumerable<(string Title, RectD Frame)> controls, string name, RectD? place)
    {
        var words = DialogConsequencePolicy.Words(name);
        return controls.Any(c => DialogConsequencePolicy.Words(c.Title).SequenceEqual(words) && !(place is { } here && here.Center.DistanceTo(c.Frame.Center) <= SamePlace));
    }

    /// <summary>True when pressing <paramref name="button"/> only answers the app's own question about this choice, asked right after it.</summary>
    public bool Answers(string button, string app, string dialogText, TimeSpan since) =>
        App == app && Steps <= 1 && since < Lifetime && DialogConsequencePolicy.Repeats(Name, button, dialogText);
}
