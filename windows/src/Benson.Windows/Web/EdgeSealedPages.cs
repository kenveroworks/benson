using System.Text.Json;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Microsoft.Web.WebView2.Core;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.Web;

/// <summary>
/// Pages with the whole seal of the mini apps, in WebView2. The same parts as on the Mac: the policy in the page, a no to
/// every load, the scripts that run first, a proxy where nobody answers, nothing kept on disk, calls between browsers off, and
/// a no to every place it wants to go. They have a browser of their own, apart from the one that knows the internet.
/// </summary>
/// <param name="folder">The web view wants one, though it keeps nothing of the apps in it.</param>
/// <param name="alsoTold">More switches, for a check that wants to know what the browser did.</param>
internal sealed class EdgeSealedPages(string folder, WpfThreading.Dispatcher ui, string alsoTold = "")
{
    private Task<CoreWebView2Environment>? _environment;

    /// <summary>Null when a part of the seal can't be set up: then there is no app rather than an open one.</summary>
    public async Task<ISealedPlacedPage?> MakeAsync(SizeD size, string? saved, Action<string>? save)
    {
        if (Edge.Version is null || ui.HasShutdownStarted) return null;
        try { return await ui.InvokeAsync(() => StartAsync(size, saved, save)).Task.Unwrap().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private async Task<ISealedPlacedPage?> StartAsync(SizeD size, string? saved, Action<string>? save)
    {
        if (_environment is { IsFaulted: true }) _environment = null;
        var environment = await (_environment ??= CoreWebView2Environment.CreateAsync(null, folder, new CoreWebView2EnvironmentOptions($"{MiniAppSeal.SwitchesInOneLine} {Edge.StaysAwake}{alsoTold}")
        {
            AllowSingleSignOnUsingOSPrimaryAccount = false, AreBrowserExtensionsEnabled = false
        }));
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        var shelf = new EdgeShelf((int)size.Width, (int)size.Height);
        CoreWebView2Controller? controller = null;
        try
        {
            controller = await environment.CreateCoreWebView2ControllerAsync(shelf.Handle, options);
            var page = new EdgeSealedPage(environment, controller, shelf, ui);
            await page.SealAsync(saved, save);
            return page;
        }
        catch
        {
            _environment = null;
            controller?.Close();
            shelf.Dispose();
            throw;
        }
    }
}

/// <summary>One of them. It is laid out out of sight until a window takes it.</summary>
internal sealed class EdgeSealedPage(CoreWebView2Environment environment, CoreWebView2Controller controller, EdgeShelf shelf, WpfThreading.Dispatcher ui) : ISealedPlacedPage
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);

    private readonly MiniAppGuard _guard = new();
    private readonly GivenAsText _given = new();
    private readonly TaskCompletionSource _isThere = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _isGone;

    public int Refused => _guard.Refused;

    /// <summary>Before anything is loaded. Whatever fails here is thrown, and there is no page then.</summary>
    public async Task SealAsync(string? saved, Action<string>? save)
    {
        await Edge.LimitAsync(controller, _guard.Refuse);
        var core = controller.CoreWebView2;
        core.Settings.IsReputationCheckingRequired = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.IsWebMessageEnabled = save is not null;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            string address = e.Request.Uri;
            // Pictures, fonts and sounds that are part of the page itself, as in MiniAppSeal.Rules.
            if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            e.Response = environment.CreateWebResourceResponse(Stream.Null, 403, "Blocked", string.Empty);
        };
        core.NavigationStarting += (_, e) => { if (_isGone || !_guard.MayGo(_given.AddressOf(e.Uri), isMainFrame: true)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => { if (!_guard.MayGo(e.Uri, isMainFrame: false)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            _guard.Refuse();
        };
        core.DownloadStarting += (_, e) =>
        {
            (e.Cancel, e.Handled) = (true, true);
            _guard.Refuse();
        };
        // Its questions get no answer: nobody would see them, and it needs none.
        core.NavigationCompleted += (_, _) => _isThere.TrySetResult();
        core.ProcessFailed += (_, _) => _isThere.TrySetResult();
        if (save is not null)
        {
            core.WebMessageReceived += (_, e) =>
            {
                string? text;
                try { text = e.TryGetWebMessageAsString(); }
                catch (ArgumentException) { return; }
                if (!_isGone && text is not null) save(text);
            };
        }
        // These run in every page and every frame before anything of the app's own. Only the page itself has a memory.
        await core.AddScriptToExecuteOnDocumentCreatedAsync(MiniAppSeal.NoCalls);
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"if (window === window.top) {{\n{MiniAppSeal.Memory(saved, "window.chrome?.webview")}\n}}");
        shelf.Put(controller);
    }

    public async Task LoadAsync(string html, bool runsText = false)
    {
        await ui.InvokeAsync(() =>
        {
            if (_isGone) return;
            _given.Give();
            controller.CoreWebView2.NavigateToString(MiniAppSeal.Sealed(html, runsText));
        });
        await Task.WhenAny(_isThere.Task, Task.Delay(Longest)).ConfigureAwait(false);
    }

    public async Task<string?> AskAsync(string expression)
    {
        var answer = ui.InvokeAsync(() => _isGone ? Task.FromResult("null") : controller.CoreWebView2.ExecuteScriptAsync(expression)).Task.Unwrap();
        // One that comes too late is nobody's any more.
        _ = answer.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        if (await Task.WhenAny(answer, Task.Delay(Longest)).ConfigureAwait(false) != answer || !answer.IsCompletedSuccessfully) return null;
        string json = await answer.ConfigureAwait(false);
        return json.StartsWith('"') ? JsonSerializer.Deserialize<string>(json) : json is "null" or "" ? null : json;
    }

    /// <summary>Runs a script as if the user had pressed something. Only the check of the seal does.</summary>
    public Task PressAsync(string script) => ui.InvokeAsync(() => _isGone ? Task.FromResult(string.Empty) : Edge.PressAsync(controller.CoreWebView2, script)).Task.Unwrap();

    /// <summary>The page as a PDF, on the paper that is usual where the user is.</summary>
    public Task<bool> PrintAsync(string path) => ui.InvokeAsync(async () =>
    {
        if (_isGone) return false;
        var paper = environment.CreatePrintSettings();
        (paper.PageWidth, paper.PageHeight) = System.Globalization.RegionInfo.CurrentRegion.IsMetric ? (8.27, 11.69) : (8.5, 11);
        (paper.MarginTop, paper.MarginBottom, paper.MarginLeft, paper.MarginRight) = (0.8, 0.8, 0.75, 0.75);
        paper.ShouldPrintHeaderAndFooter = false;
        return await controller.CoreWebView2.PrintToPdfAsync(path, paper);
    }).Task.Unwrap();

    public void PutIn(Wpf.Window window, RectD pixels) { if (!_isGone) Edge.Place(controller, window, pixels); }

    public void Dispose()
    {
        if (ui.HasShutdownFinished) return;
        if (ui.CheckAccess()) End();
        else ui.BeginInvoke(End);
    }

    private void End()
    {
        if (_isGone) return;
        _isGone = true;
        try { controller.Close(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        shelf.Dispose();
    }
}
