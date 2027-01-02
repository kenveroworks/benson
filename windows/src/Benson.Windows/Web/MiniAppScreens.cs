using System.Globalization;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Windows.UI;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfShell = System.Windows.Shell;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.Web;

/// <summary>The windows of the mini apps, with sealed pages in them.</summary>
internal sealed class MiniAppScreens(MakeSealedPage make, string version, WpfThreading.Dispatcher ui) : IMiniAppScreens
{
    public string Engine => $"WebView2 {version}";
    public IMiniAppScreen Make(MiniAppWindow window, int others) => new MiniAppScreen(window, make, others, ui);
    public async Task<ISealedPage?> MakeSealedPageAsync(string? saved = null) => await make(new SizeD(480, 640), saved, null).ConfigureAwait(false);
}

/// <summary>One mini app in a window that floats above the others and takes the keyboard only when the user clicks in it.</summary>
internal sealed class MiniAppScreen : IMiniAppScreen
{
    private readonly MiniAppWindow _app;
    private readonly MakeSealedPage _make;
    private readonly WpfThreading.Dispatcher _ui;
    // All on the thread of the windows.
    private MiniAppFrame? _frame;
    private ISealedPlacedPage? _page;
    private bool _isGone;

    public MiniAppScreen(MiniAppWindow app, MakeSealedPage make, int others, WpfThreading.Dispatcher ui)
    {
        (_app, _make, _ui) = (app, make, ui);
        Do(() =>
        {
            _frame = new MiniAppFrame(app, others);
            _frame.Closed += (_, _) =>
            {
                _app.HasClosed();
                End();
            };
            _frame.StageMoved += PlacePage;
            _frame.Say(hasPage: false);
            _frame.Show();
        });
    }

    private void Do(Action work)
    {
        if (_ui.HasShutdownStarted) return;
        _ui.BeginInvoke(() => { if (!_isGone) work(); });
    }

    public void Update() => Do(() => _frame?.Say(_page is not null));

    public async Task<bool> ShowAsync(MiniApp app, Func<bool> isStillWanted)
    {
        if (await _make(new SizeD(app.Width, app.Height), app.Saved, _app.Save).ConfigureAwait(false) is not { } page) return false;
        await page.LoadAsync(app.Html).ConfigureAwait(false);
        string? told = await page.AskAsync(MiniAppSeal.PageHeight).ConfigureAwait(false);
        var size = MiniAppPlaces.SizeOf(app, double.TryParse(told, NumberStyles.Float, CultureInfo.InvariantCulture, out double height) ? height : null);
        await _ui.InvokeAsync(() =>
        {
            if (_isGone || _frame is null || !isStillWanted())
            {
                page.Dispose();
                return;
            }
            _page?.Dispose();
            _page = page;
            _frame.Say(hasPage: true);
            _frame.Fit(size);
            PlacePage();
        });
        return true;
    }

    private void PlacePage()
    {
        if (_frame is not null) _page?.PutIn(_frame, _frame.Stage);
    }

    public void BringForward() => Do(() => _frame?.Raise());
    public void Close() => Do(End);

    private void End()
    {
        if (_isGone) return;
        _isGone = true;
        _page?.Dispose();
        _page = null;
        _frame?.Close();
    }
}

/// <summary>
/// The window: a line with its name, Keep and the cross, the app below it, and at the bottom what is happening to it. The
/// web view is a window of its own in there, and nothing can be drawn over it.
/// </summary>
internal sealed class MiniAppFrame : Wpf.Window
{
    private const double BarHeight = 34, Rim = 4;
    private static readonly WpfMedia.Brush Back = WpfHelpers.Freeze(WpfHelpers.HexBrush("#FF1C1F26"));

    private readonly MiniAppWindow _app;
    private readonly WpfControls.TextBlock _name, _noteTitle, _noteText, _line;
    private readonly WpfControls.Button _keep, _noteAgain, _lineAgain;
    private readonly WpfControls.Grid _note, _status, _stage = new();
    private readonly WpfControls.ProgressBar _noteBusy = Busy();
    private readonly int _others;

    public MiniAppFrame(MiniAppWindow app, int others)
    {
        (_app, _others) = (app, others);
        WindowStyle = Wpf.WindowStyle.None;
        ResizeMode = Wpf.ResizeMode.CanResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Back;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.WhiteBrush;
        MinWidth = 160;
        WpfShell.WindowChrome.SetWindowChrome(this, new WpfShell.WindowChrome { CaptionHeight = BarHeight, ResizeBorderThickness = new Wpf.Thickness(Rim), GlassFrameThickness = new Wpf.Thickness(0, 0, 0, 1), UseAeroCaptionButtons = false });
        // The AI wrote what is in it, so it must not come back to the AI as something seen on the screen.
        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        _name = Words(string.Empty, 12, isBold: true);
        _keep = Button(app.KeepButton, app.ToggleKept);
        var close = Button("\u00D7", Close);
        WpfAutomation.AutomationProperties.SetName(close, "Close");
        var bar = Columns(1, 0, 0);
        bar.Height = BarHeight;
        Put(bar, _name, 0, new Wpf.Thickness(12, 0, 8, 0));
        Put(bar, _keep, 1, new Wpf.Thickness(0, 0, 6, 0));
        Put(bar, close, 2, new Wpf.Thickness(0, 0, 6, 0));

        (_noteTitle, _noteText) = (Words(string.Empty, 13, isBold: true), Words(string.Empty, 12));
        _noteText.TextWrapping = Wpf.TextWrapping.Wrap;
        _noteAgain = Button(MiniAppWindow.TryAgainButton, app.TryAgain);
        _note = Columns(0, 1, 0);
        Put(_note, _noteBusy, 0, new Wpf.Thickness(16, 0, 0, 0));
        Put(_note, new WpfControls.StackPanel { Children = { _noteTitle, _noteText }, VerticalAlignment = Wpf.VerticalAlignment.Center }, 1, new Wpf.Thickness(12, 6, 12, 8));
        Put(_note, _noteAgain, 2, new Wpf.Thickness(0, 0, 12, 0));

        _line = Words(string.Empty, 12);
        _line.TextWrapping = Wpf.TextWrapping.Wrap;
        _lineAgain = Button(MiniAppWindow.TryAgainButton, app.TryAgain);
        _status = Columns(1, 0);
        Put(_status, _line, 0, new Wpf.Thickness(12, 7, 8, 7));
        Put(_status, _lineAgain, 1, new Wpf.Thickness(0, 0, 8, 0));

        var all = new WpfControls.Grid();
        foreach (var height in new[] { Wpf.GridLength.Auto, new Wpf.GridLength(1, Wpf.GridUnitType.Star), Wpf.GridLength.Auto }) all.RowDefinitions.Add(new() { Height = height });
        foreach (var (part, row) in new (Wpf.UIElement, int)[] { (bar, 0), (_note, 1), (_stage, 1), (_status, 2) })
        {
            WpfControls.Grid.SetRow(part, row);
            all.Children.Add(part);
        }
        // The rim is what the user pulls to make it bigger.
        _stage.Margin = new Wpf.Thickness(Rim, 0, Rim, Rim);
        Content = all;
        _stage.SizeChanged += (_, _) => StageMoved?.Invoke();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => StageMoved?.Invoke());
        SourceInitialized += (_, _) => PlaceAt((area, _) => MiniAppPlaces.First(Whole(MiniAppWindow.NoteSize), area, _others));
    }

    /// <summary>Where the page goes is different now.</summary>
    public event Action? StageMoved;

    /// <summary>In pixels of the window.</summary>
    public RectD Stage
    {
        get
        {
            double scale = WpfHelpers.GetDpiScale(this);
            var corner = _stage.TranslatePoint(default, this);
            return new RectD(corner.X * scale, corner.Y * scale, _stage.ActualWidth * scale, _stage.ActualHeight * scale);
        }
    }

    /// <summary>With the line at the top and the rim around it.</summary>
    private static SizeD Whole(SizeD page) => new(page.Width + 2 * Rim, page.Height + BarHeight + Rim);

    /// <summary>In the size of its page, with the top right corner where it is.</summary>
    public void Fit(SizeD page) => PlaceAt((area, now) => MiniAppPlaces.Resized(now, Whole(page), area));

    private void PlaceAt(Func<RectD, RectD, RectD> place)
    {
        var now = WpfHelpers.GetWindowPhysicalBounds(this);
        var screens = WpfHelpers.GetAllScreensInfo();
        var screen = screens.FirstOrDefault(s => s.PhysicalBounds.Contains(now.Center), screens[0]);
        double scale = screen.DpiScale;
        var to = place(screen.DipWorkArea, new RectD(now.X / scale, now.Y / scale, now.Width / scale, now.Height / scale));
        WpfHelpers.SetWindowPhysicalBounds(this, new RectD(to.X * scale, to.Y * scale, to.Width * scale, to.Height * scale));
    }

    public void Say(bool hasPage)
    {
        string? problem = _app.Problem;
        Title = _name.Text = _app.Name;
        _keep.Visibility = Shown(_app.App is not null);
        _keep.Content = _app.KeepButton;
        _keep.ToolTip = _app.KeepHelp;
        _note.Visibility = Shown(!hasPage);
        _stage.Visibility = Shown(hasPage);
        _noteBusy.Visibility = _noteTitle.Visibility = Shown(problem is null);
        _noteAgain.Visibility = Shown(problem is not null);
        _noteTitle.Text = _app.NoteTitle;
        _noteText.Text = problem ?? MiniAppWindow.NoteText;
        string? line = hasPage ? _app.StatusLine : null;
        _status.Visibility = Shown(line is not null);
        _line.Text = line ?? string.Empty;
        _lineAgain.Visibility = Shown(!_app.IsBuilding);
        UpdateLayout();
    }

    /// <summary>In front of the other windows, without the keyboard.</summary>
    public void Raise()
    {
        Topmost = false;
        Topmost = true;
    }

    protected override void OnKeyDown(WpfInput.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e is { Key: WpfInput.Key.W, KeyboardDevice.Modifiers: WpfInput.ModifierKeys.Control }) Close();
    }

    private static Wpf.Visibility Shown(bool isShown) => isShown ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    private static WpfControls.ProgressBar Busy() => new() { IsIndeterminate = true, Width = 26, Height = 4, VerticalAlignment = Wpf.VerticalAlignment.Center };

    private static WpfControls.TextBlock Words(string words, double size, bool isBold = false) => new()
    {
        Text = words, FontSize = size, FontWeight = isBold ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Normal, TextTrimming = Wpf.TextTrimming.CharacterEllipsis, VerticalAlignment = Wpf.VerticalAlignment.Center
    };

    private static WpfControls.Button Button(string label, Action click)
    {
        var button = WpfHelpers.MakeModernButton(label, click, cornerRadius: 6, padding: new Wpf.Thickness(9, 3, 9, 3), fontSize: 11, focusable: false);
        WpfShell.WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        return button;
    }

    /// <summary>One for each number: 0 is as wide as what is in it, 1 takes the rest.</summary>
    private static WpfControls.Grid Columns(params int[] widths)
    {
        var grid = new WpfControls.Grid();
        foreach (int width in widths) grid.ColumnDefinitions.Add(new() { Width = width == 0 ? Wpf.GridLength.Auto : new Wpf.GridLength(width, Wpf.GridUnitType.Star) });
        return grid;
    }

    private static void Put(WpfControls.Grid grid, Wpf.FrameworkElement part, int column, Wpf.Thickness margin)
    {
        part.Margin = margin;
        WpfControls.Grid.SetColumn(part, column);
        grid.Children.Add(part);
    }
}
