using System.Globalization;
using Benson.Core.Brain;

namespace Benson.Core.State;

/// <summary>Benson is taking notes, or making the summary of them.</summary>
public sealed record NoteSign(bool IsCall, bool IsSummingUp = false)
{
    /// <summary>What the bar says all the while.</summary>
    public string Text => IsSummingUp ? "Summing up" : "Taking notes";
}

public enum NotePartKind { Title, Text, Head, Point }

/// <summary>A line of the card.</summary>
public sealed record NotePart(NotePartKind Kind, string Text);

/// <summary>What came of the notes. Without a summary the card shows the notes themselves.</summary>
/// <param name="Notes">What was said, line by line.</param>
/// <param name="ToDos">How many of the user's own tasks went to the to-do list.</param>
public sealed record NoteCard(NoteSummary? Summary, string Notes, bool IsCall, DateTimeOffset MadeAt, int ToDos = 0, string? SavedAs = null)
{
    /// <summary>One that is not saved goes after this long.</summary>
    public static readonly TimeSpan Lasts = TimeSpan.FromHours(4);

    /// <summary>For so long "that" can mean the card.</summary>
    public static readonly TimeSpan IsMeant = TimeSpan.FromMinutes(30);

    public string Title => Summary?.Title ?? (IsCall ? "Call notes" : "Notes");

    /// <summary>What the card shows, the same on every system.</summary>
    public IEnumerable<NotePart> Parts()
    {
        yield return new(NotePartKind.Title, Title);
        if (Summary is null)
        {
            yield return new(NotePartKind.Head, "Your AI model gave no summary, so this is what was said:");
            foreach (string line in Notes.Split('\n')) yield return new(NotePartKind.Text, line);
            yield break;
        }
        if (Summary.Summary.Length > 0) yield return new(NotePartKind.Text, Summary.Summary);
        if (Summary.Plan.Count > 0) yield return new(NotePartKind.Head, "To do");
        foreach (var task in Summary.Plan) yield return new(NotePartKind.Point, task.Who is null ? task.Text : $"{task.Who}: {task.Text}");
        if (Summary.Questions.Count > 0) yield return new(NotePartKind.Head, "Still open");
        foreach (string question in Summary.Questions) yield return new(NotePartKind.Point, question);
    }

    /// <summary>The same for a page on paper, with when it was and what was said.</summary>
    public IEnumerable<NotePart> Page()
    {
        yield return new(NotePartKind.Title, Title);
        yield return new(NotePartKind.Head, MadeAt.LocalDateTime.ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture));
        if (Summary is not null)
        {
            foreach (var part in Parts().Skip(1)) yield return part;
            yield return new(NotePartKind.Head, "What was said");
        }
        foreach (string line in Notes.Split('\n')) yield return new(NotePartKind.Text, line);
    }

    /// <summary>What becomes of it, small under the rest.</summary>
    public string Foot
    {
        get
        {
            string list = ToDos switch { 0 => string.Empty, 1 => "1 task is on your to-do list. ", _ => $"{ToDos} tasks are on your to-do list. " };
            return list + (SavedAs is null ? $"The notes are deleted in {(int)Lasts.TotalHours} hours unless you save them." : $"Saved as \u201C{Path.GetFileName(SavedAs)}\u201D.");
        }
    }

    /// <summary>For Copy.</summary>
    public string Words => Summary?.InWords() ?? Notes;

    /// <summary>For Save: what was said is in the file too.</summary>
    public string Whole => Summary?.InWords(Notes) ?? $"# {Title}\n\n{Notes.Replace("\n", "\n\n")}\n";
}

public sealed partial class AppState
{
    private NoteSign? _notes;
    private NoteCard? _noteCard;
    private bool _offersNotes;

    /// <summary>Null while Benson takes no notes. The bar has a sign of its own as long as it does.</summary>
    public NoteSign? Notes { get => _notes; set => SetField(ref _notes, value); }

    public NoteCard? NoteCard { get => _noteCard; set => SetField(ref _noteCard, value); }

    /// <summary>The user is in a call, and a card asks whether Benson should take notes of it (<c>CallOffer</c>).</summary>
    public bool OffersNotes { get => _offersNotes; set => SetField(ref _offersNotes, value); }

    /// <summary>"Suggest notes in calls". On until the user says "never again".</summary>
    public bool SuggestsCallNotes { get => _settings.SuggestsCallNotes; set { if (_settings.SuggestsCallNotes != value) { _settings.SuggestsCallNotes = value; Persist(); OnPropertyChanged(); } } }

    /// <summary>When they were offered last.</summary>
    public DateTimeOffset? CallNotesOfferedAt { get => _settings.CallNotesOfferedAt; set { if (_settings.CallNotesOfferedAt != value) { _settings.CallNotesOfferedAt = value; Persist(); } } }
}
