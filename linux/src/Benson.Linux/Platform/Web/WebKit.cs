using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Benson.Linux.Platform.Web;

/// <summary>
/// WebKitGTK, the web view of the system. It is the engine that the Mac's web view has too, so it takes the same seal and the
/// same page agent. Benson ships none of it: it uses what is installed, and does without where it is missing or too old.
/// 4.1 and 4.0 are the same but for the network library under them. 6.0 needs GTK 4, which can't draw a page out of sight.
/// </summary>
internal static class WebKit
{
    private const string Lib = "benson-webkit", LibScript = "benson-javascriptcore";

    private static readonly (string Web, string Script)[] Known =
    [
        ("libwebkit2gtk-4.1.so.0", "libjavascriptcoregtk-4.1.so.0"),
        ("libwebkit2gtk-4.0.so.37", "libjavascriptcoregtk-4.0.so.18")
    ];

    /// <summary>The newest of what Benson uses: with them, all the others are there too.</summary>
    private static readonly string[] Needed = ["webkit_web_view_call_async_javascript_function", "webkit_response_policy_decision_is_main_frame_main_resource", "webkit_settings_set_enable_webrtc"];

    private static readonly Lazy<(IntPtr Web, IntPtr Script, string Name)?> Found = new(Find);
    private static readonly Lazy<bool> HasSandbox = new(TrySandbox);

    /// <summary>Says whether it is installed, without starting it.</summary>
    public static bool IsInstalled => Found.Value is not null;

    /// <summary>For the seal of the mini apps, which is tried again with every other version.</summary>
    public static string Version => Found.Value is { } found
        ? $"{found.Name} {webkit_get_major_version()}.{webkit_get_minor_version()}.{webkit_get_micro_version()}" : "no WebKitGTK";

    private static (IntPtr, IntPtr, string)? Find()
    {
        if (!OperatingSystem.IsLinux()) return null;
        foreach (var (web, script) in Known)
        {
            if (!NativeLibrary.TryLoad(web, out var library)) continue;
            if (!Needed.All(name => NativeLibrary.TryGetExport(library, name, out _)) || !NativeLibrary.TryLoad(script, out var scripts)) continue;
            NativeLibrary.SetDllImportResolver(typeof(WebKit).Assembly, Resolve);
            return (library, scripts, web);
        }
        return null;
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path) => name switch
    {
        Lib => Found.Value?.Web ?? IntPtr.Zero,
        LibScript => Found.Value?.Script ?? IntPtr.Zero,
        _ => IntPtr.Zero
    };

    // ---------------- WebKit ----------------

    public const int EveryFrame = 0, MainFrame = 1;
    public const int AtStart = 0, AtEnd = 1;
    public const int LoadStarted = 0, LoadRedirected = 1, LoadCommitted = 2, LoadFinished = 3;
    public const int DecidesNavigation = 0, DecidesNewWindow = 1, DecidesResponse = 2;
    public const int DialogAlert = 0, DialogConfirm = 1, DialogPrompt = 2, DialogBeforeUnload = 3;
    public const int ProxyCustom = 2, NeverAccelerated = 2, CookiesInSqlite = 1, AllWebsiteData = (1 << 14) - 1;
    /// <summary>It was stopped here, and that was said already.</summary>
    public const int ErrorInterruptedByPolicy = 102, ErrorCancelled = 302;

    [DllImport(Lib)] public static extern uint webkit_get_major_version();
    [DllImport(Lib)] public static extern uint webkit_get_minor_version();
    [DllImport(Lib)] public static extern uint webkit_get_micro_version();

    // Takes names and values in turn, up to a null. All of them are pointers, so this is how C would hand them over too.
    [DllImport(Lib)] private static extern IntPtr webkit_website_data_manager_new([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, [MarshalAs(UnmanagedType.LPUTF8Str)] string nextName, [MarshalAs(UnmanagedType.LPUTF8Str)] string nextValue, IntPtr end);
    [DllImport(Lib)] public static extern IntPtr webkit_website_data_manager_new_ephemeral();
    [DllImport(Lib)] public static extern IntPtr webkit_website_data_manager_get_cookie_manager(IntPtr manager);
    [DllImport(Lib)] public static extern void webkit_website_data_manager_set_itp_enabled(IntPtr manager, int enabled);
    [DllImport(Lib)] public static extern void webkit_website_data_manager_set_network_proxy_settings(IntPtr manager, int mode, IntPtr settings);
    [DllImport(Lib)] public static extern void webkit_website_data_manager_clear(IntPtr manager, int types, long since, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(Lib)] public static extern int webkit_website_data_manager_clear_finish(IntPtr manager, IntPtr result, out IntPtr error);
    [DllImport(Lib)] public static extern void webkit_cookie_manager_set_persistent_storage(IntPtr manager, [MarshalAs(UnmanagedType.LPUTF8Str)] string file, int storage);
    [DllImport(Lib)] public static extern IntPtr webkit_network_proxy_settings_new([MarshalAs(UnmanagedType.LPUTF8Str)] string address, IntPtr ignored);
    [DllImport(Lib)] public static extern void webkit_network_proxy_settings_free(IntPtr settings);

    [DllImport(Lib)] public static extern IntPtr webkit_web_context_new_with_website_data_manager(IntPtr manager);
    [DllImport(Lib)] private static extern void webkit_web_context_set_sandbox_enabled(IntPtr context, int enabled);
    [DllImport(Lib)] public static extern void webkit_download_cancel(IntPtr download);

    [DllImport(Lib)] public static extern IntPtr webkit_web_view_new_with_context(IntPtr context);
    [DllImport(Lib)] public static extern IntPtr webkit_web_view_new_with_related_view(IntPtr view);
    [DllImport(Lib)] public static extern IntPtr webkit_web_view_get_user_content_manager(IntPtr view);
    [DllImport(Lib)] public static extern IntPtr webkit_web_view_get_settings(IntPtr view);
    [DllImport(Lib)] public static extern IntPtr webkit_web_view_get_uri(IntPtr view);
    [DllImport(Lib)] public static extern int webkit_web_view_is_loading(IntPtr view);
    [DllImport(Lib)] public static extern void webkit_web_view_load_uri(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string address);
    [DllImport(Lib)] public static extern void webkit_web_view_load_html(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string html, IntPtr address);
    [DllImport(Lib)] public static extern void webkit_web_view_reload(IntPtr view);
    [DllImport(Lib)] public static extern void webkit_web_view_stop_loading(IntPtr view);
    [DllImport(Lib)] public static extern void webkit_web_view_terminate_web_process(IntPtr view);
    [DllImport(Lib)] public static extern int webkit_web_view_can_go_back(IntPtr view);
    [DllImport(Lib)] public static extern void webkit_web_view_go_back(IntPtr view);
    [DllImport(Lib)] private static extern void webkit_web_view_call_async_javascript_function(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string body, nint length, IntPtr arguments, [MarshalAs(UnmanagedType.LPUTF8Str)] string? world, IntPtr source, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(Lib)] private static extern IntPtr webkit_web_view_call_async_javascript_function_finish(IntPtr view, IntPtr result, out IntPtr error);
    [DllImport(Lib)] public static extern void webkit_web_view_get_snapshot(IntPtr view, int region, int options, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(Lib)] public static extern IntPtr webkit_web_view_get_snapshot_finish(IntPtr view, IntPtr result, out IntPtr error);

    [DllImport(Lib)] public static extern IntPtr webkit_user_script_new([MarshalAs(UnmanagedType.LPUTF8Str)] string source, int frames, int time, IntPtr allowed, IntPtr blocked);
    [DllImport(Lib)] public static extern IntPtr webkit_user_script_new_for_world([MarshalAs(UnmanagedType.LPUTF8Str)] string source, int frames, int time, [MarshalAs(UnmanagedType.LPUTF8Str)] string world, IntPtr allowed, IntPtr blocked);
    [DllImport(Lib)] public static extern void webkit_user_script_unref(IntPtr script);
    [DllImport(Lib)] public static extern void webkit_user_content_manager_add_script(IntPtr manager, IntPtr script);
    [DllImport(Lib)] public static extern void webkit_user_content_manager_add_filter(IntPtr manager, IntPtr filter);
    [DllImport(Lib)] public static extern int webkit_user_content_manager_register_script_message_handler(IntPtr manager, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] public static extern IntPtr webkit_javascript_result_get_js_value(IntPtr result);
    [DllImport(Lib)] public static extern IntPtr webkit_user_content_filter_store_new([MarshalAs(UnmanagedType.LPUTF8Str)] string folder);
    [DllImport(Lib)] public static extern void webkit_user_content_filter_store_save(IntPtr store, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, IntPtr rules, IntPtr cancellable, IntPtr callback, IntPtr data);
    [DllImport(Lib)] public static extern IntPtr webkit_user_content_filter_store_save_finish(IntPtr store, IntPtr result, out IntPtr error);

    [DllImport(Lib)] public static extern void webkit_settings_set_enable_webrtc(IntPtr settings, int enabled);
    [DllImport(Lib)] public static extern void webkit_settings_set_enable_media_stream(IntPtr settings, int enabled);
    [DllImport(Lib)] public static extern void webkit_settings_set_enable_fullscreen(IntPtr settings, int enabled);
    [DllImport(Lib)] public static extern void webkit_settings_set_enable_developer_extras(IntPtr settings, int enabled);
    [DllImport(Lib)] public static extern void webkit_settings_set_javascript_can_open_windows_automatically(IntPtr settings, int enabled);
    [DllImport(Lib)] public static extern void webkit_settings_set_media_playback_requires_user_gesture(IntPtr settings, int needed);
    [DllImport(Lib)] public static extern void webkit_settings_set_allow_file_access_from_file_urls(IntPtr settings, int allowed);
    [DllImport(Lib)] public static extern void webkit_settings_set_allow_universal_access_from_file_urls(IntPtr settings, int allowed);
    [DllImport(Lib)] public static extern void webkit_settings_set_hardware_acceleration_policy(IntPtr settings, int policy);

    [DllImport(Lib)] private static extern void webkit_policy_decision_use(IntPtr decision);
    [DllImport(Lib)] private static extern void webkit_policy_decision_ignore(IntPtr decision);
    [DllImport(Lib)] private static extern IntPtr webkit_navigation_policy_decision_get_navigation_action(IntPtr decision);
    [DllImport(Lib)] private static extern IntPtr webkit_navigation_action_get_request(IntPtr action);
    [DllImport(Lib)] private static extern IntPtr webkit_uri_request_get_uri(IntPtr request);
    [DllImport(Lib)] public static extern int webkit_response_policy_decision_is_mime_type_supported(IntPtr decision);
    [DllImport(Lib)] public static extern int webkit_response_policy_decision_is_main_frame_main_resource(IntPtr decision);
    [DllImport(Lib)] private static extern IntPtr webkit_response_policy_decision_get_response(IntPtr decision);
    [DllImport(Lib)] private static extern uint webkit_uri_response_get_status_code(IntPtr response);
    [DllImport(Lib)] public static extern void webkit_permission_request_deny(IntPtr request);
    [DllImport(Lib)] public static extern void webkit_file_chooser_request_cancel(IntPtr request);
    [DllImport(Lib)] public static extern void webkit_authentication_request_cancel(IntPtr request);
    [DllImport(Lib)] public static extern int webkit_script_dialog_get_dialog_type(IntPtr dialog);
    [DllImport(Lib)] private static extern IntPtr webkit_script_dialog_get_message(IntPtr dialog);
    [DllImport(Lib)] public static extern void webkit_script_dialog_confirm_set_confirmed(IntPtr dialog, int confirmed);

    [DllImport(LibScript)] private static extern int jsc_value_is_undefined(IntPtr value);
    [DllImport(LibScript)] private static extern int jsc_value_is_null(IntPtr value);
    [DllImport(LibScript)] private static extern int jsc_value_is_string(IntPtr value);
    [DllImport(LibScript)] private static extern IntPtr jsc_value_to_string(IntPtr value);

    // ---------------- put together ----------------

    /// <summary>A place for cookies and the like on disk.</summary>
    public static IntPtr KeepIn(string folder)
    {
        var manager = webkit_website_data_manager_new("base-data-directory", folder, "base-cache-directory", Path.Combine(folder, "Cache"), IntPtr.Zero);
        webkit_cookie_manager_set_persistent_storage(webkit_website_data_manager_get_cookie_manager(manager), Path.Combine(folder, "cookies.sqlite"), CookiesInSqlite);
        // As in the Mac's web view: a site can't follow the user to other sites.
        webkit_website_data_manager_set_itp_enabled(manager, 1);
        return manager;
    }

    /// <summary>All pages in a context are shut in by the system too, where it lets WebKit do that.</summary>
    public static IntPtr ContextFor(IntPtr manager)
    {
        var context = webkit_web_context_new_with_website_data_manager(manager);
        if (HasSandbox.Value) webkit_web_context_set_sandbox_enabled(context, 1);
        return context;
    }

    /// <summary>
    /// WebKit ends the whole app when its sandbox can't be set up, and some systems forbid what it needs. So the same is tried
    /// first, with a program that does nothing.
    /// </summary>
    private static bool TrySandbox()
    {
        const string bubblewrap = "/usr/bin/bwrap";
        if (!File.Exists(bubblewrap) || !File.Exists("/usr/bin/xdg-dbus-proxy")) return false;
        try
        {
            var start = new ProcessStartInfo(bubblewrap) { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string word in new[] { "--ro-bind", "/", "/", "--unshare-all", "--die-with-parent", "/bin/true" }) start.ArgumentList.Add(word);
            using var trial = Process.Start(start);
            return trial is not null && trial.WaitForExit(3_000) && trial.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>What no page of Benson's gets, whatever it is for.</summary>
    public static void Limit(IntPtr view)
    {
        var settings = webkit_web_view_get_settings(view);
        webkit_settings_set_enable_webrtc(settings, 0);
        webkit_settings_set_enable_media_stream(settings, 0);
        webkit_settings_set_enable_fullscreen(settings, 0);
        webkit_settings_set_enable_developer_extras(settings, 0);
        webkit_settings_set_javascript_can_open_windows_automatically(settings, 0);
        webkit_settings_set_media_playback_requires_user_gesture(settings, 1);
        webkit_settings_set_allow_file_access_from_file_urls(settings, 0);
        webkit_settings_set_allow_universal_access_from_file_urls(settings, 0);
        // A page out of sight has no screen to draw on.
        webkit_settings_set_hardware_acceleration_policy(settings, NeverAccelerated);
        Signals.Answer(view, "permission-request", (request, _, _) =>
        {
            webkit_permission_request_deny(request);
            return true;
        });
        Signals.Answer(view, "run-file-chooser", (request, _, _) =>
        {
            webkit_file_chooser_request_cancel(request);
            return true;
        });
        // A window that asks for a password would be drawn in a page that nobody sees.
        Signals.Answer(view, "authenticate", (request, _, _) =>
        {
            webkit_authentication_request_cancel(request);
            return true;
        });
        // Taken care of, and nothing done: no paper, no PDF, no message of the system's.
        Signals.Answer(view, "print", static (_, _, _) => true);
        Signals.Answer(view, "show-notification", static (_, _, _) => true);
        Signals.Answer(view, "enter-fullscreen", static (_, _, _) => true);
    }

    /// <summary>Asked before every load. When something goes wrong while it is asked, the answer is no: WebKit's own would be yes.</summary>
    public static void Decide(IntPtr view, Func<IntPtr, int, bool> may) => Signals.Answer(view, "decide-policy", (decision, type, _) =>
    {
        bool goes = false;
        try { goes = may(decision, (int)type); }
        finally
        {
            if (goes) webkit_policy_decision_use(decision);
            else webkit_policy_decision_ignore(decision);
        }
        return true;
    });

    public static void AddScript(IntPtr view, string source, int frames, int time, string? world = null)
    {
        var script = world is null ? webkit_user_script_new(source, frames, time, IntPtr.Zero, IntPtr.Zero) : webkit_user_script_new_for_world(source, frames, time, world, IntPtr.Zero, IntPtr.Zero);
        webkit_user_content_manager_add_script(webkit_web_view_get_user_content_manager(view), script);
        webkit_user_script_unref(script);
    }

    /// <summary>Runs the body of an async function in the page.</summary>
    /// <param name="world">Null: where the page's own scripts are.</param>
    /// <param name="done">Gets the text that it returns, or what went wrong.</param>
    public static void Run(IntPtr view, string body, string? world, Action<string?, string?> done)
    {
        var (callback, number) = Signals.Await((source, result) =>
        {
            var value = webkit_web_view_call_async_javascript_function_finish(source, result, out var error);
            if (Gtk.TakeError(error) is { } wrong)
            {
                done(null, WebPageRules.ScriptError(wrong.Words));
                return;
            }
            string? text = TextOf(value);
            if (value != IntPtr.Zero) Gtk.g_object_unref(value);
            done(text, null);
        });
        webkit_web_view_call_async_javascript_function(view, body, -1, IntPtr.Zero, world, IntPtr.Zero, IntPtr.Zero, callback, number);
    }

    private static string? TextOf(IntPtr value) =>
        value == IntPtr.Zero || jsc_value_is_undefined(value) != 0 || jsc_value_is_null(value) != 0 ? null : Gtk.TakeText(jsc_value_to_string(value));

    /// <summary>The text that a page has sent. Null for anything but a text.</summary>
    public static string? MessageIn(IntPtr result)
    {
        var value = webkit_javascript_result_get_js_value(result);
        return value != IntPtr.Zero && jsc_value_is_string(value) != 0 ? Gtk.TakeText(jsc_value_to_string(value)) : null;
    }

    /// <summary>The address has no page, and the one that is there stays. WebKitGTK 2.42 shows an empty one instead.</summary>
    public static bool BringsNoPage(IntPtr decision) =>
        webkit_response_policy_decision_get_response(decision) is var response && response != IntPtr.Zero && webkit_uri_response_get_status_code(response) is 204 or 205;

    /// <summary>Where a page wants to go, from the decision or from the wish for a window.</summary>
    public static string AddressOfDecision(IntPtr decision) => AddressOfAction(webkit_navigation_policy_decision_get_navigation_action(decision));

    public static string AddressOfAction(IntPtr action) => Marshal.PtrToStringUTF8(webkit_uri_request_get_uri(webkit_navigation_action_get_request(action))) ?? string.Empty;

    public static string AddressOf(IntPtr view) => Marshal.PtrToStringUTF8(webkit_web_view_get_uri(view)) ?? string.Empty;

    public static string MessageOf(IntPtr dialog) => Marshal.PtrToStringUTF8(webkit_script_dialog_get_message(dialog)) ?? string.Empty;
}
