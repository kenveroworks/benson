using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>
/// The image Benson has made: small under the bar, large, or over the whole screen. The same card as on the Mac
/// (ImageCard.swift). It never takes the keyboard by itself. <see cref="ImageDesk"/> decides, this draws.
/// </summary>
internal sealed class ImageWindow : Window
{
    private static readonly IBrush Soft = UiKit.Hex("#B8FFFFFF"), Grey = UiKit.Hex("#8CFFFFFF"), Edge = UiKit.Hex("#21FFFFFF"), Sign = UiKit.Hex("#CCFFFFFF"), Quiet = UiKit.Hex("#1AFFFFFF"),
        OnPicture = UiKit.Hex("#9E000000"), Field = UiKit.Hex("#17FFFFFF"), FieldOnPicture = UiKit.Hex("#A7232323"), Blue = UiKit.Hex("#FF0A6EED"), Ground = UiKit.Hex("#0FFFFFFF");
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(180);

    private readonly AppState _state;
    private readonly ImageDesk _desk;
    private readonly Action<string> _showInFolder;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private readonly Border _card, _stage, _ground, _trouble, _box, _outline;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Panel _light = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly BensonMarkView _mark = new(40) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title, _problem, _note;
    private readonly Panel _head;
    private readonly StackPanel _foot, _left, _right;
    private readonly Button _close, _before, _smallerLeft, _smaller, _bigger, _save, _again, _send;
    private readonly TextBox _words;

    private Bitmap? _bitmap;
    /// <summary>Whose bitmap it is, and which one is being read.</summary>
    private Guid? _loaded, _loading;
    private ImageScene? _scene;
    private ImagePlace? _place;
    private Point? _pressed;
    private nuint _previous;
    private bool _hasKeyboard, _isPointedAt, _disposed;
    private int _isSyncing, _dodges;

    /// <summary>It came, went or moved.</summary>
    public Action Moved { get; set; } = static () => { };
    /// <summary>Benson's other windows, which come before this one over the whole screen. The last one is on top.</summary>
    public Func<IEnumerable<Window?>> Before { get; set; } = static () => [];

    public ImageWindow(AppState state, ImageDesk desk, Action<string> showInFolder)
    {
        (_state, _desk, _showInFolder) = (state, desk, showInFolder);
        Title = "Image";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        RequestedThemeVariant = ThemeVariant.Dark;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);

        _title = UiKit.Text(string.Empty, 13, Soft, FontWeight.Medium);
        (_title.HorizontalAlignment, _title.VerticalAlignment, _title.TextTrimming, _title.Margin) = (HorizontalAlignment.Center, VerticalAlignment.Center, TextTrimming.CharacterEllipsis, new Thickness(74, 0));
        _close = Round(ImageSigns.Close, ImageScene.Close, _desk.Close);
        _before = Round(ImageSigns.Before, ImageScene.Before, () => _desk.Back());
        _smallerLeft = Round(ImageSigns.Smaller, ImageScene.Smaller, _desk.Shrink);
        _smaller = Round(ImageSigns.Smaller, ImageScene.Smaller, _desk.Shrink);
        _bigger = Round(ImageSigns.Bigger, ImageScene.Bigger, () => Grow(_desk.Form == ImageForm.Small ? ImageForm.Large : ImageForm.Full));
        _save = Round(ImageSigns.Save, ImageScene.Save, SaveOrShow);
        (_left, _right) = (Row(HorizontalAlignment.Left, _close, _before, _smallerLeft), Row(HorizontalAlignment.Right, _save, _smaller, _bigger));
        _head = new Panel { VerticalAlignment = VerticalAlignment.Top, Children = { _title, _left, _right } };

        _problem = UiKit.Text(string.Empty, 14, weight: FontWeight.Medium, wrap: true);
        _problem.TextAlignment = TextAlignment.Center;
        _again = TopBarWindow.ConfirmButton(ImageScene.TryAgain, "#FF0A6EED", _desk.TryAgain, isSmall: true);
        _again.HorizontalAlignment = HorizontalAlignment.Center;
        _trouble = new Border
        {
            Background = UiKit.Hex("#C7000000"), CornerRadius = new CornerRadius(16), Padding = new Thickness(18), MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Spacing = 12, Children = { _problem, _again } }
        };
        _ground = new Border { Background = Ground };
        _stage = new Border { ClipToBounds = true, Background = Brushes.Transparent, Child = new Panel { Children = { _ground, _image, _light, _mark, _trouble } } };

        _words = UiKit.Bare(new TextBox { Background = Brushes.Transparent, BorderThickness = default, Foreground = UiKit.White, CaretBrush = UiKit.White, FontSize = 13.5, Padding = new Thickness(14, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 4_000 });
        _send = Round(ImageSigns.Send, ImageScene.Send, Send, size: 24);
        _send.Margin = new Thickness(0, 0, 6, 0);
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _words, _send } };
        Grid.SetColumn(_send, 1);
        _box = new Border { Height = ImageLayout.Field, CornerRadius = new CornerRadius(ImageLayout.Field / 2), Child = line, Cursor = new Cursor(StandardCursorType.Ibeam) };
        _note = UiKit.Text(string.Empty, 11, Grey);
        (_note.Height, _note.HorizontalAlignment) = (ImageLayout.Note, HorizontalAlignment.Center);
        _foot = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom, Children = { _box, _note } };

        _outline = new Border { BorderBrush = Edge, BorderThickness = new Thickness(1), IsHitTestVisible = false };
        _card = new Border { Background = UiKit.Black, ClipToBounds = true, Child = new Panel { Children = { _stage, _head, _foot, _outline } } };
        if (!_state.KeepsStill)
            foreach (var part in new Control[] { _card, _head, _foot }) part.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = Fade }];
        Content = _card;

        _stage.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && _scene?.Picture is not null) _pressed = e.GetPosition(this); };
        _stage.PointerReleased += (_, e) => Released(e.GetPosition(this));
        PointerEntered += (_, _) => PointAt(true);
        PointerExited += (_, _) => PointAt(false);
        _box.AddHandler(PointerPressedEvent, (_, _) => Write(), RoutingStrategies.Tunnel);
        _words.TextChanged += (_, _) => Colour();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closing += (_, e) => { if (!_disposed) e.Cancel = true; };
        Deactivated += (_, _) => LostKeyboard();
        // The bar gives the keyboard back to the window it had it from, and that can be this one.
        Activated += (_, _) =>
        {
            if (!_hasKeyboard) HandOn();
            KeepBelow();
        };
        WindowHints.SetWindowType(this, "UTILITY");
        WindowHints.TakeKeyboard(this, false);
        WindowHints.KeepOnEveryDesktop(this);
        _watch.Tick += (_, _) => { if (WindowHints.ActiveWindow() is var front and not 0 && front != _previous && !WindowHints.IsOurs(front)) LeaveFull(); };
        _desk.Changed += OnChanged;
        _state.PropertyChanged += OnStateChanged;
    }

    // ---------------- what stands there ----------------

    /// <summary>One after the other, however many changes come in at once, and on this thread.</summary>
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _isSyncing, 1) == 0) Dispatcher.UIThread.Post(Sync);
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.TopBarPlace) or nameof(AppState.PendingConfirmation) or nameof(AppState.UpdateCard) or nameof(AppState.ShowsMascot):
                OnChanged();
                break;
            // What the user says now is about the app they are in.
            case nameof(AppState.Phase):
                Dispatcher.UIThread.Post(() =>
                {
                    if (_state.Phase == JarvisPhase.Sleeping) KeepFullReady();
                    else if (string.IsNullOrWhiteSpace(_words.Text)) GiveKeyboardBack();
                });
                break;
        }
    }

    public void Sync()
    {
        Interlocked.Exchange(ref _isSyncing, 0);
        if (_disposed) return;
        var scene = _desk.Scene;
        // A question comes first, and what is new in Benson has the same place.
        bool isCovered = _state.PendingConfirmation is not null || scene.Form == ImageForm.Small && _state.UpdateCard is not null;
        if (!scene.IsShowing || isCovered || _state.TopBarPlace is not { } at)
        {
            Leave(isOver: !scene.IsShowing);
            return;
        }
        if (scene.Picture is { } picture && _loaded != picture.Id)
        {
            Read(picture);
            return;
        }
        var before = _scene;
        _scene = scene;
        var size = scene.Picture is not null && _bitmap is { } bitmap ? new SizeD(bitmap.PixelSize.Width, bitmap.PixelSize.Height) : (SizeD?)null;
        var place = ImageLayout.Place(scene.Form, size, at);
        Draw(scene, place);
        if (_place?.Window == place.Window && IsVisible && before?.Form == scene.Form) return;
        _place = place;
        Put(scene.Form, place.Window, at.Screen.Scale);
        if (!IsVisible)
        {
            if (!_state.KeepsStill) _card.Opacity = 0;
            Show();
            if (scene.Form != ImageForm.Full) Position = Corner(place.Window);
            _card.Opacity = 1;
        }
        if (scene.IsMaking) _mark.Show(BensonMark.Palette.Blue, BensonMark.Motion.Breathing);
        if (before?.Form != scene.Form) KeepFullReady();
        KeepBelow();
        Moved();
    }

    private void Read(ImagePicture picture)
    {
        if (_loading == picture.Id) return;
        _loading = picture.Id;
        _ = Task.Run(() =>
        {
            Bitmap? read = null;
            try { read = new Bitmap(picture.File); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || _loading != picture.Id)
                {
                    read?.Dispose();
                    return;
                }
                Forget();
                (_bitmap, _loaded, _image.Source) = (read, picture.Id, read);
                Sync();
            });
        });
    }

    private void Forget()
    {
        _image.Source = null;
        _bitmap?.Dispose();
        (_bitmap, _loaded, _loading) = (null, null, null);
    }

    private void Draw(ImageScene scene, ImagePlace place)
    {
        bool isFull = scene.Form == ImageForm.Full, isThere = scene.Picture is not null;
        double corner = isFull ? 0 : ImageLayout.PictureCorner, round = isFull ? 0 : ImageLayout.Corner;
        _card.CornerRadius = _outline.CornerRadius = new CornerRadius(round);
        _outline.IsVisible = !isFull;
        (_stage.Width, _stage.Height, _stage.CornerRadius) = (place.Picture.Width, place.Picture.Height, new CornerRadius(corner));
        (_stage.VerticalAlignment, _stage.Margin) = isFull ? (VerticalAlignment.Center, default) : (VerticalAlignment.Top, new Thickness(0, ImageLayout.Header, 0, 0));
        _stage.Cursor = isThere ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        AutomationProperties.SetName(_stage, scene.Picture?.Asked ?? string.Empty);

        _title.Text = scene.Title;
        _title.IsVisible = !isFull;
        // In the middle, clear of the buttons on both sides.
        _title.Margin = new Thickness(scene.Form == ImageForm.Large ? 108 : 74, 0);
        _before.IsVisible = scene.CanGoBack;
        _smallerLeft.IsVisible = isFull;
        _smaller.IsVisible = scene.Form == ImageForm.Large;
        _bigger.IsVisible = isThere && !isFull;
        Name(_bigger, scene.Form == ImageForm.Small ? ImageScene.Bigger : ImageScene.FullScreen);
        (_head.Height, _head.Margin) = isFull ? (28, new Thickness(22, 20)) : (ImageLayout.Header, new Thickness(ImageLayout.Inset, 0));
        foreach (var button in new[] { _close, _before, _smallerLeft, _save }) button.Background = isFull ? OnPicture : Quiet;
        _left.Spacing = _right.Spacing = isFull ? 8 : 6;

        _image.IsVisible = isThere;
        _image.Opacity = scene.IsMaking ? 0.45 : 1;
        _ground.IsVisible = !isThere || _bitmap is null;
        _mark.Figure = _state.MarkFigure;
        _mark.IsVisible = scene.IsMaking && !isThere;
        Lighten(scene.IsMaking ? place.Picture.Width : 0);
        string? problem = scene.Problem ?? (isThere && _bitmap is null ? ImageScene.CannotShow : null);
        _problem.Text = problem;
        _trouble.IsVisible = problem is not null;
        _again.IsVisible = scene.Problem is not null;
        bool isSaved = scene.Picture?.SavedAs is not null;
        ((Avalonia.Controls.Shapes.Path)_save.Content!).Data = UiKit.Geo(isSaved ? ImageSigns.Folder : ImageSigns.Save);
        Name(_save, isSaved ? ImageScene.ShowSaved : ImageScene.Save);
        _save.IsVisible = isThere && !scene.IsMaking && _bitmap is not null;

        _words.Watermark = scene.Hint;
        _note.Text = scene.Note;
        _box.Background = isFull ? FieldOnPicture : Field;
        (_foot.Width, _foot.Margin) = isFull ? (480, new Thickness(0, 0, 0, 20)) : (double.NaN, new Thickness(ImageLayout.Inset, 0, ImageLayout.Inset, 12));
        Colour();
        Uncover();
    }

    /// <summary>The words and buttons lie on the picture in full screen, so they only show when they are wanted.</summary>
    private void Uncover()
    {
        if (_scene is not { } scene) return;
        bool isWanted = scene.Form != ImageForm.Full || _isPointedAt || _words.IsFocused && _hasKeyboard && !string.IsNullOrEmpty(_words.Text) || scene.IsMaking || scene.Problem is not null;
        foreach (var part in new Control[] { _head, _foot }) (part.Opacity, part.IsHitTestVisible) = (isWanted ? 1 : 0, isWanted);
    }

    private void Colour()
    {
        bool hasWords = !string.IsNullOrWhiteSpace(_words.Text);
        _send.Background = hasWords ? Blue : Quiet;
        _send.Opacity = hasWords ? 1 : 0.6;
        Uncover();
    }

    /// <summary>A light that wanders over what is being made. 0: none.</summary>
    private void Lighten(double width)
    {
        if (width <= 0)
        {
            _light.Children.Clear();
            return;
        }
        if (_light.Children is [Control { Tag: double same }] && same == width) return;
        double from = -0.8 * width, to = 1.1 * width;
        var beam = new Border
        {
            Width = width * 0.7, HorizontalAlignment = HorizontalAlignment.Left, Tag = width, RenderTransform = new TranslateTransform(from, 0),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#00FFFFFF"), 0), new GradientStop(Color.Parse("#21FFFFFF"), 0.5), new GradientStop(Color.Parse("#00FFFFFF"), 1) }
            }
        };
        if (!_state.KeepsStill)
            beam.Styles.Add(new Style(static x => x.OfType<Border>())
            {
                Animations =
                {
                    new Animation
                    {
                        Duration = TimeSpan.FromSeconds(1.7), IterationCount = IterationCount.Infinite, Easing = new SineEaseInOut(),
                        Children =
                        {
                            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(TranslateTransform.XProperty, from) } },
                            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(TranslateTransform.XProperty, to) } }
                        }
                    }
                }
            });
        _light.Children.Clear();
        _light.Children.Add(beam);
    }

    private static StackPanel Row(HorizontalAlignment side, params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center };
        row.Children.AddRange(buttons);
        return row;
    }

    private static Button Round(string lines, string name, Action click, double size = 28)
    {
        var button = UiKit.Button(string.Empty, click);
        button.Content = new Avalonia.Controls.Shapes.Path { Data = UiKit.Geo(lines), Stroke = Sign, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Width = 10, Height = 10, Stretch = Stretch.None };
        (button.Width, button.Height, button.Padding, button.Background, button.CornerRadius, button.Cursor) = (size, size, default, Quiet, new CornerRadius(size / 2), Cursor.Default);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        // The words box keeps the keyboard, and Return is for that.
        button.Focusable = false;
        Name(button, name);
        return button;
    }

    private static void Name(Button button, string name)
    {
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
    }

    // ---------------- its place ----------------

    private static PixelPoint Corner(RectD window) => new((int)window.X, (int)window.Y);

    private void Put(ImageForm form, RectD window, double scale)
    {
        if (form == ImageForm.Full)
        {
            if (WindowState == WindowState.FullScreen) return;
            Position = Corner(window);
            CanResize = true;
            // GNOME gives the whole screen only to an ordinary window.
            WindowHints.SetWindowType(this, "NORMAL");
            WindowState = WindowState.FullScreen;
            return;
        }
        LeaveFullScreen();
        (Width, Height) = (window.Width / scale, window.Height / scale);
        Position = Corner(window);
    }

    /// <summary>Also over the whole screen Benson's bar shows, and what it answers. The window manager takes a moment to put this one there.</summary>
    private void KeepBelow()
    {
        Raise();
        DispatcherTimer.RunOnce(Raise, TimeSpan.FromMilliseconds(250));

        void Raise()
        {
            if (_disposed || !IsVisible || _desk.Form != ImageForm.Full) return;
            foreach (var window in Before()) WindowHints.Raise(window);
        }
    }

    private void LeaveFullScreen()
    {
        if (WindowState != WindowState.FullScreen) return;
        WindowState = WindowState.Normal;
        WindowHints.SetWindowType(this, "UTILITY");
        CanResize = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // The window manager may have moved it when it was given another size.
        if (change.Property == ClientSizeProperty && IsVisible && WindowState == WindowState.Normal && _place is { } place && Position != Corner(place.Window)) Position = Corner(place.Window);
    }

    /// <param name="isOver">The image is not only out of the way for a moment.</param>
    private void Leave(bool isOver)
    {
        GiveKeyboardBack();
        LeaveFullScreen();
        bool wasThere = IsVisible;
        if (wasThere) Hide();
        _place = null;
        Lighten(0);
        if (isOver)
        {
            _words.Text = string.Empty;
            _scene = null;
            Forget();
        }
        if (wasThere) Moved();
    }

    /// <summary>In pixels, for screenshots and for clicks that have to get past it. Null while it isn't there.</summary>
    public RectD? ScreenRect() => IsVisible ? _place?.Window : null;

    /// <summary>The card under the bar: others keep clear of it.</summary>
    public RectD? SmallRect() => _scene?.Form == ImageForm.Small ? ScreenRect() : null;

    /// <summary>Without a compositor nothing can be seen through it, so Benson would only see itself.</summary>
    public void MakeRoom()
    {
        if (IsVisible && _desk.Form != ImageForm.Small) Shrunk();
    }

    private void Shrunk()
    {
        _desk.Show(ImageForm.Small);
        Sync();
    }

    /// <summary>While Benson presses what lies under it, it is small and the press goes through it. On any thread.</summary>
    public async Task<T> WithDodgeAsync<T>(PointD point, Func<Task<T>> action)
    {
        bool dodges = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed || ScreenRect() is not { } frame || !frame.InsetBy(-8, -8).Contains(point)) return false;
            if (_desk.Form != ImageForm.Small) Shrunk();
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

    // ---------------- the user's hand on it ----------------

    private void PointAt(bool isPointedAt)
    {
        _isPointedAt = isPointedAt;
        Uncover();
    }

    /// <summary>A press that moved is no click.</summary>
    private void Released(Point at)
    {
        if (_pressed is not { } start) return;
        _pressed = null;
        if (Point.Distance(start, at) <= 3) Grow(ImageLayout.AfterClick(_desk.Form));
    }

    /// <summary>For the Escape key, and to notice when the user goes elsewhere.</summary>
    private void Grow(ImageForm form)
    {
        _desk.Show(form);
        Sync();
        TakeKeyboard();
    }

    private void SaveOrShow()
    {
        if (_scene?.Picture?.SavedAs is { } there && File.Exists(there))
        {
            // The folder comes to the front, which it can't while this window is typed into.
            GiveKeyboardBack();
            _showInFolder(there);
        }
        else _ = Task.Run(_desk.Save);
    }

    private void Send()
    {
        string words = _words.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(words)) return;
        _words.Text = string.Empty;
        _desk.Change(words);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return && _words.IsFocused) Send();
        // First what is being written, then one size smaller.
        else if (e.Key == Key.Escape && !string.IsNullOrWhiteSpace(_words.Text)) _words.Text = string.Empty;
        else if (e.Key == Key.Escape) _desk.Shrink();
        else return;
        e.Handled = true;
    }

    // ---------------- the keyboard ----------------

    private void Write()
    {
        TakeKeyboard();
        _words.Focus();
    }

    private void TakeKeyboard()
    {
        nuint front = WindowHints.ActiveWindow(), own = WindowHints.Xid(this);
        if (front != 0 && !WindowHints.IsOurs(front)) _previous = front;
        _hasKeyboard = true;
        _watch.Stop();
        WindowHints.TakeKeyboard(this, true);
        Activate();
        WindowHints.Activate(own);
    }

    /// <summary>Over the whole screen there is nothing else to type to, and Escape makes it smaller.</summary>
    private void KeepFullReady()
    {
        if (!_disposed && IsVisible && _desk.Form == ImageForm.Full && !_hasKeyboard && _state.Phase == JarvisPhase.Sleeping) TakeKeyboard();
    }

    private void GiveKeyboardBack()
    {
        if (!_hasKeyboard) return;
        _hasKeyboard = false;
        WindowHints.TakeKeyboard(this, false);
        HandOn();
        // Over the whole screen, it goes smaller once another app comes up.
        if (_desk.Form == ImageForm.Full) _watch.Start();
    }

    /// <summary>To the app the user was in: what they ask for next is about that one.</summary>
    private void HandOn()
    {
        if (_previous != 0) WindowHints.Activate(_previous);
    }

    /// <summary>The user, or Benson, went to another app. Typing to Benson is no other app.</summary>
    private void LostKeyboard()
    {
        if (!_hasKeyboard) return;
        _hasKeyboard = false;
        WindowHints.TakeKeyboard(this, false);
        if (WindowHints.ActiveWindow() is var front and not 0 && !WindowHints.IsOurs(front)) LeaveFull();
        else if (_desk.Form == ImageForm.Full) _watch.Start();
    }

    private void LeaveFull()
    {
        _watch.Stop();
        if (IsVisible && _desk.Form == ImageForm.Full) _desk.Show(ImageForm.Large);
    }

    public void DisposeWindow()
    {
        _disposed = true;
        _watch.Stop();
        _desk.Changed -= OnChanged;
        _state.PropertyChanged -= OnStateChanged;
        try { Close(); } catch { }
        Forget();
    }

    /// <summary>For tests.</summary>
    internal (Border Stage, TextBox Words, Button Save, TextBlock Problem) Inside => (_stage, _words, _save, _problem);
}
