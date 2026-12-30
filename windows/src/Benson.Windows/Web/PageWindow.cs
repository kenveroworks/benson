using Benson.Core.Errands;
using Benson.Core.Models;
using Benson.Windows.UI;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfMedia = System.Windows.Media;

namespace Benson.Windows.Web;

/// <summary>
/// The page of a background task in full size, for the user's own hand: to sign in, to look, to finish it themselves. While it
/// is open the task waits. The line at the top is Benson's: nothing that a page draws can stand there.
/// </summary>
internal sealed class PageWindow : Wpf.Window
{
    private const double BarHeight = 40;

    private readonly Errand _errand;
    private readonly IPlacedPage _page;
    private readonly ErrandDesk _desk;
    private readonly WpfControls.TextBlock _lock, _site;
    private readonly WpfControls.Grid _stage = new() { Background = WpfHelpers.WhiteBrush };

    /// <summary>Null when its page is not one of this browser's.</summary>
    public static PageWindow? Open(Errand errand, ErrandDesk desk)
    {
        if (errand.Page.View is not IPlacedPage page) return null;
        var window = new PageWindow(errand, page, desk);
        window.Show();
        window.Activate();
        return window;
    }

    private PageWindow(Errand errand, IPlacedPage page, ErrandDesk desk)
    {
        (_errand, _page, _desk) = (errand, page, desk);
        Title = errand.Name;
        Background = WpfHelpers.HexBrush("#FF1C1F26");
        Foreground = WpfHelpers.WhiteBrush;
        FontFamily = WpfHelpers.UiFont;
        WindowStartupLocation = Wpf.WindowStartupLocation.CenterScreen;
        var area = Wpf.SystemParameters.WorkArea;
        (Width, Height) = (Math.Min(ErrandPage.Width, area.Width - 40), Math.Min(ErrandPage.Height + BarHeight, area.Height - 60));
        // What the user sees when they are signed in is not for the AI's pictures of the screen.
        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        var back = WpfHelpers.MakeModernButton("\u2190", errand.Page.View.GoBack, cornerRadius: 6, fontSize: 13, toolTip: ErrandFace.Back);
        _lock = Words(string.Empty);
        _lock.FontFamily = new WpfMedia.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        _site = Words(string.Empty);
        var waits = Words(ErrandFace.Waits);
        waits.Foreground = WpfHelpers.TextSecondaryBrush;
        waits.HorizontalAlignment = Wpf.HorizontalAlignment.Right;
        var done = WpfHelpers.MakeModernButton(ErrandFace.GiveBack, Close, cornerRadius: 6, fontSize: 12, isPrimary: true);
        var bar = new WpfControls.Grid { Height = BarHeight, Margin = new Wpf.Thickness(12, 0, 12, 0) };
        foreach (var width in new[] { Wpf.GridLength.Auto, Wpf.GridLength.Auto, Wpf.GridLength.Auto, new Wpf.GridLength(1, Wpf.GridUnitType.Star), Wpf.GridLength.Auto }) bar.ColumnDefinitions.Add(new() { Width = width });
        int column = 0;
        foreach (var part in new Wpf.FrameworkElement[] { back, _lock, _site, waits, done })
        {
            if (column > 0) part.Margin = new Wpf.Thickness(10, 0, 0, 0);
            WpfControls.Grid.SetColumn(part, column++);
            bar.Children.Add(part);
        }
        var all = new WpfControls.DockPanel();
        WpfControls.DockPanel.SetDock(bar, WpfControls.Dock.Top);
        all.Children.Add(bar);
        all.Children.Add(_stage);
        Content = all;

        page.Moved += SayWhere;
        page.Touched += Touched;
        // Whoever types something here shows it what is only theirs. The web view tells of its own keys and clicks.
        PreviewKeyDown += (_, _) => Touched();
        _stage.SizeChanged += (_, _) => PlacePage();
        Loaded += (_, _) => PlacePage();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(PlacePage);
        Closed += (_, _) => End();
        SayWhere();
    }

    private static WpfControls.TextBlock Words(string words) => new() { Text = words, FontSize = 12.5, VerticalAlignment = Wpf.VerticalAlignment.Center, TextTrimming = Wpf.TextTrimming.CharacterEllipsis };

    private void Touched() => _desk.UserDidSomething();

    private void PlacePage()
    {
        if (!IsLoaded || _stage.ActualWidth < 1 || WindowState == Wpf.WindowState.Minimized) return;
        double scale = WpfHelpers.GetDpiScale(this);
        var corner = _stage.TranslatePoint(default, this);
        // The window itself has no rim on the inside, so this counts from the corner of what is drawn in.
        _page.PutIn(this, new RectD(corner.X * scale, corner.Y * scale, _stage.ActualWidth * scale, _stage.ActualHeight * scale));
    }

    private void SayWhere()
    {
        var address = _errand.Page.Address;
        bool isSafe = address?.Scheme == "https";
        // A closed lock, or a warning.
        _lock.Text = isSafe ? "\uE72E" : "\uE7BA";
        _lock.Foreground = isSafe ? WpfHelpers.TextSecondaryBrush : WpfHelpers.AccentAmberBrush;
        // The end of a name says whose it is, so that part always stays.
        string host = address?.IdnHost ?? string.Empty;
        _site.Text = host.Length > 60 ? "\u2026" + host[^59..] : host;
    }

    private void End()
    {
        _page.Moved -= SayWhere;
        _page.Touched -= Touched;
        _page.PutOnShelf();
        if (_desk.Opened == _errand) _desk.LetGo();
    }
}
