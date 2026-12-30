using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Benson.Core.Errands;

namespace Benson.Linux.Platform.Web;

/// <summary>What has to be worked out because WebKitGTK does not say it.</summary>
internal static partial class WebPageRules
{
    /// <summary>
    /// WebKitGTK does not tell whether the page itself would go somewhere or a frame in it. So whatever leaves for another
    /// place is judged as if the page went there: a frame that shows a hidden site stays empty here, where the Mac shows it.
    /// What a page draws into a frame by itself goes nowhere, and <see cref="IsMadeByPage"/> catches it when the page itself
    /// has become that.
    /// </summary>
    public static bool MayGo(IWebPageOwner owner, string address) => owner.MayGo(address, isMainFrame: !IsMadeByPage(address));

    /// <summary>An address that names no place, only something the page made.</summary>
    public static bool IsMadeByPage(string address) =>
        address != "about:blank" && (Is(address, "about:") || Is(address, "data:") || Is(address, "blob:"));

    private static bool Is(string address, string scheme) => address.StartsWith(scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a script said went wrong, without the place in it: "undefined:3:7: Error: the page is not ready".</summary>
    public static string ScriptError(string words) => Place().Replace(words, string.Empty, 1);

    [GeneratedRegex(@"^\S*:\d+:\d+: ")]
    private static partial Regex Place();
}

/// <summary>A picture of a page: blue, green, red and how much of it is there, each a byte.</summary>
internal readonly record struct PagePicture(byte[] Pixels, int Width, int Height, int Stride);

/// <summary>The browser that Benson has to itself, in WebKitGTK. Its cookies are in a folder of its own.</summary>
internal sealed class WebPages(string folder, Action<string> log) : IWebPages
{
    // Only on the thread of GTK.
    private IntPtr _context, _data;
    private readonly List<WebPage> _open = [];
    private volatile bool _isInUse;

    public IWebPage? Make(IWebPageOwner owner, string script)
    {
        try { return GtkThread.IsThere ? GtkThread.Ask(() => Open(owner, script)).GetAwaiter().GetResult() : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log($"The background browser did not start: {ex.Message}");
            return null;
        }
    }

    private WebPage Open(IWebPageOwner owner, string script)
    {
        if (_context == IntPtr.Zero)
        {
            // It is signed in to the user's accounts, so nobody else on this computer may read it.
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _isInUse = true;
            _data = WebKit.KeepIn(folder);
            _context = WebKit.ContextFor(_data);
            Signals.On(_context, "download-started", (download, _) =>
            {
                WebKit.webkit_download_cancel(download);
                // It does not say whose it was. More than one page is seldom open.
                foreach (var one in _open) one.WantedToDownload();
            });
        }
        var page = new WebPage(_context, owner, script, one => _open.Remove(one));
        _open.Add(page);
        return page;
    }

    public async Task ForgetEverythingAsync()
    {
        if (!_isInUse)
        {
            // Not used since the start, so nobody has its files open.
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            return;
        }
        var isDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        GtkThread.Post(() =>
        {
            var (callback, number) = Signals.Await((manager, result) =>
            {
                _ = WebKit.webkit_website_data_manager_clear_finish(manager, result, out var error);
                if (Gtk.TakeError(error) is { } wrong) isDone.SetException(new IOException(wrong.Words));
                else isDone.SetResult();
            });
            WebKit.webkit_website_data_manager_clear(_data, WebKit.AllWebsiteData, 0, IntPtr.Zero, callback, number);
        });
        await isDone.Task.ConfigureAwait(false);
    }
}

/// <summary>
/// One page of it. While it is only a picture on a card, it is laid out in a window that is on no screen, so that it goes on
/// as if somebody looked at it. For the user's own hand it moves into a real window and back.
/// </summary>
internal sealed class WebPage : IWebPage
{
    /// <summary>Benson's own scripts are here, out of the reach of the page's.</summary>
    private const string World = "benson";

    private readonly IWebPageOwner _owner;
    private readonly Action<WebPage> _closed;
    private readonly IntPtr _shelf;
    /// <summary>The window it is in.</summary>
    private IntPtr _place;
    private volatile Uri? _address;
    private volatile bool _isLoading, _isGone;

    /// <summary>On the thread of GTK, like all that is private here.</summary>
    public WebPage(IntPtr context, IWebPageOwner owner, string script, Action<WebPage> closed)
    {
        (_owner, _closed) = (owner, closed);
        View = Gtk.g_object_ref_sink(WebKit.webkit_web_view_new_with_context(context));
        WebKit.Limit(View);
        WebKit.AddScript(View, script, WebKit.MainFrame, WebKit.AtEnd, World);
        WebKit.Decide(View, (decision, type) =>
        {
            if (_isGone) return false;
            if (MayGoOn(decision, type)) return true;
            // It stays where it is, so nobody has to wait for it.
            _isLoading = WebKit.webkit_web_view_is_loading(View) != 0;
            ReadAddress();
            return false;
        });
        Signals.Refuse(View, "create", action => GoInsteadOfWindow(WebKit.AddressOfAction(action)));
        Signals.On(View, "load-changed", (what, _) => LoadChanged((int)what));
        Signals.On(View, "notify::uri", (_, _) => ReadAddress());
        Signals.On(View, "notify::is-loading", (_, _) => _isLoading = WebKit.webkit_web_view_is_loading(View) != 0);
        Signals.Answer(View, "load-failed", (_, _, error) =>
        {
            var (code, words) = Gtk.Read(error);
            if (code is not (WebKit.ErrorInterruptedByPolicy or WebKit.ErrorCancelled) && !_isGone) _owner.DidNotOpen(words);
            return true;
        });
        Signals.On(View, "web-process-terminated", (_, _) =>
        {
            if (_isGone) return;
            _owner.Crashed();
            WebKit.webkit_web_view_reload(View);
        });
        Signals.Answer(View, "script-dialog", (dialog, _, _) => Answer(dialog));

        _shelf = Gtk.gtk_offscreen_window_new();
        Gtk.gtk_window_set_default_size(_shelf, ErrandPage.Width, ErrandPage.Height);
        PutOnShelf();
        Gtk.gtk_widget_show_all(_shelf);
    }

    public IntPtr View { get; }
    public Uri? Address => _address;
    public bool IsLoading => _isLoading;
    /// <summary>It is somewhere else now. On the thread of GTK.</summary>
    public event Action? Moved;

    // ---------------- going somewhere ----------------

    public void Load(Uri address)
    {
        // At once: whoever asked waits for it from now on.
        (_isLoading, _address) = (true, address);
        Do(() => WebKit.webkit_web_view_load_uri(View, address.AbsoluteUri));
    }

    public void GoBack() => Do(() => WebKit.webkit_web_view_go_back(View));
    public void StopLoading() => Do(() => WebKit.webkit_web_view_stop_loading(View));

    private void Do(Action work) => GtkThread.Post(() => { if (!_isGone) work(); });

    private bool MayGoOn(IntPtr decision, int type)
    {
        switch (type)
        {
            case WebKit.DecidesNavigation:
                return WebPageRules.MayGo(_owner, WebKit.AddressOfDecision(decision));
            case WebKit.DecidesNewWindow:
                GoInsteadOfWindow(WebKit.AddressOfDecision(decision));
                return false;
            default:
                if (WebKit.BringsNoPage(decision)) return false;
                if (WebKit.webkit_response_policy_decision_is_mime_type_supported(decision) != 0) return true;
                if (WebKit.webkit_response_policy_decision_is_main_frame_main_resource(decision) != 0) _owner.WantedToDownload();
                return false;
        }
    }

    private void GoInsteadOfWindow(string address)
    {
        if (!_isGone && _owner.WantsWindow(address) is { } url) Load(url);
    }

    private void LoadChanged(int what)
    {
        if (_isGone) return;
        _isLoading = what != WebKit.LoadFinished;
        ReadAddress();
        if (what != WebKit.LoadCommitted) return;
        if (_address is { } address) _owner.WentTo(address);
        // The page itself has become something it made, which it may not. Nothing was asked of the network for that.
        string now = WebKit.AddressOf(View);
        if (!WebPageRules.IsMadeByPage(now) || _owner.MayGo(now, isMainFrame: true)) return;
        if (WebKit.webkit_web_view_can_go_back(View) != 0) GoBack();
        else Load(new Uri("about:blank"));
    }

    private void ReadAddress()
    {
        _address = Uri.TryCreate(WebKit.AddressOf(View), UriKind.Absolute, out var address) ? address : null;
        Moved?.Invoke();
    }

    /// <summary>Yes is the user's to say.</summary>
    private bool Answer(IntPtr dialog)
    {
        switch (WebKit.webkit_script_dialog_get_dialog_type(dialog))
        {
            case WebKit.DialogAlert:
                if (!_isGone) _owner.Said(WebKit.MessageOf(dialog));
                break;
            case WebKit.DialogConfirm:
                WebKit.webkit_script_dialog_confirm_set_confirmed(dialog, 0);
                if (!_isGone) _owner.Asked(WebKit.MessageOf(dialog));
                break;
            // "Leave this page?" Benson has decided that already.
            case WebKit.DialogBeforeUnload:
                WebKit.webkit_script_dialog_confirm_set_confirmed(dialog, 1);
                break;
        }
        return true;
    }

    public void WantedToDownload() => _owner.WantedToDownload();

    // ---------------- reading it ----------------

    public Task<string?> RunAsync(string body)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        GtkThread.Post(() =>
        {
            if (_isGone)
            {
                answer.TrySetException(new WebPageException("the page was closed"));
                return;
            }
            WebKit.Run(View, body, World, (text, wrong) =>
            {
                if (wrong is null) answer.TrySetResult(text);
                else answer.TrySetException(new WebPageException(wrong));
            });
        });
        return answer.Task;
    }

    /// <summary>What the page looks like now. Null when there is nothing to see.</summary>
    /// <param name="reuse">The pixels of the last picture, when nobody needs them any more.</param>
    public Task<PagePicture?> PictureAsync(byte[]? reuse = null)
    {
        var picture = new TaskCompletionSource<PagePicture?>(TaskCreationOptions.RunContinuationsAsynchronously);
        GtkThread.Post(() =>
        {
            if (_isGone)
            {
                picture.TrySetResult(null);
                return;
            }
            var (callback, number) = Signals.Await((view, result) =>
            {
                var surface = WebKit.webkit_web_view_get_snapshot_finish(view, result, out var error);
                _ = Gtk.TakeError(error);
                PagePicture? made = null;
                try { made = Copy(surface, reuse); }
                finally
                {
                    if (surface != IntPtr.Zero) Gtk.cairo_surface_destroy(surface);
                    picture.TrySetResult(made);
                }
            });
            WebKit.webkit_web_view_get_snapshot(View, 0, 0, IntPtr.Zero, callback, number);
        });
        return picture.Task;
    }

    private static PagePicture? Copy(IntPtr surface, byte[]? reuse)
    {
        // A plain picture in memory, with four bytes for each point.
        if (surface == IntPtr.Zero || Gtk.cairo_surface_get_type(surface) != 0 || Gtk.cairo_image_surface_get_format(surface) is not (0 or 1)) return null;
        Gtk.cairo_surface_flush(surface);
        int width = Gtk.cairo_image_surface_get_width(surface), height = Gtk.cairo_image_surface_get_height(surface), stride = Gtk.cairo_image_surface_get_stride(surface);
        var data = Gtk.cairo_image_surface_get_data(surface);
        if (data == IntPtr.Zero || width <= 0 || height <= 0 || stride < width * 4) return null;
        var pixels = reuse?.Length == stride * height ? reuse : new byte[stride * height];
        Marshal.Copy(data, pixels, 0, pixels.Length);
        return new PagePicture(pixels, width, height, stride);
    }

    // ---------------- where it is ----------------

    /// <summary>Into a window of the user's. On the thread of GTK, like <see cref="PutOnShelf"/>.</summary>
    public void PutIn(IntPtr container)
    {
        if (_isGone) return;
        TakeOut();
        // The window has the say about its size now.
        Gtk.gtk_widget_set_size_request(View, -1, -1);
        Gtk.gtk_container_add(container, View);
        _place = container;
        Gtk.gtk_widget_show(View);
    }

    public void PutOnShelf()
    {
        if (_isGone || _place == _shelf) return;
        TakeOut();
        Gtk.gtk_widget_set_size_request(View, ErrandPage.Width, ErrandPage.Height);
        Gtk.gtk_container_add(_shelf, View);
        _place = _shelf;
        Gtk.gtk_widget_show(View);
    }

    private void TakeOut()
    {
        if (_place != IntPtr.Zero) Gtk.gtk_container_remove(_place, View);
        _place = IntPtr.Zero;
    }

    public void Dispose() => GtkThread.Post(() =>
    {
        if (_isGone) return;
        _isGone = true;
        _closed(this);
        WebKit.webkit_web_view_stop_loading(View);
        TakeOut();
        Gtk.gtk_widget_destroy(View);
        Gtk.g_object_unref(View);
        Gtk.gtk_widget_destroy(_shelf);
    });
}
