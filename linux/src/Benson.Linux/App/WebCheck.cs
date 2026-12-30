using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.WebViewChecks;
using Benson.Linux.Platform.Web;

namespace Benson.Linux.App;

/// <summary>
/// "benson --web-check": whether the background browser works in the web view of this system, and whether anything gets out
/// of the seal of the mini apps. For a real desktop, and with the pages of the app itself. All of Benson's own files stay as
/// they are: what this needs goes into a throwaway folder. Ends with 0 when all is well, 1 when something is wrong and 2 when
/// not everything could be checked.
/// </summary>
internal static class WebCheck
{
    public static int Run(Action<string> say)
    {
        if (!WebKit.IsInstalled || !GtkThread.IsThere)
        {
            say(WebKit.IsInstalled ? "GTK can't be started, or finds no screen." : $"This computer does not have {OwnBrowserText.WebKitGtk}.");
            return SealCheck.IsNotProven;
        }
        string folder = Directory.CreateTempSubdirectory("benson-web-check-").FullName;
        try { return Task.Run(() => CheckAsync(folder, say)).GetAwaiter().GetResult(); }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<int> CheckAsync(string folder, Action<string> say)
    {
        say(WebKit.Version);
        var pages = new WebPages(Path.Combine(folder, "browser"), say);
        int agent = await AgentCheck.RunAsync(pages, say, knowsFrames: false).ConfigureAwait(false);
        if (await PictureAsync(pages).ConfigureAwait(false) is { } wrong)
        {
            say($"  FAIL  a picture of a page: {wrong}");
            agent = SealCheck.IsWrong;
        }
        else say("  pass  a picture of a page");

        using var names = NameEar.Start();
        if (names is null) say(NameEar.HowTo);
        var sealedPages = new SealedPages(Path.Combine(folder, "filters"));
        SealRound Round(string name, Func<Task<ICheckedPage?>> make) => new(name, make) { NamesAskedFor = () => Task.FromResult(names?.Take()) };
        static async Task<ICheckedPage?> Plain(bool hasSettings) => await GtkThread.Ask(() => new PlainPage(hasSettings)).ConfigureAwait(false);
        int seal = await SealCheck.RunAsync(
            Round("a page without the seal", () => Plain(hasSettings: false)) with { IsSealed = false, HasProgram = false },
            [
                Round("a page of a mini app", async () => SealCheck.Checked(await sealedPages.MakeAsync(new SizeD(320, 330)).ConfigureAwait(false))),
                Round("a page with only the settings against calls", () => Plain(hasSettings: true)) with { HasProgram = false, OnlyCalls = true }
            ], say).ConfigureAwait(false);
        return SealCheck.End(agent, seal, say);
    }

    private sealed class Anyone : IWebPageOwner
    {
        public bool MayGo(string address, bool isMainFrame) => true;
        public void WentTo(Uri address) { }
        public void DidNotOpen(string why) { }
        public void WantedToDownload() { }
        public Uri? WantsWindow(string address) => null;
        public void Crashed() { }
        public void Said(string text) { }
        public void Asked(string question) { }
    }

    /// <summary>The card shows pictures of a page that is on no screen. An empty page is all one colour, so this one gets several.</summary>
    private static async Task<string?> PictureAsync(WebPages pages)
    {
        if (pages.Make(new Anyone(), "globalThis.here = 1") is not WebPage page) return "no page could be made";
        using (page)
        {
            page.Load(new Uri("about:blank"));
            await Task.Delay(1_000).ConfigureAwait(false);
            await page.RunAsync("document.body.innerHTML = '<div style=\"height:500px;background:linear-gradient(red,blue)\">x</div>'").WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            if (await page.PictureAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false) is not { } picture) return "there is none";
            return picture.Pixels.Where(static (_, i) => i % 4 == 0).Distinct().Count() < 5 ? "it is blank" : null;
        }
    }
}

/// <summary>
/// A page of WebKitGTK as it comes, for the counter-check: windows, sound and calls are allowed. With the settings it has the
/// one part of the seal that keeps calls in besides the script, and the proxy where nobody answers.
/// </summary>
internal sealed class PlainPage : ICheckedPage
{
    private readonly bool _hasSettings;
    private readonly IntPtr _shelf, _context, _data, _view;
    private readonly List<IntPtr> _windows = [];

    /// <summary>On the thread of GTK.</summary>
    public PlainPage(bool hasSettings)
    {
        _hasSettings = hasSettings;
        _data = WebKit.webkit_website_data_manager_new_ephemeral();
        if (hasSettings)
        {
            var nobody = WebKit.webkit_network_proxy_settings_new(MiniAppSeal.NobodysProxy, IntPtr.Zero);
            WebKit.webkit_website_data_manager_set_network_proxy_settings(_data, WebKit.ProxyCustom, nobody);
            WebKit.webkit_network_proxy_settings_free(nobody);
        }
        _context = WebKit.ContextFor(_data);
        // Nothing is saved, but only once the answer is there: by then it has got out.
        Signals.On(_context, "download-started", static (download, _) => Signals.Answer(download, "decide-destination", (_, _, _) =>
        {
            WebKit.webkit_download_cancel(download);
            return true;
        }));
        _view = Gtk.g_object_ref_sink(WebKit.webkit_web_view_new_with_context(_context));
        var settings = WebKit.webkit_web_view_get_settings(_view);
        WebKit.webkit_settings_set_enable_webrtc(settings, hasSettings ? 0 : 1);
        WebKit.webkit_settings_set_javascript_can_open_windows_automatically(settings, 1);
        WebKit.webkit_settings_set_media_playback_requires_user_gesture(settings, 0);
        WebKit.webkit_settings_set_hardware_acceleration_policy(settings, WebKit.NeverAccelerated);
        Signals.Give(_view, "create", () =>
        {
            var window = Gtk.g_object_ref_sink(WebKit.webkit_web_view_new_with_related_view(_view));
            _windows.Add(window);
            return window;
        });
        _shelf = Gtk.gtk_offscreen_window_new();
        Gtk.gtk_widget_set_size_request(_view, 320, 330);
        Gtk.gtk_container_add(_shelf, _view);
        Gtk.gtk_widget_show_all(_shelf);
    }

    public int Refused => 0;

    public async Task OpenAsync(string html, Uri address)
    {
        GtkThread.Post(() =>
        {
            // With the settings it can't fetch the page itself.
            if (_hasSettings) WebKit.webkit_web_view_load_html(_view, "<!doctype html><meta charset=\"utf-8\">" + html, IntPtr.Zero);
            else WebKit.webkit_web_view_load_uri(_view, address.AbsoluteUri);
        });
        for (int i = 0; i < 30 && await AskAsync("document.title").ConfigureAwait(false) != "tried"; i++) await Task.Delay(100).ConfigureAwait(false);
    }

    /// <summary>For WebKitGTK every script of the app is one that the user wanted.</summary>
    public Task PressAsync(string script) => AskAsync(script);

    public async Task<string?> AskAsync(string expression)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        GtkThread.Post(() => WebKit.Run(_view, $"return ({expression})", world: null, (text, _) => answer.TrySetResult(text)));
        return await Task.WhenAny(answer.Task, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false) == answer.Task ? await answer.Task.ConfigureAwait(false) : null;
    }

    public void Dispose() => GtkThread.Post(() =>
    {
        WebKit.webkit_web_view_stop_loading(_view);
        foreach (var window in _windows)
        {
            Gtk.gtk_widget_destroy(window);
            Gtk.g_object_unref(window);
        }
        Gtk.gtk_container_remove(_shelf, _view);
        Gtk.gtk_widget_destroy(_view);
        Gtk.g_object_unref(_view);
        Gtk.gtk_widget_destroy(_shelf);
        Gtk.g_object_unref(_context);
        Gtk.g_object_unref(_data);
    });
}
