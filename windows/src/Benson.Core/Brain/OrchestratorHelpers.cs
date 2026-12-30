using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

public static class OrchestratorHelpers
{
    public static readonly HashSet<string> CompactUtilityApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "calculator", "calc", "calculatorapp", "clock", "time", "stickynotes", "stickies", "microsoft.notes",
        "settings", "systemsettings", "system settings", "system preferences",
        "snippingtool", "snipping tool", "screenclippinghost", "screenshot",
        "soundrecorder", "voice recorder", "voice memos", "reminders",
        "taskmgr", "task manager", "activity monitor", "charmap", "notepad"
    };

    public static readonly HashSet<string> InfoGatheringOps = new(StringComparer.Ordinal)
    {
        "web_search", "fetch_url", "read_text", "find_files", "read_file", "clipboard_get", "list_windows",
        "screen_history", "cdp_eval", "shell", "applescript", "mcp_call"
    };

    public static readonly HashSet<string> ObserveRequiredOps = new(StringComparer.Ordinal)
    {
        "web_search", "fetch_url", "cdp_eval", "shell", "applescript", "zoom",
        "screen_history", "read_text", "find_files", "read_file", "clipboard_get", "copy_text", "list_windows"
    };

    public static readonly HashSet<string> UntrustedContentApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "brave browser", "chrome", "google chrome", "safari", "arc", "firefox",
        "msedge", "edge", "microsoft edge", "orion", "vivaldi", "opera",
        "mail", "outlook", "olk", "thunderbird", "slack", "discord", "whatsapp", "telegram",
        "messages", "ms-teams", "teams", "preview", "notion"
    };

    public static readonly HashSet<string> BrowserAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "brave browser", "chrome", "google chrome", "safari", "arc", "firefox", "mozilla firefox",
        "msedge", "edge", "microsoft edge", "orion", "vivaldi", "opera", "opera gx"
    };

    public static readonly HashSet<string> ExplicitOnlySingleWordTier0 = new(StringComparer.OrdinalIgnoreCase)
    {
        "copy", "paste", "undo", "redo", "save", "enter", "return", "escape",
        "refresh", "reload", "mute", "unmute", "louder", "quieter",
        "pause", "play", "resume", "unpause", "rewind", "captions",
        "minimize", "brighter", "dimmer"
    };

    public static bool ShouldSkipSpeculativeDraft(bool hasPendingPreOpen, bool fromOpenSession, bool hasGeminiDecisionKey) =>
        hasPendingPreOpen || (fromOpenSession && hasGeminiDecisionKey);

    public static bool ShouldReadSelectionContext(string command)
    {
        var low = " " + (command ?? string.Empty).ToLowerInvariant() + " ";
        var words = SplitAlphaWords(command ?? string.Empty);
        string[] cues =
        [
            "this", "selected", "selection", "highlight", "highlighted",
            "rewrite", "translate", "summarize", "shorten", "fix",
            "proofread", "rephrase", "rename", "file", "files", "folder"
        ];
        if (cues.Any(words.Contains)) return true;
        return low.Contains("what i selected", StringComparison.Ordinal) || low.Contains("selected text", StringComparison.Ordinal);
    }

    public static bool ShouldReadClipboardContext(string command)
    {
        var low = (command ?? string.Empty).ToLowerInvariant();
        string[] cues = ["clipboard", "what i copied", "i copied", "copied text", "copied link", "copied url", "my copy", "paste buffer"];
        return cues.Any(c => low.Contains(c, StringComparison.Ordinal));
    }

    public static bool LooksLikeAnnotateCommand(string command)
    {
        var low = (command ?? string.Empty).ToLowerInvariant();
        string[] cues =
        [
            "annotate", "draw", "circle", "highlight", "box", "arrow",
            "underline", "point to", "point out", "mark ", "label "
        ];
        return cues.Any(c => low.Contains(c, StringComparison.Ordinal));
    }

    private static readonly string[] TrivialActionAckPrefixes =
    [
        "done", "ok", "okay", "sure", "got it", "here you go",
        "opening ", "opened ", "clicking ", "clicked ", "scrolling ", "scrolled ",
        "typing ", "typed ", "closing ", "closed ", "switching ", "switched ",
        "navigating ", "navigated ", "searching ", "i've ", "i have ", "i just ",
        "i'll ", "i will ", "let me ", "you're on ", "you are on ", "you're now ",
        "you are now ", "now on ", "it's open", "that's open", "that is open"
    ];

    public static bool IsTrivialActionAcknowledgement(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return true;
        var low = trimmed.ToLowerInvariant();
        if (!TrivialActionAckPrefixes.Any(p => low.StartsWith(p, StringComparison.Ordinal))) return false;
        if (trimmed.Length < 60) return true;
        // A longer one still says no more than that while it is one sentence that opens with "done".
        return trimmed.Length < 120 && trimmed.AsSpan(0, trimmed.Length - 1).IndexOfAny(".!?\n") < 0 && (low.StartsWith("done", StringComparison.Ordinal) || low.StartsWith("got it", StringComparison.Ordinal));
    }

    /// <summary>
    /// Strict anti-flicker gate for live streamed <c>say</c> deltas: waits for &gt;= 28 chars
    /// (or &gt;= 12 chars containing <c>?</c>) and suppresses short action acknowledgement prefixes.
    /// </summary>
    public static bool ShouldPublishStreamingSay(string accumulated)
    {
        var trimmed = (accumulated ?? string.Empty).Trim();
        if (trimmed.Length < 28)
            return trimmed.Length >= 12 && trimmed.Contains('?');
        if (trimmed.Length >= 60 || trimmed.Contains('?'))
            return true;
        return !IsTrivialActionAcknowledgement(trimmed);
    }

    private sealed class OcrColumnCluster
    {
        public double MinX;
        public double MaxX;
        public readonly List<RectD> Rects = [];
        public double OverlapArea;
    }

    /// <summary>
    /// Geometry-first OCR box snapper for <see cref="HUDDrawingKind.Box"/> and <see cref="HUDDrawingKind.Highlight"/>:
    /// splits columns across gutters &gt; 90, requires &gt;= 22% line-area coverage, and applies strict resize/shift guards.
    /// </summary>
    /// <param name="namesTarget">It says what it marks, so there may be less text in it than it takes otherwise.</param>
    public static RectD SnapAnnotationRect(RectD proposed, IReadOnlyList<OcrHit> ocrLines, HUDDrawingKind kind, bool namesTarget = false)
    {
        if (kind is not (HUDDrawingKind.Box or HUDDrawingKind.Highlight))
            return proposed;
        if (proposed.Width < 20 || proposed.Height < 12 || ocrLines is null || ocrLines.Count == 0)
            return proposed;

        double yMin = proposed.Top - 12;
        double yMax = proposed.Bottom + 12;
        var candidates = new List<OcrHit>();
        foreach (var hit in ocrLines)
        {
            var r = hit.Frame;
            if (r.Width < 6 || r.Height < 6) continue;
            if (r.MidY < yMin || r.MidY > yMax) continue;
            double overlapX = Math.Min(r.Right, proposed.Right) - Math.Max(r.Left, proposed.Left);
            if (overlapX <= 0) continue;
            if (overlapX >= r.Width * 0.35 || overlapX >= proposed.Width * 0.35)
                candidates.Add(hit);
        }
        if (candidates.Count == 0)
            return proposed;

        candidates.Sort(static (a, b) => a.Frame.Left.CompareTo(b.Frame.Left));
        var clusters = new List<OcrColumnCluster>();
        foreach (var hit in candidates)
        {
            var r = hit.Frame;
            var inter = r.Intersect(proposed);
            double area = inter.IsEmpty ? 0 : inter.Area;
            if (clusters.Count > 0 && r.Left <= clusters[^1].MaxX + 90.0)
            {
                var last = clusters[^1];
                last.MaxX = Math.Max(last.MaxX, r.Right);
                last.Rects.Add(r);
                last.OverlapArea += area;
            }
            else
            {
                var c = new OcrColumnCluster { MinX = r.Left, MaxX = r.Right, OverlapArea = area };
                c.Rects.Add(r);
                clusters.Add(c);
            }
        }

        OcrColumnCluster? best = null;
        foreach (var c in clusters)
        {
            if (best is null || c.OverlapArea > best.OverlapArea)
                best = c;
        }
        if (best is null || best.Rects.Count == 0)
            return proposed;

        double uMinX = best.Rects[0].Left;
        double uMinY = best.Rects[0].Top;
        double uMaxX = best.Rects[0].Right;
        double uMaxY = best.Rects[0].Bottom;
        double lineAreaSum = 0;
        foreach (var r in best.Rects)
        {
            uMinX = Math.Min(uMinX, r.Left);
            uMinY = Math.Min(uMinY, r.Top);
            uMaxX = Math.Max(uMaxX, r.Right);
            uMaxY = Math.Max(uMaxY, r.Bottom);
            lineAreaSum += r.Area;
        }
        var union = new RectD(uMinX, uMinY, uMaxX - uMinX, uMaxY - uMinY);

        double proposedArea = proposed.Area;
        if (proposedArea <= 0 || (!namesTarget && (lineAreaSum / proposedArea) < 0.22))
            return proposed;
        if (!namesTarget && kind == HUDDrawingKind.Box && (union.Height / proposed.Height) < 0.35)
            return proposed;

        double padX = kind == HUDDrawingKind.Box ? -10 : -5;
        double padY = kind == HUDDrawingKind.Box ? -6 : -3;
        var snapped = union.InsetBy(padX, padY);
        if (snapped.Width < 16 || snapped.Height < 12)
            return proposed;

        double wRatio = snapped.Width / proposed.Width;
        double hRatio = snapped.Height / proposed.Height;
        double areaRatio = snapped.Area / proposedArea;
        if (wRatio is < 0.50 or > 1.40 || hRatio is < 0.45 or > 1.45 || areaRatio is < 0.38 or > 1.60)
            return proposed;

        double maxShiftX = Math.Max(80.0, proposed.Width * 0.22);
        double maxShiftY = Math.Max(40.0, proposed.Height * 0.25);
        if (Math.Abs(snapped.MidX - proposed.MidX) > maxShiftX || Math.Abs(snapped.MidY - proposed.MidY) > maxShiftY)
            return proposed;

        return snapped;
    }

    public static List<HUDDrawing> SnapDrawingsToOcr(
        IReadOnlyList<HUDDrawing> drawings,
        CapturedFrame? frame,
        IReadOnlyList<OcrLine>? ocrLines,
        bool privacyEnabled,
        bool namesTarget = false)
    {
        if (drawings.Count == 0 || frame is null || frame.LogicalBounds.IsEmpty || ocrLines is null || ocrLines.Count == 0)
            return [.. drawings];
        if (!drawings.Any(d => d.Kind is HUDDrawingKind.Box or HUDDrawingKind.Highlight))
            return [.. drawings];

        var bounds = frame.LogicalBounds;
        var hits = new List<OcrHit>(ocrLines.Count);
        foreach (var line in ocrLines)
        {
            var text = (line.Text ?? string.Empty).Trim();
            if (text.Length == 0) continue;
            if (privacyEnabled && PrivacyRedactor.ContainsSecret(text)) continue;
            var bb = line.NormalizedBounds;
            var rect = new RectD(
                bounds.X + bb.X * bounds.Width,
                bounds.Y + bb.Y * bounds.Height,
                bb.Width * bounds.Width,
                bb.Height * bounds.Height);
            if (rect.Width < 6 || rect.Height < 6) continue;
            hits.Add(new OcrHit(text, rect.Center, rect, line.Confidence));
        }
        if (hits.Count == 0)
            return [.. drawings];

        var clipBounds = bounds.Width > 24 && bounds.Height > 24 ? bounds.InsetBy(8, 8) : bounds;
        var result = new List<HUDDrawing>(drawings.Count);
        foreach (var item in drawings)
        {
            if (item.Kind is not (HUDDrawingKind.Box or HUDDrawingKind.Highlight))
            {
                result.Add(item);
                continue;
            }
            var proposed = new RectD(item.X, item.Y, item.Width, item.Height);
            var snappedRaw = SnapAnnotationRect(proposed, hits, item.Kind, namesTarget);
            if (snappedRaw == proposed)
            {
                result.Add(item);
                continue;
            }
            var snapped = clipBounds.IsEmpty ? snappedRaw : snappedRaw.Intersect(clipBounds);
            if (snapped.IsEmpty || snapped.Width < 16 || snapped.Height < 12)
            {
                result.Add(item);
                continue;
            }
            result.Add(item with
            {
                X = snapped.X,
                Y = snapped.Y,
                EndX = item.EndX.HasValue ? snapped.Right : null,
                EndY = item.EndY.HasValue ? snapped.Bottom : null,
                Width = snapped.Width,
                Height = snapped.Height
            });
        }
        return result;
    }

    public static bool CommandExplicitlyRequestedGuide(string command)
    {
        var low = (command ?? string.Empty).ToLowerInvariant();
        return low.Contains("guide me", StringComparison.Ordinal) ||
               low.Contains("walk me through", StringComparison.Ordinal) ||
               low.Contains("step by step", StringComparison.Ordinal) ||
               low.Contains("step-by-step", StringComparison.Ordinal) ||
               low.Contains("show me how", StringComparison.Ordinal) ||
               low.Contains("teach me how", StringComparison.Ordinal);
    }

    public static bool LooksLikeClarificationOrWait(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains('?')) return true;
        var low = text.ToLowerInvariant();
        string[] cues = ["waiting", "let me know", "tell me", "what date", "missing", "invalid", "step limit"];
        return cues.Any(c => low.Contains(c, StringComparison.Ordinal));
    }

    /// <summary>
    /// How long a reply stays at least. A question at its end waits for the answer. One in the middle of an answer
    /// ("Is it safe? Yes, ...") is mostly none, and gets half the time.
    /// </summary>
    public static double SecondsForAnAnswer(string say)
    {
        if (!LooksLikeClarificationOrWait(say)) return ReadingTime.Shortest;
        string end = say.TrimEnd().TrimEnd('*', '_', '`', '"', '\'', '”', '’', ')', ']');
        return say.Contains('?') && !end.EndsWith('?') ? 10 : 20;
    }

    public static RectD? ResolveReplyAvoidRect(RectD? focusedLive, PointD? lastPoint, double screenW, double screenH)
    {
        double sw = Math.Max(1.0, screenW);
        double sh = Math.Max(1.0, screenH);
        if (focusedLive is { } f && !f.IsEmpty && f.Width >= 16.0 && f.Height >= 12.0 &&
            !(f.Width > sw * 0.72 && f.Height > sh * 0.72))
        {
            return f;
        }
        if (lastPoint is { } pt && double.IsFinite(pt.X) && double.IsFinite(pt.Y))
        {
            return new RectD(pt.X - 100.0, pt.Y - 60.0, 200.0, 120.0);
        }
        return null;
    }

    /// <summary>
    /// Picks a work-area-local top-left position for an unanchored reply card: keeps top-center when clear,
    /// otherwise shifts beside or away from <paramref name="avoidRectLocal"/> (focused input, modal, or last target).
    /// </summary>
    public static (double Left, double Top) UnanchoredReplyTopLeft(
        RectD? avoidRectLocal,
        double cardW,
        double cardH,
        double waLeft,
        double waTop,
        double waWidth,
        double waHeight,
        double pillSafeTop)
    {
        const double sidePad = 16.0;
        double minX = waLeft + sidePad;
        double maxX = Math.Max(minX, waLeft + waWidth - sidePad - cardW);
        double maxY = Math.Max(waTop + 16.0, waTop + waHeight - 16.0 - cardH);
        double topCenterLeft = Math.Clamp(waLeft + (waWidth - cardW) * 0.5, minX, maxX);
        double topCenterTop = Math.Clamp(pillSafeTop, waTop + 16.0, maxY);

        if (avoidRectLocal is not { } raw || raw.IsEmpty || raw.Width <= 0 || raw.Height <= 0)
            return (topCenterLeft, topCenterTop);

        if (raw.Width > waWidth * 0.72 && raw.Height > waHeight * 0.72)
            return (topCenterLeft, topCenterTop);

        var avoid = new RectD(raw.X - 48.0, raw.Y - 96.0, raw.Width + 96.0, raw.Height + 144.0);

        double OverlapArea(double left, double top)
        {
            var inter = new RectD(left, top, cardW, cardH).Intersect(avoid);
            return inter.IsEmpty ? 0.0 : inter.Width * inter.Height;
        }

        if (OverlapArea(topCenterLeft, topCenterTop) <= 0.5)
            return (topCenterLeft, topCenterTop);

        double cornerMinY = Math.Min(Math.Max(waTop + 72.0, pillSafeTop), maxY);
        double midTop = Math.Clamp(raw.MidY - cardH * 0.5, cornerMinY, maxY);
        (double Left, double Top)[] candidates =
        [
            (maxX, midTop),
            (minX, midTop),
            (maxX, cornerMinY),
            (minX, cornerMinY),
            (maxX, maxY),
            (minX, maxY),
            (topCenterLeft, maxY),
            (topCenterLeft, topCenterTop)
        ];

        var best = (topCenterLeft, topCenterTop);
        double bestArea = double.PositiveInfinity;
        foreach (var cand in candidates)
        {
            double area = OverlapArea(cand.Left, cand.Top);
            if (area <= 0.5) return cand;
            if (area < bestArea)
            {
                bestArea = area;
                best = cand;
            }
        }
        return best;
    }

    /// <summary>A question, and one that wants words: "can you open Safari?" does not. "Read both offers" is an order and may end in silence.</summary>
    public static bool AsksForWords(string? command) => command?.Contains('?') == true && CommandAsksForAnswer(command);

    public static bool CommandAsksForAnswer(string? command)
    {
        var low = (command ?? string.Empty).Replace('\u2019', '\'').Trim().ToLowerInvariant();
        if (low.Length == 0) return false;
        var padded = " " + low + " ";
        string[] infoPhrases =
        [
            " what ", " what's ", " whats ", " who ", " who's ", " whos ",
            " when ", " when's ", " where ", " where's ", " why ", " how ",
            " which ", " tell me", " explain", " summarize", " summarise",
            " read ", " check if", " check whether", " check my", " check the",
            " is there", " are there", " do you know", " do you see",
            " can you see", " can you tell", " can you read", " can you hear",
            " find out", " list ", " count ", " translate", " define ", " compare ",
            " recommend"
        ];
        return infoPhrases.Any(p => padded.Contains(p, StringComparison.Ordinal));
    }

    public static bool ShouldDisplayReply(
        string text,
        bool actionsRan,
        bool hasDrawings,
        bool taskChangedSomething = false,
        bool taskRanInfoTool = false,
        string? userCommand = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (hasDrawings) return true;
        if (LooksLikeClarificationOrWait(text)) return true;
        var low = text.ToLowerInvariant();
        string[] errorCues = ["couldn't", "could not", "unable", "failed", "error", "need ", "please ", "which ", "sorry", "not found", "password", "blocked"];
        if (errorCues.Any(c => low.Contains(c, StringComparison.Ordinal))) return true;
        // Written together with the steps, before their result: only an answer that was asked for.
        if (actionsRan)
            return CommandAsksForAnswer(userCommand) && !IsTrivialActionAcknowledgement(text);
        // After the work the model leaves `say` empty unless it has something to say, so only "I did it" is left out.
        if (taskChangedSomething && !taskRanInfoTool && !CommandAsksForAnswer(userCommand)) return !IsTrivialActionAcknowledgement(text);
        return true;
    }

    /// <summary>What was done out of sight, and of the model's words only what goes beyond "I did it".</summary>
    internal static string ReplyWith(string ownWords, string say, string? userCommand) =>
        ShouldDisplayReply(say, actionsRan: true, hasDrawings: false, userCommand: userCommand) ? $"{ownWords}\n{say}" : ownWords;

    public static (int Streak, bool ClearLastClick) NextUnchangedScreenStreak(
        int currentStreak,
        ulong previousHash,
        RectD previousBounds,
        ulong previousFullHash,
        ulong frameHash,
        RectD frameBounds,
        ulong currentRingHash)
    {
        bool sameBounds = previousBounds.Width > 0
                          && Math.Abs(previousBounds.X - frameBounds.X) <= 2
                          && Math.Abs(previousBounds.Y - frameBounds.Y) <= 2
                          && Math.Abs(previousBounds.Width - frameBounds.Width) <= 2
                          && Math.Abs(previousBounds.Height - frameBounds.Height) <= 2;
        if (sameBounds && previousHash != 0)
        {
            if (VisionMath.HammingDistance(previousHash, frameHash) <= 2)
                return (currentStreak + 1, false);
            return (0, true);
        }
        if (previousFullHash != 0 && currentRingHash != 0)
        {
            if (VisionMath.HammingDistance(previousFullHash, currentRingHash) <= 2)
                return (currentStreak + 1, false);
            return (0, true);
        }
        return (currentStreak, false);
    }

    public static string ActionSignature(IReadOnlyList<ActionStep> actions)
    {
        if (actions.Count == 0) return string.Empty;
        return string.Join("|", actions.Select(a => a.Op switch
        {
            "click" or "double_click" or "right_click" or "hover" when a.Id is { } aid && !(a.X.HasValue && a.Y.HasValue) =>
                $"{a.Op}:id={aid}",
            "click" or "double_click" or "right_click" or "hover" =>
                $"{a.Op}:{(int)Math.Round((a.X ?? 0) / 16.0)},{(int)Math.Round((a.Y ?? 0) / 16.0)}",
            "press" => $"press:{(a.Target ?? a.Label ?? string.Empty).ToLowerInvariant()}|{(a.Role ?? string.Empty).ToLowerInvariant()}|{(a.Near ?? string.Empty).ToLowerInvariant()}",
            "key" => $"key:{(a.Key ?? string.Empty).ToLowerInvariant()}",
            "hotkey" => $"hotkey:{string.Join("+", (a.Keys ?? []).Select(k => k.ToLowerInvariant()))}",
            "scroll" => $"scroll:{((a.Dy ?? -1) < 0 ? "down" : "up")}",
            "ax_press" => $"ax_press:{a.Id ?? -1}",
            "ocr_click" => $"ocr_click:{(a.Target ?? string.Empty).ToLowerInvariant()}",
            "wait_for" => $"wait_for:{Truncate((a.Target ?? a.Condition ?? a.Expect ?? string.Empty).ToLowerInvariant(), 24)}",
            "read_text" => $"read_text:{(a.Target ?? a.Kind ?? "window").ToLowerInvariant()}",
            "schedule" => $"schedule:{a.DelaySeconds?.ToString(CultureInfo.InvariantCulture) ?? a.At ?? ""}{(a.Repeats is { Length: > 0 } often ? $":{often}" : string.Empty)}",
            "cancel_scheduled" => $"cancel_scheduled:{Truncate((a.Target ?? a.Label ?? string.Empty).ToLowerInvariant(), 24)}",
            _ => $"{a.Op}:{string.Join(' ', Does(a))}"
        }));

        // All that a step says it does, but not what it is called: a command that was put right has the label of the first one.
        // Without its command, its text or its place, any three commands and any three values would be the same step.
        static IEnumerable<string> Does(ActionStep a) =>
            new[] { a.Id?.ToString(CultureInfo.InvariantCulture), a.Target, a.Near, a.Path, a.Url, a.Query, a.Text, a.Script, a.Command, a.Condition, Spot(a.X, a.Y), Spot(a.EndX, a.EndY) }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim().ToLowerInvariant());

        static string? Spot(double? x, double? y) => x is null && y is null ? null : $"{(int)Math.Round((x ?? 0) / 16.0)},{(int)Math.Round((y ?? 0) / 16.0)}";
    }

    /// <summary>Reads, asks, looks closer or runs a command. That nothing on screen changed after it says nothing about it.</summary>
    public static bool LeavesScreenAlone(string op) => InfoGatheringOps.Contains(op) || op is "zoom" or "say" or "pause" or "clipboard_set" or "copy_text" or "schedule" or "cancel_scheduled" or "remember" or "forget" or "new_session" or "reply_voice" or "mute_self" or "mini_app" or "background" or
        "annotate" or "draw" or "animate" or "image" or "clear_drawings" or "move_drawings";

    /// <param name="most">How many times in a row the same thing may be done. More for scrolling on, see <see cref="ScrollAim.IsScrollingOn"/>.</param>
    public static string? DetectRepetition(IReadOnlyList<string> recentSignatures, int most = 3)
    {
        int n = recentSignatures.Count;
        if (n >= most && !string.IsNullOrEmpty(recentSignatures[n - 1]) && recentSignatures.Skip(n - most).Distinct().Count() == 1)
        {
            return $"You did the same thing {most} times in a row ({Truncate(recentSignatures[n - 1], 120)}). If it brought nothing new, do not do it again: take another way (menu, keyboard, another app, `shell`).";
        }
        if (n >= 4 && !string.IsNullOrEmpty(recentSignatures[n - 1]) &&
            recentSignatures[n - 1] == recentSignatures[n - 3] &&
            recentSignatures[n - 2] == recentSignatures[n - 4] &&
            recentSignatures[n - 1] != recentSignatures[n - 2])
        {
            return $"You went back and forth between ({Truncate(recentSignatures[n - 2], 80)}) and ({Truncate(recentSignatures[n - 1], 80)}). If that brought nothing new, take another way.";
        }
        return null;
    }

    private static readonly TimeSpan SanitizeRegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly (Regex Pattern, string Replacement)[] UntrustedHeaderReplacements =
    [
        (new(@"<\s*/\s*untrusted_", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[/untrusted_"),
        (new(@"<\s*untrusted_", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[untrusted_"),
        (new(@"<\s*/\s*personal_memory", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[/personal_memory"),
        (new(@"<\s*personal_memory", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[personal_memory"),
        (new(@"USER\s+COMMAND\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_user_command]:"),
        (new(@"USER\s+GOAL\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_user_goal]:"),
        (new(@"COMPLETION\s+CHECK", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_completion_check]"),
        (new(@"LIVE\s+USER\s+STEERING", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_steering]"),
        (new(@"PERSONAL\s+MEMORY", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_personal_memory]"),
        (new(@"OBSERVATION\s+AFTER\s+TURN", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_observation]"),
        (new(@"ALREADY\s+PRE\s*-\s*OPENED", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_pre_opened]"),
        (new(@"STRATEGY\s+RECOVERY\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_strategy_recovery]:"),
        (new(@"HINT\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_hint]:"),
        (new(@"COMPACTED\s+EARLIER\s+SESSION\s+MEMORY", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_compacted_memory]"),
        (new(@"SCREENSHOT\s+ATTACHED", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_screenshot_attached]"),
        (new(@"LAST\s+ACTION\s+RESULTS\s*:", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, SanitizeRegexTimeout), "[quoted_action_results]:")
    ];

    public static string SanitizeUntrustedPayload(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                sb.Append('\n');
                continue;
            }
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(text, i) != UnicodeCategory.Format)
                {
                    sb.Append(c);
                    sb.Append(text[i + 1]);
                }
                i++;
                continue;
            }
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
                continue;
            sb.Append(c);
        }

        var normalized = sb.ToString();
        try
        {
            foreach (var (pattern, replacement) in UntrustedHeaderReplacements)
                normalized = pattern.Replace(normalized, replacement);
            return normalized;
        }
        catch (RegexMatchTimeoutException)
        {
            return normalized.Replace('<', '[').Replace('>', ']').Replace(':', ';');
        }
    }

    public static List<ConversationMessage> PruneAndCompact(
        IReadOnlyList<ConversationMessage> messages,
        int maxScreenshots,
        int maxMessagesBeforeCompact = 24) =>
        ActionJournal.PruneAndCompact(messages, maxScreenshots, maxMessagesBeforeCompact);

    public static (double X, double Y) ScaleModelToImage(double x, double y, double imageWidth, double imageHeight, ModelCoordinateSpace space) => space switch
    {
        ModelCoordinateSpace.Normalized1000 => ((x / 1000.0) * imageWidth, (y / 1000.0) * imageHeight),
        ModelCoordinateSpace.Normalized1 => (x * imageWidth, y * imageHeight),
        _ => (x, y)
    };

    public static (double X, double Y) ScaleImageToModel(double x, double y, double imageWidth, double imageHeight, ModelCoordinateSpace space)
    {
        if (imageWidth <= 0 || imageHeight <= 0) return (x, y);
        return space switch
        {
            ModelCoordinateSpace.Normalized1000 => ((x / imageWidth) * 1000.0, (y / imageHeight) * 1000.0),
            ModelCoordinateSpace.Normalized1 => (x / imageWidth, y / imageHeight),
            _ => (x, y)
        };
    }

    public static PointD ToLogicalPoint(CapturedFrame? frame, double x, double y, ModelCoordinateSpace space)
    {
        if (frame is null) return new PointD(x, y);
        if (frame.EncodedSize.Width <= 0 || frame.EncodedSize.Height <= 0) return frame.ToLogicalPoint(x, y);
        var (ix, iy) = ScaleModelToImage(x, y, frame.EncodedSize.Width, frame.EncodedSize.Height, space);
        return frame.ToLogicalPoint(ix, iy);
    }

    public static (double Sx, double Sy) ModelScaleFactors(CapturedFrame? frame, ModelCoordinateSpace space)
    {
        if (frame is null) return (1.0, 1.0);
        return space switch
        {
            ModelCoordinateSpace.Normalized1000 => (frame.LogicalBounds.Width / 1000.0, frame.LogicalBounds.Height / 1000.0),
            ModelCoordinateSpace.Normalized1 => (frame.LogicalBounds.Width, frame.LogicalBounds.Height),
            _ => frame.EncodedSize is { Width: > 0, Height: > 0 }
                ? (frame.LogicalBounds.Width / frame.EncodedSize.Width, frame.LogicalBounds.Height / frame.EncodedSize.Height)
                : (1.0, 1.0)
        };
    }

    public static SizeD? PromptCoordinateSize(CapturedFrame? frame, ModelCoordinateSpace space)
    {
        if (frame is null) return null;
        return space == ModelCoordinateSpace.Normalized1000 ? new SizeD(1000, 1000) : frame.EncodedSize;
    }

    public static string FormatModelPoint(PointD pt, ModelCoordinateSpace space) =>
        space == ModelCoordinateSpace.Normalized1
            ? string.Create(CultureInfo.InvariantCulture, $"({pt.X:F3},{pt.Y:F3})")
            : $"({(int)Math.Round(pt.X)},{(int)Math.Round(pt.Y)})";

    /// <summary>A place on screen in the numbers of the picture that the model has. It takes up points from everything it is told.</summary>
    public static string TellPoint(CapturedFrame? frame, PointD at, ModelCoordinateSpace space)
    {
        if (frame is not { EncodedSize: { Width: > 0, Height: > 0 } size }) return FormatModelPoint(at, ModelCoordinateSpace.Pixels);
        var there = frame.ToImagePoint(at.X, at.Y);
        var (x, y) = ScaleImageToModel(there.X, there.Y, size.Width, size.Height, space);
        return FormatModelPoint(new PointD(x, y), space);
    }

    /// <summary>
    /// What the user just said while the task was running, next to the job it is about. The model decides whether it adds
    /// to the job, changes it or replaces it: only it knows what the words mean for this screen.
    /// </summary>
    internal static string SteeringNote(string said, string? job) =>
        $"""
        LIVE USER STEERING (HIGHEST PRIORITY), said while you work:
        user_said: {said}
        current_job: {(string.IsNullOrWhiteSpace(job) ? "the USER COMMAND above" : job)}
        If `user_said` adds something, keep going with `current_job` and do this too, in whichever order is quickest. If it corrects or replaces part of the job, change that part at once. If it asks something, answer in `say` now and keep going. If it only thanks or praises, just keep going. Do not repeat completed steps. `more_steps: false` only when everything the user still wants is done or in this reply.
        """;

    /// <summary>Local clock time and UTC offset ("17:42 UTC+02:00"), so "what time is it in Tokyo" needs no search.</summary>
    internal static string LocalTimeString(DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.Now;
        return string.Create(CultureInfo.InvariantCulture, $"{now:HH:mm} UTC{(now.Offset < TimeSpan.Zero ? '-' : '+')}{now.Offset:hh\\:mm}");
    }

    internal const string NoPictureNote = "NO SCREENSHOT: an app that the user hides from you has a window open, and this desktop does not say where it is, so there are no pictures of the screen. Go by the controls. If they are not enough, stop and say that the user has to close the hidden app first.";

    internal const string NewSessionFact = "NEW SESSION: the user just cleared the conversation. Asked about anything before this, say you started fresh and don't have it.";

    public static string ComposeTurnText(
        string? command,
        string? preOpenedNote,
        int turn,
        string defaultBrowser,
        AccessibilitySnapshot desktop,
        SizeD screenSize,
        string? cdpSummary,
        CapturedFrame? frame,
        PointD cursorGlobal,
        IReadOnlyList<string> previousResults,
        IReadOnlyList<string> liveSteering,
        int unchangedStreak,
        string? repetitionHint,
        bool shellAllowed,
        bool backgroundMode,
        bool privacyEnabled,
        IReadOnlyList<string?>? extraUntrustedContext = null,
        string? memorySnippet = null,
        string? nonceOverride = null,
        ModelCoordinateSpace coordinateSpace = ModelCoordinateSpace.Pixels,
        string? pinnedGoal = null,
        string? extraTrustedNote = null,
        string? ocrTargetsBlock = null,
        ScreenFilmstrip? filmstrip = null,
        string? completedSteps = null,
        string? personaPrompt = null,
        bool openMic = false,
        IReadOnlyList<string>? heardAside = null,
        CapturedFrame? closeUp = null,
        string? modelId = null,
        bool isNewSession = false,
        string? previousApp = null,
        DrawingsNote? drawings = null,
        string? scheduledNote = null,
        string? openingNote = null,
        string? pauseNote = null,
        string? skillNote = null)
    {
        var parts = new List<string>();
        if (command is not null)
        {
            parts.Add($"USER COMMAND: {command}");
            if (isNewSession) parts.Add(NewSessionFact);
            if (openMic) parts.Add(IgnorePolicy.OpenMicNote);
            if (pauseNote is not null) parts.Add(pauseNote);
        }
        else
        {
            var obsHeader = $"OBSERVATION AFTER TURN {turn - 1}:";
            if (ActionJournal.PinnedGoalLine(pinnedGoal) is { } goalLine)
                obsHeader = $"{obsHeader}\n{goalLine}";
            parts.Add(obsHeader);
        }
        if (skillNote is not null) parts.Add(skillNote);
        if (!string.IsNullOrEmpty(preOpenedNote))
            parts.Add($"ALREADY PRE-OPENED WHILE USER WAS SPEAKING: {preOpenedNote}. IT IS ALREADY OPEN & FOCUSED ON SCREEN. DO NOT call open_url or open_app for it again; act directly on the visible page/app!");
        if (!string.IsNullOrEmpty(openingNote))
            parts.Add(openingNote);

        var nonce = nonceOverride ?? Guid.NewGuid().ToString("N")[..8];
        var tag = $"untrusted_screen_data_{nonce}";

        string cursorPart;
        if (frame?.CursorInImage is { } cImg)
        {
            var (mx, my) = ScaleImageToModel(cImg.X, cImg.Y, frame.EncodedSize.Width, frame.EncodedSize.Height, coordinateSpace);
            cursorPart = $"CURSOR IN IMAGE: {FormatModelPoint(new PointD(mx, my), coordinateSpace)}";
        }
        else
        {
            cursorPart = frame is null ? $"CURSOR GLOBAL: ({(int)cursorGlobal.X},{(int)cursorGlobal.Y})" : string.Empty;
        }

        if (turn == 1)
        {
            var meta = $"OS: {HostPlatform.OsName} | DATE: {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} | TIME: {LocalTimeString()} | SCREEN: {(int)screenSize.Width}x{(int)screenSize.Height} | DEFAULT BROWSER: {defaultBrowser} | SHELL/SCRIPTS: {shellAllowed.ToString().ToLowerInvariant()} | BACKGROUND MODE: {(backgroundMode ? "ON" : "OFF")} | PRIVACY SHIELD: {(privacyEnabled ? "ON" : "OFF")}";
            // Models guess wrong about themselves: DeepSeek once said that it was Claude.
            if (!string.IsNullOrEmpty(modelId)) meta += $" | AI MODEL YOU RUN ON: {modelId}";
            if (!string.IsNullOrEmpty(previousApp)) meta += $" | APP IN FRONT BEFORE THIS ONE: {previousApp}";
            if (!string.IsNullOrEmpty(cursorPart)) meta += $" | {cursorPart}";
            parts.Add(meta);
            if (!string.IsNullOrWhiteSpace(memorySnippet))
            {
                var memRaw = privacyEnabled ? PrivacyRedactor.RedactText(memorySnippet) : memorySnippet;
                var safeMem = SanitizeUntrustedPayload(memRaw);
                parts.Add($"PERSONAL MEMORY (user preferences):\n<personal_memory>\n{safeMem}\n</personal_memory>");
            }
            if (personaPrompt is not null) parts.Add(personaPrompt);
        }
        else if (!string.IsNullOrEmpty(cursorPart))
        {
            parts.Add(cursorPart);
        }

        if (drawings is not null) parts.Add(drawings.Status);
        if (!string.IsNullOrEmpty(completedSteps))
            parts.Add(completedSteps);

        if (liveSteering.Count > 0)
            parts.Add(SteeringNote(string.Join("; ", liveSteering), pinnedGoal));

        if (heardAside is { Count: > 0 }) parts.Add(HeardAside.Note);
        if (scheduledNote is not null) parts.Add(scheduledNote);
        if (!string.IsNullOrWhiteSpace(extraTrustedNote))
            parts.Add(extraTrustedNote.Trim());

        if (!string.IsNullOrEmpty(repetitionHint))
            parts.Add($"STRATEGY RECOVERY: {repetitionHint}");
        else if (unchangedStreak >= 2)
            parts.Add("HINT: Nothing on screen changed in the last 2 turns. Try clicking exact visual coordinates, press(target), zoom(x,y), hover, ocr_click, or a keyboard shortcut.");

        var untrusted = new List<string>();
        if (previousResults.Count > 0)
        {
            var resultsLines = privacyEnabled ? previousResults.Select(PrivacyRedactor.RedactText) : previousResults;
            var safeResults = SanitizeUntrustedPayload(string.Join("\n", resultsLines));
            untrusted.Add("LAST ACTION RESULTS:\n" + safeResults);
        }
        untrusted.Add(SanitizeUntrustedPayload(desktop.CompactPromptSummary(privacyEnabled, frame?.LogicalBounds, PromptCoordinateSize(frame, coordinateSpace), ControlList.Lines)));
        if (!string.IsNullOrWhiteSpace(ocrTargetsBlock))
            untrusted.Add(SanitizeUntrustedPayload(privacyEnabled ? PrivacyRedactor.RedactText(ocrTargetsBlock) : ocrTargetsBlock));
        if (!string.IsNullOrWhiteSpace(cdpSummary))
            untrusted.Add(SanitizeUntrustedPayload(privacyEnabled ? PrivacyRedactor.RedactText(cdpSummary) : cdpSummary));
        if (extraUntrustedContext is not null)
        {
            foreach (var extra in extraUntrustedContext)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                    untrusted.Add(SanitizeUntrustedPayload(privacyEnabled ? PrivacyRedactor.RedactText(extra) : extra));
            }
        }
        if (drawings is not null)
            untrusted.Add(SanitizeUntrustedPayload(privacyEnabled ? PrivacyRedactor.RedactText(drawings.List) : drawings.List));
        if (heardAside is { Count: > 0 })
        {
            var heard = HeardAside.List(heardAside);
            untrusted.Add(SanitizeUntrustedPayload(privacyEnabled ? PrivacyRedactor.RedactText(heard) : heard));
        }
        parts.Add($"<{tag}>\n{string.Join("\n\n", untrusted)}\n</{tag}>");

        if (frame is not null)
        {
            var scope = frame.IsWindowCrop ? "FOCUSED CROP" : "FULL DISPLAY";
            var spaceNote = coordinateSpace switch
            {
                ModelCoordinateSpace.Normalized1000 => "IMPORTANT: output normalized 0-1000 coordinates (0=left/top, 1000=right/bottom, x/y order) for click/hover/drag/zoom/draw.",
                ModelCoordinateSpace.Normalized1 => "IMPORTANT: output normalized 0.0-1.0 coordinates (0=left/top, 1=right/bottom, x/y order) for click/hover/drag/zoom/draw (AX node coords remain in px; prefer ax_press by id).",
                _ => "(use this exact pixel space for click/hover/drag/zoom/draw)."
            };
            var shotLine = $"SCREENSHOT ATTACHED ({scope}): {(int)frame.EncodedSize.Width}x{(int)frame.EncodedSize.Height} px {spaceNote}";
            if (frame.RetryMarkerInImage is { } rm)
            {
                var (rmx, rmy) = ScaleImageToModel(rm.X, rm.Y, frame.EncodedSize.Width, frame.EncodedSize.Height, coordinateSpace);
                shotLine += $" RED CROSSHAIR AT {FormatModelPoint(new PointD(rmx, rmy), coordinateSpace)} shows your prior click (screen looked unchanged): verify visually before clicking again or adjust coordinates.";
            }
            if (frame.RedactedCount > 0)
                shotLine += $" [Privacy Shield locally redacted {frame.RedactedCount} sensitive box(es).]";
            parts.Add(shotLine);
            if (closeUp is not null) parts.Add(CloseUp.Note(closeUp, frame, coordinateSpace));
        }
        if (filmstrip is not null)
        {
            parts.Add(ScreenHistoryPolicy.TurnPromptNote(filmstrip));
        }

        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Fixed, transcription-free set of 1-word action labels permitted in the floating status pill during <see cref="JarvisPhase.Acting"/>.
    /// </summary>
    public static readonly HashSet<string> AllowedActingStatusLabels = new(StringComparer.Ordinal)
    {
        "Opening", "Closing", "Clicking", "Typing", "Scrolling", "Searching", "Reading", "Waiting", "Working", "Noted", "Loaded"
    };

    /// <summary>
    /// Resolves the floating status pill title to a strict fixed-word vocabulary so spoken user transcripts
    /// or arbitrary target strings never flash inside the pill.
    /// </summary>
    public static string ResolveStatusTitle(
        JarvisPhase phase,
        string? liveStatusText,
        bool isScreenRecording,
        int? recordingCountdown,
        bool isGuideActive,
        string? guideProgressLabel = null,
        string? errorPillLabel = null)
    {
        if (recordingCountdown is > 0)
            return $"Recording in {recordingCountdown.Value}\u2026";
        if (isScreenRecording && phase == JarvisPhase.Sleeping)
            return "Recording";
        return phase switch
        {
            JarvisPhase.Listening => "Listening",
            JarvisPhase.Thinking => "Thinking",
            JarvisPhase.Acting => (liveStatusText ?? string.Empty).Trim() is { Length: > 0 } live && AllowedActingStatusLabels.Contains(live)
                ? live
                : "Working",
            JarvisPhase.Confirming => "Waiting for you",
            JarvisPhase.Paused => PausePolicy.PausedStatusLabel,
            JarvisPhase.Error => !string.IsNullOrWhiteSpace(errorPillLabel) ? errorPillLabel.Trim() : "Error",
            JarvisPhase.Sleeping => isGuideActive ? $"Guide {guideProgressLabel}" : "Working",
            _ => "Working"
        };
    }

    /// <summary>
    /// Deterministic 1-word status pill label describing the active action (no user text or target details).
    /// </summary>
    public static string NarratingStatusLabel(ActionStep action) => action.Op switch
    {
        "open_app" or "open_url" or "focus_window" or "open_system_settings" => "Opening",
        "close_app" => "Closing",
        "click" or "double_click" or "right_click" or "ax_press" or "ocr_click" or "press" or "ax_menu" => "Clicking",
        "type_text" or "ax_set_value" or "replace_selection" or "key" or "hotkey" => "Typing",
        "scroll" => "Scrolling",
        "web_search" => "Searching",
        "fetch_url" or "cdp_eval" or "zoom" or "screen_history" or "read_text" or "find_files" or "read_file" or "clipboard_get" or "copy_text" or "list_windows" => "Reading",
        "wait_ms" or "pause" or "wait_for" => "Waiting",
        "annotate" or "draw" or "animate" or "image" => "Drawing",
        _ => "Working"
    };

    /// <summary>
    /// Fixed thinking label (never echoes spoken user transcription into the status pill).
    /// </summary>
    public static string ThinkingStatusLabel(string command) => "Thinking";

    public static List<HUDDrawing> MapDrawings(IReadOnlyList<PlanAnnotation>? annotations, CapturedFrame? frame, ModelCoordinateSpace coordinateSpace = ModelCoordinateSpace.Pixels) =>
        [.. MapDrawingPairs(annotations, frame, coordinateSpace).Select(static p => p.Drawing)];

    /// <summary>The drawings that can be made, each with what it was asked for as.</summary>
    public static List<(PlanAnnotation Spec, HUDDrawing Drawing)> MapDrawingPairs(
        IReadOnlyList<PlanAnnotation>? annotations, CapturedFrame? frame, ModelCoordinateSpace coordinateSpace = ModelCoordinateSpace.Pixels)
    {
        if (annotations is null || annotations.Count == 0) return [];
        var list = new List<(PlanAnnotation, HUDDrawing)>(Math.Min(16, annotations.Count));
        bool hasBounds = frame is not null && !frame.LogicalBounds.IsEmpty;
        var bounds = hasBounds ? frame!.LogicalBounds : RectD.Empty;
        double sx = frame is not null && frame.EncodedSize.Width > 0 ? frame.LogicalBounds.Width / frame.EncodedSize.Width : 1.0;
        double sy = frame is not null && frame.EncodedSize.Height > 0 ? frame.LogicalBounds.Height / frame.EncodedSize.Height : 1.0;
        var (msx, msy) = ModelScaleFactors(frame, coordinateSpace);

        foreach (var a in annotations.Take(DrawingTargets.Most))
        {
            if (a is not { HasPlace: true, X: { } x, Y: { } y }) continue;
            var kind = (a.Kind ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "circle" => HUDDrawingKind.Circle,
                "box" => HUDDrawingKind.Box,
                "arrow" => HUDDrawingKind.Arrow,
                "line" => HUDDrawingKind.Line,
                "underline" => HUDDrawingKind.Underline,
                "highlight" => HUDDrawingKind.Highlight,
                "label" => HUDDrawingKind.Label,
                "ripple" => HUDDrawingKind.Ripple,
                _ => HUDDrawingKind.Circle
            };

            PointD pt = frame is not null && frame.EncodedSize is { Width: > 0, Height: > 0 }
                ? ToLogicalPoint(frame, x, y, coordinateSpace)
                : new PointD(x, y);
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y)) continue;

            PointD? endPt = null;
            if (a.EndX is { } rawEx && a.EndY is { } rawEy && double.IsFinite(rawEx) && double.IsFinite(rawEy))
            {
                var mapped = frame is not null && frame.EncodedSize is { Width: > 0, Height: > 0 }
                    ? ToLogicalPoint(frame, rawEx, rawEy, coordinateSpace)
                    : new PointD(rawEx, rawEy);
                if (double.IsFinite(mapped.X) && double.IsFinite(mapped.Y))
                    endPt = mapped;
            }

            double originX = pt.X;
            double originY = pt.Y;
            bool isUnderline = kind == HUDDrawingKind.Underline;
            double rawW = a.Width is { } aw ? aw * msx : (isUnderline ? 80 : 48) * sx;
            double rawH = a.Height is { } ah ? ah * msy : (isUnderline ? 0 : 48) * sy;
            bool hasCorners = false;

            // Two corners, (x, y) and (end_x, end_y), are as good as a place and a size.
            if (endPt is { } ep)
            {
                double minX = Math.Min(pt.X, ep.X);
                double minY = Math.Min(pt.Y, ep.Y);
                double spanW = Math.Abs(ep.X - pt.X);
                double spanH = Math.Abs(ep.Y - pt.Y);
                bool isArea = spanW >= 8 && spanH >= 8;
                if (isUnderline)
                {
                    originX = minX;
                    originY = minY;
                    endPt = new PointD(Math.Max(pt.X, ep.X), Math.Max(pt.Y, ep.Y));
                    rawW = Math.Max(24, spanW);
                    rawH = spanH;
                }
                else if (isArea && kind is HUDDrawingKind.Box or HUDDrawingKind.Highlight)
                {
                    originX = minX;
                    originY = minY;
                    rawW = spanW;
                    rawH = spanH;
                }
                else if (isArea && kind is HUDDrawingKind.Circle or HUDDrawingKind.Label)
                {
                    originX = (pt.X + ep.X) * 0.5;
                    originY = (pt.Y + ep.Y) * 0.5;
                    rawW = spanW;
                    rawH = spanH;
                    endPt = null;
                    hasCorners = true;
                }
            }

            double clampedW = double.IsFinite(rawW) ? Math.Clamp(rawW, 12, 1200) : 48;
            double clampedH = double.IsFinite(rawH) ? Math.Clamp(rawH, isUnderline ? 0 : 12, 900) : isUnderline ? 0 : 48;
            bool fillsItsSize = kind == HUDDrawingKind.Label && (hasCorners || a.Width is not null || a.Height is not null);
            if (fillsItsSize && !hasCorners)
            {
                // One of the two is enough: the words keep their shape.
                if (a.Width is null) clampedW = 1200;
                if (a.Height is null) clampedH = 900;
            }

            if (hasBounds)
            {
                if (kind is HUDDrawingKind.Box or HUDDrawingKind.Highlight)
                {
                    clampedW = Math.Min(clampedW, Math.Max(12, bounds.Width));
                    clampedH = Math.Min(clampedH, Math.Max(12, bounds.Height));
                    originX = Math.Clamp(originX, bounds.Left, Math.Max(bounds.Left, bounds.Right - clampedW));
                    originY = Math.Clamp(originY, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - clampedH));
                    if (endPt is not null)
                        endPt = new PointD(originX + clampedW, originY + clampedH);
                }
                else
                {
                    originX = Math.Clamp(originX, bounds.Left, bounds.Right);
                    originY = Math.Clamp(originY, bounds.Top, bounds.Bottom);
                    if (endPt is { } e2)
                        endPt = new PointD(Math.Clamp(e2.X, bounds.Left, bounds.Right), Math.Clamp(e2.Y, bounds.Top, bounds.Bottom));
                }
            }

            string? safeLabel = a.Label is not null ? TrimDrawingLabel(PrivacyRedactor.RedactText(a.Label)) : null;
            list.Add((a, new HUDDrawing(
                Guid.NewGuid(),
                kind,
                originX,
                originY,
                endPt?.X,
                endPt?.Y,
                clampedW,
                clampedH,
                safeLabel,
                a.Color,
                a.Persist ?? false) { FillsItsSize = fillsItsSize }));
        }
        return list;
    }

    private static HashSet<string> SplitAlphaWords(string text)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            bool isAlpha = i < text.Length && char.IsLetter(text[i]);
            if (isAlpha && start < 0) start = i;
            else if (!isAlpha && start >= 0)
            {
                set.Add(text[start..i].ToLowerInvariant());
                start = -1;
            }
        }
        return set;
    }

    /// <summary>
    /// Trims a HUD drawing label cleanly at a word boundary so prices/words are not chopped in half.
    /// </summary>
    public static string TrimDrawingLabel(string raw, int maxLength = 120)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (maxLength < 4 || trimmed.Length <= maxLength) return trimmed;
        int cutoff = maxLength - 1;
        string slice = trimmed[..cutoff];
        if (!char.IsWhiteSpace(trimmed[cutoff]))
        {
            int spaceIdx = -1;
            for (int i = slice.Length - 1; i >= 0; i--)
            {
                if (char.IsWhiteSpace(slice[i])) { spaceIdx = i; break; }
            }
            if (spaceIdx >= maxLength / 2)
                slice = slice[..spaceIdx];
        }
        return slice.TrimEnd(' ', '\t', '\r', '\n', ',', ';', ':', '-') + "\u2026";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
