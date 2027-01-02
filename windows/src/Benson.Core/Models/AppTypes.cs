using System.Globalization;
using System.Text;
using Benson.Core.Accessibility;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.Vision;

namespace Benson.Core.Models;

public sealed record HUDDrawing(
    Guid Id,
    HUDDrawingKind Kind,
    double X,
    double Y,
    double? EndX = null,
    double? EndY = null,
    double Width = 48,
    double Height = 48,
    string? Label = null,
    string? ColorHex = null,
    bool Persist = false)
{
    /// <summary>It marks something that was found on the screen, so it stays exactly there.</summary>
    public bool IsOnTarget { get; init; }

    /// <summary>What it marks is scrolled out of sight. It comes back with that.</summary>
    public bool IsAway { get; init; }

    /// <summary>The words of a label fill its width and height, instead of having the usual size.</summary>
    public bool FillsItsSize { get; init; }

    /// <summary>The picture it is part of: what was drawn together stays together when the user drags it.</summary>
    public Guid? Sheet { get; init; }

    /// <summary>How far the user has dragged it from where it was laid out.</summary>
    public PointD Dragged { get; init; }

    /// <summary>The user has seen how it was drawn: on another display it is there at once.</summary>
    public bool IsDrawn { get; init; }

    public Ink.InkMotion? Motion { get; init; }

    /// <summary>The same drawing somewhere else, laid out for there: it keeps its id, so it is not drawn again.</summary>
    public HUDDrawing MovedBy(double dx, double dy)
    {
        (dx, dy) = (dx + Dragged.X, dy + Dragged.Y);
        return this with { X = X + dx, Y = Y + dy, EndX = EndX + dx, EndY = EndY + dy, Dragged = PointD.Zero };
    }

    /// <summary>With coordinates that say where it is now.</summary>
    public HUDDrawing Placed => Dragged == PointD.Zero ? this : MovedBy(0, 0);

    /// <summary>Dragged by the user, it keeps the look it has.</summary>
    public HUDDrawing DraggedBy(double dx, double dy) => this with { Dragged = new PointD(Dragged.X + dx, Dragged.Y + dy) };
}

/// <param name="IsMessage">A message that is typed and waits to be sent.</param>
/// <param name="Question">What Benson itself asks about the message, in the words of the model.</param>
/// <param name="Leaves">The button this is about, when it leaves or closes something. Its name is a yes too: "leave".</param>
/// <param name="Stays">The button that stays, when an app's own question is on the card.</param>
/// <param name="SendsTo">Where the message goes, when the user may say here that messages to it need no question any more.</param>
public sealed record PendingConfirmation(
    string Summary,
    string Reason,
    string CommandPreview,
    RectD? TargetRect = null,
    double? AutoProceedSeconds = null,
    bool IsMessage = false,
    string? Purpose = null,
    string? Question = null,
    bool IsSensitive = false,
    PlainWords? Plain = null,
    string? Leaves = null,
    string? Stays = null,
    SendPlace? SendsTo = null)
{
    /// <summary>See <see cref="SafetyRisk.Goes"/>.</summary>
    public string? Goes { get; init; }
    /// <summary>A yes opens or reads a page, and nothing is sent, changed or run.</summary>
    public bool OnlyOpens { get; init; }
    /// <summary>See <see cref="SafetyRisk.IsMinor"/>.</summary>
    public bool IsMinor { get; init; }

    /// <summary>
    /// One of its buttons by its name and nothing else, as "leave" or "yes, leave please": true for the one that goes on,
    /// false for the one that stays.
    /// </summary>
    internal bool? ButtonNamedIn(string? heard, string wakeWord)
    {
        if (Leaves is null && Goes is null && Stays is null) return null;
        var said = DialogConsequencePolicy.Words(heard);
        var name = DialogConsequencePolicy.Words(wakeWord);
        bool IsNamed(string? button) => button is not null && DialogConsequencePolicy.IsName(said, DialogConsequencePolicy.Words(button), name);
        return IsNamed(Leaves ?? Goes) ? true : IsNamed(Stays) ? false : null;
    }

    /// <summary>Whether Benson may say this out loud while the card is open: the microphone may hear it, so no button is named in it.</summary>
    internal bool NamesNoButton(string text)
    {
        var said = DialogConsequencePolicy.Words(text);
        return new[] { Leaves ?? Goes, Stays }.All(button => button is null || !DialogConsequencePolicy.Words(button).Any(said.Contains));
    }
}

/// <summary>What the card with a question, or the undo chip, shows of its answer.</summary>
public enum QuestionAnswer
{
    None,
    /// <summary>A yes is heard and still being checked, or an undo is under way. The button looks pressed in.</summary>
    Heard,
    /// <summary>A clear yes was said, and nothing has followed it so far. It looks like <see cref="Yes"/> already.</summary>
    Coming,
    /// <summary>The button turns green and a tick is drawn on it.</summary>
    Yes,
    YesLeaving,
    /// <summary>The other button turns red, with a cross.</summary>
    No,
    NoLeaving
}

public static class QuestionAnswers
{
    public static bool IsYes(this QuestionAnswer answer) => answer is QuestionAnswer.Coming or QuestionAnswer.Yes or QuestionAnswer.YesLeaving;
    public static bool IsNo(this QuestionAnswer answer) => answer is QuestionAnswer.No or QuestionAnswer.NoLeaving;
    /// <summary>It counts. Before that the other button still works.</summary>
    public static bool IsGiven(this QuestionAnswer answer) => (answer.IsYes() || answer.IsNo()) && answer != QuestionAnswer.Coming;
    public static bool IsLeaving(this QuestionAnswer answer) => answer is QuestionAnswer.YesLeaving or QuestionAnswer.NoLeaving;
}

/// <summary>What an undo did, in words. <paramref name="TookBack"/>: something was really taken back.</summary>
public sealed record Rewound(string Said, bool TookBack);

/// <summary>What is in the text field with the keyboard, and what the field is called.</summary>
public sealed record FocusedField(string Value, string Label = "", bool IsSearchField = false);

/// <summary>What is in the address bar of a browser while it has the keyboard.</summary>
/// <param name="SelectedAtEnd">What is selected up to the end of it; empty when nothing is, or the selection ends before.</param>
public sealed record AddressField(string Value, string SelectedAtEnd = "");

public sealed record PermissionStatus(
    bool Microphone = false,
    bool SpeechRecognition = true,
    bool Accessibility = true,
    bool ScreenRecording = true);

public sealed record TokenUsageStats(
    int TotalInputTokens = 0,
    int TotalCachedReadTokens = 0,
    int TotalOutputTokens = 0,
    double TotalEstimatedUsd = 0)
{
    public int CacheHitPercent
    {
        get
        {
            var denom = TotalInputTokens + TotalCachedReadTokens;
            if (denom <= 0) return 0;
            return (int)Math.Round((double)TotalCachedReadTokens / denom * 100.0);
        }
    }

    public string FormattedCost => CostParts.Of(TotalEstimatedUsd).Text;
}

/// <summary>
/// A cost the way a price tag shows it: the whole dollars large, the rest beside them. Most commands cost less than a cent, so
/// what is below ten cents is told in cents.
/// </summary>
public readonly record struct CostParts(string Sign, string Whole, string Rest)
{
    private const string Cent = "\u00A2";

    public string Text => Sign + Whole + Rest;

    /// <summary>In pieces: the whole dollars or cents stand large.</summary>
    public IEnumerable<(string Text, bool IsLarge)> Parts => ((string Text, bool IsLarge)[])[(Sign, false), (Whole, true), (Rest, false)];

    public static CostParts Of(double usd)
    {
        usd = double.IsFinite(usd) ? Math.Max(0, usd) : 0;
        string cents = (usd * 100).ToString("F1", CultureInfo.InvariantCulture);
        if (usd > 0 && cents == "0.0") return new("<", "0.1", Cent);
        if (usd > 0 && usd * 100 < 9.95) return new(string.Empty, cents, Cent);
        string dollars = usd.ToString("F2", CultureInfo.InvariantCulture);
        return new("$", dollars[..^3], dollars[^3..]);
    }
}

/// <param name="UsdByProvider">What each provider cost that day. Days that an earlier version kept have none.</param>
/// <param name="Seconds">How long Benson was talked to or at work that day. Null before that was counted.</param>
/// <param name="Commands">How many commands it got. Null before that was counted.</param>
public sealed record DailyUsageBucket(
    string DayKey, TokenUsageStats Stats, IReadOnlyDictionary<string, double>? UsdByProvider = null, double? Seconds = null, int? Commands = null);

public static class RollingUsageLedger
{
    /// <summary>How many days are kept. The number in the tray and the bar is that of the last 30.</summary>
    public const int DaysKept = 90;

    public static string DayKey(DateTimeOffset date) =>
        date.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string CutoffDayKey(DateTimeOffset? now = null, int maxDays = 30)
    {
        var clamped = Math.Max(1, maxDays);
        var current = now ?? DateTimeOffset.Now;
        return DayKey(current.AddDays(-(clamped - 1)));
    }

    public static List<DailyUsageBucket> Pruned(IEnumerable<DailyUsageBucket> buckets, DateTimeOffset? now = null, int maxDays = DaysKept)
    {
        var cutoff = CutoffDayKey(now, maxDays);
        return buckets
            .Where(b => string.CompareOrdinal(b.DayKey, cutoff) >= 0)
            .OrderBy(b => b.DayKey, StringComparer.Ordinal)
            .ToList();
    }

    public static List<DailyUsageBucket> Record(
        IEnumerable<DailyUsageBucket> buckets,
        int inputTokens,
        int cachedReadTokens,
        int outputTokens,
        double estimatedUsd,
        string provider,
        DateTimeOffset? now = null,
        int maxDays = DaysKept)
    {
        var current = now ?? DateTimeOffset.Now;
        var next = Pruned(buckets, current, maxDays);
        var today = DayKey(current);
        var idx = next.FindIndex(b => b.DayKey == today);
        var paid = idx >= 0 ? next[idx].UsdByProvider : null;
        if (estimatedUsd > 0 && provider.Length > 0)
            paid = new Dictionary<string, double>(paid ?? new Dictionary<string, double>()) { [provider] = (paid?.GetValueOrDefault(provider) ?? 0) + estimatedUsd };
        if (idx >= 0)
        {
            var prev = next[idx].Stats;
            next[idx] = next[idx] with
            {
                Stats = new TokenUsageStats(
                    prev.TotalInputTokens + inputTokens,
                    prev.TotalCachedReadTokens + cachedReadTokens,
                    prev.TotalOutputTokens + outputTokens,
                    prev.TotalEstimatedUsd + estimatedUsd),
                UsdByProvider = paid
            };
        }
        else
        {
            next.Add(new DailyUsageBucket(today, new TokenUsageStats(inputTokens, cachedReadTokens, outputTokens, estimatedUsd), paid));
        }
        return next;
    }

    public static List<DailyUsageBucket> RecordTime(IEnumerable<DailyUsageBucket> buckets, double seconds = 0, int commands = 0, DateTimeOffset? now = null)
    {
        var next = Pruned(buckets, now);
        string today = DayKey(now ?? DateTimeOffset.Now);
        int at = next.FindIndex(b => b.DayKey == today);
        if (at < 0)
        {
            at = next.Count;
            next.Add(new DailyUsageBucket(today, new TokenUsageStats()));
        }
        next[at] = next[at] with { Seconds = (next[at].Seconds ?? 0) + seconds, Commands = (next[at].Commands ?? 0) + commands };
        return next;
    }

    public static (double Seconds, int Commands) Time(IEnumerable<DailyUsageBucket> buckets, int days, DateTimeOffset? now = null)
    {
        var counted = Pruned(buckets, now, days);
        return (counted.Sum(b => b.Seconds ?? 0), counted.Sum(b => b.Commands ?? 0));
    }

    /// <summary>Anthropic and OpenAI stand in for each other when one of them is overloaded: the model that answered says who is paid.</summary>
    internal static string Paid(string label, string? model) =>
        label is not ("Anthropic" or "OpenAI") ? label : model?.StartsWith("claude", StringComparison.OrdinalIgnoreCase) == true ? "Anthropic" : "OpenAI";

    /// <summary>Stands for what an earlier version counted without saying who was paid.</summary>
    internal const string NotSplit = "Before this update";

    /// <summary>What each provider cost, the most first, and what nobody can split up any more at the end. Empty when nothing is known.</summary>
    internal static List<(string Name, double Usd)> ByProvider(IEnumerable<DailyUsageBucket> buckets, DateTimeOffset? now = null, int maxDays = 30)
    {
        var sums = new Dictionary<string, double>();
        double rest = 0;
        foreach (var bucket in Pruned(buckets, now, maxDays))
        {
            rest += bucket.Stats.TotalEstimatedUsd;
            foreach (var (name, usd) in bucket.UsdByProvider ?? new Dictionary<string, double>())
            {
                sums[name] = sums.GetValueOrDefault(name) + usd;
                rest -= usd;
            }
        }
        if (sums.Count == 0) return [];
        List<(string, double)> list = [.. sums.OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => (s.Key, s.Value))];
        if (rest >= 0.0005) list.Add((NotSplit, rest));
        return list;
    }

    /// <summary>Estimated spend recorded for one day, or 0.</summary>
    public static double SpendOnDay(string dayKey, IEnumerable<DailyUsageBucket> buckets) =>
        buckets.FirstOrDefault(b => b.DayKey == dayKey)?.Stats.TotalEstimatedUsd ?? 0;

    public static TokenUsageStats Aggregate(IEnumerable<DailyUsageBucket> buckets, DateTimeOffset? now = null, int maxDays = 30)
    {
        int inp = 0, cached = 0, outp = 0;
        double usd = 0;
        foreach (var b in Pruned(buckets, now, maxDays))
        {
            inp += b.Stats.TotalInputTokens;
            cached += b.Stats.TotalCachedReadTokens;
            outp += b.Stats.TotalOutputTokens;
            usd += b.Stats.TotalEstimatedUsd;
        }
        return new TokenUsageStats(inp, cached, outp, usd);
    }
}

/// <param name="Message">
/// The whole text of a message that is typed and waits to be sent. Benson asks about it in a sentence, and the user may
/// answer with a change instead of a yes or a no.
/// </param>
public sealed record SafetyRisk(
    string Reason,
    string Summary,
    string Preview,
    bool HardBlocked = false,
    RectD? TargetRect = null,
    string? FullPayload = null,
    double? AutoProceedSeconds = null,
    bool IgnoresGlobalToggle = false,
    string? Message = null)
{
    /// <summary>A message that gets the full card with Allow and Deny, and that only a clear yes sends. See <see cref="SafetyGate"/>.</summary>
    public bool IsSensitive { get; init; }
    /// <summary>Where the message goes, when it is one the user may let go there without a question.</summary>
    public SendPlace? SendsTo { get; init; }
    /// <summary>The step met one of Benson's own windows. It is never done, but the task is not unsafe and goes on.</summary>
    public bool IsOwnWindow { get; init; }
    /// <summary>Easy to take back: a window or an app that closes or comes forward. With Voice ID on, a quick "yes" will do.</summary>
    public bool IsMinor { get; init; }
    /// <summary>A question of Benson's own whose yes has a better name than "Allow". <see cref="Stays"/> is then the name of its no.</summary>
    public string? Goes { get; init; }
    /// <summary>What a command or script is for, in the model's words. Shown to the user, never used to judge the step.</summary>
    public string? Purpose { get; init; }
    /// <summary>What Benson's own code reads in that command or script. A page can change the model's words, and not these.</summary>
    public PlainWords? Plain { get; init; }
    /// <summary>The site a link would open. After a yes, Benson does not ask about it again in this conversation.</summary>
    public string? Site { get; init; }
    /// <summary>The button or menu item that does it. After a yes, the app's own "Are you sure?" about it is no second question.</summary>
    public string? Control { get; init; }
    /// <summary>An app's own question on Benson's card: the button that stays, next to the one in <see cref="Control"/> that goes on.</summary>
    public string? Stays { get; init; }
    /// <summary>The command only reads a page. After a yes, reading that page again in the same task is no second question.</summary>
    internal PageRead? PageRead { get; init; }
    public double? AutoProceedSeconds { get; init; } = HardBlocked ? null : AutoProceedSeconds;
    /// <summary>What the user reads when it is not done. A reason for what is never allowed says "Blocked" itself.</summary>
    public string Refusal => HardBlocked ? Reason : $"Blocked: {Reason}";
    public SafetyRisk WithTargetRect(RectD? rect) => this with { TargetRect = rect ?? TargetRect };
}

public sealed record AXNodeSnapshot(
    int Id,
    string Role,
    string Title,
    string? Value,
    int X,
    int Y,
    int W,
    int H,
    bool IsFocused = false,
    bool? IsEnabled = null,
    bool? IsSelected = null,
    bool? IsExpanded = null)
{
    /// <summary>What the system calls this control, the same at every reading. Null when it does not say.</summary>
    public string? Key { get; init; }

    /// <summary>
    /// The number the model knows it by, see <see cref="Accessibility.ControlNumbers"/>. <see cref="Id"/> is only its
    /// place in one reading, and for the engine that made it.
    /// </summary>
    public int Number { get => _number ?? Id; init => _number = value; }
    private readonly int? _number;

    /// <summary>What it shows in grey while nothing is in it, see <see cref="Accessibility.FieldHint"/>. Null when there is no such hint.</summary>
    public string? Hint { get; init; }

    /// <summary>The list has not asked it what it holds, because a long form has too many fields for that. <see cref="Value"/> says nothing then.</summary>
    public bool IsValueLeftOut { get; init; }

    /// <summary>In an open menu, list or dialog. Such controls go away on purpose, so losing them is no page loading.</summary>
    public bool InPopup { get; init; }

    /// <summary>An open menu, list or dialog of the app lies over it, so a click there would hit that.</summary>
    public bool IsCovered { get; init; }

    /// <summary>
    /// The dialog that has to be closed before anything behind it can be used, this control included. A click does nothing
    /// there, but some apps do what they are asked to through accessibility, and LibreOffice crashes over it. Null when
    /// there is none. Windows says of such controls that they are greyed out.
    /// </summary>
    public string? Behind { get; init; }

    public bool CanBeUsed => IsEnabled != false && Behind is null;

    /// <summary>
    /// The field of a drop-down in a tool bar, such as a font size. An option chosen from the list counts at once, one
    /// written in the field only after Enter: without it the app puts the old one back.
    /// </summary>
    public bool NeedsEnter { get; init; }

    /// <summary>The button of its dialog that Enter stands for. False also when the system does not say.</summary>
    public bool IsDefault { get; init; }

    /// <summary>The place that it scrolls in. What lies outside of that is not on screen, and a click there hits something else.</summary>
    public RectD? Within { get; init; }

    /// <summary>Pressing it opens a menu and does nothing else yet. False also when the system does not say.</summary>
    public bool OpensMenu { get; init; }

    /// <summary>On the part of a page that lies above what can be seen of it.</summary>
    public bool IsAbove { get; init; }

    /// <summary>A box on a slide or in a drawing. A click there goes into it, or makes a new one when the app is set to that.</summary>
    public bool IsOnSlide { get; init; }

    /// <summary>
    /// An entry of a list that nobody sees: the list is closed, or one would have to scroll to it. The app chooses it when it
    /// is asked to press it. There is no place for a click, and its frame is that of the list.
    /// </summary>
    public bool IsOutOfView { get; init; }

    public PointD Center => new(X + W * 0.5, Y + H * 0.5);
    public RectD Frame => new(X, Y, W, H);

    public string CompactLine(bool redactSecrets = true, RectD? imageLogicalBounds = null, SizeD? imageEncodedSize = null)
    {
        var name = ControlList.Short(redactSecrets ? PrivacyRedactor.RedactText(Title) : Title);
        var valPart = string.Empty;
        if (Value is not null)
        {
            var safeV = redactSecrets ? PrivacyRedactor.RedactText(Value) : Value;
            if (safeV.Length > 40) safeV = safeV[..40];
            valPart = $" val=\"{safeV}\"";
        }
        if (Hint is not null && string.IsNullOrEmpty(Value)) valPart += $" hint=\"{(redactSecrets ? PrivacyRedactor.RedactText(Hint) : Hint)}\"";
        var statePart = string.Empty;
        if (IsFocused) statePart += " *focused";
        if (IsEnabled == false) statePart += " [disabled]";
        if (IsSelected == true) statePart += " [selected]";
        if (IsExpanded.HasValue) statePart += IsExpanded.Value ? " [expanded]" : " [collapsed]";
        if (imageLogicalBounds is { Width: > 0, Height: > 0 } bounds &&
            imageEncodedSize is { Width: > 0, Height: > 0 } encoded)
        {
            var cx = X + W * 0.5;
            var cy = Y + H * 0.5;
            if (bounds.Contains(cx, cy))
            {
                var sx = encoded.Width / bounds.Width;
                var sy = encoded.Height / bounds.Height;
                var px = (int)Math.Round((cx - bounds.X) * sx);
                var py = (int)Math.Round((cy - bounds.Y) * sy);
                var pw = Math.Max(1, (int)Math.Round(W * sx));
                var ph = Math.Max(1, (int)Math.Round(H * sy));
                return $"[{Number}] {Role} \"{name}\"{valPart}{statePart} @({px},{py}) {pw}x{ph}";
            }
            return $"[{Number}] {Role} \"{name}\"{valPart}{statePart} [off-crop - use ax_press]";
        }
        var lcx = X + W / 2;
        var lcy = Y + H / 2;
        return $"[{Number}] {Role} \"{name}\"{valPart}{statePart} @({lcx},{lcy}) {W}x{H}";
    }
}

public sealed record AccessibilitySnapshot(
    int Pid,
    string AppName,
    string ProcessIdOrBundle,
    string WindowTitle,
    RectD? WindowFrame,
    IReadOnlyList<AXNodeSnapshot> Nodes,
    IReadOnlyList<RectD> SecureFieldRects,
    bool IsPrivacyBlocked = false,
    bool IsSecureInput = false)
{
    /// <summary>The dialogs that are open in this window, or the window itself when it is one.</summary>
    public IReadOnlyList<OpenDialog> Dialogs { get; init; } = [];

    /// <summary>The visible cells of a spreadsheet as text, one line per row; a cell can be pressed by its address.</summary>
    public string? Grid { get; init; }

    /// <summary>The app was too busy to answer everything, so controls may be missing.</summary>
    public bool IsIncomplete { get; init; }

    /// <summary>In a browser, where the page is. The tabs and buttons around it stay when the page changes.</summary>
    public RectD? PageFrame { get; init; }

    /// <summary>The path of the document in the window, when the app tells it.</summary>
    public string? DocumentFile { get; init; }

    /// <summary>The page itself says that it is still loading.</summary>
    public bool IsPageLoading { get; init; }

    /// <param name="lines">So many controls get a line of their own. Of the others only the names follow, which is all that a press needs.</param>
    public string CompactPromptSummary(bool redactSecrets = true, RectD? imageLogicalBounds = null, SizeD? imageEncodedSize = null, int lines = int.MaxValue)
    {
        if (IsPrivacyBlocked && Pid == Environment.ProcessId)
            return $"App: Benson (pid {Pid})\n[Benson's own window. Bring the app you need to the front first]";
        if (IsPrivacyBlocked)
            return $"App: [Privacy Shield hidden] (pid {Pid})\nElements: hidden by Privacy Shield.";
        var sb = new StringBuilder();
        var title = redactSecrets ? PrivacyRedactor.RedactText(WindowTitle) : WindowTitle;
        sb.Append($"App: {AppName} ({ProcessIdOrBundle}, pid {Pid})");
        if (!string.IsNullOrWhiteSpace(title))
            sb.Append($" | Window: \"{title}\"");
        // With a picture, all places are given in its pixels, and this one is not.
        if (imageEncodedSize is null && WindowFrame is { Width: > 0, Height: > 0 } wf)
            sb.Append($" [{(int)wf.X},{(int)wf.Y} {(int)wf.Width}x{(int)wf.Height}]");
        if (IsSecureInput)
            sb.Append(" | [SECURE INPUT ACTIVE]");
        sb.AppendLine();
        var inFull = ControlList.InFull(Nodes, lines);
        foreach (var node in inFull)
            sb.AppendLine(node.CompactLine(redactSecrets, imageLogicalBounds, imageEncodedSize));
        if (inFull.Count < Nodes.Count && ControlList.ByNameOnly(Nodes, inFull) is { } more)
            sb.AppendLine(redactSecrets ? PrivacyRedactor.RedactText(more) : more);
        return sb.ToString().TrimEnd();
    }
}

/// <summary>A dialog or alert on screen.</summary>
public sealed record OpenDialog(string Name, RectD Frame)
{
    /// <summary>It is a window of its own, and nothing behind it can be used until it is closed.</summary>
    public bool Blocks { get; init; }
}

public sealed record HitTestResult(
    int Pid,
    string AppName,
    string ProcessName,
    string Role,
    string Title,
    RectD? Frame,
    bool IsPassword = false)
{
    /// <summary>It holds other things, as a page or a panel does: the app cannot tell more exactly what is at that point.</summary>
    public bool IsContainer { get; init; }
    public bool HasName => Title.Trim().Length > 0;
    /// <summary>The dialog that has to be closed before its window takes a click, see <see cref="AXNodeSnapshot.Behind"/>.</summary>
    public string? Behind { get; init; }
}

public sealed record RunningAppInfo(int Pid, string AppName, string ProcessName, IntPtr MainWindowHandle = default);

public sealed record SoMBadge(int Id, RectD LogicalRect);

/// <param name="Standing">Whether the text stands alone like a control's label or is a word inside a longer text.</param>
/// <param name="Label">The whole label when it says more than the words searched for ("Save as…" for "Save").</param>
public sealed record OcrHit(
    string Text, PointD Center, RectD Frame, float Confidence,
    LabelStanding Standing = LabelStanding.Alone, string? Label = null)
{
    public string LabelText => Label ?? Text;

    /// <summary>The word was only found inside a longer text, so it may not be the control that was meant.</summary>
    public bool IsInsideLongerText => Standing <= LabelStanding.InsideText;
}

public sealed record OcrLine(string Text, RectD NormalizedBounds, float Confidence, IReadOnlyList<OcrWord>? Words = null);

public sealed record OcrWord(string Text, RectD NormalizedBounds);

public sealed record CapturedFrame(
    byte[] JpegData,
    RectD LogicalBounds,
    SizeD EncodedSize,
    ulong DHash,
    int CaptureMs,
    bool IsWindowCrop,
    int RedactedCount,
    PointD? CursorInImage = null,
    PointD? RetryMarkerInImage = null)
{
    public (double Sx, double Sy) ScaleFactors =>
        LogicalBounds is { Width: > 0, Height: > 0 }
            ? (EncodedSize.Width / LogicalBounds.Width, EncodedSize.Height / LogicalBounds.Height)
            : (1.0, 1.0);

    public PointD ToLogicalPoint(double imageX, double imageY)
    {
        if (EncodedSize.Width <= 0 || EncodedSize.Height <= 0) return new PointD(imageX, imageY);
        var lx = LogicalBounds.X + (imageX / EncodedSize.Width) * LogicalBounds.Width;
        var ly = LogicalBounds.Y + (imageY / EncodedSize.Height) * LogicalBounds.Height;
        return new PointD(lx, ly);
    }

    public PointD ToImagePoint(double logicalX, double logicalY)
    {
        if (LogicalBounds.Width <= 0 || LogicalBounds.Height <= 0) return new PointD(logicalX, logicalY);
        var ix = ((logicalX - LogicalBounds.X) / LogicalBounds.Width) * EncodedSize.Width;
        var iy = ((logicalY - LogicalBounds.Y) / LogicalBounds.Height) * EncodedSize.Height;
        return new PointD(ix, iy);
    }
}

public sealed record ToolExecResult(bool Ok, string Output)
{
    /// <summary>No app has that name.</summary>
    public bool IsMissing { get; init; }
    /// <summary>The app was open already and its window only had to come forward.</summary>
    public bool WasOpen { get; init; }
    /// <summary>Its window was in front already, so nothing changes on screen.</summary>
    public bool WasInFront { get; init; }
    /// <summary>The app has menus and tells what is in them only once they are open.</summary>
    public bool MenusUntold { get; init; }
    /// <summary>The command has not ended. The output is what it has written so far.</summary>
    public RunningCommand? StillRunning { get; init; }
    /// <summary>The app that was told to close something. It can ask something first.</summary>
    public int? ClosedIn { get; init; }
    /// <summary>Nothing closed yet: the app asks something first, and nothing more was sent to it.</summary>
    public bool IsAskedFirst { get; init; }

    /// <param name="what">The tab, or the app itself.</param>
    public static ToolExecResult AskedFirst(string what, string app, int pid) => new(false,
        $"{what} is still open: {(what == app ? "it" : app)} is asking something first. {(what == app ? "What was not saved there may get lost" : "Leaving a page loses what was not sent or saved there")}, so ask the user, unless they have already said that it can go.")
    { ClosedIn = pid, IsAskedFirst = true };
}

/// <summary>A command that goes on by itself.</summary>
/// <param name="End">How it ended, whenever that is.</param>
/// <param name="SoFar">What it has written until now.</param>
/// <param name="Stop">Ends it and everything it has started.</param>
public sealed record RunningCommand(Task<ToolExecResult> End, Func<string> SoFar, Action Stop);

public sealed record CdpTabInfo(string Id, string Title, string Url, string Type, string? WebSocketDebuggerUrl);

/// <param name="CostUsd">What OpenRouter says the answer cost; null when the request went straight to TypeSafe.</param>
public sealed record JevVoiceTriage(double AddressedToJarvisProb, double WantsSleepProb, int InputTokens, int LatencyMs, double? CostUsd = null, string Provider = JevAccess.OwnKey)
{
    public bool IsLikelySideChatter => AddressedToJarvisProb < 0.25 && WantsSleepProb < 0.5;
    public bool WantsSleep => WantsSleepProb >= 0.78;
}

public sealed record JevBoxResult(RectD NormalizedRect, double Confidence, int InputTokens, int LatencyMs)
{
    public PointD NormalizedCenter => NormalizedRect.Center;
}

public sealed record JevChoiceResult(string Choice, double Confidence, int InputTokens, int LatencyMs);

public sealed record JevInjectionCheck(double InjectionProb, int InputTokens, int LatencyMs)
{
    public bool IsSuspicious => InjectionProb >= 0.72;
}

public enum ScreenRecordingAction
{
    Start,
    Stop
}

public sealed record ScreenRecordingCommand(ScreenRecordingAction Action, int CountdownSeconds = 0);

public sealed record LiveScrollCommand(ScrollDirection Direction, ScrollMagnitude Magnitude, bool IsPureScroll);

public sealed record LiveDictationCommand(string? TargetBox, string InitialText);

public enum SpeculativeTargetKind
{
    App,
    Url,
    /// <summary>A window that is open, by what its title names.</summary>
    Window
}

/// <summary>Where a command goes, known while the user is still speaking.</summary>
/// <param name="Value">The app's name, the address, or what the window goes by.</param>
public sealed record SpeculativeTarget(SpeculativeTargetKind Kind, string Value)
{
    /// <summary>The window itself, and the app it belongs to.</summary>
    public IntPtr Window { get; init; }
    public string App { get; init; } = string.Empty;
    /// <summary>What a site was called when that is not its address.</summary>
    public string Label { get; init; } = string.Empty;

    public string DisplayLabel => Kind == SpeculativeTargetKind.Window ? $"the window \"{(Value.Length > 60 ? Value[..60] : Value)}\" in {App}" : Value;
}

public enum EffortCommandKind
{
    Absolute,
    Relative
}

public sealed record EffortVoiceCommand(EffortCommandKind Kind, ReasoningEffortLevel? Level = null, int Delta = 0);

public enum MemoryCommandKind
{
    Remember,
    ForgetAll
}

public sealed record MemoryVoiceCommand(MemoryCommandKind Kind, string? Fact = null);

public sealed record VadSnapshot(bool IsReady, bool IsVoiceActive, float Probability, double UpdatedAtSeconds);
