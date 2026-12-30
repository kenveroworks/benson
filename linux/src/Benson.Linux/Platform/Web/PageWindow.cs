using Benson.Core.Errands;

namespace Benson.Linux.Platform.Web;

/// <summary>
/// The page of a background task in full size, for the user's own hand: to sign in, to look, to finish it themselves. While it
/// is open the task waits. The line at the top is Benson's: nothing that a page draws can stand there.
/// </summary>
internal sealed class PageWindow
{
    private const int BarHeight = 40;

    private readonly Errand _errand;
    private readonly WebPage _page;
    private readonly ErrandDesk _desk;
    // On the thread of GTK.
    private GtkFrame _frame = null!;
    private IntPtr _lock, _site;
    private bool _isGone;

    /// <summary>Null when its page is not one of this browser's.</summary>
    public static PageWindow? Open(Errand errand, ErrandDesk desk) => errand.Page.View is WebPage page ? new PageWindow(errand, page, desk) : null;

    private PageWindow(Errand errand, WebPage page, ErrandDesk desk)
    {
        (_errand, _page, _desk) = (errand, page, desk);
        GtkThread.Post(Show);
    }

    private void Show()
    {
        // Stopped before the window was there.
        if (_isGone) return;
        _frame = new GtkFrame(_errand.Name);
        var window = _frame.Window;
        Signals.Answer(window, "delete-event", (_, _, _) =>
        {
            End();
            return true;
        });
        // Whoever presses or types something here shows it what is only theirs. The keys go on to the page.
        foreach (string touch in new[] { "key-press-event", "button-press-event" })
        {
            Signals.Answer(touch == "key-press-event" ? window : _page.View, touch, (_, _, _) =>
            {
                if (!_isGone) _desk.UserDidSomething();
                return false;
            });
        }

        var bar = Gtk.gtk_box_new(Gtk.Horizontal, 10);
        Gtk.gtk_widget_set_size_request(bar, -1, BarHeight);
        var back = Gtk.gtk_button_new_from_icon_name("go-previous-symbolic", Gtk.IconButton);
        Gtk.gtk_widget_set_tooltip_text(back, ErrandFace.Back);
        Signals.On(back, "clicked", (_, _) => _page.GoBack());
        _lock = Gtk.gtk_image_new_from_icon_name("dialog-warning-symbolic", Gtk.IconButton);
        _site = Gtk.gtk_label_new(string.Empty);
        // The end of a name says whose it is.
        Gtk.gtk_label_set_ellipsize(_site, Gtk.EllipsizeStart);
        var waits = Gtk.gtk_label_new(ErrandFace.Waits);
        Gtk.gtk_label_set_ellipsize(waits, Gtk.EllipsizeEnd);
        Gtk.gtk_style_context_add_class(Gtk.gtk_widget_get_style_context(waits), "dim-label");
        var done = Gtk.gtk_button_new_with_label(ErrandFace.GiveBack);
        Signals.On(done, "clicked", (_, _) => End());
        foreach (var button in new[] { back, done }) Gtk.gtk_widget_set_valign(button, Gtk.AlignCenter);
        Gtk.gtk_box_pack_start(bar, back, 0, 0, 0);
        Gtk.gtk_box_pack_start(bar, _lock, 0, 0, 0);
        Gtk.gtk_box_pack_start(bar, _site, 0, 0, 0);
        Gtk.gtk_box_pack_end(bar, done, 0, 0, 0);
        Gtk.gtk_box_pack_end(bar, waits, 0, 0, 0);
        Gtk.gtk_widget_set_margin_start(bar, 12);
        Gtk.gtk_widget_set_margin_end(bar, 12);

        var all = Gtk.gtk_box_new(Gtk.Vertical, 0);
        var stage = Gtk.gtk_overlay_new();
        Gtk.gtk_box_pack_start(all, bar, 0, 0, 0);
        Gtk.gtk_box_pack_start(all, stage, 1, 1, 0);
        Gtk.gtk_container_add(window, all);
        _page.PutIn(stage);
        _page.Moved += SayWhere;
        SayWhere();

        var area = Gtk.WorkArea();
        Gtk.gtk_window_set_default_size(window, Math.Min(ErrandPage.Width, area.Width - 40), Math.Min(ErrandPage.Height + BarHeight, area.Height - 60));
        Gtk.gtk_window_set_position(window, 1);
        Gtk.gtk_widget_show_all(window);
        Gtk.gtk_window_present(window);
        Gtk.gtk_widget_grab_focus(_page.View);
        _frame.Look();
    }

    private void SayWhere()
    {
        if (_isGone) return;
        var address = _page.Address;
        Gtk.gtk_image_set_from_icon_name(_lock, address?.Scheme == "https" ? "channel-secure-symbolic" : "dialog-warning-symbolic", Gtk.IconButton);
        Gtk.gtk_label_set_text(_site, address?.IdnHost ?? string.Empty);
    }

    public void Close() => GtkThread.Post(End);

    private void End()
    {
        if (_isGone) return;
        _isGone = true;
        if (_frame is null) return;
        _page.Moved -= SayWhere;
        _page.PutOnShelf();
        _frame.Close();
        if (_desk.Opened == _errand) _desk.LetGo();
    }
}
