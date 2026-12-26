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
        public readonly string App = app;
        public readonly List<string> Parts = [];
        /// <summary>The parts that were in the field when it was last read.</summary>
        public readonly List<string> InField = [];
        /// <summary>The user asked for other words, so what is typed next takes the place of what was in the field.</summary>
        public bool IsBeingReworded;
        /// <summary>Another page was opened since.</summary>
        public bool IsOnEarlierPage;
        public long TypedAt;
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly List<Draft> _drafts = [];
    /// <summary>Where Benson typed last. It counts in the front app too, until Benson itself opens another one.</summary>
    private Draft? _latest;

    public bool IsEmpty => _drafts.Count == 0;

    public void Clear()
    {
        _drafts.Clear();
        _latest = null;
    }

    public void Add(string app, string? text)
    {
        string part = (text ?? string.Empty).Trim();
        if (part.Length == 0) return;
        var draft = _drafts.Find(d => d.App == app) ?? new Draft(app);
        if (draft.Parts.Count > 0 && !IsCurrent(draft)) draft.Parts.Clear();
        else if (draft.IsBeingReworded)
        {
            if (draft.InField.Count > 0) draft.Parts.RemoveAll(draft.InField.Contains);
            else if (draft.Parts.Count > 0) draft.Parts.RemoveAt(draft.Parts.Count - 1);
        }
        draft.Parts.Add(part);
        draft.InField.Clear();
        draft.IsBeingReworded = false;
        draft.IsOnEarlierPage = false;
        draft.TypedAt = _clock.GetTimestamp();
        _drafts.Remove(draft);
        _drafts.Add(draft);
        if (_drafts.Count > MaxApps) _drafts.RemoveAt(0);
        _latest = draft;
    }

    /// <summary>What waits to be sent in this app. Empty when nothing does.</summary>
    public string In(string app) => For(app) is { } draft ? Joined(draft.Parts) : string.Empty;

    /// <summary>
    /// What is about to be sent, as the user should see it. The field itself is right when it can be read: it also has
    /// what was there before, and what the user changed by hand. What went into other fields comes first.
    /// </summary>
    public string MessageIn(string app, string? field)
    {
        if (For(app) is not { } draft) return string.Empty;
        draft.InField.Clear();
        string shown = (field ?? string.Empty).Trim();
        string flat = Flat(shown);
        bool IsInField(string part) => part == Pasted || flat.Contains(Flat(part), StringComparison.Ordinal);
        bool isHere = flat.Length > 0 && IsInField(draft.Parts[^1]);
        // Typed in another app, or long ago: what is in the field now is the message.
        if (!isHere) return shown.Length > 0 && (draft.App != app || !IsCurrent(draft)) ? Cut(shown) : Joined(draft.Parts);
        draft.InField.AddRange(draft.Parts.Where(IsInField));
        return Joined([.. draft.Parts.Except(draft.InField), shown]);
    }

    /// <summary>The user answered the question about this message with other words.</summary>
    public void Reword(string app)
    {
        if (For(app) is not { } draft) return;
        draft.IsBeingReworded = true;
        // The question may have been open for long. It is still the same message.
        draft.TypedAt = _clock.GetTimestamp();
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

    public void OpenedApp() => _latest = null;

    public void OpenedPage()
    {
        _latest = null;
        foreach (var draft in _drafts) draft.IsOnEarlierPage = true;
    }

    private Draft? For(string app) => _drafts.Find(d => d.App == app) ?? _latest;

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
