using System.ComponentModel;
using Benson.Core.Abstractions;
using Benson.Core.Errands;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Windows.Web;
using Wpf = System.Windows;
using WpfAnimation = System.Windows.Media.Animation;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfPrimitives = System.Windows.Controls.Primitives;
using WpfShapes = System.Windows.Shapes;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>What the cards need from the rest of the app.</summary>
internal sealed record ErrandCardMeans
{
    /// <summary>Opens its page in a window for the user's own hand.</summary>
    public required Action<Errand> OpenPage { get; init; }
    public required Action ClosePage { get; init; }
    public required Action<string> Copy { get; init; }
}

/// <summary>
/// The background tasks in a corner of the screen: the page of one of them, small and live, and a line for each other one.
/// The user puts them where they like, in the size they like, as a line or over the whole screen. They never take the
/// keyboard by themselves. <see cref="ErrandCards"/> decides, this draws. The same as on Linux.
/// </summary>
internal sealed class ErrandCardWindow : Wpf.Window
{
    private const double LineHeight = 34, MostWords = 150, WordsWhenFull = 640, Gap = 6;
    private static readonly WpfMedia.Brush Soft = WpfHelpers.TextSecondaryBrush, Told = WpfHelpers.Freeze(WpfHelpers.HexBrush("#F2FFFFFF")), Faint = WpfHelpers.Freeze(WpfHelpers.HexBrush("#80FFFFFF")),
        Edge = WpfHelpers.Freeze(WpfHelpers.HexBrush("#21FFFFFF")), Stage = WpfHelpers.Freeze(WpfHelpers.HexBrush("#FF1F1F1F")), Quiet = WpfHelpers.Freeze(WpfHelpers.HexBrush("#29FFFFFF"));

    private readonly AppState _state;
    private readonly ErrandDesk _desk;
    private readonly ErrandCardMeans _means;
    private readonly ErrandCards _cards;
    private readonly WpfThreading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly WpfThreading.DispatcherTimer _camera = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>What a click does there. A press that moves is no click.</summary>
    private readonly Dictionary<Wpf.FrameworkElement, Action> _clicks = [];
    /// <summary>What changes while a card stands: the words and the clocks.</summary>
    private readonly List<Action<DateTimeOffset>> _live = [];
    private readonly WpfMedia.ImageBrush _picture = new() { Stretch = WpfMedia.Stretch.UniformToFill };
    private string _shown = string.Empty;
    private int _isSyncing, _dodges;
    private Wpf.FrameworkElement? _stack, _screen;
    private Guid? _pictured;
    private bool _isTaking, _isGone, _takesKeyboard;
    /// <summary>The screen in use when the cards came up, for as long as the user has not put them anywhere.</summary>
    private string? _home;
    private Hand? _hand;

    /// <summary>The user has hold of the cards.</summary>
    private sealed class Hand(PointD start, RectD window, ErrandEdge edge, Action? click)
    {
        public PointD Start => start;
        public RectD Window => window;
        public ErrandEdge Edge => edge;
        public Action? Click => click;
        public bool HasMoved { get; set; }
        public bool IsPulling { get; set; }
    }

    public ErrandCardWindow(AppState state, ErrandDesk desk, ErrandCardMeans means)
    {
        (_state, _desk, _means) = (state, desk, means);
        _cards = new ErrandCards(state.BackgroundTaskCard, spot => state.BackgroundTaskCard = spot);
        Title = "Background tasks";
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        SizeToContent = Wpf.SizeToContent.WidthAndHeight;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.WhiteBrush;
        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
        // It may show a page where the user is signed in, and that is not for the AI's pictures of the screen.
        WpfHelpers.SetStealthExcludeFromCapture(this, true);
        Closing += (_, e) => { if (!_isGone) e.Cancel = true; };
        Deactivated += (_, _) => LeaveFull();
        // It grows and shrinks with what it says, and only its far side moves then.
        SizeChanged += (_, _) => Place();
        PreviewMouseLeftButtonDown += OnPressed;
        PreviewMouseMove += OnMoved;
        PreviewMouseLeftButtonUp += OnReleased;
        LostMouseCapture += (_, _) => PutDown();
        PreviewKeyDown += (_, e) => { if (e.Key == WpfInput.Key.Escape && LeaveFull()) e.Handled = true; };
        _clock.Tick += (_, _) => SayAgain();
        _camera.Tick += (_, _) => _ = TakePictureAsync();
        _desk.Changed += OnChanged;
        _state.PropertyChanged += OnStateChanged;
    }

    /// <summary>One after the other, however many changes come in at once, and on this thread.</summary>
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _isSyncing, 1) == 0) Dispatcher.BeginInvoke(Sync);
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Benson does something on the screen itself.
        if (e.PropertyName == nameof(AppState.Phase) && _state.Phase == JarvisPhase.Acting) Dispatcher.BeginInvoke(() => LeaveFull());
    }

    public void Sync()
    {
        Interlocked.Exchange(ref _isSyncing, 0);
        if (_isGone) return;
        var errands = _desk.Errands;
        if (errands.Count == 0)
        {
            _clock.Stop();
            _camera.Stop();
            LeaveFull();
            _cards.Empty();
            (_shown, _home, _pictured) = (string.Empty, null, null);
            if (IsVisible) Hide();
            return;
        }
        _cards.Asks(_desk.Question);
        string look = Look(errands);
        if (look != _shown)
        {
            _shown = look;
            Draw(errands);
        }
        SayAgain();
        if (!IsVisible)
        {
            _home = InUse()?.Key;
            Show();
        }
        Place();
        _clock.Start();
        _camera.Start();
        _ = TakePictureAsync();
    }

    /// <summary>What the cards are made of. While that stays, only the words in them change, so nobody loses an answer they are typing.</summary>
    private string Look(IReadOnlyList<Errand> errands) => string.Join('|',
        errands.Select(static e => (e, e.State)).Select(static one => $"{one.e.Id} {one.State.Is} {System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(one.State)}")
            .Append($"{_desk.Front?.Id} {_desk.Opened?.Id} {_cards.Shape} {_cards.IsTop} {_cards.Corner(errands.Count)?.Lines} {_cards.Width >= ErrandCards.WidthForClock}"));

    // ---------------- drawing ----------------

    private void Draw(IReadOnlyList<Errand> errands)
    {
        _clicks.Clear();
        _live.Clear();
        (_stack, _screen) = (null, null);
        var front = _desk.Front ?? errands[^1];
        bool isFull = _cards.Shape == ErrandCardShape.Full;
        var others = errands.Where(e => e != front).ToList();
        // Only a field to type in needs the keyboard, and only once the user clicks in it.
        _takesKeyboard = isFull || (_cards.Shape != ErrandCardShape.Folded && front.State is { Is: ErrandState.Kind.Asking, IsYesNo: false });
        SetStyles();
        if (_cards.Shape == ErrandCardShape.Folded)
        {
            Content = Column([.. errands.Select(e => Line(e, holdsPicture: e == front))], ErrandCards.LineWidth);
            return;
        }
        if (isFull)
        {
            var row = Row(8, [.. others.Select(e => { var line = Line(e); line.Width = ErrandCards.LineWidth; return line; })]);
            row.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
            row.Margin = new Wpf.Thickness(0, 14, 0, 0);
            var words = Words(front, isFull);
            words.Margin = new Wpf.Thickness(0, 14, 0, 0);
            var all = new WpfControls.Grid { Margin = new Wpf.Thickness(20, 28, 20, 20) };
            foreach (var height in new[] { new Wpf.GridLength(1, Wpf.GridUnitType.Star), Wpf.GridLength.Auto, Wpf.GridLength.Auto }) all.RowDefinitions.Add(new() { Height = height });
            Add(all, Picture(front, isFull), row: 0);
            Add(all, words, row: 1);
            Add(all, row, row: 2);
            Content = new WpfControls.Border { Background = WpfHelpers.BlackBrush, Child = all };
            return;
        }
        var card = new WpfControls.Border
        {
            Background = WpfHelpers.BlackBrush, CornerRadius = new Wpf.CornerRadius(18), BorderBrush = Edge, BorderThickness = new Wpf.Thickness(1),
            Child = new WpfControls.StackPanel { Children = { Picture(front, isFull), Words(front, isFull) } }
        };
        List<Wpf.FrameworkElement> parts = [.. others.Select(e => Line(e))];
        parts.Insert(_cards.IsTop ? 0 : parts.Count, _cards.Corner(errands.Count) is { } corner ? new WpfControls.Grid { Children = { card, Mark(corner, "#59000000", 5), Mark(corner, "#BFFFFFFF", 2.5) } } : card);
        Content = _stack = Column(parts, _cards.Width);
        Widen();
    }

    /// <summary>Drawn twice, because the page behind it can be white.</summary>
    private static WpfShapes.Path Mark(ErrandCorner corner, string color, double thickness) => new()
    {
        Data = WpfMedia.Geometry.Parse(corner.Lines), Stroke = WpfHelpers.HexBrush(color), StrokeThickness = thickness, Width = ErrandCorner.Size, Height = ErrandCorner.Size,
        StrokeStartLineCap = WpfMedia.PenLineCap.Round, StrokeEndLineCap = WpfMedia.PenLineCap.Round, IsHitTestVisible = false,
        HorizontalAlignment = corner.IsLeft ? Wpf.HorizontalAlignment.Left : Wpf.HorizontalAlignment.Right, VerticalAlignment = corner.IsTop ? Wpf.VerticalAlignment.Top : Wpf.VerticalAlignment.Bottom
    };

    private void Widen()
    {
        if (_stack is not null) _stack.Width = _cards.Width;
        if (_screen is not null) _screen.Height = Math.Round(_cards.Width / ErrandCards.Ratio);
    }

    private static WpfControls.StackPanel Column(IReadOnlyList<Wpf.FrameworkElement> parts, double width)
    {
        var column = new WpfControls.StackPanel { Width = width };
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) parts[i].Margin = new Wpf.Thickness(0, Gap, 0, 0);
            column.Children.Add(parts[i]);
        }
        return column;
    }

    private static WpfControls.StackPanel Row(double gap, params Wpf.FrameworkElement[] parts)
    {
        var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) parts[i].Margin = new Wpf.Thickness(gap, 0, 0, 0);
            row.Children.Add(parts[i]);
        }
        return row;
    }

    private static void Add(WpfControls.Grid grid, Wpf.FrameworkElement part, int row = 0, int column = 0, double gap = 0)
    {
        WpfControls.Grid.SetRow(part, row);
        WpfControls.Grid.SetColumn(part, column);
        if (gap > 0) part.Margin = new Wpf.Thickness(gap, 0, 0, 0);
        grid.Children.Add(part);
    }

    private static WpfControls.Grid Columns(params Wpf.GridLength[] widths)
    {
        var grid = new WpfControls.Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new() { Width = width });
        return grid;
    }

    private static readonly Wpf.GridLength Rest = new(1, Wpf.GridUnitType.Star);

    private static WpfControls.TextBlock Text(string words, double size, WpfMedia.Brush? color = null, bool isBold = false) => new()
    {
        Text = words, FontSize = size, Foreground = color ?? WpfHelpers.WhiteBrush, FontWeight = isBold ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Normal,
        TextTrimming = Wpf.TextTrimming.CharacterEllipsis, VerticalAlignment = Wpf.VerticalAlignment.Center
    };

    /// <summary>The page, small and live. Only a picture of it.</summary>
    private Wpf.FrameworkElement Picture(Errand errand, bool isFull)
    {
        // A picture has no corners cut off, a brush has.
        var pane = new WpfControls.Border();
        var screen = new WpfControls.Border { Background = Stage, Child = pane, Cursor = WpfInput.Cursors.Hand };
        screen.CornerRadius = pane.CornerRadius = isFull ? new Wpf.CornerRadius(12) : new Wpf.CornerRadius(17, 17, 0, 0);
        if (_desk.Opened == errand)
        {
            var words = Text(ErrandFace.OpenInItsWindow, 13, Soft);
            words.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
            pane.Child = words;
        }
        else
        {
            if (_pictured != errand.Id) _picture.ImageSource = null;
            pane.Background = _picture;
        }
        screen.ToolTip = ErrandFace.PageHelp;
        WpfAutomation.AutomationProperties.SetName(screen, ErrandFace.Of(errand, DateTimeOffset.Now).OpenLabel);
        _clicks[screen] = () => OpenPage(errand);
        if (!isFull) return _screen = screen;
        (screen.Width, screen.Height) = (ErrandPage.Width, ErrandPage.Height);
        return new WpfControls.Viewbox { Stretch = WpfMedia.Stretch.Uniform, Child = screen };
    }

    private WpfControls.Border Words(Errand errand, bool isFull)
    {
        var face = ErrandFace.Of(errand, DateTimeOffset.Now);
        var clock = Text(face.Clock, 11, Faint);
        clock.Visibility = isFull || _cards.Width >= ErrandCards.WidthForClock ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        var buttons = Row(2,
            Small("M 0,5 L 10,5", ErrandFace.FoldHelp, Fold),
            Small(isFull ? "M 6,0 L 6,4 L 10,4 M 4,10 L 4,6 L 0,6" : "M 6,0 L 10,0 L 10,4 M 4,10 L 0,10 L 0,6", isFull ? ErrandFace.LeaveFullHelp : ErrandFace.FullHelp, ToggleFull),
            Small("M 0,0 L 10,10 M 10,0 L 0,10", face.CloseHelp, () => _desk.Close(errand)));
        var head = Columns(Wpf.GridLength.Auto, Rest, Wpf.GridLength.Auto, Wpf.GridLength.Auto);
        Add(head, Sign(face.State));
        Add(head, Text(face.Name, 13, isBold: true), column: 1, gap: 7);
        Add(head, clock, column: 2, gap: 7);
        Add(head, buttons, column: 3, gap: 7);

        var said = new WpfControls.TextBlock { Foreground = face.IsTold ? Told : Soft, FontSize = 13, LineHeight = 18.5, TextWrapping = Wpf.TextWrapping.Wrap };
        _live.Add(now =>
        {
            var current = ErrandFace.Of(errand, now);
            (said.Text, clock.Text) = (current.Words, current.Clock);
        });
        var all = new WpfControls.StackPanel
        {
            Children =
            {
                head,
                new WpfControls.ScrollViewer { MaxHeight = MostWords, Content = said, VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto, Margin = new Wpf.Thickness(0, 8, 0, 0), Focusable = false }
            }
        };
        if (Controls(errand, face.State) is { } controls)
        {
            controls.Margin = new Wpf.Thickness(0, 8, 0, 0);
            all.Children.Add(controls);
        }
        // A press anywhere in here takes hold of the card.
        return new WpfControls.Border
        {
            Background = WpfHelpers.TransparentBrush, Child = all, MaxWidth = isFull ? WordsWhenFull : double.PositiveInfinity, Padding = isFull ? default : new Wpf.Thickness(14, 10, 14, 13)
        };
    }

    private Wpf.FrameworkElement? Controls(Errand errand, ErrandState state)
    {
        switch (state)
        {
            case { Is: ErrandState.Kind.Asking, IsYesNo: true }:
                // Not before it can have been read. The question they answer is the one that stands here.
                bool isReady = false;
                var yes = Button(ErrandFace.Yes, () => { if (isReady) errand.Reply(Errand.Yes, state); }, isPrimary: true);
                yes.Opacity = 0.6;
                var soon = new WpfThreading.DispatcherTimer { Interval = ErrandCards.BeforeYes };
                soon.Tick += (_, _) =>
                {
                    soon.Stop();
                    (isReady, yes.Opacity) = (true, 1);
                };
                soon.Start();
                return Row(8, Button(ErrandFace.No, () => errand.Reply(string.Empty, state)), yes);
            case { Is: ErrandState.Kind.Asking }:
                var (field, answer, _) = WpfHelpers.MakeDarkTextBox(ErrandFace.AnswerHint, fontSize: 13, height: 28);
                WpfAutomation.AutomationProperties.SetName(answer, ErrandFace.AnswerHint);
                var send = Button(ErrandFace.AnswerButton(string.Empty), Send, isPrimary: true);
                answer.TextChanged += (_, _) => send.Content = ErrandFace.AnswerButton(answer.Text);
                answer.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != WpfInput.Key.Enter) return;
                    e.Handled = true;
                    Send();
                };
                var row = Columns(Rest, Wpf.GridLength.Auto);
                Add(row, field);
                Add(row, send, column: 1, gap: 8);
                if (ErrandFace.Of(errand, DateTimeOffset.Now).OnlyFor is not { } where) return row;
                return new WpfControls.StackPanel { Children = { row, new WpfControls.TextBlock { Text = where, Foreground = Soft, FontSize = 11, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(2, 6, 0, 0) } } };

                void Send()
                {
                    string words = answer.Text.Trim();
                    // They have done something in the page, and that is their answer.
                    if (_desk.Opened == errand) _means.ClosePage();
                    errand.Reply(words, state);
                }
            case { Is: ErrandState.Kind.Done }:
                return Row(6, Button(ErrandFace.Copy, () => _means.Copy(state.Text)), Button(ErrandFace.OpenPage, () => OpenPage(errand)));
            default:
                return null;
        }
    }

    private static WpfControls.Button Button(string label, Action click, bool isPrimary = false) =>
        WpfHelpers.MakeModernButton(label, click, cornerRadius: 13, padding: new Wpf.Thickness(12, 4, 12, 4), background: isPrimary ? null : Quiet, fontSize: 12, isPrimary: isPrimary, focusable: false);

    private static WpfControls.Button Small(string lines, string help, Action click)
    {
        var sign = new WpfShapes.Path
        {
            Data = WpfMedia.Geometry.Parse(lines), Stroke = Soft, StrokeThickness = 1.7, Width = 11, Height = 11, Stretch = WpfMedia.Stretch.None,
            StrokeStartLineCap = WpfMedia.PenLineCap.Round, StrokeEndLineCap = WpfMedia.PenLineCap.Round
        };
        var button = WpfHelpers.MakeModernButton(sign, click, cornerRadius: 6, padding: new Wpf.Thickness(0), background: WpfHelpers.TransparentBrush, borderBrush: WpfHelpers.TransparentBrush, toolTip: help, focusable: false);
        (button.Width, button.Height) = (20, 20);
        return button;
    }

    /// <summary>One of the others, or each of them while the cards are folded. A click brings its page up.</summary>
    private WpfControls.Border Line(Errand errand, bool holdsPicture = false)
    {
        var face = ErrandFace.Of(errand, DateTimeOffset.Now);
        var words = Text(face.InOneRow, 12, Soft);
        _live.Add(now => words.Text = ErrandFace.Of(errand, now).InOneRow);
        var name = Text(face.Name, 12, isBold: true);
        name.MaxWidth = 150;
        var row = Columns(Wpf.GridLength.Auto, Wpf.GridLength.Auto, Wpf.GridLength.Auto, Rest);
        if (holdsPicture)
        {
            var small = new WpfControls.Border { Width = 33, Height = 22, CornerRadius = new Wpf.CornerRadius(4), Background = Stage, VerticalAlignment = Wpf.VerticalAlignment.Center };
            if (_desk.Opened != errand)
            {
                if (_pictured != errand.Id) _picture.ImageSource = null;
                small.Child = new WpfControls.Border { CornerRadius = small.CornerRadius, Background = _picture };
            }
            Add(row, small);
            small.Margin = new Wpf.Thickness(-4, 0, 7, 0);
        }
        Add(row, Sign(face.State), column: 1);
        Add(row, name, column: 2, gap: 7);
        Add(row, words, column: 3, gap: 7);
        var line = new WpfControls.Border
        {
            Height = LineHeight, CornerRadius = new Wpf.CornerRadius(LineHeight / 2), Background = WpfHelpers.BlackBrush, BorderBrush = Edge, BorderThickness = new Wpf.Thickness(1),
            Padding = new Wpf.Thickness(14, 0, 14, 0), Child = row, Cursor = WpfInput.Cursors.Hand
        };
        WpfAutomation.AutomationProperties.SetName(line, face.Label);
        _clicks[line] = () =>
        {
            if (_cards.Shape == ErrandCardShape.Folded) _cards.Unfold();
            _desk.Front = errand;
        };
        return line;
    }

    private Wpf.FrameworkElement Sign(ErrandState state)
    {
        const double size = 13;
        if (state.Is == ErrandState.Kind.Working)
        {
            var arc = new WpfShapes.Path
            {
                Data = WpfMedia.Geometry.Parse("M 6.5,1 A 5.5,5.5 0 1 1 1,6.5"), Width = size, Height = size, Stroke = WpfHelpers.HexBrush("#B3FFFFFF"), StrokeThickness = 2,
                StrokeStartLineCap = WpfMedia.PenLineCap.Round, StrokeEndLineCap = WpfMedia.PenLineCap.Round, VerticalAlignment = Wpf.VerticalAlignment.Center
            };
            if (_state.KeepsStill) return arc;
            var turn = new WpfMedia.RotateTransform(0, size / 2, size / 2);
            arc.RenderTransform = turn;
            turn.BeginAnimation(WpfMedia.RotateTransform.AngleProperty, new WpfAnimation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = WpfAnimation.RepeatBehavior.Forever });
            return arc;
        }
        var (color, mark) = state.Is switch
        {
            ErrandState.Kind.Asking => ("#FFFF9F0A", "?"),
            ErrandState.Kind.Done => ("#FF21B35C", "\u2713"),
            _ => ("#80FFFFFF", "\u25A0")
        };
        var sign = Text(mark, mark == "\u25A0" ? 6 : 10, state.Is == ErrandState.Kind.Stopped ? WpfHelpers.BlackBrush : null, isBold: true);
        sign.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        return new WpfControls.Border { Width = size + 1, Height = size + 1, CornerRadius = new Wpf.CornerRadius((size + 1) / 2), Background = WpfHelpers.HexBrush(color), Child = sign, VerticalAlignment = Wpf.VerticalAlignment.Center };
    }

    private void SayAgain()
    {
        var now = DateTimeOffset.Now;
        foreach (var say in _live) say(now);
    }

    // ---------------- the picture ----------------

    private async Task TakePictureAsync()
    {
        if (_isTaking || _isGone || !IsVisible || _desk.Front is not { } front || _desk.Opened == front || front.Page.View is not IPlacedPage page) return;
        _isTaking = true;
        try
        {
            // A page that nobody works in seldom changes.
            _camera.Interval = TimeSpan.FromMilliseconds(front.State.IsOver ? 2_000 : 500);
            byte[]? picture = await page.PictureAsync();
            if (_isGone || _desk.Front != front || WpfHelpers.DecodeImageFromBytes(picture) is not { } image) return;
            _picture.ImageSource = image;
            _pictured = front.Id;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { _isTaking = false; }
    }

    // ---------------- a line, a card, the whole screen ----------------

    private void Fold()
    {
        LeaveFull();
        _cards.Fold();
        Sync();
    }

    private void ToggleFull()
    {
        if (LeaveFull() || ScreenNow() is not { } screen) return;
        _cards.ToggleFull();
        Sync();
        SizeToContent = Wpf.SizeToContent.Manual;
        WpfHelpers.SetWindowPhysicalBounds(this, screen.Frame);
        // For the Escape key, and to notice when the user goes elsewhere.
        Activate();
    }

    private bool LeaveFull()
    {
        if (!_cards.LeaveFull()) return false;
        SizeToContent = Wpf.SizeToContent.WidthAndHeight;
        Sync();
        return true;
    }

    private void OpenPage(Errand errand)
    {
        LeaveFull();
        _means.OpenPage(errand);
    }

    // ---------------- its place, and the user's hand on it ----------------

    private static RectD Points(RectD pixels, double scale) => new(pixels.X / scale, pixels.Y / scale, pixels.Width / scale, pixels.Height / scale);
    private static List<TopBarScreen> Screens() => [.. WpfHelpers.GetAllScreensInfo().Select(static s => s.ForBar)];

    private TopBarScreen? InUse()
    {
        var screens = Screens();
        return _state.TopBarPlace is { } bar && screens.Any(s => s.Key == bar.Screen.Key) ? bar.Screen : screens is [var first, ..] ? first : null;
    }

    private TopBarScreen? ScreenNow()
    {
        var screens = Screens();
        foreach (string? key in new[] { _cards.Display, _home })
            foreach (var screen in screens)
                if (screen.Key == key) return screen;
        return InUse();
    }

    private void Place()
    {
        if (!IsVisible || _cards.Shape == ErrandCardShape.Full || _hand is { HasMoved: true, IsPulling: false } || ActualWidth <= 1 || ScreenNow() is not { } screen) return;
        var at = _cards.Place(new SizeD(ActualWidth, ActualHeight), Points(screen.WorkArea, screen.Scale));
        WpfHelpers.MoveWindow(this, new PointD(at.X * screen.Scale, at.Y * screen.Scale));
    }

    private ErrandEdge EdgeAt(WpfInput.MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        return _cards.Shape != ErrandCardShape.Card ? ErrandEdge.None : ErrandEdges.At(new PointD(at.X, at.Y), new SizeD(ActualWidth, ActualHeight));
    }

    private void OnPressed(object sender, WpfInput.MouseButtonEventArgs e)
    {
        Action? click = null;
        var edge = EdgeAt(e);
        if (edge == ErrandEdge.None)
        {
            for (var part = e.OriginalSource as Wpf.DependencyObject; part is not null && part != this; part = Above(part))
            {
                // These take the mouse themselves.
                if (part is WpfPrimitives.ButtonBase or WpfPrimitives.TextBoxBase or WpfPrimitives.ScrollBar) return;
                if (part is Wpf.FrameworkElement one && _clicks.TryGetValue(one, out click)) break;
            }
        }
        _hand = new Hand(WpfHelpers.PointerPosition(), WpfHelpers.GetWindowPhysicalBounds(this), edge, click);
        CaptureMouse();
        e.Handled = true;

        static Wpf.DependencyObject? Above(Wpf.DependencyObject part) =>
            part is WpfMedia.Visual ? WpfMedia.VisualTreeHelper.GetParent(part) : Wpf.LogicalTreeHelper.GetParent(part);
    }

    private void OnMoved(object sender, WpfInput.MouseEventArgs e)
    {
        if (_hand is not { } hand)
        {
            Cursor = EdgeAt(e) switch
            {
                ErrandEdge.None => null,
                ErrandEdge.Left or ErrandEdge.Right => WpfInput.Cursors.SizeWE,
                ErrandEdge.Top or ErrandEdge.Bottom => WpfInput.Cursors.SizeNS,
                (ErrandEdge.Top | ErrandEdge.Left) or (ErrandEdge.Bottom | ErrandEdge.Right) => WpfInput.Cursors.SizeNWSE,
                _ => WpfInput.Cursors.SizeNESW
            };
            // Over the picture too, which has a hand of its own.
            ForceCursor = Cursor is not null;
            return;
        }
        e.Handled = true;
        if (_cards.Shape == ErrandCardShape.Full || ScreenNow() is not { } screen) return;
        var now = WpfHelpers.PointerPosition();
        double across = now.X - hand.Start.X, along = now.Y - hand.Start.Y;
        if (!hand.HasMoved)
        {
            if (Math.Sqrt(across * across + along * along) <= 3 * screen.Scale) return;
            hand.HasMoved = true;
            if (hand.Edge != ErrandEdge.None) hand.IsPulling = _cards.Grip(hand.Edge, Points(hand.Window, screen.Scale), Points(screen.WorkArea, screen.Scale));
        }
        if (hand.IsPulling)
        {
            _cards.Pull(new SizeD(across / screen.Scale, along / screen.Scale));
            Widen();
        }
        else WpfHelpers.MoveWindow(this, new PointD(hand.Window.X + across, hand.Window.Y + along));
    }

    private void OnReleased(object sender, WpfInput.MouseButtonEventArgs e)
    {
        if (_hand is not { } hand) return;
        e.Handled = true;
        PutDown(WpfHelpers.PointerPosition());
        ReleaseMouseCapture();
        if (!hand.HasMoved) hand.Click?.Invoke();
    }

    /// <summary>Where it is now, it stays.</summary>
    private void PutDown(PointD? pointer = null)
    {
        if (_hand is not { } hand) return;
        _hand = null;
        if (!hand.HasMoved || ScreenNow() is not { } screen) return;
        if (!hand.IsPulling && pointer is { } at && Screens().Where(s => s.Frame.Contains(at)).Select(static s => (TopBarScreen?)s).FirstOrDefault() is { } other) screen = other;
        _cards.PutDown(Points(WpfHelpers.GetWindowPhysicalBounds(this), screen.Scale), Points(screen.WorkArea, screen.Scale), screen.Key);
        // The others may stand on its other side now.
        Sync();
    }

    /// <summary>While Benson presses what lies under the cards, the press goes through them. On any thread.</summary>
    public async Task<T> WithDodgeAsync<T>(PointD point, Func<Task<T>> action)
    {
        if (_isGone || Dispatcher.HasShutdownStarted) return await action().ConfigureAwait(false);
        bool dodges = await Dispatcher.InvokeAsync(() =>
        {
            if (_isGone || !IsVisible || !WpfHelpers.GetWindowPhysicalBounds(this).InsetBy(-8, -8).Contains(point)) return false;
            LeaveFull();
            _dodges++;
            SetStyles();
            return true;
        });
        if (!dodges) return await action().ConfigureAwait(false);
        try
        {
            await Task.Delay(40).ConfigureAwait(false);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _dodges--;
                SetStyles();
            });
        }
    }

    private void SetStyles() => WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: _dodges > 0, noActivate: _dodges > 0 || !_takesKeyboard);

    public void End()
    {
        if (_isGone) return;
        _isGone = true;
        _clock.Stop();
        _camera.Stop();
        _desk.Changed -= OnChanged;
        _state.PropertyChanged -= OnStateChanged;
        Close();
    }
}
