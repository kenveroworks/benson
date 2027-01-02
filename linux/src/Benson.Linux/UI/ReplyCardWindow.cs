using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>
/// Benson's spoken and written replies: a card under the top bar that streams the reply as it arrives,
/// pauses its auto-hide while hovered, moves long answers on as they are read, and offers the reply's one-click action.
/// </summary>
internal sealed class ReplyCardWindow : Window
{
    private const double CardWidth = 360;
    private readonly AppState _state;
    private readonly Func<RectD?> _barRect;
    private readonly Border _card;
    private readonly TextBlock _text;
    private readonly Border _tipLine;
    private readonly TextBlock _tip;
    private readonly Button _action;
    private readonly Button _copy;
    private readonly Button _close;
    private readonly ScrollViewer _scroll;
    private readonly ReadingScroll _reading = new();
    private readonly ReplyHold _hold = new();
    private readonly DispatcherTimer _readingTimer;
    private long _lastStep;
    private string _shown = string.Empty;
    private bool _disposed;

    public ReplyCardWindow(AppState state, Func<RectD?> barRect, Action<string> copyToClipboard)
    {
        _state = state;
        _barRect = barRect;
        Title = "Benson Reply";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        SizeToContent = SizeToContent.Height;
        Width = CardWidth + 24;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;

        _text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 19 };
        // A hint stands small under the text (AppState.ReplyTip).
        _tip = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 17, Opacity = 0.62, Margin = new Thickness(0, 8, 0, 0) };
        _tipLine = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 10, 0, 0), Child = _tip, IsVisible = false };
        _action = UiKit.Button("Open", () =>
        {
            var a = _state.ReplyAction;
            _state.DismissReply();
            a?.Invoke();
        }, primary: true);
        _copy = UiKit.Button("Copy", () => copyToClipboard(_state.ReplyText ?? string.Empty));
        _close = UiKit.Button("Close", () => _state.DismissReply());
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _copy, _action, _close }
        };
        _scroll = new ScrollViewer { MaxHeight = 320, Content = _text, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        _card = new Border
        {
            Width = CardWidth,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(12),
            Child = new StackPanel
            {
                Children =
                {
                    _scroll,
                    _tipLine,
                    buttons
                }
            }
        };
        _card.PointerEntered += (_, e) => { var at = this.PointToScreen(e.GetPosition(this)); _hold.Entered(at.X, at.Y); };
        _card.PointerMoved += (_, e) =>
        {
            var at = this.PointToScreen(e.GetPosition(this));
            if (_hold.Moved(at.X, at.Y)) _state.SetReplyHoverPaused(true);
        };
        _card.PointerExited += (_, _) => { _hold.Left(); _state.SetReplyHoverPaused(false); };
        _readingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _readingTimer.Tick += (_, _) => MoveOn();
        Content = _card;
        Closing += (_, e) => { if (!_disposed) e.Cancel = true; };
        WindowHints.SetWindowType(this, "NOTIFICATION");
        WindowHints.TakeKeyboard(this, false);
        WindowHints.KeepOnEveryDesktop(this);
        _state.PropertyChanged += OnStateChanged;
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.ReplyText):
            case nameof(AppState.TopBarPlace):
            case nameof(AppState.IsReplyOnlySpoken):
            case nameof(AppState.IsReplyStreaming):
            case nameof(AppState.ReplyUseLightSurface):
            case nameof(AppState.IsReplyError):
            case nameof(AppState.ReplyActionLabel):
            case nameof(AppState.ReplyTip):
            case nameof(AppState.PendingConfirmation):
            case nameof(AppState.AnsweredQuestion):
                Dispatcher.UIThread.Post(Sync);
                break;
        }
    }

    public void Sync()
    {
        if (_disposed) return;
        string? text = _state.QuestionOnScreen is null ? _state.ReplyCardText : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            _readingTimer.Stop();
            _shown = string.Empty;
            if (IsVisible) { _hold.Left(); Hide(); }
            _state.SetReplyHoverPaused(false);
            return;
        }
        ReadFrom(text);
        bool light = _state.ReplyUseLightSurface;
        _card.Background = light ? UiKit.Hex("#F7FAFAFC") : UiKit.Hex("#F2121317");
        _card.BorderBrush = _state.IsReplyError ? UiKit.ErrorBorder : light ? UiKit.Hex("#22000000") : UiKit.Hairline;
        _text.Foreground = light ? UiKit.Hex("#FF15161A") : UiKit.White;
        // The theme colours a button under the pointer, so it has to know which card it is on.
        RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        foreach (var button in (Button[])[_copy, _close])
        {
            button.Foreground = _text.Foreground;
            button.Background = UiKit.Hex(light ? "#14000000" : "#22FFFFFF");
        }
        Write(ReplyMarkup.Parse(text.Trim() + (_state.IsReplyStreaming ? " \u2026" : string.Empty)));
        _tip.Text = _state.ReplyTip;
        _tip.Foreground = _text.Foreground;
        _tipLine.BorderBrush = UiKit.Hex(light ? "#24000000" : "#24FFFFFF");
        _tipLine.IsVisible = _state.ReplyTip is not null;
        _action.IsVisible = !string.IsNullOrWhiteSpace(_state.ReplyActionLabel) && _state.ReplyAction is not null;
        if (_action.IsVisible) _action.Content = _state.ReplyActionLabel;
        _copy.IsVisible = !_state.IsReplyStreaming;
        Place();
        if (!IsVisible) Show();
    }

    private void Write(IReadOnlyList<ReplyRun> runs)
    {
        _text.Inlines?.Clear();
        if (_text.Inlines is not { } inlines || runs is [{ Look: ReplyLook.Plain }])
        {
            _text.Text = ReplyMarkup.Plain(runs);
            return;
        }
        // Text that is still there would be put in front of the first of them.
        _text.Text = null;
        foreach (var run in runs)
        {
            var words = new Run(run.Text);
            if (run.Look.HasFlag(ReplyLook.Bold)) words.FontWeight = FontWeight.Bold;
            if (run.Look.HasFlag(ReplyLook.Italic)) words.FontStyle = FontStyle.Italic;
            if (run.Look.HasFlag(ReplyLook.Code)) words.FontFamily = new FontFamily("monospace");
            if (run.Look.HasFlag(ReplyLook.Struck)) words.TextDecorations = TextDecorations.Strikethrough;
            inlines.Add(words);
        }
    }

    /// <summary>Another reply starts at its beginning. One that is still coming in goes on where it is.</summary>
    private void ReadFrom(string text)
    {
        if (text == _shown) return;
        bool isContinuation = _shown.Length > 0 && (text.StartsWith(_shown, StringComparison.Ordinal) || _shown.StartsWith(text, StringComparison.Ordinal));
        _shown = text;
        _reading.SecondsToRead = ReadingTime.Seconds(text);
        if (isContinuation) return;
        _placed = null;
        _scroll.Offset = default;
        _reading.Restart();
        _lastStep = Stopwatch.GetTimestamp();
        _readingTimer.Start();
    }

    private void MoveOn()
    {
        double passed = Stopwatch.GetElapsedTime(_lastStep).TotalSeconds;
        _lastStep = Stopwatch.GetTimestamp();
        if (_reading.Step(passed, _scroll.Offset.Y, _scroll.Extent.Height, _scroll.Viewport.Height, _card.IsPointerOver) is { } down)
            _scroll.Offset = new Vector(0, down);
    }

    // Above the bar it grows upwards, so it is placed again whenever its height changes.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible && (_state?.TopBarPlace is { OpensAbove: true } || InkAreas().Count > 0)) Place();
    }

    /// <summary>The room that the ink on screen takes, in the pixels of the whole desktop.</summary>
    public Func<IReadOnlyList<RectD>> InkAreas { get; set; } = () => [];
    /// <summary>Where this reply was placed last.</summary>
    private RectD? _placed;

    /// <summary>The ink is another: the card goes where there is none.</summary>
    public void KeepOffInk()
    {
        if (IsVisible) Place();
    }

    private void Place()
    {
        if (_state.TopBarPlace is not { } place) return;
        double scale = place.Screen.Scale;
        var work = place.Screen.WorkArea;
        double width = (CardWidth + 24) * scale;
        double x = place.Bar.MidX - width / 2;
        // Without the bar, the card takes its place.
        double beside = _barRect() is null ? -place.Bar.Height : 6 * scale;
        double y = place.OpensAbove ? place.WithList.Top - beside - ClientSize.Height * scale : place.WithList.Bottom + beside;
        x = Math.Clamp(x, work.X, Math.Max(work.X, work.Right - width));
        // It is where people look for it, unless there is ink.
        var card = new RectD(x, y, width, ClientSize.Height * scale);
        if (InkAreas() is { Count: > 0 } ink)
        {
            (x, y) = InkRoom.Near(card, [.. ink, place.WithList], work, _placed);
            card = card with { X = x, Y = y };
        }
        _placed = card;
        var target = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
        if (Position != target) Position = target;
    }

    public RectD? ScreenRect()
    {
        if (!IsVisible) return null;
        double scale = _state.TopBarPlace?.Screen.Scale ?? 1.0;
        return new RectD(Position.X, Position.Y, ClientSize.Width * scale, ClientSize.Height * scale);
    }

    public void DisposeCard()
    {
        _disposed = true;
        _readingTimer.Stop();
        _state.PropertyChanged -= OnStateChanged;
        try { Close(); } catch { }
    }
}
