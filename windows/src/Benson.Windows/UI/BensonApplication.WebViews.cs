using Benson.Core;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Windows.Web;

namespace Benson.Windows.UI;

/// <summary>The background browser and the mini apps, where the system has a web view for them.</summary>
public sealed partial class BensonApplication
{
    private ErrandCardWindow? _errandCards;
    private PageWindow? _pageWindow;
    private Errand? _pageOf;
    private volatile string? _noOwnBrowser;

    private async Task GiveWebViewsAsync()
    {
        try
        {
            // Finding it loads it, which takes a moment.
            var found = await Task.Run(OwnWebView.Look);
            if (found.Version is not { } version)
            {
                _noOwnBrowser = found.Problem is null ? OwnBrowserText.Missing(OwnBrowserText.WebView2) : OwnBrowserText.Broken;
                _state.AppendLog(found.Problem is null ? $"No background tasks here: they need {OwnBrowserText.WebView2}." : $"Web view: {found.Problem}");
                return;
            }
            var pages = OwnWebView.Pages(BensonPaths.BrowserDirectory, _dispatcher, _state.AppendLog);
            var screens = OwnWebView.Sealed(BensonPaths.WebFiltersDirectory, _dispatcher) is { } make ? new MiniAppScreens(make, version, _dispatcher) : null;
            var signedIn = new SignedInSites(Path.Combine(BensonPaths.BrowserDirectory, "signed_in.txt"));
            if (_disposed) return;
            var isGiven = OwnWebViews.GiveAsync(_orchestrator, _state, pages, signedIn, screens, new MiniAppStore(BensonPaths.MiniAppsDirectory), Program.Version);
            if (_orchestrator.Errands is { } desk)
            {
                desk.Changed += () => RunOnUiThread(FollowPageWindow);
                _errandCards = new ErrandCardWindow(_state, desk, new ErrandCardMeans
                {
                    OpenPage = errand => OpenPage(errand, desk), ClosePage = ClosePageWindow, Copy = text => _tools.SetClipboard(text)
                });
            }
            await isGiven;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _state.AppendLog($"Web view: {ex.Message}"); }
    }

    private void OpenPage(Errand errand, ErrandDesk desk)
    {
        ClosePageWindow();
        desk.Open(errand);
        (_pageWindow, _pageOf) = (PageWindow.Open(errand, desk), errand);
        if (_pageWindow is null) desk.LetGo();
    }

    private void ClosePageWindow()
    {
        var window = _pageWindow;
        (_pageWindow, _pageOf) = (null, null);
        window?.Close();
    }

    /// <summary>It goes when the user gives the page back, and when the task is closed.</summary>
    private void FollowPageWindow()
    {
        if (_pageWindow is not null && _orchestrator.Errands?.Opened != _pageOf) ClosePageWindow();
    }

    private void CloseWebViews()
    {
        // What an app wanted to remember is written down as its window closes.
        _orchestrator.MiniApps?.CloseAll();
        ClosePageWindow();
        _errandCards?.End();
        if (_orchestrator.Errands is { } desk)
            foreach (var errand in desk.Errands) desk.Close(errand);
    }
}
