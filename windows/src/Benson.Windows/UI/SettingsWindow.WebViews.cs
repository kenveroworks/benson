using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>The parts of Settings that need a web view: the mini apps, and the browser that Benson has to itself.</summary>
public sealed partial class SettingsWindow
{
    private MiniAppsCard _miniApps = null!;
    private WpfControls.Border _ownBrowser = null!;
    private WpfControls.Button _ownBrowserClear = null!;
    private WpfControls.TextBlock _ownBrowserDetail = null!;

    public Func<MiniAppWindows?>? MiniApps { get; set; }
    public Func<ErrandDesk?>? BackgroundTasks { get; set; }
    /// <summary>Why there is no browser for them. Null while that is not known, and where there is one.</summary>
    public Func<string?>? NoOwnBrowser { get; set; }

    private SpacedRows BuildMiniApps() => Page(Section(null, _miniApps = new MiniAppsCard(() => MiniApps?.Invoke())), SayIt(MiniAppsText.Examples));

    /// <summary>What to say for it, and the browser it works in. First the reason where there is none.</summary>
    private SpacedRows BuildBackground()
    {
        _ownBrowserClear = Small(OwnBrowserText.Clear, () => _ = BackgroundTasks?.Invoke()?.ClearAsync());
        _ownBrowserClear.ToolTip = OwnBrowserText.ClearHelp;
        _ownBrowserDetail = Words(OwnBrowserText.Detail);
        _ownBrowser = Section(null, Row(OwnBrowserText.Title, _ownBrowserDetail, _ownBrowserClear));
        return Page(_ownBrowser, SayIt(SettingsFeature.Background));
    }

    /// <summary>Each time it opens: a web view is found, and its seal tried, only after the start.</summary>
    private void SyncWebViews()
    {
        bool hasMiniApps = _miniApps.Look();
        _cards[SettingsFeature.MiniApps].Visibility = hasMiniApps ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (!hasMiniApps && _feature == SettingsFeature.MiniApps) Go(SettingsTab.Features);

        bool isThere = BackgroundTasks?.Invoke() is not null;
        string? why = isThere ? null : NoOwnBrowser?.Invoke();
        _ownBrowser.Visibility = isThere || why is not null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _ownBrowserClear.Visibility = isThere ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _ownBrowserDetail.Text = why ?? OwnBrowserText.Detail;
        if (_backgroundCardState is { } state)
            (state.Text, state.Foreground) = why is null ? (SettingsFeature.Background.Say(), WpfHelpers.WhiteBrush) : (NotSetUp, WpfHelpers.TextSecondaryBrush);
    }
}
