using System.ComponentModel;
using System.IO;
using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Windows.Native;
using ImageLayout = Benson.Core.Images.ImageLayout;
using Wpf = System.Windows;
using WpfAnimation = System.Windows.Media.Animation;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfImaging = System.Windows.Media.Imaging;
using WpfInput = System.Windows.Input;
using WpfInterop = System.Windows.Interop;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// The image Benson has made: small under the bar, large, or over the whole screen. The same card as on the Mac
/// (ImageCard.swift) and on Linux. It never takes the keyboard by itself, except over the whole screen, where there is
/// nothing else to type to. <see cref="ImageDesk"/> decides, this draws.
/// </summary>
internal sealed class ImageWindow : Wpf.Window
{
    private static readonly WpfMedia.Brush Soft = Hex("#B8FFFFFF"), Grey = Hex("#8CFFFFFF"), Edge = Hex("#21FFFFFF"), Sign = Hex("#CCFFFFFF"), Quiet = Hex("#1AFFFFFF"),
        Pointed = Hex("#33FFFFFF"), OnPicture = Hex("#9E000000"), Field = Hex("#17FFFFFF"), FieldOnPicture = Hex("#A7232323"), Blue = Hex("#FF0A6EED"), Ground = Hex("#0FFFFFFF"), Hint = Hex("#6BFFFFFF");
    private const double Fade = 0.18;

    private readonly AppState _state;
    private readonly ImageDesk _desk;
    private readonly Action<string> _showInFolder;
    private readonly WpfThreading.DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(400) };

    private readonly WpfControls.Border _card, _stage, _picture, _light, _trouble, _box, _outline;
    private readonly WpfMedia.ImageBrush _image = new() { Stretch = WpfMedia.Stretch.Uniform };
    private readonly BensonMarkView _mark = new(40) { HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center };
    private readonly WpfControls.TextBlock _title, _problem, _note, _hint;
    private readonly WpfControls.Grid _head;
    private readonly WpfControls.StackPanel _foot, _left, _right;
    private readonly WpfControls.Button _close, _before, _smallerLeft, _smaller, _bigger, _save, _again, _send;
    private readonly WpfControls.TextBox _words;

    private WpfImaging.BitmapSource? _bitmap;
    /// <summary>Whose bitmap it is, and which one is being read.</summary>
    private Guid? _loaded, _loading;
    private ImageScene? _scene;
    private ImagePlace? _place;
    private PointD? _pressed;
    private IntPtr _previous;
    private bool _hasKeyboard, _isPointedAt, _isGone, _isHidden;
    private double _lit;
    private int _isSyncing, _dodges;

    /// <summary>It came, went or moved.</summary>
    public Action Moved { get; set; } = static () => { };

    public ImageWindow(AppState state, ImageDesk desk, Action<string> showInFolder)
    {
        (_state, _desk, _showInFolder) = (state, desk, showInFolder);
        Title = "Image";
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.WhiteBrush;
        WpfMedia.RenderOptions.SetBitmapScalingMode(_image, WpfMedia.BitmapScalingMode.HighQuality);

        _title = Text(13, Soft, Wpf.FontWeights.Medium);
        (_title.HorizontalAlignment, _title.VerticalAlignment, _title.TextTrimming) = (Wpf.HorizontalAlignment.Center, Wpf.VerticalAlignment.Center, Wpf.TextTrimming.CharacterEllipsis);
        _close = Round(ImageSigns.Close, ImageScene.Close, _desk.Close);
        _before = Round(ImageSigns.Before, ImageScene.Before, () => _desk.Back());
        _smallerLeft = Round(ImageSigns.Smaller, ImageScene.Smaller, _desk.Shrink);
        _save = Round(ImageSigns.Save, ImageScene.Save, SaveOrShow);
        _smaller = Round(ImageSigns.Smaller, ImageScene.Smaller, _desk.Shrink);
        _bigger = Round(ImageSigns.Bigger, ImageScene.Bigger, () => Grow(_desk.Form == ImageForm.Small ? ImageForm.Large : ImageForm.Full));
        (_left, _right) = (Row(Wpf.HorizontalAlignment.Left, _close, _before, _smallerLeft), Row(Wpf.HorizontalAlignment.Right, _save, _smaller, _bigger));
        _head = new WpfControls.Grid { VerticalAlignment = Wpf.VerticalAlignment.Top };
        foreach (var part in new Wpf.UIElement[] { _title, _left, _right }) _head.Children.Add(part);

        _problem = Text(14, WpfHelpers.WhiteBrush, Wpf.FontWeights.Medium);
        (_problem.TextWrapping, _problem.TextAlignment) = (Wpf.TextWrapping.Wrap, Wpf.TextAlignment.Center);
        _again = StatusPillWindow.MakeConfirmButton(ImageScene.TryAgain, "#FF0A6EED", "#FF2A84F5", _desk.TryAgain, isSmall: true);
        (_again.HorizontalAlignment, _again.Margin, _again.Focusable) = (Wpf.HorizontalAlignment.Center, new Wpf.Thickness(0, 12, 0, 0), false);
        var trouble = new WpfControls.StackPanel();
        trouble.Children.Add(_problem);
        trouble.Children.Add(_again);
        _trouble = new WpfControls.Border
        {
            Background = Hex("#C7000000"), CornerRadius = new Wpf.CornerRadius(16), Padding = new Wpf.Thickness(18), MaxWidth = 300,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center, Child = trouble
        };
        _picture = new WpfControls.Border { Background = _image };
        _light = new WpfControls.Border { IsHitTestVisible = false };
        var layers = new WpfControls.Grid();
        foreach (var part in new Wpf.UIElement[] { _picture, _light, _mark, _trouble }) layers.Children.Add(part);
        _stage = new WpfControls.Border { Background = WpfHelpers.TransparentBrush, Child = layers };

        _words = new WpfControls.TextBox
        {
            Background = WpfHelpers.TransparentBrush, BorderThickness = default, Foreground = WpfHelpers.WhiteBrush, CaretBrush = WpfHelpers.WhiteBrush, FontSize = 13.5,
            Padding = new Wpf.Thickness(12, 0, 4, 0), VerticalContentAlignment = Wpf.VerticalAlignment.Center, FocusVisualStyle = null
        };
        _hint = Text(13.5, Hint);
        (_hint.Margin, _hint.VerticalAlignment, _hint.IsHitTestVisible, _hint.TextTrimming) = (new Wpf.Thickness(14, 0, 4, 0), Wpf.VerticalAlignment.Center, false, Wpf.TextTrimming.CharacterEllipsis);
        _send = Round(ImageSigns.Send, ImageScene.Send, Send, size: 24);
        _send.Margin = new Wpf.Thickness(0, 0, 6, 0);
        var line = new WpfControls.Grid();
        line.ColumnDefinitions.Add(new WpfControls.ColumnDefinition());
        line.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        WpfControls.Grid.SetColumn(_send, 1);
        foreach (var part in new Wpf.UIElement[] { _words, _hint, _send }) line.Children.Add(part);
        _box = new WpfControls.Border { Height = ImageLayout.Field, CornerRadius = new Wpf.CornerRadius(ImageLayout.Field / 2), Child = line, Cursor = WpfInput.Cursors.IBeam };
        _note = Text(11, Grey);
        (_note.Height, _note.HorizontalAlignment, _note.Margin) = (ImageLayout.Note, Wpf.HorizontalAlignment.Center, new Wpf.Thickness(0, 8, 0, 0));
        _foot = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Bottom };
        _foot.Children.Add(_box);
        _foot.Children.Add(_note);

        _outline = new WpfControls.Border { BorderBrush = Edge, BorderThickness = new Wpf.Thickness(1), IsHitTestVisible = false };
        var whole = new WpfControls.Grid();
        foreach (var part in new Wpf.UIElement[] { _stage, _head, _foot, _outline }) whole.Children.Add(part);
        _card = new WpfControls.Border { Background = WpfHelpers.BlackBrush, Child = whole };
        Content = _card;

        _stage.MouseLeftButtonDown += (_, e) => { if (_scene?.Picture is not null && !Within(e.OriginalSource, _trouble)) _pressed = WpfHelpers.PointerPosition(); };
        _stage.MouseLeftButtonUp += (_, _) => Released();
        _stage.MouseMove += (_, e) => DragOut(e);
        MouseEnter += (_, _) => PointAt(true);
        MouseLeave += (_, _) => PointAt(false);
        _box.PreviewMouseLeftButtonDown += (_, e) => { if (!Within(e.OriginalSource, _send)) Write(); };
        _words.TextChanged += (_, _) => Colour();
        PreviewKeyDown += OnKey;
        Closing += (_, e) => { if (!_isGone) e.Cancel = true; };
        Deactivated += (_, _) => LostKeyboard();
        // The bar gives the keyboard back to the window it had it from, and that can be this one.
        Activated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!_hasKeyboard) HandOn();
            Win32.KeepBelowOurs(Own);
        });
        // On a display with another scale Windows gives it a size of its own.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (_place is { } at) WpfHelpers.SetWindowPhysicalBounds(this, at.Window); });
        SetStyles();
        HideFromPictures();
        _watch.Tick += (_, _) => { if (WpfHelpers.GetForegroundWindow() is var front && front != IntPtr.Zero && front != _previous && !Win32.IsOurs(front)) LeaveFull(); };
        _desk.Changed += OnChanged;
        _state.PropertyChanged += OnStateChanged;
    }

    private IntPtr Own => new WpfInterop.WindowInteropHelper(this).Handle;

    // ---------------- what stands there ----------------

    /// <summary>One after the other, however many changes come in at once, and on this thread.</summary>
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _isSyncing, 1) == 0) Dispatcher.BeginInvoke(Sync);
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.TopBarPlace) or nameof(AppState.PendingConfirmation) or nameof(AppState.UpdateCard) or nameof(AppState.ShowsMascot):
                OnChanged();
                break;
            case nameof(AppState.StealthOnScreenShare):
                Dispatcher.BeginInvoke(HideFromPictures);
                break;
            case nameof(AppState.Phase):
                Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Send, () =>
                {
                    HideFromPictures();
                    // What the user says now is about the app they are in.
                    if (_state.Phase != JarvisPhase.Sleeping && string.IsNullOrWhiteSpace(_words.Text)) GiveKeyboardBack();
                    else if (_state.Phase == JarvisPhase.Sleeping) KeepFullReady();
                });
                break;
        }
    }

    /// <summary>Benson looks at what lies under it, and not at its own image.</summary>
    private void HideFromPictures()
    {
        bool hides = _state.StealthOnScreenShare || _state.Phase is JarvisPhase.Listening or JarvisPhase.Thinking or JarvisPhase.Acting;
        if (hides == _isHidden) return;
        _isHidden = hides;
        WpfHelpers.SetStealthExcludeFromCapture(this, hides);
    }

    public void Sync()
    {
        Interlocked.Exchange(ref _isSyncing, 0);
        if (_isGone) return;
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
        var size = scene.Picture is not null && _bitmap is { } bitmap ? new SizeD(bitmap.PixelWidth, bitmap.PixelHeight) : (SizeD?)null;
        var place = ImageLayout.Place(scene.Form, size, at);
        Draw(scene, place);
        if (_place?.Window == place.Window && IsVisible && before?.Form == scene.Form) return;
        _place = place;
        // Before it shows, or it would be seen in its old place for a moment.
        WpfHelpers.EnsureWindowHandle(this);
        WpfHelpers.SetWindowPhysicalBounds(this, place.Window);
        if (!IsVisible)
        {
            _card.BeginAnimation(OpacityProperty, null);
            _card.Opacity = _state.KeepsStill ? 1 : 0;
            Show();
            WpfHelpers.SetWindowPhysicalBounds(this, place.Window);
            To(_card, 1);
        }
        if (scene.IsMaking) _mark.Show(BensonMark.Palette.Blue, BensonMark.Motion.Breathing);
        if (before?.Form != scene.Form) KeepFullReady();
        // Also over the whole screen Benson's bar shows, and what it answers.
        Win32.KeepBelowOurs(Own);
        Moved();
    }

    private void Read(ImagePicture picture)
    {
        if (_loading == picture.Id) return;
        _loading = picture.Id;
        _ = Task.Run(() =>
        {
            WpfImaging.BitmapSource? read = null;
            try { read = WpfHelpers.DecodeImageFromBytes(File.ReadAllBytes(picture.File)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Dispatcher.BeginInvoke(() =>
            {
                if (_isGone || _loading != picture.Id) return;
                (_bitmap, _loaded, _loading, _image.ImageSource) = (read, picture.Id, null, read);
                Sync();
            });
        });
    }

    private void Forget() => (_image.ImageSource, _bitmap, _loaded, _loading) = (null, null, null, null);

    private void Draw(ImageScene scene, ImagePlace place)
    {
        bool isFull = scene.Form == ImageForm.Full, isThere = scene.Picture is not null;
        var corner = new Wpf.CornerRadius(isFull ? 0 : ImageLayout.PictureCorner);
        _card.CornerRadius = _outline.CornerRadius = new Wpf.CornerRadius(isFull ? 0 : ImageLayout.Corner);
        Shows(_outline, !isFull);
        (_stage.Width, _stage.Height, _picture.CornerRadius, _light.CornerRadius) = (place.Picture.Width, place.Picture.Height, corner, corner);
        (_stage.VerticalAlignment, _stage.Margin) = isFull ? (Wpf.VerticalAlignment.Center, default) : (Wpf.VerticalAlignment.Top, new Wpf.Thickness(0, ImageLayout.Header, 0, 0));
        _stage.Cursor = isThere ? WpfInput.Cursors.Hand : null;
        WpfAutomation.AutomationProperties.SetName(_picture, scene.Picture?.Asked ?? string.Empty);

        _title.Text = scene.Title;
        Shows(_title, !isFull);
        // In the middle, clear of the buttons on both sides.
        _title.Margin = new Wpf.Thickness(scene.Form == ImageForm.Large ? 108 : 74, 0, scene.Form == ImageForm.Large ? 108 : 74, 0);
        Shows(_before, scene.CanGoBack);
        Shows(_smallerLeft, isFull);
        Shows(_smaller, scene.Form == ImageForm.Large);
        Shows(_bigger, isThere && !isFull);
        Shows(_save, isThere && !scene.IsMaking && _bitmap is not null);
        Name(_bigger, scene.Form == ImageForm.Small ? ImageScene.Bigger : ImageScene.FullScreen);
        (_head.Height, _head.Margin) = isFull ? (28, new Wpf.Thickness(22, 20, 22, 20)) : (ImageLayout.Header, new Wpf.Thickness(ImageLayout.Inset, 0, ImageLayout.Inset, 0));
        foreach (var button in new[] { _close, _before, _smallerLeft, _save }) button.Background = isFull ? OnPicture : Quiet;
        Space(_left, isFull ? 8 : 6);
        Space(_right, isFull ? 8 : 6);

        _picture.Background = isThere && _bitmap is not null ? _image : Ground;
        _image.Opacity = scene.IsMaking ? 0.45 : 1;
        _mark.Figure = _state.MarkFigure;
        Shows(_mark, scene.IsMaking && !isThere);
        Lighten(scene.IsMaking ? place.Picture.Width : 0);
        string? problem = scene.Problem ?? (isThere && _bitmap is null ? ImageScene.CannotShow : null);
        _problem.Text = problem;
        Shows(_trouble, problem is not null);
        Shows(_again, scene.Problem is not null);
        bool isSaved = scene.Picture?.SavedAs is not null;
        ((WpfShapes.Path)_save.Content).Data = Lines(isSaved ? ImageSigns.Folder : ImageSigns.Save);
        Name(_save, isSaved ? ImageScene.ShowSaved : ImageScene.Save);

        _hint.Text = scene.Hint;
        WpfAutomation.AutomationProperties.SetName(_words, scene.Hint);
        _note.Text = scene.Note;
        _box.Background = isFull ? FieldOnPicture : Field;
        (_foot.Width, _foot.Margin) = isFull ? (480, new Wpf.Thickness(0, 0, 0, 20)) : (double.NaN, new Wpf.Thickness(ImageLayout.Inset, 0, ImageLayout.Inset, 12));
        Colour();
    }

    /// <summary>The words and buttons lie on the picture in full screen, so they only show when they are wanted.</summary>
    private void Uncover()
    {
        if (_scene is not { } scene) return;
        bool isWanted = scene.Form != ImageForm.Full || _isPointedAt || _hasKeyboard && _words.Text.Length > 0 || scene.IsMaking || scene.Problem is not null;
        foreach (var part in new Wpf.FrameworkElement[] { _head, _foot })
        {
            part.IsHitTestVisible = isWanted;
            To(part, isWanted ? 1 : 0);
        }
    }

    private void Colour()
    {
        bool hasWords = !string.IsNullOrWhiteSpace(_words.Text);
        Shows(_hint, _words.Text.Length == 0);
        _send.Background = hasWords ? Blue : Quiet;
        _send.Opacity = hasWords ? 1 : 0.6;
        Uncover();
    }

    /// <summary>A light that wanders over what is being made. 0: none.</summary>
    private void Lighten(double width)
    {
        if (width == _lit) return;
        _lit = width;
        if (width <= 0 || _state.KeepsStill)
        {
            _light.Background = null;
            return;
        }
        var clear = WpfMedia.Color.FromArgb(0, 255, 255, 255);
        var way = new WpfMedia.TranslateTransform(-0.8, 0);
        var beam = new WpfMedia.LinearGradientBrush { StartPoint = new Wpf.Point(0, 0), EndPoint = new Wpf.Point(0.7, 0), RelativeTransform = way };
        beam.GradientStops.Add(new WpfMedia.GradientStop(clear, 0));
        beam.GradientStops.Add(new WpfMedia.GradientStop(WpfMedia.Color.FromArgb(33, 255, 255, 255), 0.5));
        beam.GradientStops.Add(new WpfMedia.GradientStop(clear, 1));
        way.BeginAnimation(WpfMedia.TranslateTransform.XProperty, new WpfAnimation.DoubleAnimation(-0.8, 1.1, TimeSpan.FromSeconds(1.7))
        {
            RepeatBehavior = WpfAnimation.RepeatBehavior.Forever, EasingFunction = new WpfAnimation.SineEase { EasingMode = WpfAnimation.EasingMode.EaseInOut }
        });
        _light.Background = beam;
    }

    // ---------------- its parts ----------------

    private static WpfMedia.Brush Hex(string colour) => WpfHelpers.Freeze(WpfHelpers.HexBrush(colour));

    private static WpfMedia.Geometry Lines(string sign) => WpfHelpers.Freeze(WpfMedia.Geometry.Parse(sign));

    private static void Shows(Wpf.UIElement part, bool isThere) => part.Visibility = isThere ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

    private void To(Wpf.UIElement part, double opacity)
    {
        if (_state.KeepsStill)
        {
            part.BeginAnimation(OpacityProperty, null);
            part.Opacity = opacity;
        }
        else if (part.Opacity != opacity) part.BeginAnimation(OpacityProperty, new WpfAnimation.DoubleAnimation(opacity, TimeSpan.FromSeconds(Fade)));
    }

    private static WpfControls.TextBlock Text(double size, WpfMedia.Brush colour, Wpf.FontWeight? weight = null) =>
        new() { FontFamily = WpfHelpers.UiFont, FontSize = size, Foreground = colour, FontWeight = weight ?? Wpf.FontWeights.Normal };

    private static WpfControls.StackPanel Row(Wpf.HorizontalAlignment side, params WpfControls.Button[] buttons)
    {
        var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = side, VerticalAlignment = Wpf.VerticalAlignment.Center };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    /// <summary>A gap at the inner side of each: hidden ones take none.</summary>
    private static void Space(WpfControls.StackPanel row, double gap)
    {
        bool isLeft = row.HorizontalAlignment == Wpf.HorizontalAlignment.Left;
        foreach (Wpf.FrameworkElement button in row.Children) button.Margin = isLeft ? new Wpf.Thickness(0, 0, gap, 0) : new Wpf.Thickness(gap, 0, 0, 0);
    }

    private static WpfControls.Button Round(string lines, string name, Action click, double size = 28)
    {
        var sign = new WpfShapes.Path
        {
            Data = Lines(lines), Stroke = Sign, StrokeThickness = 1.6, StrokeLineJoin = WpfMedia.PenLineJoin.Round, Width = 10, Height = 10, Stretch = WpfMedia.Stretch.None,
            StrokeStartLineCap = WpfMedia.PenLineCap.Round, StrokeEndLineCap = WpfMedia.PenLineCap.Round
        };
        // The words box keeps the keyboard, and Return is for that.
        var button = WpfHelpers.MakeModernButton(sign, click, cornerRadius: size / 2, padding: default(Wpf.Thickness), background: Quiet, hoverBackground: Pointed, borderBrush: WpfHelpers.TransparentBrush,
            toolTip: name, focusable: false);
        (button.Width, button.Height, button.Cursor) = (size, size, WpfInput.Cursors.Arrow);
        return button;
    }

    private static void Name(WpfControls.Button button, string name)
    {
        button.ToolTip = name;
        WpfAutomation.AutomationProperties.SetName(button, name);
    }

    private static bool Within(object? source, Wpf.DependencyObject whole)
    {
        for (var part = source as Wpf.DependencyObject; part is not null; part = part is WpfMedia.Visual ? WpfMedia.VisualTreeHelper.GetParent(part) : Wpf.LogicalTreeHelper.GetParent(part))
            if (part == whole) return true;
        return false;
    }

    // ---------------- its place ----------------

    /// <param name="isOver">The image is not only out of the way for a moment.</param>
    private void Leave(bool isOver)
    {
        GiveKeyboardBack();
        _watch.Stop();
        bool wasThere = IsVisible;
        if (wasThere) Hide();
        _place = null;
        Lighten(0);
        if (isOver)
        {
            _words.Clear();
            _scene = null;
            Forget();
        }
        if (wasThere) Moved();
    }

    /// <summary>In pixels, for clicks that have to get past it. Null while it isn't there.</summary>
    public RectD? ScreenRect() => IsVisible ? _place?.Window : null;

    /// <summary>The card under the bar: others keep clear of it.</summary>
    public RectD? SmallRect() => _scene?.Form == ImageForm.Small ? ScreenRect() : null;

    /// <summary>While Benson presses what lies under it, it is small and the press goes through it. On any thread.</summary>
    public async Task<T> WithDodgeAsync<T>(PointD point, Func<Task<T>> action)
    {
        if (_isGone || Dispatcher.HasShutdownStarted) return await action().ConfigureAwait(false);
        bool dodges = await Dispatcher.InvokeAsync(() =>
        {
            if (_isGone || ScreenRect() is not { } frame || !frame.InsetBy(-8, -8).Contains(point)) return false;
            if (_desk.Form != ImageForm.Small)
            {
                _desk.Show(ImageForm.Small);
                Sync();
            }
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

    private void SetStyles() => WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: _dodges > 0, noActivate: _dodges > 0 || !_hasKeyboard);

    // ---------------- the user's hand on it ----------------

    private void PointAt(bool isPointedAt)
    {
        _isPointedAt = isPointedAt;
        Uncover();
    }

    private void Released()
    {
        if (_pressed is null) return;
        _pressed = null;
        Grow(ImageLayout.AfterClick(_desk.Form));
    }

    /// <summary>A press that moves is no click: it takes the image along, as a file, into another app or a folder.</summary>
    private void DragOut(WpfInput.MouseEventArgs e)
    {
        if (_pressed is not { } start || _scene?.Picture is not { } picture) return;
        if (e.LeftButton != WpfInput.MouseButtonState.Pressed)
        {
            _pressed = null;
            return;
        }
        var now = WpfHelpers.PointerPosition();
        double across = now.X - start.X, along = now.Y - start.Y, far = 3 * WpfHelpers.GetDpiScale(this);
        if (across * across + along * along <= far * far) return;
        _pressed = null;
        if (!File.Exists(picture.File)) return;
        try { Wpf.DragDrop.DoDragDrop(_stage, new Wpf.DataObject(Wpf.DataFormats.FileDrop, new[] { picture.File }), Wpf.DragDropEffects.Copy); }
        catch (System.Runtime.InteropServices.COMException ex) { _state.AppendLog($"Image: it could not be dragged ({ex.HResult:X8})"); }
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
        if (_scene?.Picture?.SavedAs is { } there && File.Exists(there)) _showInFolder(there);
        else _ = Task.Run(_desk.Save);
    }

    private void Send()
    {
        string words = _words.Text;
        if (string.IsNullOrWhiteSpace(words)) return;
        _words.Clear();
        _desk.Change(words);
    }

    private void OnKey(object sender, WpfInput.KeyEventArgs e)
    {
        if (e.Key == WpfInput.Key.Enter && _words.IsKeyboardFocused) Send();
        // First what is being written, then one size smaller.
        else if (e.Key == WpfInput.Key.Escape && !string.IsNullOrWhiteSpace(_words.Text)) _words.Clear();
        else if (e.Key == WpfInput.Key.Escape) _desk.Shrink();
        else return;
        e.Handled = true;
    }

    // ---------------- the keyboard ----------------

    private void Write()
    {
        TakeKeyboard();
        _words.Focus();
        WpfInput.Keyboard.Focus(_words);
    }

    private async void TakeKeyboard()
    {
        if (!IsVisible) return;
        IntPtr front = WpfHelpers.GetForegroundWindow();
        if (front != IntPtr.Zero && !Win32.IsOurs(front)) _previous = front;
        _hasKeyboard = true;
        _watch.Stop();
        SetStyles();
        // Windows refuses it at times, and then the words would go to the app in front.
        for (int left = 4; left >= 0 && _hasKeyboard && !_isGone && !Win32.IsInFront(Own); left--)
        {
            Win32.EarnTheForeground();
            Activate();
            if (left > 0) await Task.Delay(40);
        }
        if (_hasKeyboard && !_isGone && !Win32.IsInFront(Own))
        {
            _hasKeyboard = false;
            SetStyles();
        }
    }

    /// <summary>Over the whole screen there is nothing else to type to, and Escape makes it smaller.</summary>
    private void KeepFullReady()
    {
        if (!_isGone && IsVisible && _desk.Form == ImageForm.Full && !_hasKeyboard && _state.Phase == JarvisPhase.Sleeping) TakeKeyboard();
    }

    private void GiveKeyboardBack()
    {
        if (!_hasKeyboard) return;
        _hasKeyboard = false;
        SetStyles();
        HandOn();
        // Over the whole screen, it goes smaller once another app comes up.
        if (_desk.Form == ImageForm.Full) _watch.Start();
    }

    /// <summary>To the app the user was in: what they ask for next is about that one.</summary>
    private void HandOn()
    {
        if (!_isGone && !_hasKeyboard && _previous != IntPtr.Zero && Win32.IsInFront(Own)) WpfHelpers.SetForegroundWindow(_previous);
    }

    /// <summary>The user, or Benson, went to another app. Typing to Benson is no other app.</summary>
    private void LostKeyboard()
    {
        if (!_hasKeyboard || _isGone) return;
        _hasKeyboard = false;
        SetStyles();
        if (WpfHelpers.GetForegroundWindow() is var front && front != IntPtr.Zero && !Win32.IsOurs(front)) LeaveFull();
        else if (_desk.Form == ImageForm.Full) _watch.Start();
    }

    private void LeaveFull()
    {
        _watch.Stop();
        if (IsVisible && _desk.Form == ImageForm.Full) _desk.Show(ImageForm.Large);
    }

    public void End()
    {
        if (_isGone) return;
        _isGone = true;
        _watch.Stop();
        _desk.Changed -= OnChanged;
        _state.PropertyChanged -= OnStateChanged;
        Close();
    }
}
