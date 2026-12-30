using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Benson.Linux.Platform.X11;

namespace Benson.Linux.Platform.Web;

/// <summary>The few calls of GLib, GTK 3 and cairo that a web view and its window need. All of them belong on <see cref="GtkThread"/>.</summary>
internal static class Gtk
{
    private const string LibGlib = "libglib-2.0.so.0";
    private const string LibObject = "libgobject-2.0.so.0";
    private const string LibGtk = "libgtk-3.so.0";
    private const string LibGdk = "libgdk-3.so.0";
    private const string LibCairo = "libcairo.so.2";

    public const int Horizontal = 0, Vertical = 1;
    public const int AlignFill = 0, AlignEnd = 2, AlignCenter = 3;
    public const int EllipsizeStart = 1, EllipsizeEnd = 3;
    public const int IconButton = 4, IconDialog = 6;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rectangle
    {
        public int X, Y, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Error
    {
        public uint Domain;
        public int Code;
        public IntPtr Message;
    }

    // GLib
    [DllImport(LibGlib)] public static extern uint g_idle_add_full(int priority, IntPtr function, IntPtr data, IntPtr notify);
    [DllImport(LibGlib)] public static extern void g_free(IntPtr memory);
    [DllImport(LibGlib)] public static extern void g_error_free(IntPtr error);
    [DllImport(LibGlib)] public static extern IntPtr g_bytes_new(byte[] data, nuint size);
    [DllImport(LibGlib)] public static extern void g_bytes_unref(IntPtr bytes);
    [DllImport(LibObject)] public static extern IntPtr g_object_ref(IntPtr item);
    [DllImport(LibObject)] public static extern IntPtr g_object_ref_sink(IntPtr item);
    [DllImport(LibObject)] public static extern void g_object_unref(IntPtr item);
    [DllImport(LibObject)] public static extern nuint g_signal_connect_data(IntPtr item, [MarshalAs(UnmanagedType.LPUTF8Str)] string signal, IntPtr handler, IntPtr data, IntPtr destroyData, int flags);

    // GTK
    [DllImport(LibGdk)] public static extern void gdk_set_allowed_backends([MarshalAs(UnmanagedType.LPUTF8Str)] string backends);
    [DllImport(LibGtk)] public static extern void gtk_disable_setlocale();
    [DllImport(LibGtk)] public static extern int gtk_init_check(IntPtr count, IntPtr values);
    [DllImport(LibGtk)] public static extern void gtk_main();
    [DllImport(LibGtk)] public static extern IntPtr gtk_offscreen_window_new();
    [DllImport(LibGtk)] public static extern IntPtr gtk_window_new(int type);
    [DllImport(LibGtk)] public static extern void gtk_window_set_title(IntPtr window, [MarshalAs(UnmanagedType.LPUTF8Str)] string title);
    [DllImport(LibGtk)] public static extern void gtk_window_set_default_size(IntPtr window, int width, int height);
    [DllImport(LibGtk)] public static extern void gtk_window_resize(IntPtr window, int width, int height);
    [DllImport(LibGtk)] public static extern void gtk_window_get_size(IntPtr window, out int width, out int height);
    [DllImport(LibGtk)] public static extern void gtk_window_move(IntPtr window, int x, int y);
    [DllImport(LibGtk)] public static extern void gtk_window_get_position(IntPtr window, out int x, out int y);
    [DllImport(LibGtk)] public static extern void gtk_window_set_position(IntPtr window, int position);
    [DllImport(LibGtk)] public static extern void gtk_window_set_keep_above(IntPtr window, int above);
    [DllImport(LibGtk)] public static extern void gtk_window_set_focus_on_map(IntPtr window, int focus);
    [DllImport(LibGtk)] public static extern void gtk_window_set_titlebar(IntPtr window, IntPtr bar);
    [DllImport(LibGtk)] public static extern void gtk_window_set_icon_name(IntPtr window, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(LibGtk)] public static extern void gtk_window_present(IntPtr window);
    [DllImport(LibGtk)] public static extern void gtk_container_add(IntPtr container, IntPtr widget);
    [DllImport(LibGtk)] public static extern void gtk_container_remove(IntPtr container, IntPtr widget);
    [DllImport(LibGtk)] public static extern IntPtr gtk_box_new(int orientation, int spacing);
    [DllImport(LibGtk)] public static extern void gtk_box_pack_start(IntPtr box, IntPtr child, int expand, int fill, uint padding);
    [DllImport(LibGtk)] public static extern void gtk_box_pack_end(IntPtr box, IntPtr child, int expand, int fill, uint padding);
    [DllImport(LibGtk)] public static extern IntPtr gtk_overlay_new();
    [DllImport(LibGtk)] public static extern void gtk_overlay_add_overlay(IntPtr overlay, IntPtr widget);
    [DllImport(LibGtk)] public static extern IntPtr gtk_header_bar_new();
    [DllImport(LibGtk)] public static extern void gtk_header_bar_set_title(IntPtr bar, [MarshalAs(UnmanagedType.LPUTF8Str)] string title);
    [DllImport(LibGtk)] public static extern void gtk_header_bar_set_show_close_button(IntPtr bar, int show);
    [DllImport(LibGtk)] public static extern void gtk_header_bar_set_decoration_layout(IntPtr bar, [MarshalAs(UnmanagedType.LPUTF8Str)] string layout);
    [DllImport(LibGtk)] public static extern void gtk_header_bar_pack_end(IntPtr bar, IntPtr child);
    [DllImport(LibGtk)] public static extern IntPtr gtk_button_new_with_label([MarshalAs(UnmanagedType.LPUTF8Str)] string label);
    [DllImport(LibGtk)] public static extern IntPtr gtk_button_new_from_icon_name([MarshalAs(UnmanagedType.LPUTF8Str)] string icon, int size);
    [DllImport(LibGtk)] public static extern void gtk_button_set_label(IntPtr button, [MarshalAs(UnmanagedType.LPUTF8Str)] string label);
    [DllImport(LibGtk)] public static extern IntPtr gtk_label_new([MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(LibGtk)] public static extern void gtk_label_set_text(IntPtr label, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(LibGtk)] public static extern void gtk_label_set_ellipsize(IntPtr label, int mode);
    [DllImport(LibGtk)] public static extern void gtk_label_set_line_wrap(IntPtr label, int wrap);
    [DllImport(LibGtk)] public static extern void gtk_label_set_xalign(IntPtr label, float align);
    [DllImport(LibGtk)] public static extern IntPtr gtk_image_new_from_icon_name([MarshalAs(UnmanagedType.LPUTF8Str)] string icon, int size);
    [DllImport(LibGtk)] public static extern void gtk_image_set_from_icon_name(IntPtr image, [MarshalAs(UnmanagedType.LPUTF8Str)] string icon, int size);
    [DllImport(LibGtk)] public static extern IntPtr gtk_spinner_new();
    [DllImport(LibGtk)] public static extern void gtk_spinner_start(IntPtr spinner);
    [DllImport(LibGtk)] public static extern void gtk_widget_show(IntPtr widget);
    [DllImport(LibGtk)] public static extern void gtk_widget_show_all(IntPtr widget);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_visible(IntPtr widget, int visible);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_no_show_all(IntPtr widget, int not);
    [DllImport(LibGtk)] public static extern void gtk_widget_destroy(IntPtr widget);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_size_request(IntPtr widget, int width, int height);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_tooltip_text(IntPtr widget, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_halign(IntPtr widget, int align);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_valign(IntPtr widget, int align);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_margin_top(IntPtr widget, int margin);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_margin_bottom(IntPtr widget, int margin);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_margin_start(IntPtr widget, int margin);
    [DllImport(LibGtk)] public static extern void gtk_widget_set_margin_end(IntPtr widget, int margin);
    [DllImport(LibGtk)] public static extern void gtk_widget_grab_focus(IntPtr widget);
    [DllImport(LibGtk)] public static extern IntPtr gtk_widget_get_window(IntPtr widget);
    [DllImport(LibGtk)] public static extern IntPtr gtk_widget_get_style_context(IntPtr widget);
    [DllImport(LibGtk)] public static extern void gtk_style_context_add_class(IntPtr context, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(LibGdk)] public static extern void gdk_window_raise(IntPtr window);
    [DllImport(LibGdk)] public static extern void gdk_window_get_frame_extents(IntPtr window, out Rectangle frame);
    [DllImport(LibGdk)] public static extern nuint gdk_x11_window_get_xid(IntPtr window);
    [DllImport(LibGdk)] public static extern int gdk_window_get_scale_factor(IntPtr window);
    [DllImport(LibGdk)] public static extern IntPtr gdk_display_get_default();
    [DllImport(LibGdk)] public static extern IntPtr gdk_display_get_primary_monitor(IntPtr display);
    [DllImport(LibGdk)] public static extern IntPtr gdk_display_get_monitor(IntPtr display, int number);
    [DllImport(LibGdk)] public static extern void gdk_monitor_get_workarea(IntPtr monitor, out Rectangle area);

    // cairo
    [DllImport(LibCairo)] public static extern int cairo_surface_get_type(IntPtr surface);
    [DllImport(LibCairo)] public static extern void cairo_surface_flush(IntPtr surface);
    [DllImport(LibCairo)] public static extern void cairo_surface_destroy(IntPtr surface);
    [DllImport(LibCairo)] public static extern IntPtr cairo_image_surface_get_data(IntPtr surface);
    [DllImport(LibCairo)] public static extern int cairo_image_surface_get_width(IntPtr surface);
    [DllImport(LibCairo)] public static extern int cairo_image_surface_get_height(IntPtr surface);
    [DllImport(LibCairo)] public static extern int cairo_image_surface_get_stride(IntPtr surface);
    [DllImport(LibCairo)] public static extern int cairo_image_surface_get_format(IntPtr surface);

    /// <summary>What went wrong, and gives the error back. Null when there was none.</summary>
    public static (int Code, string Words)? TakeError(IntPtr error)
    {
        if (error == IntPtr.Zero) return null;
        try { return Read(error); }
        finally { g_error_free(error); }
    }

    /// <summary>The same for an error that belongs to somebody else.</summary>
    public static (int Code, string Words) Read(IntPtr error)
    {
        if (error == IntPtr.Zero) return (0, "no reason given");
        var read = Marshal.PtrToStructure<Error>(error);
        return (read.Code, Marshal.PtrToStringUTF8(read.Message) ?? "no reason given");
    }

    /// <summary>A text that the library made for whoever asked.</summary>
    public static string? TakeText(IntPtr text)
    {
        if (text == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(text); }
        finally { g_free(text); }
    }

    public static void Pad(IntPtr widget, int across, int along)
    {
        gtk_widget_set_margin_start(widget, across);
        gtk_widget_set_margin_end(widget, across);
        gtk_widget_set_margin_top(widget, along);
        gtk_widget_set_margin_bottom(widget, along);
    }

    /// <summary>What the panels of the desktop leave of the first screen.</summary>
    public static Rectangle WorkArea()
    {
        var display = gdk_display_get_default();
        var monitor = display == IntPtr.Zero ? IntPtr.Zero : gdk_display_get_primary_monitor(display);
        if (monitor == IntPtr.Zero && display != IntPtr.Zero) monitor = gdk_display_get_monitor(display, 0);
        if (monitor == IntPtr.Zero) return new Rectangle { Width = 1280, Height = 800 };
        gdk_monitor_get_workarea(monitor, out var area);
        return area;
    }
}

/// <summary>
/// The one thread that GTK lives on. Avalonia draws Benson's other windows and knows nothing of it. It starts with the first
/// page, not before.
/// </summary>
internal static class GtkThread
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int IdleCall(IntPtr data);

    private static readonly ConcurrentDictionary<long, Action> Waiting = new();
    private static readonly IdleCall Idle = RunOne;
    private static readonly Lazy<bool> Started = new(Start);
    private static long s_last;
    private static Thread? s_thread;

    /// <summary>False where GTK is missing or finds no screen. Starts it when it is not running yet.</summary>
    public static bool IsThere => Started.Value;

    private static bool Start()
    {
        var isReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        s_thread = new Thread(() =>
        {
            try
            {
                bool hasScreen = false;
                X11Connection.KeepErrorHandler(() =>
                {
                    // The rest of Benson is on X11 too, or on XWayland. Only there can a window say where it goes and stay on top.
                    Gtk.gdk_set_allowed_backends("x11");
                    Gtk.gtk_disable_setlocale();
                    hasScreen = Gtk.gtk_init_check(IntPtr.Zero, IntPtr.Zero) != 0;
                });
                isReady.SetResult(hasScreen);
                if (hasScreen) Gtk.gtk_main();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { isReady.TrySetResult(false); }
        }) { IsBackground = true, Name = "benson-web" };
        s_thread.Start();
        return isReady.Task.Wait(TimeSpan.FromSeconds(15)) && isReady.Task.Result;
    }

    /// <summary>Does it there, a moment later. In the order in which it was given.</summary>
    public static void Post(Action work)
    {
        if (!IsThere) return;
        long number = Interlocked.Increment(ref s_last);
        Waiting[number] = work;
        _ = Gtk.g_idle_add_full(0, Marshal.GetFunctionPointerForDelegate(Idle), (IntPtr)number, IntPtr.Zero);
    }

    public static Task<T> Ask<T>(Func<T> work)
    {
        if (!IsThere) return Task.FromException<T>(new InvalidOperationException("GTK can't be started"));
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Answer()
        {
            try { answer.SetResult(work()); }
            catch (Exception ex) { answer.SetException(ex); }
        }
        if (Thread.CurrentThread == s_thread) Answer();
        else Post(Answer);
        return answer.Task;
    }

    private static int RunOne(IntPtr number)
    {
        if (Waiting.TryRemove(number, out var work)) Quietly(work);
        return 0;
    }

    /// <summary>Nothing may be thrown into GTK: that would end Benson.</summary>
    public static void Quietly(Action work)
    {
        try { work(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"Benson web view: {ex}"); }
    }
}

/// <summary>What GTK and WebKit call back. What is connected stays alive for as long as the widget does.</summary>
internal static class Signals
{
    /// <summary>
    /// Every handler has this one shape. The registers of what a signal does not give hold anything at all, so a handler only
    /// takes what its signal has. A yes or no is the lower half of the answer.
    /// </summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Handler(IntPtr sender, IntPtr first, IntPtr second, IntPtr third);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Forget(IntPtr number, IntPtr closure);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Ready(IntPtr source, IntPtr result, IntPtr number);

    private static readonly ConcurrentDictionary<long, Handler> Connected = new();
    private static readonly ConcurrentDictionary<long, Action<IntPtr, IntPtr>> Awaited = new();
    private static readonly Forget Gone = static (number, closure) => Connected.TryRemove(number, out _);
    private static readonly Ready Done = static (source, result, number) =>
    {
        if (Awaited.TryRemove(number, out var then)) GtkThread.Quietly(() => then(source, result));
    };
    private static long s_last;

    /// <summary>For a signal that wants no answer.</summary>
    public static void On(IntPtr sender, string signal, Action<IntPtr, IntPtr> heard) => Connect(sender, signal, (_, first, second, _) =>
    {
        GtkThread.Quietly(() => heard(first, second));
        return 0;
    });

    /// <summary>For a signal that asks whether it was taken care of. After an error it was: the library must not go on by itself.</summary>
    public static void Answer(IntPtr sender, string signal, Func<IntPtr, IntPtr, IntPtr, bool> answer) => Connect(sender, signal, (_, first, second, third) =>
    {
        bool isTaken = true;
        GtkThread.Quietly(() => isTaken = answer(first, second, third));
        return isTaken ? 1 : 0;
    });

    /// <summary>For a signal that wants a widget: it never gets one.</summary>
    public static void Refuse(IntPtr sender, string signal, Action<IntPtr> heard) => Connect(sender, signal, (_, first, _, _) =>
    {
        GtkThread.Quietly(() => heard(first));
        return 0;
    });

    /// <summary>For a signal that wants a widget, and gets one.</summary>
    public static void Give(IntPtr sender, string signal, Func<IntPtr> make) => Connect(sender, signal, (_, _, _, _) =>
    {
        var widget = IntPtr.Zero;
        GtkThread.Quietly(() => widget = make());
        return widget;
    });

    private static void Connect(IntPtr sender, string signal, Handler handler)
    {
        long number = Interlocked.Increment(ref s_last);
        Connected[number] = handler;
        if (Gtk.g_signal_connect_data(sender, signal, Marshal.GetFunctionPointerForDelegate(handler), (IntPtr)number, Marshal.GetFunctionPointerForDelegate(Gone), 0) != 0) return;
        Connected.TryRemove(number, out _);
        throw new EntryPointNotFoundException($"there is no signal {signal}");
    }

    /// <summary>The number that stands for the caller when an answer comes later, and the function that gets it.</summary>
    public static (IntPtr Callback, IntPtr Number) Await(Action<IntPtr, IntPtr> then)
    {
        long number = Interlocked.Increment(ref s_last);
        Awaited[number] = then;
        return (Marshal.GetFunctionPointerForDelegate(Done), (IntPtr)number);
    }
}
