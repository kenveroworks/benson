using System.Globalization;
using Benson.Core.Models;
using Benson.Windows.UI.Liquid;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FormattedText = System.Windows.Media.FormattedText;
using Geometry = System.Windows.Media.Geometry;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;
using Typeface = System.Windows.Media.Typeface;

namespace Benson.Windows.UI;

public sealed partial class LiquidGlassCornerWindow
{
    private static readonly Typeface UiNormal = new(WpfHelpers.UiFont, Wpf.FontStyles.Normal, Wpf.FontWeights.Normal, Wpf.FontStretches.Normal);
    private static readonly Typeface UiMedium = new(WpfHelpers.UiFont, Wpf.FontStyles.Normal, Wpf.FontWeights.Medium, Wpf.FontStretches.Normal);
    private static readonly Typeface UiSemiBold = new(WpfHelpers.UiFont, Wpf.FontStyles.Normal, Wpf.FontWeights.SemiBold, Wpf.FontStretches.Normal);
    private static readonly Typeface UiItalic = new(WpfHelpers.UiFont, Wpf.FontStyles.Italic, Wpf.FontWeights.Normal, Wpf.FontStretches.Normal);
    private static readonly Typeface MonoNormal = new(WpfHelpers.MonoFont, Wpf.FontStyles.Normal, Wpf.FontWeights.Normal, Wpf.FontStretches.Normal);

    private static readonly Dictionary<uint, WpfMedia.SolidColorBrush> BrushCache = new();

    private sealed class LiquidSurface : Wpf.FrameworkElement
    {
        private readonly LiquidGlassCornerWindow _owner;

        public LiquidSurface(LiquidGlassCornerWindow owner)
        {
            _owner = owner;
            IsHitTestVisible = true;
            ClipToBounds = false;
        }

        protected override void OnRender(WpfMedia.DrawingContext dc)
        {
            base.OnRender(dc);
            _owner.RenderSurface(dc);
        }
    }

    private enum ButtonStyle
    {
        Mark,
        Icon,
        IconSubtle,
        Send,
        MiniPill,
        MiniPillAccent,
        MiniPillDanger,
        CallCtrl,
        CallCtrlSubtle,
        CallCtrlHangup,
        GlassSecondary,
        GlassPrimary,
        Chip,
        TextLink
    }

    private sealed class LiquidButton
    {
        public string Id = "";
        public Rect Rect;
        public ButtonStyle Style;
        public string? Label;
        public Geometry? Icon;
        public double IconSize;
        public double IconStroke;
        public bool IconFilled;
        public double IconRotation;
        public double FontSize;
    }

    private sealed class ChatMessageLayout
    {
        public string Role = "assistant";
        public FormattedText Text = null!;
        public double Height;
        public double BubbleWidth;
        public Rect BubbleRect;
        public Rect TextRect;

        public void Place(double left, double innerWidth, double y)
        {
            if (Role == "user")
            {
                double bw = Math.Min(innerWidth, BubbleWidth);
                BubbleRect = new Rect(left + innerWidth - bw, y, bw, Height);
                TextRect = new Rect(BubbleRect.Left + 11, y + 5, Math.Max(0, bw - 22), Math.Max(0, Height - 10));
            }
            else
            {
                TextRect = new Rect(left + 2, y + 1, Math.Max(0, innerWidth - 4), Math.Max(0, Height - 2));
            }
        }
    }

    private sealed class ReplyLayout
    {
        public Rect Box;
        public Rect? Header;
        public FormattedText? StatusText;
        public Rect? StatusTextRect;
        public LiquidButton? ClearDrawings;
        public Rect ChatRect;
        public List<ChatMessageLayout> Messages = new();
        public double ContentHeight;
        public double MaxScroll;
        public double ScrollOffset;
        public bool Expanded;
    }

    private sealed class BannerLayout
    {
        public Rect Rect;
        public Color Bg;
        public Color Border;
        public Color TextColor;
        public FormattedText Text = null!;
        public Rect TextRect;
        public List<LiquidButton> Buttons = new();
        public bool IsError;
        public bool IsPaused;
        public bool IsUndo;
    }

    private sealed class ConfirmLayout
    {
        public Rect Card;
        public FormattedText Badge = null!;
        public Rect BadgeRect;
        public LiquidButton StopButton = null!;
        public FormattedText Title = null!;
        public Rect TitleRect;
        public FormattedText? Message;
        public Rect MessageRect;
        public LiquidButton? DetailToggle;
        public FormattedText? DetailToggleText;
        public Rect DetailToggleTextRect;
        public FormattedText? Detail;
        public Rect? DetailBox;
        public Rect DetailTextRect;
        public double DetailContentHeight;
        public bool DetailScrollable;
        public double DetailScrollOffset;
        public LiquidButton DenyButton = null!;
        public LiquidButton AllowButton = null!;
        public FormattedText? VoiceHint;
        public Rect VoiceHintRect;
    }

    private sealed class ReadyPillLayout
    {
        public Rect MarkRect;
        public List<LiquidButton> Buttons = new();
        public Rect LabelRect;
        public string Label = "";
        public bool ShowWave;
    }

    private sealed class CapsuleLayout
    {
        public double ContentHeight;
        public Rect InputRow;
        public Rect MarkRect;
        public Rect InputRect;
        public List<LiquidButton> ActionButtons = new();
        public ReplyLayout? Reply;
        public BannerLayout? Banner;
        public ConfirmLayout? Confirm;
        public bool HasText;
        public string Placeholder = "Ask Benson…";
    }

    private sealed class FrameLayout
    {
        public LiquidUiMode Mode;
        public Rect Pill;
        public double Radius;
        public double Opacity;
        public double ContentAlpha;
        public Rect HitRect;
        public Rect MarkRect;
        public Rect InputRect;
        public CapsuleLayout? Capsule;
        public ReadyPillLayout? ReadyPill;
        public List<LiquidButton> Buttons = new();
    }

    // ───────────────────────────── Layout ─────────────────────────────

    private void InvalidateLayout()
    {
        _layoutVersion++;
        _layoutKey = "";
        _frameLayout = null;
    }

    private FrameLayout GetFrameLayout()
    {
        double cx = _center.X.Value;
        double cy = _center.Y.Value;
        double hx = Math.Max(0, _half.X.Value);
        double hy = Math.Max(0, _half.Y.Value);
        var pill = new Rect(cx - hx, cy - hy, hx * 2, hy * 2);
        string key = string.Create(CultureInfo.InvariantCulture,
            $"{(int)_mode}|{pill.Left:F1}|{pill.Top:F1}|{pill.Width:F1}|{pill.Height:F1}|{_layoutVersion}|{_chatScrollOffset:F0}|{_detailScrollOffset:F0}|{_topCenter}");
        if (_frameLayout is not null && key == _layoutKey) return _frameLayout;
        _layoutKey = key;
        _frameLayout = BuildFrameLayout(pill);
        return _frameLayout;
    }

    private FrameLayout BuildFrameLayout(Rect pill)
    {
        double radius = Math.Max(0, _radius.Value);
        double opacity = Math.Clamp(_opacity.Value, 0, 1);
        double contentAlpha = opacity * Math.Clamp(_contentFade.Value, 0, 1);
        var layout = new FrameLayout
        {
            Mode = _mode,
            Pill = pill,
            Radius = radius,
            Opacity = opacity,
            ContentAlpha = contentAlpha,
            HitRect = Rect.Inflate(pill, 2, 2)
        };

        switch (_mode)
        {
            case LiquidUiMode.Capsule:
            {
                var cap = BuildCapsuleLayout(pill);
                layout.Capsule = cap;
                layout.MarkRect = cap.MarkRect;
                layout.InputRect = cap.InputRect;
                layout.Buttons.Add(new LiquidButton { Id = "voice", Rect = cap.MarkRect, Style = ButtonStyle.Mark });
                layout.Buttons.AddRange(cap.ActionButtons);
                if (cap.Reply?.ClearDrawings is { } cd) layout.Buttons.Add(cd);
                if (cap.Banner is { } banner) layout.Buttons.AddRange(banner.Buttons);
                if (cap.Confirm is { } confirm)
                {
                    layout.Buttons.Add(confirm.StopButton);
                    if (confirm.DetailToggle is { } dt) layout.Buttons.Add(dt);
                    layout.Buttons.Add(confirm.DenyButton);
                    layout.Buttons.Add(confirm.AllowButton);
                }
                break;
            }
            case LiquidUiMode.ReadyPill:
            {
                var rp = BuildReadyPillLayout(pill);
                layout.ReadyPill = rp;
                layout.MarkRect = rp.MarkRect;
                layout.Buttons.Add(new LiquidButton { Id = "voice", Rect = rp.MarkRect, Style = ButtonStyle.Mark });
                layout.Buttons.AddRange(rp.Buttons);
                break;
            }
            case LiquidUiMode.Orb:
            {
                layout.MarkRect = new Rect(pill.Left + (pill.Width - LiquidSpec.MarkSizeOrb) / 2, pill.Top + (pill.Height - LiquidSpec.MarkSizeOrb) / 2, LiquidSpec.MarkSizeOrb, LiquidSpec.MarkSizeOrb);
                break;
            }
        }
        return layout;
    }

    private double MeasureCapsuleTargetHeight()
    {
        var probe = new Rect(0, 0, LiquidSpec.CapsuleWidth, 0);
        var layout = BuildCapsuleLayout(probe);
        return Math.Clamp(layout.ContentHeight, LiquidSpec.CapsuleBaseHeight, LiquidSpec.CapsuleMaxHeight);
    }

    private static List<ChatEntry> BuildTurns(LiquidSnapshot s)
    {
        var turns = new List<ChatEntry>();
        if (s.ChatLog is null) return turns;
        foreach (var t in s.ChatLog)
        {
            string clean = (t.Text ?? string.Empty).Trim();
            if (clean.Length == 0 || clean == "Started a new session.") continue;
            if (turns.Count > 0)
            {
                var prev = turns[^1];
                if (prev.Role == t.Role && prev.Text.Trim() == clean) continue;
            }
            turns.Add(new ChatEntry { Id = t.Id, Role = t.Role, Text = clean, Ts = t.Ts });
        }
        return turns;
    }

    private CapsuleLayout BuildCapsuleLayout(Rect pill)
    {
        var s = _snapshot;
        var layout = new CapsuleLayout();
        double left = pill.Left;
        double right = pill.Right;
        double bottom = pill.Bottom;
        double contentW = Math.Max(0, pill.Width - LiquidSpec.CapsulePaddingX * 2);

        var turns = BuildTurns(s);
        string liveReply = (s.ReplyText ?? string.Empty).Trim();
        if (liveReply == "Started a new session.") liveReply = string.Empty;
        string lastAssistant = string.Empty;
        for (int i = turns.Count - 1; i >= 0; i--)
        {
            if (turns[i].Role == "assistant") { lastAssistant = turns[i].Text; break; }
        }
        string latestAnswer = liveReply.Length > 0 ? liveReply : lastAssistant;
        bool isBusy = s.Phase is "Thinking" or "Acting" || s.IsReplyStreaming;
        bool hasHistory = turns.Count > 0;
        bool showAnswerBox = _showFullChat ? (hasHistory || latestAnswer.Length > 0) : (latestAnswer.Length > 0 || s.IsReplyStreaming);
        string inputText = _inputBox?.Text ?? string.Empty;
        bool hasText = inputText.Trim().Length > 0;

        // 1. Input row (bottom)
        double rowBottom = bottom - LiquidSpec.CapsulePaddingY;
        double rowTop = rowBottom - LiquidSpec.InputRowMinHeight;
        double rowCenterY = rowTop + LiquidSpec.InputRowMinHeight / 2;
        layout.InputRow = new Rect(left + LiquidSpec.CapsulePaddingX, rowTop, contentW, LiquidSpec.InputRowMinHeight);
        layout.MarkRect = new Rect(left + LiquidSpec.CapsulePaddingX, rowCenterY - LiquidSpec.MarkSizeCapsule / 2, LiquidSpec.MarkSizeCapsule, LiquidSpec.MarkSizeCapsule);

        bool showNewChat = s.SessionTurnCount > 0 || turns.Count > 0 || latestAnswer.Length > 0;
        bool showChevron = hasHistory;
        bool showMic = !hasText;
        bool showSettings = !hasText;
        bool showSend = hasText;

        var actionDefs = new List<(string Id, double W, double H)>();
        if (showNewChat) actionDefs.Add(("newChat", 28, 28));
        if (showChevron) actionDefs.Add(("expandChat", 28, 28));
        if (showMic) actionDefs.Add(("mic", 28, 28));
        if (showSettings) actionDefs.Add(("settings", 28, 28));
        if (showSend) actionDefs.Add(("send", 26, 26));

        double ax = right - LiquidSpec.CapsulePaddingX;
        for (int i = actionDefs.Count - 1; i >= 0; i--)
        {
            var (id, w, h) = actionDefs[i];
            var rect = new Rect(ax - w, rowCenterY - h / 2, w, h);
            ax -= w + 2;
            var btn = new LiquidButton
            {
                Id = id,
                Rect = rect,
                Style = id == "send" ? ButtonStyle.Send : (id == "settings" ? ButtonStyle.IconSubtle : ButtonStyle.Icon),
                IconSize = 17
            };
            switch (id)
            {
                case "newChat":
                    btn.Icon = LiquidIcons.Plus;
                    btn.IconStroke = LiquidIcons.PlusStrokeWidth;
                    break;
                case "expandChat":
                    btn.Icon = LiquidIcons.Chevron;
                    btn.IconStroke = LiquidIcons.ChevronStrokeWidth;
                    btn.IconRotation = _showFullChat ? 180 : 0;
                    break;
                case "mic":
                    btn.Icon = LiquidIcons.Mic;
                    btn.IconStroke = LiquidIcons.MicStrokeWidth;
                    break;
            }
            layout.ActionButtons.Insert(0, btn);
        }
        double actionsLeft = actionDefs.Count > 0 ? ax + 2 : right - LiquidSpec.CapsulePaddingX;
        double inputLeft = left + LiquidSpec.CapsulePaddingX + LiquidSpec.MarkSizeCapsule + LiquidSpec.RowGap;
        double inputRight = actionsLeft - LiquidSpec.RowGap;
        layout.InputRect = new Rect(inputLeft, rowTop, Math.Max(0, inputRight - inputLeft), LiquidSpec.InputRowMinHeight);
        layout.HasText = hasText;
        layout.Placeholder = s.HasRunningTask
            ? (string.IsNullOrEmpty(s.StatusTitle) ? "Steer Benson…" : s.StatusTitle)
            : s.Phase == "Thinking" ? "Thinking…" : "Ask Benson…";

        double stackTop = rowTop;

        // 2. Reply box (above the input row)
        if (showAnswerBox)
        {
            var reply = BuildReplyLayout(s, turns, liveReply, latestAnswer, isBusy, left + LiquidSpec.CapsulePaddingX, contentW, stackTop - LiquidSpec.ContentGap);
            layout.Reply = reply;
            stackTop = reply.Box.Top;
        }

        // 3. Status banner
        var banner = BuildBannerLayout(s, left + LiquidSpec.CapsulePaddingX, contentW, stackTop - LiquidSpec.ContentGap);
        if (banner is not null)
        {
            layout.Banner = banner;
            stackTop = banner.Rect.Top;
        }

        // 4. Confirm card (top)
        if (s.PendingConfirmation is { } pending)
        {
            var confirm = BuildConfirmLayout(pending, left + LiquidSpec.CapsulePaddingX, contentW, stackTop - LiquidSpec.ContentGap);
            layout.Confirm = confirm;
            stackTop = confirm.Card.Top;
        }

        layout.ContentHeight = (bottom - stackTop) + LiquidSpec.CapsulePaddingY;
        return layout;
    }

    private ReplyLayout BuildReplyLayout(LiquidSnapshot s, List<ChatEntry> turns, string liveReply, string latestAnswer, bool isBusy, double left, double width, double bottom)
    {
        var reply = new ReplyLayout { Expanded = _showFullChat };
        double innerLeft = left + 2;
        double innerWidth = Math.Max(0, width - 4);
        double cursorBottom = bottom - 9 - 1;

        var msgs = new List<ChatMessageLayout>();
        double chatMaxHeight;
        if (_showFullChat)
        {
            foreach (var t in turns) msgs.Add(BuildChatMessage(t.Role, t.Text, innerWidth));
            if (liveReply.Length > 0)
            {
                var last = turns.Count > 0 ? turns[^1] : null;
                if (!(last is not null && last.Role == "assistant" && last.Text == liveReply))
                    msgs.Add(BuildChatMessage("assistant", liveReply, innerWidth));
            }
            chatMaxHeight = 310;
        }
        else
        {
            if (latestAnswer.Length > 0)
                msgs.Add(BuildChatMessage("assistant", latestAnswer, innerWidth, collapsed: true));
            chatMaxHeight = 3 * LiquidSpec.ReplyFontSize * LiquidSpec.ReplyLineHeight + 2;
        }

        double contentHeight = 0;
        for (int i = 0; i < msgs.Count; i++)
        {
            contentHeight += msgs[i].Height;
            if (i > 0) contentHeight += 8;
        }
        double viewport = _showFullChat ? Math.Min(contentHeight, chatMaxHeight) : contentHeight;
        double maxScroll = Math.Max(0, contentHeight - viewport);
        _chatScrollOffset = Math.Clamp(_chatScrollOffset, 0, maxScroll);
        reply.ContentHeight = contentHeight;
        reply.MaxScroll = maxScroll;
        reply.ScrollOffset = _chatScrollOffset;

        bool showHeader = isBusy || s.HasDrawings;
        if (showHeader)
        {
            const double headerH = 16;
            double headerTop = cursorBottom - headerH;
            reply.Header = new Rect(innerLeft, headerTop, innerWidth, headerH);
            if (isBusy)
            {
                string status = string.IsNullOrEmpty(s.StatusTitle) ? "Thinking…" : s.StatusTitle;
                reply.StatusText = Text(status, 11.2, LiquidSpec.TextMuted, Wpf.FontWeights.Normal);
                reply.StatusTextRect = new Rect(innerLeft + 12, headerTop + (headerH - reply.StatusText.Height) / 2, Math.Max(0, innerWidth - 12), reply.StatusText.Height);
            }
            if (s.HasDrawings)
            {
                var ft = Text("Clear drawings", 10.6, WithAlpha(LiquidSpec.White, 0.78), Wpf.FontWeights.Normal);
                double w = ft.Width + 16;
                const double h = 20;
                var rect = new Rect(innerLeft + innerWidth - w, headerTop + (headerH - h) / 2, w, h);
                reply.ClearDrawings = new LiquidButton { Id = "clearDrawings", Rect = rect, Style = ButtonStyle.Chip, Label = "Clear drawings", FontSize = 10.6 };
            }
            cursorBottom = headerTop - 6;
        }

        double chatTop = cursorBottom - viewport;
        reply.ChatRect = new Rect(innerLeft, chatTop, innerWidth, viewport);
        double scrollFromTop = maxScroll - _chatScrollOffset;
        double y = chatTop - scrollFromTop;
        for (int i = 0; i < msgs.Count; i++)
        {
            var m = msgs[i];
            m.Place(innerLeft, innerWidth, y);
            y += m.Height + 8;
        }
        reply.Messages = msgs;

        double boxTop = chatTop - 2;
        reply.Box = new Rect(left, boxTop, width, bottom - boxTop);
        return reply;
    }

    private ChatMessageLayout BuildChatMessage(string role, string text, double innerWidth, bool collapsed = false)
    {
        if (role == "user")
        {
            double maxW = Math.Max(40, innerWidth * 0.88 - 22);
            var ft = Text(text, 12.2, WithAlpha(LiquidSpec.White, 0.94), Wpf.FontWeights.Medium, maxWidth: maxW, lineHeight: 12.2 * 1.46);
            double bubbleW = Math.Min(innerWidth * 0.88, ft.Width + 22);
            return new ChatMessageLayout { Role = role, Text = ft, Height = ft.Height + 10, BubbleWidth = bubbleW };
        }
        if (role == "system")
        {
            var ft = Text(text, 11.2, WithAlpha(LiquidSpec.White, 0.56), Wpf.FontWeights.Normal, italic: true, maxWidth: Math.Max(1, innerWidth - 4), lineHeight: 11.2 * 1.46);
            return new ChatMessageLayout { Role = role, Text = ft, Height = ft.Height + 2 };
        }
        var aft = Text(text, LiquidSpec.ReplyFontSize, WithAlpha(LiquidSpec.White, 0.96), Wpf.FontWeights.Normal,
            maxWidth: Math.Max(1, innerWidth - 4), maxLines: collapsed ? 3 : null, lineHeight: LiquidSpec.ReplyFontSize * LiquidSpec.ReplyLineHeight);
        return new ChatMessageLayout { Role = "assistant", Text = aft, Height = aft.Height + 2 };
    }

    private BannerLayout? BuildBannerLayout(LiquidSnapshot s, double left, double width, double bottom)
    {
        bool pending = s.PendingConfirmation is not null;
        bool isError = s.Phase == "Error" || (!string.IsNullOrEmpty(s.ErrorPillLabel) && s.Phase == "Sleeping");
        bool isPaused = !s.IsScreenRecording && !pending && (s.Phase == "Paused" || s.PausedByUserTakeover);
        bool isRec = s.IsScreenRecording || (s.ScreenRecordingCountdown ?? 0) > 0;
        bool isUndo = !pending && !isError && !isPaused && !isRec && s.CanUndoLastTask && !s.HasRunningTask;
        bool isGuide = !pending && !isError && !isPaused && !isRec && s.GuideActive;
        bool hasReplyAction = !pending && !string.IsNullOrEmpty(s.ReplyActionLabel);
        if (!(isError || isPaused || isRec || isUndo || isGuide || hasReplyAction)) return null;

        string text = isUndo
            ? (string.IsNullOrEmpty(s.LastTaskUndoSummary) ? "Task finished" : $"Done · {s.LastTaskUndoSummary}")
            : isGuide
                ? $"Guide · Step {s.GuideStepLabel}"
                : !string.IsNullOrEmpty(s.StatusTitle)
                    ? s.StatusTitle
                    : !string.IsNullOrEmpty(s.ErrorPillLabel) ? s.ErrorPillLabel! : "Working…";

        Color bg, border, textColor;
        if (isError)
        {
            bg = WithAlpha(Rgb(0xFF, 0x5A, 0x5F), 0.13);
            border = WithAlpha(Rgb(0xFF, 0x5A, 0x5F), 0.42);
            textColor = Rgb(0xFF, 0xD1, 0xD3);
        }
        else if (isPaused)
        {
            bg = WithAlpha(Rgb(0xFF, 0xB3, 0x40), 0.11);
            border = WithAlpha(Rgb(0xFF, 0xB3, 0x40), 0.36);
            textColor = Rgb(0xFF, 0xE3, 0xB0);
        }
        else if (isUndo)
        {
            bg = WithAlpha(LiquidSpec.White, 0.08);
            border = WithAlpha(LiquidSpec.White, 0.22);
            textColor = LiquidSpec.Text;
        }
        else
        {
            bg = WithAlpha(LiquidSpec.White, 0.06);
            border = WithAlpha(LiquidSpec.White, 0.11);
            textColor = LiquidSpec.Text;
        }

        var buttons = new List<LiquidButton>();
        double bx = left + width - 10;
        const double h = 23;
        void AddRight(string id, ButtonStyle style, string? label, Geometry? icon = null, double iconSize = 11, double iconStroke = 1.7, bool filled = false)
        {
            double w;
            if (label is not null)
            {
                Color fg = style == ButtonStyle.MiniPillAccent ? LiquidSpec.SendArrow
                    : style == ButtonStyle.MiniPillDanger ? Rgb(0xFF, 0xD4, 0xD6) : LiquidSpec.Text;
                var ft = Text(label, 10.8, fg, Wpf.FontWeights.Medium);
                w = ft.Width + 16;
            }
            else
            {
                w = 23;
            }
            var rect = new Rect(bx - w, bottom - 6 - h, w, h);
            bx -= w + 7;
            buttons.Insert(0, new LiquidButton
            {
                Id = id,
                Rect = rect,
                Style = style,
                Label = label,
                Icon = icon,
                IconSize = iconSize,
                IconStroke = iconStroke,
                IconFilled = filled,
                FontSize = 10.8
            });
        }

        if (isError || isUndo) AddRight("bannerDismiss", ButtonStyle.MiniPill, null, LiquidIcons.Dismiss, 11, LiquidIcons.DismissStrokeWidth);
        if (s.HasRunningTask || isRec || isPaused) AddRight("bannerStop", ButtonStyle.MiniPillDanger, "Stop");
        if (isUndo) AddRight("bannerUndo", ButtonStyle.MiniPillAccent, "Undo");
        if (isPaused) AddRight("bannerResume", ButtonStyle.MiniPillAccent, "Resume");
        if (hasReplyAction) AddRight("bannerReplyAction", ButtonStyle.MiniPillAccent, s.ReplyActionLabel);

        double buttonsLeft = buttons.Count > 0 ? bx + 7 : left + width - 10;
        double textLeft = left + 10 + 6 + 7;
        double textMaxW = Math.Max(10, buttonsLeft - 7 - textLeft);
        var textFt = Text(text, 12, textColor, Wpf.FontWeights.Normal, maxWidth: textMaxW, ellipsis: true);
        double bannerH = Math.Max(23, textFt.Height) + 12 + 2;
        var rect = new Rect(left, bottom - bannerH, width, bannerH);
        foreach (var b in buttons)
        {
            var r = b.Rect;
            b.Rect = new Rect(r.X, rect.Top + (bannerH - r.Height) / 2, r.Width, r.Height);
        }

        return new BannerLayout
        {
            Rect = rect,
            Bg = bg,
            Border = border,
            TextColor = textColor,
            Text = textFt,
            TextRect = new Rect(textLeft, rect.Top + (bannerH - textFt.Height) / 2, textMaxW, textFt.Height),
            Buttons = buttons,
            IsError = isError,
            IsPaused = isPaused,
            IsUndo = isUndo
        };
    }

    private ConfirmLayout BuildConfirmLayout(ConfirmInfo p, double left, double width, double bottom)
    {
        double innerLeft = left + 12;
        double innerWidth = Math.Max(0, width - 24);
        const double gap = 7;
        var layout = new ConfirmLayout();

        var badgeFt = Text("Waiting for you", 11, Rgb(0xFF, 0xB3, 0x40), Wpf.FontWeights.SemiBold);
        var stopFt = Text("Stop", 10.8, Rgb(0xFF, 0xD4, 0xD6), Wpf.FontWeights.Medium);
        double stopW = stopFt.Width + 16;
        const double headH = 23;

        var titleFt = Text(p.Title ?? string.Empty, 13.5, LiquidSpec.White, Wpf.FontWeights.SemiBold, maxWidth: Math.Max(1, innerWidth), lineHeight: 13.5 * 1.3);

        FormattedText? msgFt = null;
        if (!string.IsNullOrEmpty(p.Message))
            msgFt = Text(p.Message, 12, WithAlpha(LiquidSpec.White, 0.78), Wpf.FontWeights.Normal, maxWidth: Math.Max(1, innerWidth), lineHeight: 12 * 1.4);

        bool hasDetail = !string.IsNullOrEmpty(p.Detail);
        bool showToggle = hasDetail && p.ShowDetailLabel is not null;
        string toggleLabel = _showConfirmDetail ? (p.HideDetailLabel ?? "Hide details") : (p.ShowDetailLabel ?? "Show details");
        FormattedText? toggleFt = showToggle ? Text(toggleLabel, 11.5, WithAlpha(LiquidSpec.White, 0.82), Wpf.FontWeights.Normal) : null;
        double toggleH = toggleFt is not null ? toggleFt.Height + 4 : 0;

        bool showDetailBox = hasDetail && (!showToggle || _showConfirmDetail);
        FormattedText? detailFt = null;
        double detailContentH = 0, detailBoxH = 0;
        if (showDetailBox)
        {
            detailFt = Text(p.Detail, 11.5, WithAlpha(LiquidSpec.White, 0.9), Wpf.FontWeights.Normal, mono: p.DetailIsCode,
                maxWidth: Math.Max(1, innerWidth - 20), lineHeight: 11.5 * 1.4);
            detailContentH = detailFt.Height;
            detailBoxH = Math.Min(detailContentH, 110) + 16 + 2;
        }

        string denyLabel = string.IsNullOrEmpty(p.DenyLabel) ? "Deny" : p.DenyLabel;
        string allowLabel = string.IsNullOrEmpty(p.AllowLabel) ? "Allow" : p.AllowLabel;
        var denyFt = Text(denyLabel, 11.8, LiquidSpec.Text, Wpf.FontWeights.SemiBold);
        var allowFt = Text(allowLabel, 11.8, LiquidSpec.SendArrow, Wpf.FontWeights.SemiBold);
        double denyW = denyFt.Width + 24, allowW = allowFt.Width + 24;
        const double actionsH = 29;

        FormattedText? voiceFt = null;
        if (p.ShowVoiceHint && !string.IsNullOrEmpty(p.SpokenHint))
            voiceFt = Text(p.SpokenHint, 10.5, WithAlpha(LiquidSpec.White, 0.56), Wpf.FontWeights.Normal, maxWidth: Math.Max(1, innerWidth), lineHeight: 10.5 * 1.4);

        var heights = new List<double> { headH, titleFt.Height };
        if (msgFt is not null) heights.Add(msgFt.Height);
        if (toggleFt is not null) heights.Add(toggleH);
        if (detailFt is not null) heights.Add(detailBoxH);
        heights.Add(actionsH + 2);
        if (voiceFt is not null) heights.Add(voiceFt.Height);
        double sum = 0;
        foreach (var h in heights) sum += h;
        double cardH = 11 * 2 + 2 + sum + gap * (heights.Count - 1);
        var card = new Rect(left, bottom - cardH, width, cardH);
        layout.Card = card;

        double y = card.Top + 12;
        layout.Badge = badgeFt;
        layout.BadgeRect = new Rect(innerLeft, y + (headH - badgeFt.Height) / 2, badgeFt.Width, badgeFt.Height);
        layout.StopButton = new LiquidButton
        {
            Id = "confirmStop",
            Rect = new Rect(innerLeft + innerWidth - stopW, y, stopW, headH),
            Style = ButtonStyle.MiniPillDanger,
            Label = "Stop",
            FontSize = 10.8
        };
        y += headH + gap;

        layout.Title = titleFt;
        layout.TitleRect = new Rect(innerLeft, y, innerWidth, titleFt.Height);
        y += titleFt.Height + gap;

        if (msgFt is not null)
        {
            layout.Message = msgFt;
            layout.MessageRect = new Rect(innerLeft, y, innerWidth, msgFt.Height);
            y += msgFt.Height + gap;
        }

        if (toggleFt is not null)
        {
            layout.DetailToggle = new LiquidButton
            {
                Id = "confirmDetail",
                Rect = new Rect(innerLeft, y, toggleFt.Width + 4, toggleH),
                Style = ButtonStyle.TextLink,
                Label = toggleLabel,
                FontSize = 11.5
            };
            layout.DetailToggleText = toggleFt;
            layout.DetailToggleTextRect = new Rect(innerLeft, y + 2, toggleFt.Width, toggleFt.Height);
            y += toggleH + gap;
        }

        if (detailFt is not null)
        {
            layout.Detail = detailFt;
            layout.DetailBox = new Rect(innerLeft, y, innerWidth, detailBoxH);
            layout.DetailContentHeight = detailContentH;
            layout.DetailScrollable = detailContentH > 110;
            _detailScrollOffset = Math.Clamp(_detailScrollOffset, 0, Math.Max(0, detailContentH - 110));
            layout.DetailScrollOffset = _detailScrollOffset;
            layout.DetailTextRect = new Rect(innerLeft + 10, y + 9, Math.Max(0, innerWidth - 20), Math.Min(detailContentH, 110));
            y += detailBoxH + gap;
        }

        y += 2;
        layout.DenyButton = new LiquidButton
        {
            Id = "confirmDeny",
            Rect = new Rect(innerLeft + innerWidth - allowW - 7 - denyW, y, denyW, actionsH),
            Style = ButtonStyle.GlassSecondary,
            Label = denyLabel,
            FontSize = 11.8
        };
        layout.AllowButton = new LiquidButton
        {
            Id = "confirmAllow",
            Rect = new Rect(innerLeft + innerWidth - allowW, y, allowW, actionsH),
            Style = ButtonStyle.GlassPrimary,
            Label = allowLabel,
            FontSize = 11.8
        };
        y += actionsH + gap;

        if (voiceFt is not null)
        {
            layout.VoiceHint = voiceFt;
            layout.VoiceHintRect = new Rect(innerLeft, y, innerWidth, voiceFt.Height);
        }
        return layout;
    }

    private ReadyPillLayout BuildReadyPillLayout(Rect pill)
    {
        var s = _snapshot;
        var layout = new ReadyPillLayout();
        double markSize = LiquidSpec.MarkSizeReadyPill;
        layout.MarkRect = new Rect(pill.Left + 11, pill.Top + (pill.Height - markSize) / 2, markSize, markSize);

        bool pending = s.PendingConfirmation is not null;
        bool isError = s.Phase == "Error" || (!string.IsNullOrEmpty(s.ErrorPillLabel) && s.Phase == "Sleeping");
        bool isPaused = !s.IsScreenRecording && !pending && (s.Phase == "Paused" || s.PausedByUserTakeover);
        bool isRec = s.IsScreenRecording || (s.ScreenRecordingCountdown ?? 0) > 0;
        bool isUndo = !pending && !isError && !isPaused && !isRec && s.CanUndoLastTask && !s.HasRunningTask;
        bool isWorking = s.HasRunningTask || s.Phase is "Thinking" or "Acting";

        double bx = pill.Right - 12;
        double cy = pill.Top + pill.Height / 2;
        void AddRight(string id, ButtonStyle style, string? label, Geometry? icon = null, double iconSize = 11, double iconStroke = 1.5, bool filled = false)
        {
            double w = 22, h = 22;
            if (label is not null)
            {
                var ft = Text(label, 10.8, LiquidSpec.SendArrow, Wpf.FontWeights.Medium);
                w = ft.Width + 16;
                h = 23;
            }
            var rect = new Rect(bx - w, cy - h / 2, w, h);
            bx -= w + 4;
            layout.Buttons.Insert(0, new LiquidButton
            {
                Id = id,
                Rect = rect,
                Style = style,
                Label = label,
                Icon = icon,
                IconSize = iconSize,
                IconStroke = iconStroke,
                IconFilled = filled,
                FontSize = 10.8
            });
        }

        AddRight("readySettings", ButtonStyle.CallCtrlSubtle, null, null, 16, LiquidIcons.CompactSettingsStrokeWidth);
        if (isError) AddRight("readyDismiss", ButtonStyle.CallCtrl, null, LiquidIcons.Dismiss, 11, LiquidIcons.DismissStrokeWidth);
        if (s.HasRunningTask || isRec || isPaused) AddRight("readyStop", ButtonStyle.CallCtrlHangup, null, LiquidIcons.StopSquare, 11, 0, filled: true);
        if (isPaused) AddRight("readyResume", ButtonStyle.MiniPillAccent, "Resume");

        double actionsLeft = layout.Buttons.Count > 0 ? bx + 4 : pill.Right - 12;
        double labelLeft = layout.MarkRect.Right + 9;
        layout.LabelRect = new Rect(labelLeft, pill.Top, Math.Max(0, actionsLeft - 9 - labelLeft), pill.Height);

        bool isListeningNow = s.Phase == "Listening" || s.IsTtsSpeaking || (s.IsSessionAwake && s.Phase == "Sleeping");
        layout.ShowWave = isListeningNow;
        layout.Label = isError
            ? (string.IsNullOrEmpty(s.ErrorPillLabel) ? "Error" : s.ErrorPillLabel!)
            : isPaused ? "Paused"
            : isUndo ? "Done · Undo"
            : isWorking ? (string.IsNullOrEmpty(s.StatusTitle) ? "Working…" : s.StatusTitle)
            : s.IsWakeListeningEnabled ? "Ask Benson…" : "Voice off";
        return layout;
    }

    private void UpdateInputBox()
    {
        if (_inputBox is null) return;
        if (_mode == LiquidUiMode.Capsule)
        {
            var layout = GetFrameLayout();
            var r = layout.InputRect;
            double alpha = Math.Clamp(layout.ContentAlpha, 0, 1);
            bool show = _typingMode || (r.Width > 8 && r.Height > 4 && alpha > 0.05);
            if (show)
            {
                WpfControls.Canvas.SetLeft(_inputBox, r.Left);
                WpfControls.Canvas.SetTop(_inputBox, r.Top);
                _inputBox.Width = Math.Max(1, r.Width);
                _inputBox.Height = Math.Max(1, r.Height);
                _inputBox.Opacity = alpha;
                if (_inputBox.Visibility != Wpf.Visibility.Visible) _inputBox.Visibility = Wpf.Visibility.Visible;
                if (_typingMode && IsActive && !_inputBox.IsKeyboardFocused)
                {
                    _inputBox.Focus();
                    WpfInput.Keyboard.Focus(_inputBox);
                }
                return;
            }
        }
        if (_inputBox.Visibility != Wpf.Visibility.Collapsed)
        {
            _inputBox.Visibility = Wpf.Visibility.Collapsed;
            if (_inputBox.IsKeyboardFocusWithin) WpfInput.Keyboard.ClearFocus();
        }
    }

    // ───────────────────────────── Rendering ─────────────────────────────

    internal void RenderSurface(WpfMedia.DrawingContext dc)
    {
        if (_disposed) return;
        try
        {
            var dpi = WpfMedia.VisualTreeHelper.GetDpi(_surface);
            if (dpi.PixelsPerDip > 0) _pixelsPerDip = dpi.PixelsPerDip;
        }
        catch { }

        var layout = GetFrameLayout();
        if (layout.Opacity <= 0.001 || layout.Pill.Width <= 0.5 || layout.Pill.Height <= 0.5) return;

        Color? tint = null;
        double tintStrength = Math.Clamp(_tintStr.Value, 0, 1);
        if (tintStrength > 0.002)
        {
            tint = Color.FromArgb(255,
                (byte)Math.Clamp(Math.Round(_tintR.Value * 255), 0, 255),
                (byte)Math.Clamp(Math.Round(_tintG.Value * 255), 0, 255),
                (byte)Math.Clamp(Math.Round(_tintB.Value * 255), 0, 255));
        }

        bool meniscus = false; // Clean floating liquid glass pill without permanent top stem
        LiquidGlassPainter.DrawGlass(dc, layout.Pill, layout.Radius, layout.Opacity, tint, tintStrength, meniscus, LiquidSpec.MeniscusWidth);

        if (layout.ContentAlpha <= 0.002) return;
        dc.PushOpacity(Math.Clamp(layout.ContentAlpha, 0, 1));
        switch (layout.Mode)
        {
            case LiquidUiMode.Capsule:
                RenderCapsule(dc, layout);
                break;
            case LiquidUiMode.ReadyPill:
                RenderReadyPill(dc, layout);
                break;
            case LiquidUiMode.Orb:
                RenderOrb(dc, layout);
                break;
        }
        dc.Pop();
    }

    private void RenderCapsule(WpfMedia.DrawingContext dc, FrameLayout layout)
    {
        var cap = layout.Capsule!;
        dc.PushClip(LiquidGlassPainter.RoundedRect(layout.Pill, layout.Radius));

        if (cap.Reply is { } reply)
        {
            var borderPen = new Pen(BrushOf(WithAlpha(LiquidSpec.White, 0.11)), 1);
            double by = reply.Box.Bottom - 0.5;
            dc.DrawLine(borderPen, new Point(reply.Box.Left, by), new Point(reply.Box.Right, by));
            if (reply.Header is { } header)
            {
                if (reply.StatusText is not null && reply.StatusTextRect is { } str)
                {
                    DrawStatusDot(dc, new Point(header.Left + 3, header.Top + header.Height / 2), 3);
                    dc.DrawText(reply.StatusText, new Point(str.Left, str.Top));
                }
                if (reply.ClearDrawings is { } cd) DrawButton(dc, cd);
            }
            if (reply.Messages.Count > 0)
            {
                dc.PushClip(new WpfMedia.RectangleGeometry(reply.ChatRect));
                foreach (var m in reply.Messages)
                {
                    if (m.Role == "user")
                    {
                        dc.DrawGeometry(BrushOf(WithAlpha(LiquidSpec.White, 0.13)), null, RoundedRectGeometry(m.BubbleRect, 13, 13, 4, 13));
                        dc.DrawText(m.Text, new Point(m.TextRect.Left, m.TextRect.Top));
                    }
                    else
                    {
                        dc.DrawText(m.Text, new Point(m.TextRect.Left, m.TextRect.Top));
                    }
                }
                dc.Pop();
            }
        }

        if (cap.Banner is { } banner)
        {
            dc.DrawGeometry(BrushOf(banner.Bg), new Pen(BrushOf(banner.Border), 1), LiquidGlassPainter.RoundedRect(banner.Rect, 10));
            DrawStatusDot(dc, new Point(banner.Rect.Left + 10 + 3, banner.Rect.Top + banner.Rect.Height / 2), 3);
            dc.DrawText(banner.Text, new Point(banner.TextRect.Left, banner.TextRect.Top));
            foreach (var b in banner.Buttons) DrawButton(dc, b);
        }

        if (cap.Confirm is { } confirm)
        {
            dc.DrawGeometry(
                BrushOf(WithAlpha(Rgb(0xFF, 0xB3, 0x40), 0.09)),
                new Pen(BrushOf(WithAlpha(Rgb(0xFF, 0xB3, 0x40), 0.42)), 1),
                LiquidGlassPainter.RoundedRect(confirm.Card, 14));
            dc.DrawText(confirm.Badge, new Point(confirm.BadgeRect.Left, confirm.BadgeRect.Top));
            DrawButton(dc, confirm.StopButton);
            dc.DrawText(confirm.Title, new Point(confirm.TitleRect.Left, confirm.TitleRect.Top));
            if (confirm.Message is not null)
                dc.DrawText(confirm.Message, new Point(confirm.MessageRect.Left, confirm.MessageRect.Top));
            if (confirm.DetailToggle is not null) DrawButton(dc, confirm.DetailToggle);
            if (confirm.Detail is not null && confirm.DetailBox is { } box)
            {
                dc.DrawGeometry(
                    BrushOf(WithAlpha(WpfMedia.Colors.Black, 0.45)),
                    new Pen(BrushOf(WithAlpha(LiquidSpec.White, 0.1)), 1),
                    LiquidGlassPainter.RoundedRect(box, 8));
                dc.PushClip(new WpfMedia.RectangleGeometry(confirm.DetailTextRect));
                dc.DrawText(confirm.Detail, new Point(confirm.DetailTextRect.Left, confirm.DetailTextRect.Top - confirm.DetailScrollOffset));
                dc.Pop();
            }
            DrawButton(dc, confirm.DenyButton);
            DrawButton(dc, confirm.AllowButton);
            if (confirm.VoiceHint is not null)
                dc.DrawText(confirm.VoiceHint, new Point(confirm.VoiceHintRect.Left, confirm.VoiceHintRect.Top));
        }

        if (!cap.HasText && cap.InputRect.Width > 4)
        {
            var ph = Text(cap.Placeholder, LiquidSpec.InputFontSize, LiquidSpec.Placeholder, Wpf.FontWeights.Medium);
            double py = cap.InputRect.Top + (cap.InputRect.Height - ph.Height) / 2;
            dc.DrawText(ph, new Point(cap.InputRect.Left, py));
        }
        foreach (var b in cap.ActionButtons) DrawButton(dc, b);

        var markRect = cap.MarkRect;
        if (_hoverId == "voice") markRect.Inflate(1, 1);
        LiquidIcons.DrawPointerMark(dc, markRect, _animator, BrushOf(PhaseColor(_snapshot)));

        dc.Pop();
    }

    private void RenderReadyPill(WpfMedia.DrawingContext dc, FrameLayout layout)
    {
        var rp = layout.ReadyPill!;
        dc.PushClip(LiquidGlassPainter.RoundedRect(layout.Pill, layout.Radius));

        var markRect = rp.MarkRect;
        if (_hoverId == "voice") markRect.Inflate(1, 1);
        LiquidIcons.DrawPointerMark(dc, markRect, _animator, BrushOf(PhaseColor(_snapshot)));

        if (rp.ShowWave)
        {
            double t = _clock.Elapsed.TotalSeconds;
            double lvl = Math.Clamp(_snapshot.VoiceLevel * 2.2, 0.18, 1.0);
            const double barW = 2.4, barGap = 2.8;
            double totalW = 7 * barW + 6 * barGap;
            double x0 = rp.LabelRect.Left + (rp.LabelRect.Width - totalW) / 2;
            double cy = rp.LabelRect.Top + rp.LabelRect.Height / 2;
            var brush = BrushOf(WithAlpha(LiquidSpec.White, 0.94));
            for (int i = 0; i < 7; i++)
            {
                double wave = 0.55 + 0.45 * Math.Sin(t * (7 + i * 1.3) + i * 0.9);
                double bar = Math.Clamp(wave * lvl, 0.18, 1.0);
                double h = 15 * bar;
                dc.DrawRoundedRectangle(brush, null, new Rect(x0 + i * (barW + barGap), cy - h / 2, barW, h), 1.2, 1.2);
            }
        }
        else if (rp.LabelRect.Width > 4)
        {
            var ft = Text(rp.Label, LiquidSpec.CompactLabelFontSize, WithAlpha(LiquidSpec.White, 0.88), Wpf.FontWeights.Medium,
                maxWidth: Math.Max(1, rp.LabelRect.Width), ellipsis: true);
            dc.DrawText(ft, new Point(rp.LabelRect.Left, rp.LabelRect.Top + (rp.LabelRect.Height - ft.Height) / 2));
        }

        foreach (var b in rp.Buttons) DrawButton(dc, b);
        dc.Pop();
    }

    private void RenderOrb(WpfMedia.DrawingContext dc, FrameLayout layout)
    {
        var markRect = layout.MarkRect;
        if (_hoverId == "orb") markRect.Inflate(1, 1);
        LiquidIcons.DrawPointerMark(dc, markRect, _animator, BrushOf(PhaseColor(_snapshot)));
    }

    private void DrawButton(WpfMedia.DrawingContext dc, LiquidButton b)
    {
        bool hover = _hoverId == b.Id;
        switch (b.Style)
        {
            case ButtonStyle.Icon:
            case ButtonStyle.IconSubtle:
            {
                Color c = hover ? LiquidSpec.IconHover : (b.Style == ButtonStyle.IconSubtle ? LiquidSpec.IconSubtle : LiquidSpec.Icon);
                var brush = BrushOf(c);
                if (b.Id == "settings")
                {
                    var box = new Rect(b.Rect.Left + (b.Rect.Width - 17) / 2, b.Rect.Top + (b.Rect.Height - 17) / 2, 17, 17);
                    LiquidIcons.DrawSettingsIcon(dc, box, brush, BrushOf(LiquidSpec.PillBackground), LiquidIcons.SettingsStrokeWidth);
                }
                else if (b.Icon is not null)
                {
                    double size = b.IconSize > 0 ? b.IconSize : 17;
                    var box = new Rect(b.Rect.Left + (b.Rect.Width - size) / 2, b.Rect.Top + (b.Rect.Height - size) / 2, size, size);
                    LiquidIcons.DrawIcon(dc, b.Icon, box, 20, b.IconStroke, brush, rotationDegrees: b.IconRotation);
                }
                break;
            }
            case ButtonStyle.Send:
            {
                var center = new Point(b.Rect.Left + b.Rect.Width / 2, b.Rect.Top + b.Rect.Height / 2);
                dc.DrawEllipse(BrushOf(hover ? Rgb(0xE6, 0xE6, 0xEA) : LiquidSpec.SendCircle), null, center, 13, 13);
                var arrowBox = new Rect(center.X - 6.5, center.Y - 6.5, 13, 13);
                LiquidIcons.DrawIcon(dc, LiquidIcons.Send, arrowBox, 16, LiquidIcons.SendStrokeWidth, BrushOf(LiquidSpec.SendArrow));
                break;
            }
            case ButtonStyle.MiniPill:
            case ButtonStyle.MiniPillAccent:
            case ButtonStyle.MiniPillDanger:
            {
                Color bg, border, fg;
                if (b.Style == ButtonStyle.MiniPillAccent)
                {
                    bg = hover ? Rgb(0xE8, 0xE8, 0xEC) : LiquidSpec.White;
                    border = LiquidSpec.White;
                    fg = LiquidSpec.SendArrow;
                }
                else if (b.Style == ButtonStyle.MiniPillDanger)
                {
                    bg = WithAlpha(Rgb(0xFF, 0x5A, 0x5F), hover ? 0.28 : 0.20);
                    border = WithAlpha(Rgb(0xFF, 0x5A, 0x5F), 0.45);
                    fg = Rgb(0xFF, 0xD4, 0xD6);
                }
                else
                {
                    bg = WithAlpha(LiquidSpec.White, hover ? 0.16 : 0.07);
                    border = WithAlpha(LiquidSpec.White, 0.14);
                    fg = LiquidSpec.Text;
                }
                DrawPillButton(dc, b.Rect, b.Rect.Height / 2, bg, border, fg, b.Label, b.Icon, b.IconSize, b.IconStroke, b.IconFilled, b.FontSize);
                break;
            }
            case ButtonStyle.CallCtrl:
            case ButtonStyle.CallCtrlSubtle:
            case ButtonStyle.CallCtrlHangup:
            {
                Color bg, border, fg;
                if (b.Style == ButtonStyle.CallCtrlHangup)
                {
                    bg = hover ? Rgb(0xFF, 0x45, 0x3A) : WithAlpha(Rgb(0xFF, 0x3B, 0x30), 0.86);
                    border = WithAlpha(Rgb(0xFF, 0x6E, 0x64), 0.5);
                    fg = LiquidSpec.White;
                }
                else if (b.Style == ButtonStyle.CallCtrlSubtle)
                {
                    bg = hover ? WithAlpha(LiquidSpec.White, 0.12) : WithAlpha(LiquidSpec.White, 0);
                    border = WithAlpha(LiquidSpec.White, 0);
                    fg = hover ? LiquidSpec.White : WithAlpha(LiquidSpec.White, 0.52);
                }
                else
                {
                    bg = WithAlpha(LiquidSpec.White, hover ? 0.18 : 0.08);
                    border = WithAlpha(LiquidSpec.White, 0.14);
                    fg = WithAlpha(LiquidSpec.White, 0.88);
                }
                var center = new Point(b.Rect.Left + b.Rect.Width / 2, b.Rect.Top + b.Rect.Height / 2);
                double r = Math.Min(b.Rect.Width, b.Rect.Height) / 2;
                if (bg.A > 0)
                    dc.DrawEllipse(BrushOf(bg), border.A > 0 ? new Pen(BrushOf(border), 1) : null, center, Math.Max(0, r - 0.5), Math.Max(0, r - 0.5));
                if (b.Id == "readySettings")
                {
                    var box = new Rect(center.X - 8, center.Y - 8, 16, 16);
                    LiquidIcons.DrawCompactSettingsIcon(dc, box, BrushOf(fg), BrushOf(LiquidSpec.PillBackground), LiquidIcons.CompactSettingsStrokeWidth);
                }
                else if (b.Icon is not null)
                {
                    double size = b.IconSize > 0 ? b.IconSize : 11;
                    var box = new Rect(center.X - size / 2, center.Y - size / 2, size, size);
                    LiquidIcons.DrawIcon(dc, b.Icon, box, 16, b.IconStroke, BrushOf(fg), filled: b.IconFilled);
                }
                break;
            }
            case ButtonStyle.GlassSecondary:
            case ButtonStyle.GlassPrimary:
            {
                bool primary = b.Style == ButtonStyle.GlassPrimary;
                Color bg = primary ? (hover ? Rgb(0xE8, 0xE8, 0xEC) : LiquidSpec.White) : WithAlpha(LiquidSpec.White, hover ? 0.15 : 0.07);
                Color border = primary ? LiquidSpec.White : WithAlpha(LiquidSpec.White, 0.14);
                Color fg = primary ? LiquidSpec.SendArrow : LiquidSpec.Text;
                dc.DrawGeometry(BrushOf(bg), new Pen(BrushOf(border), 1), LiquidGlassPainter.RoundedRect(b.Rect, 8));
                DrawCenteredText(dc, b.Label ?? string.Empty, b.Rect, b.FontSize > 0 ? b.FontSize : 11.8, fg, Wpf.FontWeights.SemiBold);
                break;
            }
            case ButtonStyle.Chip:
            {
                Color bg = WithAlpha(LiquidSpec.White, hover ? 0.14 : 0.06);
                Color border = WithAlpha(LiquidSpec.White, 0.14);
                Color fg = hover ? LiquidSpec.White : WithAlpha(LiquidSpec.White, 0.78);
                dc.DrawGeometry(BrushOf(bg), new Pen(BrushOf(border), 1), LiquidGlassPainter.RoundedRect(b.Rect, b.Rect.Height / 2));
                DrawCenteredText(dc, b.Label ?? string.Empty, b.Rect, b.FontSize > 0 ? b.FontSize : 10.6, fg, Wpf.FontWeights.Normal);
                break;
            }
            case ButtonStyle.TextLink:
            {
                Color fg = hover ? LiquidSpec.White : WithAlpha(LiquidSpec.White, 0.82);
                var ft = Text(b.Label ?? string.Empty, b.FontSize > 0 ? b.FontSize : 11.5, fg, Wpf.FontWeights.Normal);
                var origin = new Point(b.Rect.Left, b.Rect.Top + 2);
                dc.DrawText(ft, origin);
                double uy = origin.Y + ft.Height - 1.5;
                dc.DrawLine(new Pen(BrushOf(fg), 1), new Point(origin.X, uy), new Point(origin.X + ft.Width, uy));
                break;
            }
        }
    }

    private void DrawPillButton(WpfMedia.DrawingContext dc, Rect rect, double radius, Color bg, Color border, Color fg, string? label, Geometry? icon, double iconSize, double iconStroke, bool iconFilled, double fontSize)
    {
        dc.DrawGeometry(BrushOf(bg), new Pen(BrushOf(border), 1), LiquidGlassPainter.RoundedRect(rect, radius));
        if (label is not null)
        {
            DrawCenteredText(dc, label, rect, fontSize > 0 ? fontSize : 10.8, fg, Wpf.FontWeights.Medium);
        }
        else if (icon is not null)
        {
            double size = iconSize > 0 ? iconSize : 11;
            var box = new Rect(rect.Left + (rect.Width - size) / 2, rect.Top + (rect.Height - size) / 2, size, size);
            LiquidIcons.DrawIcon(dc, icon, box, 16, iconStroke, BrushOf(fg), filled: iconFilled);
        }
    }

    private void DrawCenteredText(WpfMedia.DrawingContext dc, string text, Rect rect, double size, Color color, Wpf.FontWeight weight)
    {
        if (text.Length == 0) return;
        var ft = Text(text, size, color, weight);
        dc.DrawText(ft, new Point(rect.Left + (rect.Width - ft.Width) / 2, rect.Top + (rect.Height - ft.Height) / 2));
    }

    private void DrawStatusDot(WpfMedia.DrawingContext dc, Point center, double radius)
    {
        double t = _clock.Elapsed.TotalSeconds;
        double s = 0.5 + 0.5 * Math.Sin(t * (2 * Math.PI / 1.05) - Math.PI / 2);
        double opacity = 0.35 + 0.65 * s;
        double scale = 0.85 + 0.30 * s;
        dc.PushOpacity(opacity);
        dc.DrawEllipse(BrushOf(PhaseColor(_snapshot)), null, center, radius * scale, radius * scale);
        dc.Pop();
    }

    // ───────────────────────────── Helpers ─────────────────────────────

    private static Color PhaseColor(LiquidSnapshot s)
    {
        string phase = s.Phase ?? "Sleeping";
        bool err = phase == "Error" || (!string.IsNullOrEmpty(s.ErrorPillLabel) && phase == "Sleeping");
        if (err) return LiquidSpec.TintRed;
        bool paused = s.PausedByUserTakeover || phase == "Paused";
        if (s.PendingConfirmation is not null || paused) return LiquidSpec.TintAmber;
        return Rgb(0xF4, 0xF4, 0xF6);
    }

    private static Color Rgb(byte r, byte g, byte b, byte a = 255) => Color.FromArgb(a, r, g, b);

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), color.R, color.G, color.B);

    private static WpfMedia.SolidColorBrush BrushOf(Color c)
    {
        uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        if (!BrushCache.TryGetValue(key, out var brush))
        {
            brush = new WpfMedia.SolidColorBrush(c);
            brush.Freeze();
            BrushCache[key] = brush;
        }
        return brush;
    }

    private FormattedText Text(
        string text,
        double size,
        Color color,
        Wpf.FontWeight weight,
        bool italic = false,
        bool mono = false,
        double? maxWidth = null,
        int? maxLines = null,
        bool ellipsis = false,
        double? lineHeight = null)
    {
        Typeface tf;
        if (mono) tf = MonoNormal;
        else if (italic) tf = UiItalic;
        else if (weight == Wpf.FontWeights.SemiBold || weight == Wpf.FontWeights.Bold) tf = UiSemiBold;
        else if (weight == Wpf.FontWeights.Medium) tf = UiMedium;
        else tf = UiNormal;

        double ppd = _pixelsPerDip > 0 ? _pixelsPerDip : 1.0;
        var ft = new FormattedText(text ?? string.Empty, CultureInfo.CurrentUICulture, Wpf.FlowDirection.LeftToRight, tf, size, BrushOf(color), ppd);
        if (maxWidth.HasValue) ft.MaxTextWidth = Math.Max(1, maxWidth.Value);
        if (maxLines.HasValue)
        {
            ft.MaxLineCount = maxLines.Value;
            ft.Trimming = Wpf.TextTrimming.CharacterEllipsis;
        }
        else if (ellipsis)
        {
            ft.MaxLineCount = 1;
            ft.Trimming = Wpf.TextTrimming.CharacterEllipsis;
        }
        if (lineHeight.HasValue)
            ft.LineHeight = lineHeight.Value;
        return ft;
    }

    private static Geometry RoundedRectGeometry(Rect r, double tl, double tr, double br, double bl)
    {
        double max = Math.Min(r.Width, r.Height) / 2;
        tl = Math.Clamp(tl, 0, max);
        tr = Math.Clamp(tr, 0, max);
        br = Math.Clamp(br, 0, max);
        bl = Math.Clamp(bl, 0, max);
        var g = new WpfMedia.StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(r.Left + tl, r.Top), true, true);
            ctx.LineTo(new Point(r.Right - tr, r.Top), true, false);
            if (tr > 0) ctx.ArcTo(new Point(r.Right, r.Top + tr), new Size(tr, tr), 0, false, WpfMedia.SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r.Right, r.Bottom - br), true, false);
            if (br > 0) ctx.ArcTo(new Point(r.Right - br, r.Bottom), new Size(br, br), 0, false, WpfMedia.SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r.Left + bl, r.Bottom), true, false);
            if (bl > 0) ctx.ArcTo(new Point(r.Left, r.Bottom - bl), new Size(bl, bl), 0, false, WpfMedia.SweepDirection.Clockwise, true, false);
            ctx.LineTo(new Point(r.Left, r.Top + tl), true, false);
            if (tl > 0) ctx.ArcTo(new Point(r.Left + tl, r.Top), new Size(tl, tl), 0, false, WpfMedia.SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}
