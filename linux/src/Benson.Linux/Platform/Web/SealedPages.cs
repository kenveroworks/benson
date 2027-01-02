using System.Text;
using Benson.Core.MiniApps;
using Benson.Core.Models;

namespace Benson.Linux.Platform.Web;

/// <summary>
/// Pages with the whole seal of the mini apps, in WebKitGTK: the same parts as on the Mac. The policy in the page, the list
/// of blocked loads, the scripts that run first, a proxy where nobody answers, nothing kept on disk, calls between browsers
/// off, and a no to every place it wants to go.
/// </summary>
/// <param name="folder">WebKit writes the list of blocked loads down in its own form here.</param>
internal sealed class SealedPages(string folder)
{
    private readonly object _lock = new();
    private Task<IntPtr>? _filter;

    /// <summary>Null when a part of the seal can't be set up: then there is no app rather than an open one.</summary>
    public async Task<SealedPage?> MakeAsync(SizeD size, string? saved = null, Action<string>? save = null)
    {
        if (!WebKit.IsInstalled || !GtkThread.IsThere) return null;
        Task<IntPtr> filter;
        lock (_lock) filter = _filter ??= MakeFilterAsync();
        var blocked = await filter.ConfigureAwait(false);
        return blocked == IntPtr.Zero ? null : await GtkThread.Ask(() => new SealedPage(blocked, size, saved, save)).ConfigureAwait(false);
    }

    private Task<IntPtr> MakeFilterAsync()
    {
        var made = new TaskCompletionSource<IntPtr>(TaskCreationOptions.RunContinuationsAsynchronously);
        GtkThread.Post(() =>
        {
            try
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var store = WebKit.webkit_user_content_filter_store_new(folder);
                byte[] rules = Encoding.UTF8.GetBytes(MiniAppSeal.Rules);
                var bytes = Gtk.g_bytes_new(rules, (nuint)rules.Length);
                var (callback, number) = Signals.Await((source, result) =>
                {
                    var filter = WebKit.webkit_user_content_filter_store_save_finish(source, result, out var error);
                    bool isWrong = Gtk.TakeError(error) is not null;
                    made.TrySetResult(isWrong ? IntPtr.Zero : filter);
                    Gtk.g_object_unref(store);
                });
                WebKit.webkit_user_content_filter_store_save(store, "benson-mini-app", bytes, IntPtr.Zero, callback, number);
                Gtk.g_bytes_unref(bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { made.TrySetResult(IntPtr.Zero); }
        });
        return made.Task;
    }
}

/// <summary>One of them. It is laid out out of sight until a window takes it.</summary>
internal sealed class SealedPage : ISealedPage
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);

    private readonly MiniAppGuard _guard = new();
    private readonly TaskCompletionSource _isThere = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly IntPtr _shelf, _context, _data;
    private IntPtr _place;
    private bool _isGone;
    /// <summary>Its code never ends. What it runs in has to be ended then: closing is not enough while it is busy.</summary>
    private volatile bool _isStuck;

    /// <summary>On the thread of GTK.</summary>
    public SealedPage(IntPtr filter, SizeD size, string? saved, Action<string>? save)
    {
        _data = WebKit.webkit_website_data_manager_new_ephemeral();
        var nobody = WebKit.webkit_network_proxy_settings_new(MiniAppSeal.NobodysProxy, IntPtr.Zero);
        WebKit.webkit_website_data_manager_set_network_proxy_settings(_data, WebKit.ProxyCustom, nobody);
        WebKit.webkit_network_proxy_settings_free(nobody);
        _context = WebKit.ContextFor(_data);
        Signals.On(_context, "download-started", (download, _) =>
        {
            WebKit.webkit_download_cancel(download);
            _guard.Refuse();
        });

        View = Gtk.g_object_ref_sink(WebKit.webkit_web_view_new_with_context(_context));
        WebKit.Limit(View);
        var manager = WebKit.webkit_web_view_get_user_content_manager(View);
        WebKit.webkit_user_content_manager_add_filter(manager, filter);
        WebKit.AddScript(View, MiniAppSeal.NoCalls, WebKit.EveryFrame, WebKit.AtStart);
        WebKit.AddScript(View, MiniAppSeal.Memory(saved, "window.webkit?.messageHandlers?.save"), WebKit.MainFrame, WebKit.AtStart);
        if (save is not null)
        {
            Signals.On(manager, "script-message-received::save", (message, _) => { if (!_isGone && WebKit.MessageIn(message) is { } text) save(text); });
            _ = WebKit.webkit_user_content_manager_register_script_message_handler(manager, "save");
        }
        WebKit.Decide(View, MayGoOn);
        Signals.Refuse(View, "create", _ => _guard.Refuse());
        // No menu with "open", "save" and "reload" in it.
        Signals.Answer(View, "context-menu", static (_, _, _) => true);
        // Nobody would see its questions, and it needs none.
        Signals.Answer(View, "script-dialog", static (_, _, _) => true);
        Signals.On(View, "load-changed", (what, _) => { if ((int)what == WebKit.LoadFinished) _isThere.TrySetResult(); });
        Signals.Answer(View, "load-failed", (_, _, _) =>
        {
            _isThere.TrySetResult();
            return true;
        });
        Signals.On(View, "web-process-terminated", (_, _) => _isThere.TrySetResult());

        _shelf = Gtk.gtk_offscreen_window_new();
        Gtk.gtk_window_set_default_size(_shelf, (int)size.Width, (int)size.Height);
        Gtk.gtk_widget_set_size_request(View, (int)size.Width, (int)size.Height);
        Gtk.gtk_container_add(_shelf, View);
        _place = _shelf;
        Gtk.gtk_widget_show_all(_shelf);
    }

    public IntPtr View { get; }
    public int Refused => _guard.Refused;

    private bool MayGoOn(IntPtr decision, int type)
    {
        switch (type)
        {
            // WebKitGTK does not tell the page from a frame in it. An app has no frames, so all of them are taken for the page:
            // only the very first load gets in.
            case WebKit.DecidesNavigation:
                return _guard.MayGo(WebKit.AddressOfDecision(decision), isMainFrame: true);
            case WebKit.DecidesNewWindow:
                _guard.Refuse();
                return false;
            default:
                return WebKit.webkit_response_policy_decision_is_mime_type_supported(decision) != 0;
        }
    }

    public async Task LoadAsync(string html, bool runsText = false)
    {
        GtkThread.Post(() => { if (!_isGone) WebKit.webkit_web_view_load_html(View, MiniAppSeal.Sealed(html, runsText), IntPtr.Zero); });
        await Task.WhenAny(_isThere.Task, Task.Delay(Longest)).ConfigureAwait(false);
    }

    public async Task<string?> AskAsync(string expression)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        GtkThread.Post(() =>
        {
            if (_isGone) answer.TrySetResult(null);
            else WebKit.Run(View, $"return ({expression})", world: null, (text, _) => answer.TrySetResult(text));
        });
        if (await Task.WhenAny(answer.Task, Task.Delay(Longest)).ConfigureAwait(false) == answer.Task) return await answer.Task.ConfigureAwait(false);
        _isStuck = true;
        return null;
    }

    /// <summary>Into the window of its app. On the thread of GTK.</summary>
    public void PutIn(IntPtr container)
    {
        Gtk.gtk_container_remove(_place, View);
        Gtk.gtk_widget_set_size_request(View, -1, -1);
        Gtk.gtk_container_add(container, View);
        _place = container;
        Gtk.gtk_widget_show(View);
    }

    public void Dispose() => GtkThread.Post(End);

    /// <summary>Closes it at once, so that its place in the window is free. On the thread of GTK.</summary>
    public void End()
    {
        if (_isGone) return;
        _isGone = true;
        WebKit.webkit_web_view_stop_loading(View);
        if (_isStuck) WebKit.webkit_web_view_terminate_web_process(View);
        Gtk.gtk_container_remove(_place, View);
        Gtk.gtk_widget_destroy(View);
        Gtk.g_object_unref(View);
        Gtk.gtk_widget_destroy(_shelf);
        Gtk.g_object_unref(_context);
        Gtk.g_object_unref(_data);
    }
}
