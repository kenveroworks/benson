using System.Globalization;
using Benson.Core.MiniApps;
using Benson.Core.Models;

namespace Benson.Linux.Platform.Web;

/// <summary>A real window of GTK's, which knows where it is on the screen. All of it on the thread of GTK, but for <see cref="Frame"/>.</summary>
internal sealed class GtkFrame
{
    private static readonly object Lock = new();
    private static readonly List<GtkFrame> Open = [];
    private RectD? _frame;
    private nuint _number;

    public GtkFrame(string title)
    {
        Window = Gtk.gtk_window_new(0);
        Gtk.gtk_window_set_title(Window, title);
        Gtk.gtk_window_set_icon_name(Window, "benson");
        Signals.Answer(Window, "configure-event", (_, _, _) =>
        {
            Look();
            return false;
        });
        lock (Lock) Open.Add(this);
    }

    public IntPtr Window { get; }

    /// <summary>Where Benson's own windows of this kind are, in pixels of the screen. On any thread.</summary>
    public static IReadOnlyList<RectD> Frames { get { lock (Lock) return [.. Open.Select(static w => w._frame).OfType<RectD>()]; } }

    /// <summary>What X11 calls them. On any thread.</summary>
    public static IReadOnlyList<nuint> Numbers { get { lock (Lock) return [.. Open.Select(static w => w._number).Where(static n => n != 0)]; } }

    public void Look()
    {
        var window = Gtk.gtk_widget_get_window(Window);
        if (window == IntPtr.Zero) return;
        Gtk.gdk_window_get_frame_extents(window, out var at);
        double scale = Math.Max(1, Gtk.gdk_window_get_scale_factor(window));
        lock (Lock) (_frame, _number) = (new RectD(at.X * scale, at.Y * scale, at.Width * scale, at.Height * scale), Gtk.gdk_x11_window_get_xid(window));
    }

    public void Close()
    {
        lock (Lock) Open.Remove(this);
        Gtk.gtk_widget_destroy(Window);
    }
}

/// <summary>The windows of the mini apps, and the web view with the whole seal in them.</summary>
/// <param name="folder">For what WebKit writes down for the seal.</param>
internal sealed class MiniAppScreens(string folder) : IMiniAppScreens
{
    public SealedPages Pages { get; } = new(folder);
    public string Engine => WebKit.Version;
    public IMiniAppScreen Make(MiniAppWindow window, int others) => new MiniAppScreen(window, Pages, others);
    public async Task<ISealedPage?> MakeSealedPageAsync(string? saved = null) => await Pages.MakeAsync(new SizeD(480, 640), saved).ConfigureAwait(false);
}

/// <summary>One mini app in a window that floats above the others and takes the keyboard only when the user clicks in it.</summary>
internal sealed class MiniAppScreen : IMiniAppScreen
{
    private readonly MiniAppWindow _app;
    private readonly SealedPages _pages;
    // All on the thread of GTK.
    private GtkFrame _frame = null!;
    private IntPtr _bar, _keep, _content, _note, _noteSpinner, _noteSign, _noteTitle, _noteText, _noteAgain, _status, _statusSpinner, _statusText, _statusAgain;
    private SealedPage? _page;
    private bool _isGone;

    public MiniAppScreen(MiniAppWindow app, SealedPages pages, int others)
    {
        (_app, _pages) = (app, pages);
        GtkThread.Post(() => Open(others));
    }

    private void Open(int others)
    {
        _frame = new GtkFrame(_app.Name);
        var window = _frame.Window;
        Gtk.gtk_window_set_keep_above(window, 1);
        Gtk.gtk_window_set_focus_on_map(window, 0);
        Signals.Answer(window, "delete-event", (_, _, _) =>
        {
            _app.HasClosed();
            End();
            return true;
        });

        _bar = Gtk.gtk_header_bar_new();
        Gtk.gtk_header_bar_set_show_close_button(_bar, 1);
        Gtk.gtk_header_bar_set_decoration_layout(_bar, ":close");
        _keep = Button(_app.KeepButton, _app.ToggleKept);
        Gtk.gtk_header_bar_pack_end(_bar, _keep);
        Gtk.gtk_window_set_titlebar(window, _bar);

        _content = Gtk.gtk_overlay_new();
        Gtk.gtk_container_add(_content, MakeNote());
        Gtk.gtk_overlay_add_overlay(_content, MakeStatus());
        Gtk.gtk_container_add(window, _content);

        Gtk.gtk_widget_show_all(_bar);
        Gtk.gtk_widget_show_all(_content);
        Say();
        var area = WorkArea();
        var at = MiniAppPlaces.First(MiniAppWindow.NoteSize, area, others);
        Gtk.gtk_window_set_default_size(window, (int)at.Width, (int)at.Height);
        Gtk.gtk_window_move(window, (int)at.X, (int)at.Y);
        Gtk.gtk_widget_show(window);
        _frame.Look();
    }

    private static RectD WorkArea() => Gtk.WorkArea() is var area ? new RectD(area.X, area.Y, area.Width, area.Height) : default;

    private static IntPtr Button(string label, Action click)
    {
        var button = Gtk.gtk_button_new_with_label(label);
        Gtk.gtk_widget_set_valign(button, Gtk.AlignCenter);
        Signals.On(button, "clicked", (_, _) => click());
        return button;
    }

    private static IntPtr Spinner()
    {
        var spinner = Gtk.gtk_spinner_new();
        Gtk.gtk_spinner_start(spinner);
        return spinner;
    }

    /// <summary>While the app is written, and when that did not work.</summary>
    private IntPtr MakeNote()
    {
        _note = Gtk.gtk_box_new(Gtk.Horizontal, 12);
        Gtk.Pad(_note, 16, 12);
        (_noteSpinner, _noteSign) = (Spinner(), Gtk.gtk_image_new_from_icon_name("dialog-warning-symbolic", Gtk.IconDialog));
        var words = Gtk.gtk_box_new(Gtk.Vertical, 2);
        Gtk.gtk_widget_set_valign(words, Gtk.AlignCenter);
        (_noteTitle, _noteText) = (Gtk.gtk_label_new(string.Empty), Gtk.gtk_label_new(string.Empty));
        foreach (var label in new[] { _noteTitle, _noteText }) Gtk.gtk_label_set_xalign(label, 0);
        Gtk.gtk_label_set_ellipsize(_noteTitle, Gtk.EllipsizeEnd);
        Gtk.gtk_label_set_line_wrap(_noteText, 1);
        Gtk.gtk_style_context_add_class(Gtk.gtk_widget_get_style_context(_noteTitle), "title");
        Gtk.gtk_box_pack_start(words, _noteTitle, 0, 0, 0);
        Gtk.gtk_box_pack_start(words, _noteText, 0, 0, 0);
        _noteAgain = Button(MiniAppWindow.TryAgainButton, _app.TryAgain);
        Gtk.gtk_box_pack_start(_note, _noteSpinner, 0, 0, 0);
        Gtk.gtk_box_pack_start(_note, _noteSign, 0, 0, 0);
        Gtk.gtk_box_pack_start(_note, words, 1, 1, 0);
        Gtk.gtk_box_pack_end(_note, _noteAgain, 0, 0, 0);
        return _note;
    }

    /// <summary>Over the app while it is being changed.</summary>
    private IntPtr MakeStatus()
    {
        _status = Gtk.gtk_box_new(Gtk.Horizontal, 8);
        Gtk.gtk_widget_set_halign(_status, Gtk.AlignCenter);
        Gtk.gtk_widget_set_valign(_status, Gtk.AlignEnd);
        Gtk.gtk_widget_set_margin_bottom(_status, 10);
        // A dark bar with light words, the same in every theme.
        Gtk.gtk_style_context_add_class(Gtk.gtk_widget_get_style_context(_status), "osd");
        (_statusSpinner, _statusText, _statusAgain) = (Spinner(), Gtk.gtk_label_new(string.Empty), Button(MiniAppWindow.TryAgainButton, _app.TryAgain));
        Gtk.gtk_label_set_line_wrap(_statusText, 1);
        Gtk.Pad(_statusText, 10, 7);
        Gtk.gtk_box_pack_start(_status, _statusSpinner, 0, 0, 8);
        Gtk.gtk_box_pack_start(_status, _statusText, 0, 0, 0);
        Gtk.gtk_box_pack_start(_status, _statusAgain, 0, 0, 4);
        return _status;
    }

    public void Update() => GtkThread.Post(() => { if (!_isGone) Say(); });

    private void Say()
    {
        string? problem = _app.Problem;
        Gtk.gtk_window_set_title(_frame.Window, _app.Name);
        Gtk.gtk_header_bar_set_title(_bar, _app.Name);
        Gtk.gtk_widget_set_visible(_keep, _app.App is null ? 0 : 1);
        Gtk.gtk_button_set_label(_keep, _app.KeepButton);
        Gtk.gtk_widget_set_tooltip_text(_keep, _app.KeepHelp);
        if (_note != IntPtr.Zero)
        {
            Gtk.gtk_widget_set_visible(_noteSpinner, problem is null ? 1 : 0);
            Gtk.gtk_widget_set_visible(_noteSign, problem is null ? 0 : 1);
            Gtk.gtk_widget_set_visible(_noteTitle, problem is null ? 1 : 0);
            Gtk.gtk_widget_set_visible(_noteAgain, problem is null ? 0 : 1);
            Gtk.gtk_label_set_text(_noteTitle, _app.NoteTitle);
            Gtk.gtk_label_set_text(_noteText, problem ?? MiniAppWindow.NoteText);
        }
        string? line = _page is null ? null : _app.StatusLine;
        Gtk.gtk_widget_set_visible(_status, line is null ? 0 : 1);
        Gtk.gtk_label_set_text(_statusText, line ?? string.Empty);
        Gtk.gtk_widget_set_visible(_statusSpinner, _app.IsBuilding ? 1 : 0);
        Gtk.gtk_widget_set_visible(_statusAgain, _app.IsBuilding ? 0 : 1);
    }

    public async Task<bool> ShowAsync(MiniApp app, Func<bool> isStillWanted)
    {
        if (await _pages.MakeAsync(new SizeD(app.Width, app.Height), app.Saved, _app.Save).ConfigureAwait(false) is not { } page) return false;
        await page.LoadAsync(app.Html).ConfigureAwait(false);
        string? told = await page.AskAsync(MiniAppSeal.PageHeight).ConfigureAwait(false);
        var size = MiniAppPlaces.SizeOf(app, double.TryParse(told, NumberStyles.Float, CultureInfo.InvariantCulture, out double height) ? height : null);
        return await GtkThread.Ask(() =>
        {
            if (_isGone || !isStillWanted())
            {
                page.Dispose();
                return true;
            }
            _page?.End();
            if (_note != IntPtr.Zero) Gtk.gtk_container_remove(_content, _note);
            (_note, _page) = (IntPtr.Zero, page);
            page.PutIn(_content);
            Resize(size);
            Gtk.gtk_widget_grab_focus(page.View);
            Say();
            return true;
        }).ConfigureAwait(false);
    }

    private void Resize(SizeD size)
    {
        var window = _frame.Window;
        Gtk.gtk_window_get_position(window, out int x, out int y);
        Gtk.gtk_window_get_size(window, out int width, out int height);
        var to = MiniAppPlaces.Resized(new RectD(x, y, width, height), size, WorkArea());
        Gtk.gtk_window_resize(window, (int)to.Width, (int)to.Height);
        Gtk.gtk_window_move(window, (int)to.X, (int)to.Y);
    }

    public void BringForward() => GtkThread.Post(() =>
    {
        if (!_isGone && Gtk.gtk_widget_get_window(_frame.Window) is var window and not 0) Gtk.gdk_window_raise(window);
    });

    public void Close() => GtkThread.Post(End);

    private void End()
    {
        if (_isGone) return;
        _isGone = true;
        _page?.End();
        _page = null;
        _frame.Close();
    }
}
