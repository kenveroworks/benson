using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// What Benson typed and has not sent yet: one text for each app, one part for each thing typed (who it goes to, a
/// subject, the message). Time alone never forgets it, so a message cannot go out unseen because an answer took long.
/// It stays in memory and is never logged. The caller holds the lock.
/// </summary>
internal sealed class UnsentText(TimeProvider? clock = null)
{
    public const int MaxLength = 4_000;
    /// <summary>Stands for what was pasted when the clipboard could not be read. Its field shows what it was.</summary>
    public const string Pasted = "(pasted text)";
    private const int MaxApps = 8;
    /// <summary>What is typed later than this starts a new text.</summary>
    private static readonly TimeSpan SameText = TimeSpan.FromSeconds(180);

    private sealed class Draft(string app)
    {
        public Draft(Draft of) : this(of.App)
        {
            Parts.AddRange(of.Parts);
            (IsOnEarlierPage, WentWithBreak, WasThereWhenTheySpoke, TypedAt, End) = (of.IsOnEarlierPage, of.WentWithBreak, of.WasThereWhenTheySpoke, of.TypedAt, of.End);
        }

        public readonly string App = app;
        public readonly List<string> Parts = [];
        /// <summary>The parts that were in the field when it was last read.</summary>
        public readonly List<string> InField = [];
        /// <summary>The field that was read last, and its name.</summary>
        public string Field = string.Empty, FieldName = string.Empty;
        /// <summary>The user said more about it: what is typed next goes on with it, or takes its place when the field was emptied first.</summary>
        public bool IsBeingReworded;
        public bool WasEmptied;
        /// <summary>The space behind the last part.</summary>
        public string End = string.Empty;
        /// <summary>Another page was opened since.</summary>
        public bool IsOnEarlierPage;
        public bool WentWithBreak;
        /// <summary>It was there already when the user spoke last.</summary>
        public bool WasThereWhenTheySpoke;
        public long TypedAt;
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly List<Draft> _drafts = [];
    /// <summary>Where Benson typed last. It counts in the front app too, until Benson itself opens another one.</summary>
    private Draft? _latest;
    /// <summary>What Enter was last pressed for in a terminal. It may not have gone (<see cref="TerminalLine"/>).</summary>
    private Draft? _sentInTerminal;

    public bool IsEmpty => _drafts.Count == 0;

    public void Clear()
    {
        _drafts.Clear();
        _latest = null;
        _sentInTerminal = null;
    }

    /// <param name="isPasted">A terminal can hold back the line break at the end of what is pasted.</param>
    /// <param name="replaces">It took the place of what stood in the field.</param>
    public void Add(string app, string? text, bool isPasted = false, bool replaces = false)
    {
        string part = (text ?? string.Empty).Trim();
        if (part.Length == 0) return;
        var draft = _drafts.Find(d => d.App == app) ?? new Draft(app);
        bool goesOn = false;
        if (draft.Parts.Count > 0 && !IsCurrent(draft)) draft.Parts.Clear();
        else if (draft.IsBeingReworded)
        {
            if (!replaces && !draft.WasEmptied) goesOn = draft.Parts.Count > 0;
            else if (draft.InField.Count > 0) draft.Parts.RemoveAll(draft.InField.Contains);
            else if (draft.Parts.Count > 0) draft.Parts.RemoveAt(draft.Parts.Count - 1);
        }
        // One text in one field: what is shown has to be what stands there.
        if (goesOn) draft.Parts[^1] += draft.End + text!.TrimEnd();
        else draft.Parts.Add(part);
        draft.End = text![text.TrimEnd().Length..];
        draft.InField.Clear();
        draft.IsBeingReworded = draft.WasEmptied = false;
        draft.IsOnEarlierPage = false;
        draft.WentWithBreak = !isPasted && text[^1] is '\n' or '\r';
        draft.WasThereWhenTheySpoke = false;
        draft.TypedAt = _clock.GetTimestamp();
        _drafts.Remove(draft);
        _drafts.Add(draft);
        if (_drafts.Count > MaxApps) _drafts.RemoveAt(0);
        _latest = draft;
    }

    /// <summary>The user said more about the text that waits here, and nobody emptied its field since: what is typed next goes on with it.</summary>
    public bool GoesOn(string app) => Here(app) is { IsBeingReworded: true, WasEmptied: false, Parts.Count: > 0 } draft && IsCurrent(draft);

    /// <summary>
    /// The model is asked to type only what is new, and now and then writes the whole text again. This says what of that is
    /// new, and how much at the end of the old text has to go first. Null when it is not the same text.
    /// </summary>
    /// <param name="field">What the field shows, when it can be read.</param>
    public (int Erase, string Added)? NewIn(string app, string text, string? field)
    {
        if (!GoesOn(app) || Here(app) is not { WentWithBreak: false, Parts: [.., { Length: > 1 } last] } draft || last == Pasted) return null;
        if (!string.IsNullOrWhiteSpace(field) && !Flat(field).Contains(Flat(last), StringComparison.Ordinal)) return null;
        string old = last + draft.End;
        int same = 0;
        while (same < old.Length && same < text.Length && char.ToLowerInvariant(old[same]) == char.ToLowerInvariant(text[same])) same++;
        // Only the sign at its end may be another one: "the page." goes on as "the page, and".
        if (same < last.Length && (same < last.Length - 1 || char.IsLetterOrDigit(last[^1]) || char.IsSurrogate(last[^1]))) return null;
        // "Check the page" is not where "Check the pages" begins.
        if (same < text.Length && char.IsLetterOrDigit(text[same]) && char.IsLetterOrDigit(text[same - 1])) return null;
        return (old.Length - same, text[same..]);
    }

    /// <summary>So much was deleted at the end of what was typed last.</summary>
    public void Erased(string app, int count)
    {
        if (count == 0 || Here(app) is not { } draft) return;
        string left = (draft.Parts[^1] + draft.End)[..^count];
        draft.Parts[^1] = left.TrimEnd();
        draft.End = left[draft.Parts[^1].Length..];
    }

    /// <summary>What was typed last had been added to a text that it was meant to replace, and is all of it now.</summary>
    public void IsAll(string app, string text)
    {
        if (Here(app) is { } draft && text.Trim() is { Length: > 0 } part) draft.Parts[^1] = part;
    }

    /// <summary>What waits to be sent in this app. Empty when nothing does.</summary>
    public string In(string app) => For(app) is { } draft ? Joined(draft.Parts) : string.Empty;

    /// <summary>What was typed last ended with a line break, which sends it in a terminal. The user has seen it by then.</summary>
    public bool WentWithBreak(string app) => For(app) is { WentWithBreak: true };

    /// <summary>The user speaks. What waits now is what they may mean with "send it".</summary>
    public void TheySpeak()
    {
        foreach (var draft in _drafts) draft.WasThereWhenTheySpoke = true;
    }

    /// <summary>Whether they had this message in front of them when they spoke last: it was typed before, and is in the field that was read last.</summary>
    public bool WasSeen(string app) => _drafts.Find(d => d.App == app) is { WasThereWhenTheySpoke: true } draft && draft.InField.Contains(draft.Parts[^1]);

    /// <summary>
    /// What is about to be sent, as the user should see it. The field itself is right when it can be read: it also has
    /// what was there before, and what the user changed by hand. What went into other fields comes first.
    /// </summary>
    public string MessageIn(string app, string? field, string fieldName = "")
    {
        if (For(app) is not { } draft) return string.Empty;
        draft.InField.Clear();
        string shown = (field ?? string.Empty).Trim();
        string flat = Flat(shown);
        bool IsInField(string part) => part == Pasted || flat.Contains(Flat(part), StringComparison.Ordinal);
        bool isHere = flat.Length > 0 && IsInField(draft.Parts[^1]);
        // What stood in a field of this name the last time, and was replaced there since, does not wait any more.
        if (isHere && fieldName.Length > 0 && fieldName == draft.FieldName)
            draft.Parts.RemoveAll(part => !IsInField(part) && draft.Field.Contains(Flat(part), StringComparison.Ordinal));
        (draft.Field, draft.FieldName) = (flat, fieldName);
        // Typed in another app, or long ago: what is in the field now is the message.
        if (!isHere) return shown.Length > 0 && (draft.App != app || !IsCurrent(draft)) ? Cut(shown) : Joined(draft.Parts);
        draft.InField.AddRange(draft.Parts.Where(IsInField));
        return Joined([.. draft.Parts.Except(draft.InField), shown]);
    }

    /// <summary>The user said something else before this message went: more of it, or how it should be.</summary>
    public void Reword(string app)
    {
        if (For(app) is not { } draft) return;
        (draft.IsBeingReworded, draft.WasEmptied) = (true, false);
        // The question may have been open for long. It is still the same message.
        draft.TypedAt = _clock.GetTimestamp();
    }

    /// <summary>What stands in the field was selected or deleted, so what is typed next is the whole text.</summary>
    public void Emptied(string app)
    {
        if (For(app) is { } draft) draft.WasEmptied = true;
    }

    /// <summary>Enter picked what was typed into the search field. A message that waits elsewhere in the app stays.</summary>
    public void Picked(string app)
    {
        if (For(app) is not { } draft) return;
        if (draft.InField.Count > 0) draft.Parts.RemoveAll(draft.InField.Contains);
        else draft.Parts.RemoveAt(draft.Parts.Count - 1);
        draft.InField.Clear();
        if (draft.Parts.Count == 0) Remove(draft);
    }

    /// <summary>It is on its way. False when nothing had been waiting.</summary>
    public bool Sent(string app)
    {
        if (For(app) is not { } draft) return false;
        Remove(draft);
        return true;
    }

    /// <summary>Enter is about to be pressed in this terminal. The text typed there last, or null when none waits.</summary>
    public string? Sends(string app)
    {
        _sentInTerminal = Here(app) is { } draft ? new Draft(draft) : null;
        return _sentInTerminal?.Parts[^1];
    }

    /// <summary>The text for which Enter was pressed last in this terminal, when nothing was typed there since.</summary>
    public string? SentLast(string app) => _sentInTerminal is { } sent && sent.App == app && Here(app) is null ? sent.Parts[^1] : null;

    /// <summary>That text is still where it was typed, so it waits again.</summary>
    public void DidNotGo(string app)
    {
        if (SentLast(app) is not null) _drafts.Add(new Draft(_sentInTerminal!));
    }

    public void OpenedApp() => _latest = null;

    public void OpenedPage()
    {
        _latest = null;
        foreach (var draft in _drafts) draft.IsOnEarlierPage = true;
    }

    private Draft? For(string app) => Here(app) ?? _latest;

    private Draft? Here(string app) => _drafts.Find(d => d.App == app);

    private bool IsCurrent(Draft draft) => !draft.IsOnEarlierPage && _clock.GetElapsedTime(draft.TypedAt) < SameText;

    private void Remove(Draft draft)
    {
        _drafts.Remove(draft);
        if (ReferenceEquals(_latest, draft)) _latest = null;
    }

    private static string Joined(IEnumerable<string> parts) => Cut(string.Join('\n', parts));

    private static string Cut(string text) => text.Length <= MaxLength ? text : "...\n" + text[^MaxLength..];

    private static string Flat(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
