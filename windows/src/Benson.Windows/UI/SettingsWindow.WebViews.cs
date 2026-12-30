using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>The parts of Settings that need a web view: the mini apps, and the browser that Benson has to itself.</summary>
public sealed partial class SettingsWindow
{
    private MiniAppsCard? _miniApps;
    private WpfControls.Border? _miniAppsCard;
    private Wpf.FrameworkElement? _ownBrowserRow, _ownBrowserClear;
    private WpfControls.TextBlock? _ownBrowserDetail;

    public Func<MiniAppWindows?>? MiniApps { get; set; }
    public Func<ErrandDesk?>? BackgroundTasks { get; set; }
    /// <summary>Why there is no browser for them. Null while that is not known, and where there is one.</summary>
    public Func<string?>? NoOwnBrowser { get; set; }

    private WpfControls.Border BuildMiniAppsCard()
    {
        _miniApps = new MiniAppsCard(() => MiniApps?.Invoke());
        _miniAppsCard = WpfHelpers.MakeSectionCard(MiniAppsText.Page, _miniApps);
        _miniAppsCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        _miniAppsCard.Visibility = Wpf.Visibility.Collapsed;
        return _miniAppsCard;
    }

    private WpfControls.DockPanel BuildOwnBrowserRow()
    {
        var clear = WpfHelpers.MakeModernButton(OwnBrowserText.Clear, () => _ = BackgroundTasks?.Invoke()?.ClearAsync(), cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        clear.ToolTip = OwnBrowserText.ClearHelp;
        WpfControls.DockPanel.SetDock(clear, WpfControls.Dock.Right);
        var detail = new WpfControls.TextBlock { Text = OwnBrowserText.Detail, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap };
        var words = new WpfControls.StackPanel
        {
            Margin = new Wpf.Thickness(0, 0, 10, 0),
            Children =
            {
                new WpfControls.TextBlock { Text = OwnBrowserText.Title, FontSize = 11.8 },
                detail
            }
        };
        var row = new WpfControls.DockPanel { Margin = new Wpf.Thickness(0, 0, 0, 6), Visibility = Wpf.Visibility.Collapsed, Children = { clear, words } };
        (_ownBrowserRow, _ownBrowserClear, _ownBrowserDetail) = (row, clear, detail);
        return row;
    }

    /// <summary>Each time it opens: a web view is found, and its seal tried, only after the start.</summary>
    private void SyncWebViews()
    {
        if (_miniAppsCard is not null) _miniAppsCard.Visibility = _miniApps?.Look() == true ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (_ownBrowserRow is null || _ownBrowserClear is null || _ownBrowserDetail is null) return;
        bool isThere = BackgroundTasks?.Invoke() is not null;
        string? why = isThere ? null : NoOwnBrowser?.Invoke();
        _ownBrowserRow.Visibility = isThere || why is not null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _ownBrowserClear.Visibility = isThere ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _ownBrowserDetail.Text = why ?? OwnBrowserText.Detail;
    }
}
