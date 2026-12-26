using System.Globalization;
using System.Text;
using Benson.Core.Accessibility;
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
    bool Persist = false);

/// <param name="IsMessage">A message that is typed and waits to be sent.</param>
/// <param name="Question">What Benson itself asks about the message, in the words of the model.</param>
public sealed record PendingConfirmation(
    string Summary,
    string Reason,
    string CommandPreview,
    RectD? TargetRect = null,
    double? AutoProceedSeconds = null,
    bool IsMessage = false,
    string? Purpose = null,
    string? Question = null);

/// <summary>What is in the text field with the keyboard, and what the field is called.</summary>
public sealed record FocusedField(string Value, string Label = "", bool IsSearchField = false);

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

    public string FormattedCost => TotalEstimatedUsd is > 0 and < 0.001
        ? string.Format(CultureInfo.InvariantCulture, "${0:F4}", TotalEstimatedUsd)
        : string.Format(CultureInfo.InvariantCulture, "${0:F3}", TotalEstimatedUsd);
}

public sealed record DailyUsageBucket(string DayKey, TokenUsageStats Stats);

public static class RollingUsageLedger
{
    public static string DayKey(DateTimeOffset date) =>
        date.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string CutoffDayKey(DateTimeOffset? now = null, int maxDays = 30)
    {
        var clamped = Math.Max(1, maxDays);
        var current = now ?? DateTimeOffset.Now;
        return DayKey(current.AddDays(-(clamped - 1)));
    }

    public static List<DailyUsageBucket> Pruned(IEnumerable<DailyUsageBucket> buckets, DateTimeOffset? now = null, int maxDays = 30)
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
        DateTimeOffset? now = null,
        int maxDays = 30)
    {
        var current = now ?? DateTimeOffset.Now;
        var next = Pruned(buckets, current, maxDays);
        var today = DayKey(current);
        var idx = next.FindIndex(b => b.DayKey == today);
        if (idx >= 0)
        {
            var prev = next[idx].Stats;
            next[idx] = new DailyUsageBucket(today, new TokenUsageStats(
                prev.TotalInputTokens + inputTokens,
                prev.TotalCachedReadTokens + cachedReadTokens,
                prev.TotalOutputTokens + outputTokens,
                prev.TotalEstimatedUsd + estimatedUsd));
        }
        else
        {
            next.Add(new DailyUsageBucket(today, new TokenUsageStats(inputTokens, cachedReadTokens, outputTokens, estimatedUsd)));
        }
        return next;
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
    /// <summary>What a command or script is for, in the model's words. Shown to the user, never used to judge the step.</summary>
    public string? Purpose { get; init; }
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
        var safeTitle = redactSecrets ? PrivacyRedactor.RedactText(Title) : Title;
        if (safeTitle.Length > 60) safeTitle = safeTitle[..60];
        var valPart = string.Empty;
        if (Value is not null)
        {
            var safeV = redactSecrets ? PrivacyRedactor.RedactText(Value) : Value;
            if (safeV.Length > 40) safeV = safeV[..40];
            valPart = $" val=\"{safeV}\"";
        }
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
                return $"[{Number}] {Role} \"{safeTitle}\"{valPart}{statePart} @({px},{py}) {pw}x{ph}";
            }
            return $"[{Number}] {Role} \"{safeTitle}\"{valPart}{statePart} [off-crop - use ax_press]";
        }
        var lcx = X + W / 2;
        var lcy = Y + H / 2;
        return $"[{Number}] {Role} \"{safeTitle}\"{valPart}{statePart} @({lcx},{lcy}) {W}x{H}";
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
    /// <summary>The app was open already and its window only had to come forward.</summary>
    public bool WasOpen { get; init; }
    /// <summary>Its window was in front already, so nothing changes on screen.</summary>
    public bool WasInFront { get; init; }
    /// <summary>The app has menus and tells what is in them only once they are open.</summary>
    public bool MenusUntold { get; init; }
    /// <summary>The command has not ended. The output is what it has written so far.</summary>
    public RunningCommand? StillRunning { get; init; }
}

/// <summary>A command that goes on by itself.</summary>
/// <param name="End">How it ended, whenever that is.</param>
/// <param name="SoFar">What it has written until now.</param>
/// <param name="Stop">Ends it and everything it has started.</param>
public sealed record RunningCommand(Task<ToolExecResult> End, Func<string> SoFar, Action Stop);

public sealed record CdpTabInfo(string Id, string Title, string Url, string Type, string? WebSocketDebuggerUrl);

/// <param name="CostUsd">What OpenRouter says the answer cost; null when the request went straight to TypeSafe.</param>
public sealed record JevVoiceTriage(double AddressedToJarvisProb, double WantsSleepProb, int InputTokens, int LatencyMs, double? CostUsd = null)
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

public enum WatchTriggerKind
{
    VisuallyFinished,
    OcrKeyword
}

public sealed record LocalWatchSpec(string Label, WatchTriggerKind Trigger, string? Keyword = null, string? FollowUpCommand = null, bool FromUntrustedPlan = false);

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
    Url
}

public sealed record SpeculativeTarget(SpeculativeTargetKind Kind, string Value);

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
