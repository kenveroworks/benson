using Benson.Core.Errands;
using Benson.Core.Models;
using Microsoft.Web.WebView2.Core;
using Drawing = System.Drawing;
using Wpf = System.Windows;
using WpfInterop = System.Windows.Interop;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.Web;

/// <summary>What the pages of the background browser and those of the mini apps have in common.</summary>
internal static class Edge
{
    /// <summary>The one that Windows has. Neither a version nor a problem: it has none.</summary>
    /// <param name="Problem">It could not even be looked for, so something is wrong with Benson's own files.</param>
    public readonly record struct Found(string? Version, string? Problem);

    public static Found Look()
    {
        try { return new(CoreWebView2Environment.GetAvailableBrowserVersionString(null) is { Length: > 0 } version ? version : null, null); }
        catch (WebView2RuntimeNotFoundException) { return default; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new(null, $"{ex.GetType().Name}: {ex.Message}"); }
    }

    public static string? Version => Look().Version;

    /// <summary>A page out of sight is worked in too, so it must not go to sleep there.</summary>
    public const string StaysAwake = "--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --disable-background-timer-throttling";

    /// <summary>No page gets a camera, a file, a login window, a menu, another program or a window of its own.</summary>
    /// <param name="refused">It wanted something it does not get.</param>
    public static async Task LimitAsync(CoreWebView2Controller controller, Action refused)
    {
        controller.AllowExternalDrop = false;
        controller.ShouldDetectMonitorScaleChanges = false;
        var core = controller.CoreWebView2;
        var settings = core.Settings;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        core.PermissionRequested += (_, e) =>
        {
            (e.State, e.Handled, e.SavesInProfile) = (CoreWebView2PermissionState.Deny, true, false);
            refused();
        };
        core.LaunchingExternalUriScheme += (_, e) =>
        {
            e.Cancel = true;
            refused();
        };
        core.ScreenCaptureStarting += (_, e) =>
        {
            e.Cancel = true;
            refused();
        };
        core.SaveAsUIShowing += (_, e) => e.Cancel = true;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) => (e.Cancel, e.Handled) = (true, true);
        // A field for files asks Benson instead of the user, and Benson says nothing.
        await core.CallDevToolsProtocolMethodAsync("Page.enable", "{}");
        await core.CallDevToolsProtocolMethodAsync("Page.setInterceptFileChooserDialog", """{"enabled":true}""");
        // Paper is a way out as well.
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""try { Object.defineProperty(window, "print", { value: () => {}, writable: false, configurable: false }); } catch (e) {}""");
    }

    /// <summary>A script that counts as pressed by the user. ExecuteScriptAsync does not.</summary>
    public static Task<string> PressAsync(CoreWebView2 core, string script) =>
        core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", new System.Text.Json.Nodes.JsonObject { ["expression"] = script, ["userGesture"] = true }.ToJsonString());

    public static void Place(CoreWebView2Controller controller, Wpf.Window window, RectD pixels)
    {
        var handle = new WpfInterop.WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        if (controller.ParentWindow != handle) controller.ParentWindow = handle;
        controller.RasterizationScale = UI.WpfHelpers.GetDpiScale(window);
        controller.Bounds = new Drawing.Rectangle((int)pixels.X, (int)pixels.Y, Math.Max(1, (int)pixels.Width), Math.Max(1, (int)pixels.Height));
    }
}

/// <summary>A window on no screen, for a page that nobody looks at in full.</summary>
internal sealed class EdgeShelf(int width, int height) : IDisposable
{
    private readonly WpfInterop.HwndSource _window = new(new WpfInterop.HwndSourceParameters("Benson")
    {
        // A plain window that is shown, but never in the taskbar and never the active one.
        WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080,
        PositionX = -32_000, PositionY = -32_000, Width = width, Height = height
    });

    public IntPtr Handle => _window.Handle;

    public void Put(CoreWebView2Controller controller)
    {
        if (controller.ParentWindow != Handle) controller.ParentWindow = Handle;
        controller.RasterizationScale = 1;
        controller.Bounds = new Drawing.Rectangle(0, 0, width, height);
        controller.IsVisible = true;
    }

    public void Dispose() => _window.Dispose();
}

/// <summary>The browser that Benson has to itself, in WebView2. Its cookies are in a folder of its own.</summary>
internal sealed class EdgePages(string folder, WpfThreading.Dispatcher ui, Action<string> log) : IWebPages
{
    // Only on the thread of the windows.
    private Task<CoreWebView2Environment>? _environment;

    public WpfThreading.Dispatcher Ui => ui;

    public IWebPage? Make(IWebPageOwner owner, string script) => Edge.Version is null || ui.HasShutdownStarted ? null : new EdgePage(this, owner, script, log);

    public Task<CoreWebView2Environment> EnvironmentAsync()
    {
        // One that could not start is not asked again.
        if (_environment is { IsFaulted: true }) _environment = null;
        // It never signs in by itself, neither with the account of the computer nor in the network of a company.
        return _environment ??= CoreWebView2Environment.CreateAsync(null, folder, new CoreWebView2EnvironmentOptions($"{Edge.StaysAwake} --auth-server-allowlist=_")
        {
            AllowSingleSignOnUsingOSPrimaryAccount = false, AreBrowserExtensionsEnabled = false
        });
    }

    /// <summary>Its process has ended. The next page starts another one.</summary>
    public void HasEnded() => _environment = null;

    public Task ForgetEverythingAsync() => ui.InvokeAsync(async () =>
    {
        if (!Directory.Exists(folder)) return;
        var environment = await EnvironmentAsync();
        using var shelf = new EdgeShelf(10, 10);
        var controller = await environment.CreateCoreWebView2ControllerAsync(shelf.Handle);
        try { await controller.CoreWebView2.Profile.ClearBrowsingDataAsync(); }
        finally { controller.Close(); }
    }).Task.Unwrap();
}

/// <summary>
/// One page of it. While it is only a picture on a card, it is in a window that is on no screen. For the user's own hand it
/// moves into a real window and back.
/// </summary>
internal sealed class EdgePage : IWebPage, IPlacedPage
{
    private readonly EdgePages _pages;
    private readonly IWebPageOwner _owner;
    private readonly WpfThreading.Dispatcher _ui;
    private readonly DevToolsWorld _world;
    private readonly Task _isReady;
    // On the thread of the windows.
    private CoreWebView2Controller? _controller;
    private EdgeShelf? _shelf;
    private volatile Uri? _address;
    private volatile bool _isLoading, _isGone;

    public EdgePage(EdgePages pages, IWebPageOwner owner, string script, Action<string> log)
    {
        (_pages, _owner, _ui) = (pages, owner, pages.Ui);
        _world = new DevToolsWorld((method, told) => _ui.InvokeAsync(() =>
            _isGone || _controller is null ? throw new WebPageException("the page was closed") : _controller.CoreWebView2.CallDevToolsProtocolMethodAsync(method, told)).Task.Unwrap(), script);
        _isReady = _ui.InvokeAsync(async () =>
        {
            try { await StartAsync(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log($"The background browser did not start: {ex.Message}");
                _isLoading = false;
                if (!_isGone) _owner.DidNotOpen("the browser did not start");
                throw new WebPageException("the browser did not start");
            }
        }).Task.Unwrap();
        // Whoever needs it hears of it. If nobody does, it is in the log.
        _ = _isReady.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private async Task StartAsync()
    {
        var environment = await _pages.EnvironmentAsync();
        var shelf = new EdgeShelf(ErrandPage.Width, ErrandPage.Height);
        CoreWebView2Controller controller;
        try { controller = await environment.CreateCoreWebView2ControllerAsync(shelf.Handle); }
        catch
        {
            shelf.Dispose();
            throw;
        }
        try { await Edge.LimitAsync(controller, static () => { }); }
        catch
        {
            controller.Close();
            shelf.Dispose();
            throw;
        }
        if (_isGone)
        {
            controller.Close();
            shelf.Dispose();
            return;
        }
        (_controller, _shelf) = (controller, shelf);
        Listen(controller, controller.CoreWebView2);
        shelf.Put(controller);
    }

    private void Listen(CoreWebView2Controller controller, CoreWebView2 core)
    {
        core.NavigationStarting += (_, e) =>
        {
            if (!_isGone && _owner.MayGo(e.Uri, isMainFrame: true))
            {
                _isLoading = true;
                return;
            }
            // It stays where it is, so nobody has to wait for it.
            e.Cancel = true;
            _isLoading = false;
            ReadAddress(core);
        };
        static string WithoutPlace(string address) => address.Split('#')[0];
        // Only on the thread of the windows. What the frames of the page that is there have asked for.
        var frames = new HashSet<string>(StringComparer.Ordinal);
        core.FrameNavigationStarting += (_, e) =>
        {
            if (_isGone || !_owner.MayGo(e.Uri, isMainFrame: false)) e.Cancel = true;
            else frames.Add(WithoutPlace(e.Uri));
        };
        // A page that it may not go to is not asked for either. The address of a frame comes here too, and was allowed above.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document, CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += (_, e) =>
        {
            if (_isGone || (!frames.Remove(WithoutPlace(e.Request.Uri)) && !_owner.MayGo(e.Request.Uri, isMainFrame: true))) e.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 403, "Blocked", string.Empty);
        };
        core.SourceChanged += (_, _) => ReadAddress(core);
        core.ContentLoading += (_, e) =>
        {
            ReadAddress(core);
            if (!_isGone && !e.IsErrorPage && _address is { } address) _owner.WentTo(address);
        };
        core.DOMContentLoaded += async (_, _) => { try { await _world.EnterAsync(); } catch (WebPageException) { } };
        core.NavigationCompleted += (_, e) =>
        {
            _isLoading = false;
            ReadAddress(core);
            // A page that says "not found" is a page too.
            if (!_isGone && !e.IsSuccess && e.HttpStatusCode == 0 && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) _owner.DidNotOpen(Words(e.WebErrorStatus));
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (!_isGone && _owner.WantsWindow(e.Uri) is { } url) Load(url);
        };
        core.DownloadStarting += (_, e) =>
        {
            (e.Cancel, e.Handled) = (true, true);
            if (!_isGone) _owner.WantedToDownload();
        };
        core.ScriptDialogOpening += (_, e) =>
        {
            switch (e.Kind)
            {
                case CoreWebView2ScriptDialogKind.Alert:
                    if (!_isGone) _owner.Said(e.Message);
                    break;
                // Yes is the user's to say.
                case CoreWebView2ScriptDialogKind.Confirm:
                    if (!_isGone) _owner.Asked(e.Message);
                    break;
                case CoreWebView2ScriptDialogKind.Prompt:
                    break;
                // "Leave this page?" Benson has decided that already.
                default:
                    e.Accept();
                    break;
            }
        };
        core.ProcessFailed += (_, e) =>
        {
            if (_isGone) return;
            switch (e.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                    _owner.Crashed();
                    core.Reload();
                    break;
                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    _isLoading = false;
                    _pages.HasEnded();
                    _owner.Crashed();
                    break;
            }
        };
        controller.GotFocus += (_, _) => Touched?.Invoke();
    }

    /// <summary>"HostNameNotResolved" in words.</summary>
    private static string Words(CoreWebView2WebErrorStatus status) => System.Text.RegularExpressions.Regex.Replace(status.ToString(), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    private void ReadAddress(CoreWebView2 core)
    {
        _address = Uri.TryCreate(core.Source, UriKind.Absolute, out var address) ? address : null;
        Moved?.Invoke();
    }

    public event Action? Moved;
    public event Action? Touched;
    public Uri? Address => _address;
    public bool IsLoading => _isLoading;

    public void Load(Uri address)
    {
        // At once: whoever asked waits for it from now on.
        (_isLoading, _address) = (true, address);
        _ = DoAsync(core => core.Navigate(address.AbsoluteUri));
    }

    public void GoBack() => _ = DoAsync(static core => { if (core.CanGoBack) core.GoBack(); });
    public void StopLoading() => _ = DoAsync(static core => core.Stop());

    private async Task DoAsync(Action<CoreWebView2> work)
    {
        try
        {
            await _isReady.ConfigureAwait(false);
            await _ui.InvokeAsync(() => { if (!_isGone && _controller is not null) work(_controller.CoreWebView2); });
        }
        // Its process has ended, or it never began. Whoever waits for the page must not wait for ever.
        catch (Exception ex) when (ex is not OutOfMemoryException) { _isLoading = false; }
    }

    public async Task<string?> RunAsync(string body)
    {
        if (_isGone) throw new WebPageException("the page was closed");
        await _isReady.ConfigureAwait(false);
        return await _world.RunAsync(body).ConfigureAwait(false);
    }

    public async Task<byte[]?> PictureAsync()
    {
        try { await _isReady.ConfigureAwait(false); }
        catch (WebPageException) { return null; }
        return _isGone || _address is null ? null : await _world.PictureAsync().ConfigureAwait(false);
    }

    public void PutIn(Wpf.Window window, RectD pixels) { if (!_isGone && _controller is not null) Edge.Place(_controller, window, pixels); }
    public void PutOnShelf() { if (!_isGone && _controller is not null) _shelf?.Put(_controller); }

    public void Dispose()
    {
        if (_isGone) return;
        _isGone = true;
        if (_ui.HasShutdownFinished) return;
        _ui.BeginInvoke(() =>
        {
            try { _controller?.Close(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            _shelf?.Dispose();
            (_controller, _shelf) = (null, null);
        });
    }
}
