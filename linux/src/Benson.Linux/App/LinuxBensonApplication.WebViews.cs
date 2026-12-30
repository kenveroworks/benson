using Avalonia.Threading;
using Benson.Core;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Linux.Platform.Web;
using Benson.Linux.UI;

namespace Benson.Linux.App;

/// <summary>The background browser and the mini apps, where the system has a web view for them.</summary>
internal sealed partial class LinuxBensonApplication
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
            if (!await Task.Run(static () => WebKit.IsInstalled))
            {
                _noOwnBrowser = OwnBrowserText.Missing(OwnBrowserText.WebKitGtk);
                _state.AppendLog($"No background tasks here: they need {OwnBrowserText.WebKitGtk}.");
                return;
            }
            var pages = new WebPages(BensonPaths.BrowserDirectory, _state.AppendLog);
            var signedIn = new SignedInSites(Path.Combine(BensonPaths.BrowserDirectory, "signed_in.txt"));
            var screens = new MiniAppScreens(BensonPaths.WebFiltersDirectory);
            var isGiven = OwnWebViews.GiveAsync(_orchestrator, _state, pages, signedIn, screens, new MiniAppStore(BensonPaths.MiniAppsDirectory), Program.Version);
            if (_disposed) return;
            if (_orchestrator.Errands is { } desk)
            {
                desk.Changed += () => Dispatcher.UIThread.Post(FollowPageWindow);
                _errandCards = new ErrandCardWindow(_state, desk, new ErrandCardMeans
                {
                    Picture = static (errand, reuse) => errand.Page.View is WebPage page ? page.PictureAsync(reuse) : Task.FromResult<PagePicture?>(null),
                    OpenPage = errand => OpenPage(errand, desk),
                    ClosePage = ClosePageWindow,
                    Copy = text => _platform.Tools.SetClipboard(text),
                    Screens = () => _topBar.Displays()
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
        _pageWindow?.Close();
        (_pageWindow, _pageOf) = (null, null);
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
        _errandCards?.DisposeCards();
        if (_orchestrator.Errands is { } desk)
            foreach (var errand in desk.Errands) desk.Close(errand);
    }
}
