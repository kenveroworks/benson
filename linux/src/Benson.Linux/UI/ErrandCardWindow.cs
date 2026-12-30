using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Benson.Core.Errands;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.Platform.Web;

namespace Benson.Linux.UI;

/// <summary>What the cards need from the rest of the app.</summary>
internal sealed record ErrandCardMeans
{
    /// <summary>What the page of a task looks like now. Gets the pixels of the last picture to use again.</summary>
    public required Func<Errand, byte[]?, Task<PagePicture?>> Picture { get; init; }
    /// <summary>Opens its page in a window for the user's own hand.</summary>
    public required Action<Errand> OpenPage { get; init; }
    public required Action ClosePage { get; init; }
    public required Action<string> Copy { get; init; }
    public required Func<IReadOnlyList<TopBarScreen>> Screens { get; init; }
}

/// <summary>
/// The background tasks in a corner of the screen: the page of one of them, small and live, and a line for each other one.
/// The user puts them where they like, in the size they like, as a line or over the whole screen. They never take the
/// keyboard by themselves, and they come along to every desktop. <see cref="ErrandCards"/> decides, this draws.
/// </summary>
internal sealed class ErrandCardWindow : Window
{
    private const double LineHeight = 34, MostWords = 150, WordsWhenFull = 640;
    private static readonly IBrush Soft = UiKit.Hex("#9EFFFFFF"), Told = UiKit.Hex("#F2FFFFFF"), Edge = UiKit.Hex("#21FFFFFF"), Stage = UiKit.Hex("#FF1F1F1F"), Quiet = UiKit.Hex("#29FFFFFF");

    private readonly AppState _state;
    private readonly ErrandDesk _desk;
    private readonly ErrandCardMeans _means;
    private readonly ErrandCards _cards;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _camera = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>What a click does there. A press that moves is no click.</summary>
    private readonly Dictionary<Control, Action> _clicks = [];
    /// <summary>What changes while a card stands: the words and the clocks.</summary>
    private readonly List<Action<DateTimeOffset>> _live = [];
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill };
    private string _shown = string.Empty;
    private int _isSyncing;
    private Border? _front, _screen;
    private TextBox? _answer;
    private WriteableBitmap? _bitmap;
    private byte[]? _pixels;
    private Guid? _pictured;
    private bool _isTaking, _disposed;
    private int _dodges;
    /// <summary>The screen in use when the cards came up, for as long as the user has not put them anywhere.</summary>
    private string? _home;
    private Hand? _hand;

    /// <summary>The user has hold of the cards.</summary>
    private sealed class Hand(PointD start, PixelPoint window, ErrandEdge edge, Action? click)
    {
        public PointD Start => start;
        public PixelPoint Window => window;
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
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        RequestedThemeVariant = ThemeVariant.Dark;
        RenderOptions.SetBitmapInterpolationMode(_picture, BitmapInterpolationMode.HighQuality);
        Closing += (_, e) => { if (!_disposed) e.Cancel = true; };
        Deactivated += (_, _) => LeaveFull();
        WindowHints.SetWindowType(this, "UTILITY");
        WindowHints.KeepOnEveryDesktop(this);
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        PointerCaptureLost += (_, _) => PutDown();
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape && LeaveFull()) e.Handled = true; }, RoutingStrategies.Tunnel);
        _clock.Tick += (_, _) => SayAgain();
        _camera.Tick += (_, _) => _ = TakePictureAsync();
        _desk.Changed += OnChanged;
        _state.PropertyChanged += OnStateChanged;
    }

    /// <summary>One after the other, however many changes come in at once, and on this thread.</summary>
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _isSyncing, 1) == 0) Dispatcher.UIThread.Post(Sync);
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Benson does something on the screen itself.
        if (e.PropertyName == nameof(AppState.Phase) && _state.Phase == JarvisPhase.Acting) Dispatcher.UIThread.Post(() => LeaveFull());
    }

    public void Sync()
    {
        Interlocked.Exchange(ref _isSyncing, 0);
        if (_disposed) return;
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
        (_front, _screen, _answer) = (null, null, null);
        if (_picture.Parent is Panel old) old.Children.Remove(_picture);
        var front = _desk.Front ?? errands[^1];
        bool isFull = _cards.Shape == ErrandCardShape.Full;
        var others = errands.Where(e => e != front).ToList();
        if (_cards.Shape == ErrandCardShape.Folded)
        {
            var lines = new StackPanel { Spacing = 6, Width = ErrandCards.LineWidth };
            foreach (var errand in errands) lines.Children.Add(Line(errand, holdsPicture: errand == front));
            Content = lines;
            return;
        }
        if (isFull)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var errand in others)
            {
                var line = Line(errand);
                line.Width = ErrandCards.LineWidth;
                row.Children.Add(line);
            }
            var all = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto"), RowSpacing = 14, Margin = new Thickness(20, 28, 20, 20) };
            var stage = Picture(front, isFull);
            var words = Words(front, isFull);
            Grid.SetRow(words, 1);
            Grid.SetRow(row, 2);
            all.Children.AddRange([stage, words, row]);
            Content = new Border { Background = UiKit.Black, Child = all };
            return;
        }
        var stack = new StackPanel { Spacing = 6 };
        var card = new Border
        {
            Background = UiKit.Black, CornerRadius = new CornerRadius(18), BorderBrush = Edge, BorderThickness = new Thickness(1), ClipToBounds = true,
            Child = new StackPanel { Children = { Picture(front, isFull), Words(front, isFull) } }
        };
        _front = card;
        stack.Children.Add(_cards.Corner(errands.Count) is { } corner ? new Panel { Children = { card, Mark(corner, "#59000000", 5), Mark(corner, "#BFFFFFFF", 2.5) } } : card);
        for (int i = 0; i < others.Count; i++) stack.Children.Insert(_cards.IsTop ? stack.Children.Count : i, Line(others[i]));
        Content = stack;
        Widen();
    }

    /// <summary>Drawn twice, because the page behind it can be white.</summary>
    private static Avalonia.Controls.Shapes.Path Mark(ErrandCorner corner, string color, double thickness) => new()
    {
        Data = UiKit.Geo(corner.Lines), Stroke = UiKit.Hex(color), StrokeThickness = thickness, StrokeLineCap = PenLineCap.Round, Width = ErrandCorner.Size, Height = ErrandCorner.Size, IsHitTestVisible = false,
        HorizontalAlignment = corner.IsLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment = corner.IsTop ? VerticalAlignment.Top : VerticalAlignment.Bottom
    };

    private void Widen()
    {
        if (Content is StackPanel stack && _front is not null) stack.Width = _cards.Width;
        if (_screen is not null) _screen.Height = Math.Round(_cards.Width / ErrandCards.Ratio);
    }

    /// <summary>The page, small and live. Only a picture of it.</summary>
    private Border Picture(Errand errand, bool isFull)
    {
        var stage = new Panel { Background = Stage };
        if (_desk.Opened == errand)
        {
            var words = UiKit.Text(ErrandFace.OpenInItsWindow, 13, Soft);
            words.HorizontalAlignment = HorizontalAlignment.Center;
            stage.Children.Add(words);
        }
        else
        {
            if (_pictured != errand.Id) _picture.Source = null;
            stage.Children.Add(_picture);
        }
        var screen = new Border { Child = stage, ClipToBounds = true, CornerRadius = new CornerRadius(isFull ? 12 : 0), Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(screen, ErrandFace.PageHelp);
        AutomationProperties.SetName(screen, ErrandFace.Of(errand, DateTimeOffset.Now).OpenLabel);
        _clicks[screen] = () => OpenPage(errand);
        if (isFull) return new Border { Child = new Viewbox { Stretch = Stretch.Uniform, Child = Sized(screen) } };
        return _screen = screen;

        static Border Sized(Border screen)
        {
            (screen.Width, screen.Height) = (ErrandPage.Width, ErrandPage.Height);
            return screen;
        }
    }

    private Control Words(Errand errand, bool isFull)
    {
        var face = ErrandFace.Of(errand, DateTimeOffset.Now);
        var name = UiKit.Text(face.Name, 13, weight: FontWeight.SemiBold);
        var clock = UiKit.Text(face.Clock, 11, UiKit.Hex("#80FFFFFF"));
        clock.IsVisible = isFull || _cards.Width >= ErrandCards.WidthForClock;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2,
            Children =
            {
                Small("M 0,5 L 10,5", ErrandFace.FoldHelp, Fold),
                Small(isFull ? "M 6,0 L 6,4 L 10,4 M 4,10 L 4,6 L 0,6" : "M 6,0 L 10,0 L 10,4 M 4,10 L 0,10 L 0,6", isFull ? ErrandFace.LeaveFullHelp : ErrandFace.FullHelp, ToggleFull),
                Small("M 0,0 L 10,10 M 10,0 L 0,10", face.CloseHelp, () => _desk.Close(errand))
            }
        };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 7 };
        foreach (var (control, column) in new (Control, int)[] { (Sign(face.State), 0), (name, 1), (clock, 2), (buttons, 3) })
        {
            Grid.SetColumn(control, column);
            head.Children.Add(control);
        }

        TextBlock said = face.IsTold ? new SelectableTextBlock { Foreground = Told } : new TextBlock { Foreground = Soft };
        (said.FontSize, said.LineHeight, said.TextWrapping) = (13, 18.5, TextWrapping.Wrap);
        _live.Add(now =>
        {
            var current = ErrandFace.Of(errand, now);
            (said.Text, clock.Text) = (current.Words, current.Clock);
        });
        var all = new StackPanel { Spacing = 8, Children = { head, new ScrollViewer { MaxHeight = MostWords, Content = said } } };
        if (Controls(errand, face.State) is { } controls) all.Children.Add(controls);
        // A press anywhere in here takes hold of the card.
        return new Border
        {
            Background = Brushes.Transparent, Child = all, MaxWidth = isFull ? WordsWhenFull : double.PositiveInfinity, Padding = isFull ? default : new Thickness(14, 10, 14, 13)
        };
    }

    private StackPanel? Controls(Errand errand, ErrandState state)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        switch (state)
        {
            case { Is: ErrandState.Kind.Asking, IsYesNo: true }:
                // Not before it can have been read. The question they answer is the one that stands here.
                bool isReady = false;
                var yes = Button(ErrandFace.Yes, () => { if (isReady) errand.Reply(Errand.Yes, state); }, primary: true);
                yes.Opacity = 0.6;
                DispatcherTimer.RunOnce(() => (isReady, yes.Opacity) = (true, 1), ErrandCards.BeforeYes);
                row.Children.AddRange([Button(ErrandFace.No, () => errand.Reply(string.Empty, state)), yes]);
                return row;
            case { Is: ErrandState.Kind.Asking }:
                var answer = _answer = new TextBox { Watermark = ErrandFace.AnswerHint, FontSize = 13, MinHeight = 28, Width = Math.Max(110, _cards.Width - 115), CornerRadius = new CornerRadius(13), Padding = new Thickness(10, 4), VerticalContentAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(answer, ErrandFace.AnswerHint);
                var send = Button(ErrandFace.AnswerButton(string.Empty), Send, primary: true);
                answer.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) send.Content = ErrandFace.AnswerButton(answer.Text ?? string.Empty); };
                answer.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    e.Handled = true;
                    Send();
                };
                row.Children.AddRange([answer, send]);
                if (ErrandFace.Of(errand, DateTimeOffset.Now).OnlyFor is not { } where) return row;
                return new StackPanel { Spacing = 6, Children = { row, new TextBlock { Text = where, Foreground = Soft, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 0) } } };

                void Send()
                {
                    string words = (answer.Text ?? string.Empty).Trim();
                    // They have done something in the page, and that is their answer.
                    if (_desk.Opened == errand) _means.ClosePage();
                    errand.Reply(words, state);
                }
            case { Is: ErrandState.Kind.Done }:
                row.Spacing = 6;
                row.Children.AddRange([Button(ErrandFace.Copy, () => _means.Copy(state.Text)), Button(ErrandFace.OpenPage, () => OpenPage(errand))]);
                return row;
            default:
                return null;
        }
    }

    private static Button Button(string label, Action click, bool primary = false)
    {
        var button = UiKit.Button(label, click, primary);
        if (!primary) button.Background = Quiet;
        return button;
    }

    private static Button Small(string lines, string help, Action click)
    {
        var button = UiKit.Button(string.Empty, click, tip: help);
        button.Content = new Avalonia.Controls.Shapes.Path { Data = UiKit.Geo(lines), Stroke = Soft, StrokeThickness = 1.7, StrokeLineCap = PenLineCap.Round, Width = 11, Height = 11, Stretch = Stretch.None };
        (button.Width, button.Height, button.Padding, button.Background) = (20, 20, default, Brushes.Transparent);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(button, help);
        return button;
    }

    /// <summary>One of the others, or each of them while the cards are folded. A click brings its page up.</summary>
    private Border Line(Errand errand, bool holdsPicture = false)
    {
        var face = ErrandFace.Of(errand, DateTimeOffset.Now);
        var words = UiKit.Text(face.InOneRow, 12, Soft);
        int first = holdsPicture ? 1 : 0;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(holdsPicture ? "Auto,Auto,Auto,*" : "Auto,Auto,*"), ColumnSpacing = 7 };
        var name = UiKit.Text(face.Name, 12, weight: FontWeight.SemiBold);
        name.MaxWidth = 150;
        if (holdsPicture)
        {
            var small = new Border { Width = 33, Height = 22, CornerRadius = new CornerRadius(4), ClipToBounds = true, Background = Stage, Margin = new Thickness(-4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (_desk.Opened != errand)
            {
                if (_pictured != errand.Id) _picture.Source = null;
                small.Child = new Panel { Children = { _picture } };
            }
            row.Children.Add(small);
        }
        foreach (var (control, column) in new (Control, int)[] { (Sign(face.State), first), (name, first + 1), (words, first + 2) })
        {
            Grid.SetColumn(control, column);
            row.Children.Add(control);
        }
        _live.Add(now => words.Text = ErrandFace.Of(errand, now).InOneRow);
        var line = new Border
        {
            Height = LineHeight, CornerRadius = new CornerRadius(LineHeight / 2), Background = UiKit.Black, BorderBrush = Edge, BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 0), Child = row, Cursor = new Cursor(StandardCursorType.Hand)
        };
        AutomationProperties.SetName(line, face.Label);
        _clicks[line] = () =>
        {
            if (_cards.Shape == ErrandCardShape.Folded) _cards.Unfold();
            _desk.Front = errand;
        };
        return line;
    }

    private Control Sign(ErrandState state)
    {
        const double size = 13;
        if (state.Is == ErrandState.Kind.Working)
        {
            var arc = new Arc { Width = size, Height = size, StartAngle = 0, SweepAngle = 270, Stroke = UiKit.Hex("#B3FFFFFF"), StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center };
            if (_state.KeepsStill) return arc;
            arc.RenderTransform = new RotateTransform();
            arc.Styles.Add(new Style(static x => x.OfType<Arc>())
            {
                Animations =
                {
                    new Animation
                    {
                        Duration = TimeSpan.FromSeconds(1), IterationCount = IterationCount.Infinite,
                        Children =
                        {
                            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(RotateTransform.AngleProperty, 0.0) } },
                            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RotateTransform.AngleProperty, 360.0) } }
                        }
                    }
                }
            });
            return arc;
        }
        var (color, mark) = state.Is switch
        {
            ErrandState.Kind.Asking => ("#FFFF9F0A", "?"),
            ErrandState.Kind.Done => ("#FF21B35C", "\u2713"),
            _ => ("#80FFFFFF", "\u25A0")
        };
        var sign = UiKit.Text(mark, mark == "\u25A0" ? 6 : 10, state.Is == ErrandState.Kind.Stopped ? UiKit.Black : UiKit.White, FontWeight.Bold);
        sign.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Width = size + 1, Height = size + 1, CornerRadius = new CornerRadius((size + 1) / 2), Background = UiKit.Hex(color), Child = sign, VerticalAlignment = VerticalAlignment.Center };
    }

    private void SayAgain()
    {
        var now = DateTimeOffset.Now;
        foreach (var say in _live) say(now);
    }

    // ---------------- the picture ----------------

    private async Task TakePictureAsync()
    {
        if (_isTaking || _disposed || !IsVisible || _desk.Front is not { } front || _desk.Opened == front) return;
        _isTaking = true;
        try
        {
            // A page that nobody works in seldom changes.
            _camera.Interval = TimeSpan.FromMilliseconds(front.State.IsOver ? 2_000 : 500);
            if (await _means.Picture(front, _pixels) is not { } picture || _disposed || _desk.Front != front) return;
            _pixels = picture.Pixels;
            Draw(picture);
            _pictured = front.Id;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { _isTaking = false; }
    }

    private void Draw(PagePicture picture)
    {
        if (_bitmap?.PixelSize != new PixelSize(picture.Width, picture.Height))
        {
            _picture.Source = null;
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(picture.Width, picture.Height), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        }
        using (var canvas = _bitmap.Lock())
        {
            for (int row = 0; row < picture.Height; row++)
                System.Runtime.InteropServices.Marshal.Copy(picture.Pixels, row * picture.Stride, canvas.Address + row * canvas.RowBytes, picture.Width * 4);
        }
        if (_picture.Source != _bitmap) _picture.Source = _bitmap;
        _picture.InvalidateVisual();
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
        if (LeaveFull()) return;
        _cards.ToggleFull();
        CanResize = true;
        SizeToContent = SizeToContent.Manual;
        WindowState = WindowState.FullScreen;
        Sync();
        // For the Escape key, and to notice when the user goes elsewhere.
        Activate();
        WindowHints.Activate(WindowHints.Xid(this));
    }

    private bool LeaveFull()
    {
        if (!_cards.LeaveFull()) return false;
        WindowState = WindowState.Normal;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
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

    private TopBarScreen? InUse() =>
        _state.TopBarPlace is { } bar && _means.Screens().Any(s => s.Key == bar.Screen.Key) ? bar.Screen : _means.Screens() is [var first, ..] ? first : null;

    private TopBarScreen? ScreenNow()
    {
        var screens = _means.Screens();
        foreach (string? key in new[] { _cards.Display, _home })
            foreach (var screen in screens)
                if (screen.Key == key) return screen;
        return InUse();
    }

    private void Place()
    {
        if (!IsVisible || _cards.Shape == ErrandCardShape.Full || _hand is { HasMoved: true, IsPulling: false } || ClientSize.Width <= 1 || ScreenNow() is not { } screen) return;
        var at = _cards.Place(new SizeD(ClientSize.Width, ClientSize.Height), Points(screen.WorkArea, screen.Scale));
        var target = new PixelPoint((int)Math.Round(at.X * screen.Scale), (int)Math.Round(at.Y * screen.Scale));
        if (Position != target) Position = target;
    }

    // It grows and shrinks with what it says, and only its far side moves then.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && _cards is not null) Place();
    }

    /// <summary>On the screen, because the window moves along with the pointer.</summary>
    private PointD PointerAt(PointerEventArgs e)
    {
        if (WindowHints.PointerPosition() is { } known) return known;
        var at = this.PointToScreen(e.GetPosition(this));
        return new PointD(at.X, at.Y);
    }

    private ErrandEdge EdgeAt(PointerEventArgs e) => _cards.Shape != ErrandCardShape.Card
        ? ErrandEdge.None : ErrandEdges.At(new PointD(e.GetPosition(this).X, e.GetPosition(this).Y), new SizeD(ClientSize.Width, ClientSize.Height));

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Action? click = null;
        var edge = EdgeAt(e);
        if (edge == ErrandEdge.None)
        {
            for (var control = e.Source as Visual; control is not null && control != this; control = control.GetVisualParent())
            {
                // These take the mouse themselves.
                if (control is Avalonia.Controls.Button or TextBox or SelectableTextBlock or Avalonia.Controls.Primitives.ScrollBar) return;
                if (control is Control one && _clicks.TryGetValue(one, out click)) break;
            }
        }
        _hand = new Hand(PointerAt(e), Position, edge, click);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_hand is not { } hand)
        {
            Cursor = EdgeAt(e) switch
            {
                ErrandEdge.None => Cursor.Default,
                ErrandEdge.Left or ErrandEdge.Right => new Cursor(StandardCursorType.SizeWestEast),
                ErrandEdge.Top or ErrandEdge.Bottom => new Cursor(StandardCursorType.SizeNorthSouth),
                ErrandEdge.Top | ErrandEdge.Left => new Cursor(StandardCursorType.TopLeftCorner),
                ErrandEdge.Top | ErrandEdge.Right => new Cursor(StandardCursorType.TopRightCorner),
                ErrandEdge.Bottom | ErrandEdge.Left => new Cursor(StandardCursorType.BottomLeftCorner),
                _ => new Cursor(StandardCursorType.BottomRightCorner)
            };
            return;
        }
        e.Handled = true;
        if (_cards.Shape == ErrandCardShape.Full || ScreenNow() is not { } screen) return;
        var now = PointerAt(e);
        double across = now.X - hand.Start.X, along = now.Y - hand.Start.Y;
        if (!hand.HasMoved)
        {
            if (Math.Sqrt(across * across + along * along) <= 3 * screen.Scale) return;
            hand.HasMoved = true;
            if (hand.Edge != ErrandEdge.None && ScreenRect() is { } frame) hand.IsPulling = _cards.Grip(hand.Edge, Points(frame, screen.Scale), Points(screen.WorkArea, screen.Scale));
        }
        if (hand.IsPulling)
        {
            _cards.Pull(new SizeD(across / screen.Scale, along / screen.Scale));
            Widen();
        }
        else Position = new PixelPoint(hand.Window.X + (int)Math.Round(across), hand.Window.Y + (int)Math.Round(along));
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_hand is not { } hand) return;
        e.Handled = true;
        PutDown(PointerAt(e));
        e.Pointer.Capture(null);
        if (!hand.HasMoved) hand.Click?.Invoke();
    }

    /// <summary>Where it is now, it stays.</summary>
    private void PutDown(PointD? pointer = null)
    {
        if (_hand is not { } hand) return;
        _hand = null;
        if (!hand.HasMoved || ScreenRect() is not { } frame || ScreenNow() is not { } screen) return;
        if (!hand.IsPulling && pointer is { } at && _means.Screens().Where(s => s.Frame.Contains(at)).Select(static s => (TopBarScreen?)s).FirstOrDefault() is { } other) screen = other;
        _cards.PutDown(Points(frame, screen.Scale), Points(screen.WorkArea, screen.Scale), screen.Key);
        // The others may stand on its other side now.
        Sync();
    }

    /// <summary>Global rectangle of the cards, for screenshots and for clicks that have to get past them.</summary>
    public RectD? ScreenRect()
    {
        if (!IsVisible) return null;
        double scale = ScreenNow()?.Scale ?? 1;
        return new RectD(Position.X, Position.Y, ClientSize.Width * scale, ClientSize.Height * scale);
    }

    /// <summary>While Benson presses what lies under the cards, the press goes through them. On any thread.</summary>
    public async Task<T> WithDodgeAsync<T>(PointD point, Func<Task<T>> action)
    {
        bool dodges = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed || ScreenRect() is not { } frame || !frame.InsetBy(-8, -8).Contains(point)) return false;
            LeaveFull();
            if (_dodges++ == 0) WindowHints.SetClickThrough(this, true);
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
            await Dispatcher.UIThread.InvokeAsync(() => { if (--_dodges == 0) WindowHints.SetClickThrough(this, false); });
        }
    }

    public void DisposeCards()
    {
        _disposed = true;
        _clock.Stop();
        _camera.Stop();
        _desk.Changed -= OnChanged;
        _state.PropertyChanged -= OnStateChanged;
        try { Close(); } catch { }
        _bitmap?.Dispose();
    }

    /// <summary>For tests.</summary>
    internal (ErrandCards Cards, TextBox? Answer) Inside => (_cards, _answer);
}
