using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Errands;

/// <summary>How the cards of the background tasks stand on the screen.</summary>
public enum ErrandCardShape
{
    /// <summary>A line for each task.</summary>
    Folded,
    /// <summary>The page of one of them, small and live, and a line for each other one.</summary>
    Card,
    /// <summary>Over the whole screen.</summary>
    Full
}

/// <summary>
/// Where the cards are, how wide, and in which shape. The app draws them and tells what the user does with them. All of it in
/// points, with Y down. For the UI thread only.
/// </summary>
/// <param name="keep">Writes the place down where the user has put them.</param>
public sealed class ErrandCards(ErrandSpot spot, Action<ErrandSpot> keep)
{
    public const double Ratio = (double)ErrandPage.Width / ErrandPage.Height;
    public const double LineWidth = 264;
    /// <summary>The time is left out of a card that is narrower.</summary>
    public const double WidthForClock = 270;
    /// <summary>A click meant for something else can't say yes to a question that has only just come up.</summary>
    public static readonly TimeSpan BeforeYes = TimeSpan.FromMilliseconds(700);

    private readonly ErrandFolding _folding = new();
    private ErrandSpot _spot = spot;
    private bool _isFull;
    private string? _question;
    private (ErrandEdge Edge, RectD Start, double Words, RectD Screen)? _pulled;

    public ErrandCardShape Shape => _isFull ? ErrandCardShape.Full : _folding.IsFolded ? ErrandCardShape.Folded : ErrandCardShape.Card;
    public double Width { get; private set; } = spot.Width;
    /// <summary>It hangs from the top of the screen and grows downwards. The other tasks stand below it then.</summary>
    public bool IsTop => _spot.IsTop;
    /// <summary>The mark on the corner to pull at. Null where there is none.</summary>
    /// <param name="tasks">With more than one the card is not alone, and its corner is not the corner of all.</param>
    public ErrandCorner? Corner(int tasks) => Shape == ErrandCardShape.Card && tasks == 1 ? new(IsLeft: _spot.IsRight, IsTop: !_spot.IsTop) : null;
    /// <summary>The screen they were put on. Null: the one in use.</summary>
    public string? Display => _spot.Display;

    /// <summary>What is asked at this moment, if anything is (<see cref="ErrandDesk.Question"/>).</summary>
    public void Asks(string? question)
    {
        _question = question;
        _folding.Asks(question);
    }

    /// <summary>All tasks are gone. The next ones come as a card again.</summary>
    public void Empty()
    {
        _isFull = false;
        _folding.User(folds: false, question: null);
        _question = null;
    }

    public void Fold()
    {
        _folding.User(folds: true, _question);
        _isFull = false;
    }

    public void Unfold() => _folding.User(folds: false, question: null);

    public void ToggleFull() => _isFull = !_isFull;
    /// <summary>False when they did not fill the screen.</summary>
    public bool LeaveFull()
    {
        bool wasFull = _isFull;
        _isFull = false;
        return wasFull;
    }

    /// <summary>Where a card of this size goes.</summary>
    public RectD Place(SizeD size, RectD screen) =>
        _pulled is { } hand ? hand.Edge.Settled(hand.Start, size, hand.Screen) : _spot.Frame(size, screen, isWhole: _question is not null);

    // ---------------- in the user's hand ----------------

    /// <summary>The user took hold of a side or a corner. False where it can't be pulled.</summary>
    public bool Grip(ErrandEdge edge, RectD frame, RectD screen)
    {
        if (edge == ErrandEdge.None || Shape != ErrandCardShape.Card) return false;
        _pulled = (edge, frame, frame.Height - Width / Ratio, screen);
        return true;
    }

    /// <param name="by">How far the mouse has gone since.</param>
    public void Pull(SizeD by)
    {
        if (_pulled is { } hand) Width = hand.Edge.Width(hand.Start, by, hand.Words, Ratio, hand.Screen);
    }

    /// <summary>Where it is now, it stays.</summary>
    public void PutDown(RectD frame, RectD screen, string? display)
    {
        _pulled = null;
        _spot = ErrandSpot.At(frame, Width, screen, display);
        keep(_spot);
    }
}

/// <summary>What a card says of one task, the same on every system.</summary>
public sealed record ErrandFace(Errand Errand, ErrandState State, string Clock, string Words)
{
    public static ErrandFace Of(Errand errand, DateTimeOffset now)
    {
        var state = errand.State;
        bool isTold = state.Is != ErrandState.Kind.Working;
        return new(errand, state, errand.Clock(now), errand.IsHeld && !isTold ? "Waits while you have the page open" : errand.WordsAt(now));
    }

    public string Name => Errand.Name;
    /// <summary>Its last words, and no longer what it is doing now.</summary>
    public bool IsTold => State.Is != ErrandState.Kind.Working;
    /// <summary>Its words in one row, for the line of a task that is not in front.</summary>
    public string InOneRow => SpokenWords.OneLine(Errand.Words);
    /// <summary>Where an answer goes, under the field for it. Null when it can go nowhere yet, or nothing is asked.</summary>
    public string? OnlyFor => Errand.AsksFor is { Length: > 0 } site ? $"Your answer is only for {site}." : null;
    /// <summary>For a screen reader.</summary>
    public string Label => $"{Name}, {Errand.StateName}";
    public string OpenLabel => $"Open the page of {Name}";
    public string CloseHelp => State.IsOver ? "Close" : "Stop and close";

    public const string OpenInItsWindow = "Open in its window";
    public const string PageHelp = "Click to open the page. You can sign in there, or take over.";
    public const string FoldHelp = "Minimize", FullHelp = "Full screen", LeaveFullHelp = "Leave full screen";
    public const string AnswerHint = "Your answer", No = "No", Yes = "Yes", Copy = "Copy", OpenPage = "Open Page", Back = "Back", GiveBack = "Give Back";
    public static string AnswerButton(string answer) => answer.Length == 0 ? "Go On" : "Send";
    public static string Waits => $"{AssistantName.Current} waits while this is open.";
}
