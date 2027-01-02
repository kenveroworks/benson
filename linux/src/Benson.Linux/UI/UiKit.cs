using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.Platform.X11;

namespace Benson.Linux.UI;

/// <summary>Colors and small builders shared by Benson's Linux windows (same palette as the Windows app).</summary>
internal static class UiKit
{
    public static IBrush Hex(string hex) => new SolidColorBrush(Color.Parse(hex));

    public static readonly IBrush Black = Hex("#FF000000");
    public static readonly IBrush White = Brushes.White;
    public static readonly IBrush Transparent = Brushes.Transparent;
    public static readonly IBrush Muted = Hex("#99FFFFFF");
    public static readonly IBrush Faint = Hex("#5CFFFFFF");
    public static readonly IBrush Hairline = Hex("#24FFFFFF");
    public static readonly IBrush Accent = Hex("#FF5BC7FF");
    public static readonly IBrush Amber = Hex("#FFFFB340");
    public static readonly IBrush ErrorText = Hex("#FFFFB4B7");
    public static readonly IBrush ErrorBorder = Hex("#66FF5A5F");
    public static readonly IBrush AmberBorder = Hex("#66FFB340");
    public static readonly IBrush NotedBorder = Hex("#D94DDB8A");
    public static readonly IBrush AskingFill = Hex(StatusPillPolicy.AskingFill);
    public static readonly IBrush ErrorFill = Hex(StatusPillPolicy.ErrorFill);
    public static readonly IBrush PanelBg = Hex("#FF16171B");
    public static readonly IBrush CardBg = Hex("#FF1E2026");
    public static readonly IBrush FieldBg = Hex("#FF262931");

    /// <summary>A colour as it looks under the mouse.</summary>
    public static IBrush Lighter(string hex)
    {
        var c = Color.Parse(hex);
        static byte Up(byte part) => (byte)(part + (255 - part) * 0.14);
        return new SolidColorBrush(Color.FromArgb(c.A, Up(c.R), Up(c.G), Up(c.B)));
    }

    /// <summary>A field that lies in a round box of its own: the theme draws no second one around it while it is typed into, and does not darken its hint.</summary>
    public static TextBox Bare(TextBox field)
    {
        // The theme shows the hint at half its strength.
        foreach (string state in new[] { "", "PointerOver", "Focused" }) (field.Resources[$"TextControlBackground{state}"], field.Resources[$"TextControlPlaceholderForeground{state}"]) = (Brushes.Transparent, White);
        field.Resources["TextControlBorderThemeThicknessFocused"] = field.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
        return field;
    }

    public static TextBlock Text(string text, double size = 12.5, IBrush? fg = null, FontWeight weight = FontWeight.Normal, bool wrap = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = fg ?? White,
        FontWeight = weight,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>The same words, but they can be selected and copied: for Settings.</summary>
    public static TextBlock Words(string text, double size = 12.5, IBrush? fg = null, FontWeight weight = FontWeight.Normal, bool wrap = false) => new SettingWords
    {
        Text = text,
        FontSize = size,
        Foreground = fg ?? White,
        FontWeight = weight,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    public static Button Button(string label, Action onClick, bool primary = false, bool destructive = false, string? tip = null)
    {
        var b = new Button
        {
            Content = label,
            FontSize = 12,
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(7),
            Background = primary ? Hex("#FF3B82F6") : destructive ? Hex("#33FF5A5F") : Hex("#22FFFFFF"),
            Foreground = destructive ? ErrorText : White,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (tip is not null) ToolTip.SetTip(b, tip);
        b.Click += (_, _) =>
        {
            try { onClick(); } catch { }
        };
        return b;
    }

    /// <param name="title">Null where the page says it already.</param>
    public static Border Section(string? title, params Control[] rows)
    {
        var stack = new StackPanel { Spacing = 8 };
        if (title is not null) stack.Children.Add(Words(title, 13.5, White, FontWeight.SemiBold));
        foreach (var r in rows) stack.Children.Add(r);
        return new Border
        {
            Background = CardKit.Ground,
            BorderBrush = CardKit.Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(CardKit.Radius),
            Padding = new Thickness(13, 11),
            Margin = new Thickness(0, 0, 0, 10),
            Child = stack
        };
    }

    /// <summary>A label on the left and a control on the right, with an optional explanation below.</summary>
    public static Control Row(string label, Control control, string? detail = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Words(label, 12.5));
        if (detail is not null) left.Children.Add(Words(detail, 11, Muted, wrap: true));
        grid.Children.Add(left);
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(12, 0, control is ToggleSwitch ? -BesideSwitch : 0, 0);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>The room a switch keeps at its right for words that these have not.</summary>
    public const double BesideSwitch = 12;

    public static ToggleSwitch Toggle(bool value, Action<bool> onChange)
    {
        var t = new ToggleSwitch { IsChecked = value, OnContent = string.Empty, OffContent = string.Empty, MinWidth = 0 };
        t.IsCheckedChanged += (_, _) =>
        {
            try { onChange(t.IsChecked == true); } catch { }
        };
        return t;
    }

    public static ComboBox Combo<T>(IEnumerable<(T Value, string Label)> items, T selected, Action<T> onChange) where T : notnull
    {
        var list = items.ToList();
        var combo = new ComboBox { MinWidth = 190, FontSize = 12 };
        foreach (var (_, label) in list) combo.Items.Add(new ComboBoxItem { Content = label });
        int idx = list.FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, selected));
        combo.SelectedIndex = idx >= 0 ? idx : 0;
        combo.SelectionChanged += (_, _) =>
        {
            int i = combo.SelectedIndex;
            if (i >= 0 && i < list.Count)
            {
                try { onChange(list[i].Value); } catch { }
            }
        };
        return combo;
    }

    public static Geometry Geo(string data) => Geometry.Parse(data);
}

/// <summary>
/// X11 properties for Benson's own windows (Avalonia runs on X11, or XWayland on Wayland sessions):
/// window type, keep-above and skip-taskbar states, click-through input shape and compositor opacity.
/// </summary>
internal static unsafe class WindowHints
{
    private static readonly Lazy<X11Connection?> Conn = new(X11Connection.TryOpen);

    public static nuint Xid(Window w)
    {
        try
        {
            var h = w.TryGetPlatformHandle();
            return h is null ? 0 : (nuint)(long)h.Handle;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Sets _NET_WM_WINDOW_TYPE (for example NOTIFICATION) before the window is shown.</summary>
    public static void SetWindowType(Window w, string type)
    {
        var c = Conn.Value;
        nuint xid = Xid(w);
        if (c is null || xid == 0) return;
        lock (c.Sync)
        {
            nuint atom = c.Atom($"_NET_WM_WINDOW_TYPE_{type}");
            nuint prop = c.Atom("_NET_WM_WINDOW_TYPE");
            Xlib.XChangeProperty(c.Display, xid, prop, Xlib.XA_ATOM, 32, Xlib.PropModeReplace, (byte*)&atom, 1);
            Xlib.XFlush(c.Display);
        }
    }

    /// <summary>Whether a click on the window gives it the keyboard, or leaves that with the app that has it (WM_HINTS).</summary>
    public static void TakeKeyboard(Window w, bool takes)
    {
        var c = Conn.Value;
        nuint xid = Xid(w);
        if (c is null || xid == 0) return;
        lock (c.Sync)
        {
            nuint prop = c.Atom("WM_HINTS");
            // Which fields count (only the first of them, "input"), and that one.
            nint* hints = stackalloc nint[9] { 1, takes ? 1 : 0, 0, 0, 0, 0, 0, 0, 0 };
            Xlib.XChangeProperty(c.Display, xid, prop, prop, 32, Xlib.PropModeReplace, (byte*)hints, 9);
            Xlib.XFlush(c.Display);
        }
    }

    /// <summary>
    /// Shows the window on every virtual desktop, and above all others if it is meant to be there. The window manager
    /// forgets both each time the window is hidden, so it is told each time the window opens, and once more when it is
    /// sure to have taken note of the window.
    /// </summary>
    public static void KeepOnEveryDesktop(Window w)
    {
        w.Opened += (_, _) =>
        {
            Tell();
            DispatcherTimer.RunOnce(() => { if (w.IsVisible) Tell(); }, TimeSpan.FromMilliseconds(200));
        };

        void Tell()
        {
            if (Conn.Value is not { } c || Xid(w) is not (var xid and not 0)) return;
            // 0xFFFFFFFF stands for all of them, the last 1 for "an ordinary app asks".
            c.SendClientMessage(xid, "_NET_WM_DESKTOP", unchecked((nint)0xFFFFFFFF), 1);
            if (w.Topmost) c.SendClientMessage(xid, "_NET_WM_STATE", 1, (nint)c.Atom("_NET_WM_STATE_ABOVE"), 0, 1);
        }
    }

    /// <summary>Lets every click pass through the window (an empty XShape input region), or restores normal input.</summary>
    public static void SetClickThrough(Window w, bool clickThrough) =>
        TakeClicks(w, clickThrough ? [] : [new Xlib.XRectangle { x = 0, y = 0, width = 32767, height = 32767 }]);

    /// <summary>The window takes clicks in these parts of it only, in pixels.</summary>
    public static void TakeClicks(Window w, IReadOnlyList<RectD> areas) => TakeClicks(w, [.. areas.Select(r => new Xlib.XRectangle
    {
        x = (short)Math.Clamp(r.X, -32000, 32000),
        y = (short)Math.Clamp(r.Y, -32000, 32000),
        width = (ushort)Math.Clamp(Math.Ceiling(r.Width), 1, 32000),
        height = (ushort)Math.Clamp(Math.Ceiling(r.Height), 1, 32000)
    })]);

    private static void TakeClicks(Window w, Xlib.XRectangle[] areas)
    {
        var c = Conn.Value;
        nuint xid = Xid(w);
        if (c is null || xid == 0) return;
        try
        {
            lock (c.Sync)
            {
                if (Xlib.XShapeQueryExtension(c.Display, out _, out _) == 0) return;
                fixed (Xlib.XRectangle* first = areas)
                    Xlib.XShapeCombineRectangles(c.Display, xid, Xlib.ShapeInput, 0, 0, first, areas.Length, Xlib.ShapeSet, 0);
                Xlib.XFlush(c.Display);
            }
        }
        catch
        {
        }
    }

    /// <summary>Window opacity through the compositor (_NET_WM_WINDOW_OPACITY); 1 removes the property.</summary>
    public static void SetOpacity(Window w, double opacity) => SetOpacity(Xid(w), opacity);

    public static void SetOpacity(nuint xid, double opacity)
    {
        var c = Conn.Value;
        if (c is null || xid == 0) return;
        lock (c.Sync)
        {
            nuint prop = c.Atom("_NET_WM_WINDOW_OPACITY");
            if (opacity >= 0.999)
            {
                Xlib.XDeleteProperty(c.Display, xid, prop);
            }
            else
            {
                nuint value = (nuint)(Math.Clamp(opacity, 0, 1) * 0xFFFFFFFFu);
                Xlib.XChangeProperty(c.Display, xid, prop, Xlib.XA_CARDINAL, 32, Xlib.PropModeReplace, (byte*)&value, 1);
            }
            Xlib.XFlush(c.Display);
        }
    }

    /// <summary>True when a compositing manager runs, which transparent overlays need (otherwise they would cover the screen in black).</summary>
    public static bool HasCompositor()
    {
        return Conn.Value is { } c && c.HasCompositor();
    }

    /// <summary>Where a mouse button is held down right now, else null.</summary>
    public static PointD? PressedAt()
    {
        const uint anyButton = 7 << 8;
        try { return Conn.Value?.PointerPosition(out uint mask) is { } p && (mask & anyButton) != 0 ? p : null; }
        catch { return null; }
    }

    /// <summary>Where the pointer is, in pixels. On Wayland only known while it is on one of Benson's windows.</summary>
    public static PointD? PointerPosition()
    {
        try { return Conn.Value?.PointerPosition(out _); }
        catch { return null; }
    }

    public static nuint ActiveWindow()
    {
        var c = Conn.Value;
        return c?.GetWindowCardinal(c.Root, "_NET_ACTIVE_WINDOW", Xlib.XA_WINDOW) ?? 0;
    }

    /// <summary>Before every other window that stays over the apps.</summary>
    public static void Raise(Window? w)
    {
        if (w is { IsVisible: true } && Xid(w) is var xid and not 0) Conn.Value?.SendClientMessage(xid, "_NET_RESTACK_WINDOW", 2);
    }

    /// <summary>One of Benson's own windows.</summary>
    public static bool IsOurs(nuint xid) => Conn.Value?.GetWindowCardinal(xid, "_NET_WM_PID", Xlib.XA_CARDINAL) == (nuint)Environment.ProcessId;

    /// <summary>Focuses a window through the window manager (pager source, which focus-stealing prevention allows).</summary>
    public static void Activate(nuint xid)
    {
        var c = Conn.Value;
        if (c is null || xid == 0) return;
        c.SendClientMessage(xid, "_NET_ACTIVE_WINDOW", 2, 0, 0);
    }
}

/// <summary>Words that can be selected and copied. On a button they stay plain, because selectable words would keep its click.</summary>
internal sealed class SettingWords : SelectableTextBlock
{
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public SettingWords() => KeyboardNavigation.SetIsTabStop(this, false);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        bool isOnButton = this.GetVisualAncestors().Any(static a => a is Avalonia.Controls.Button or TabItem or ListBoxItem);
        Focusable = IsHitTestVisible = !isOnButton;
    }
}
