using Benson.Core.Models;

namespace Benson.Core.Accessibility;

/// <summary>
/// A menu that a page lets hang out of its menu bar, as VS Code does. Chromium takes the edge of the bar for the edge of
/// the menu, and says of everything beyond it that it is not on screen: of thirty commands only the first is listed.
/// </summary>
public static class HangingMenu
{
    private const int MostMenus = 6;

    /// <summary>Puts into the tree what the open menu shows, with the menus that are open in it.</summary>
    /// <param name="fromKeyboard">The control that has the keyboard, and then what it is in, from the inside out. An open menu has the keyboard.</param>
    /// <param name="window">Where the window is.</param>
    /// <param name="partsOf">What is in a control, on screen or not.</param>
    /// <returns>Whether there was such a menu.</returns>
    public static bool Complete(ControlNode root, IEnumerable<ControlNode> fromKeyboard, RectD? window, Func<ControlNode, IReadOnlyList<ControlNode>> partsOf)
    {
        ControlNode? menu = null, bar = null;
        var open = new HashSet<string>();
        var around = new List<ControlNode>();
        foreach (var n in fromKeyboard)
        {
            if (n is { Type: UiaType.Menu, Box: not null })
            {
                (menu, bar) = (n, null);
                open.Add(n.Key);
                around.Clear();
            }
            else if (menu is null)
            {
                if (n.Type is not (UiaType.MenuItem or UiaType.CheckBox or UiaType.RadioButton)) return false;
            }
            else
            {
                if (n.IsPage || n.Box?.Contains(menu.Box!.Value.Center) == true) break;
                around.Add(n);
                if (n.Box is not null) bar = n;
            }
        }
        if (menu is null || bar is null) return false;

        var parts = partsOf(menu);
        // In a menu that is longer than its place, what can be seen is on screen wherever it is. Then the rest really is hidden.
        if (parts.Any(p => !p.IsOffscreen && p.Box is { } box && !box.Intersects(bar.Box!.Value)) || !parts.Any(p => p.IsOffscreen && IsIn(p, menu))) return false;

        var known = root.All().ToList();
        if (known.Find(n => n.Key == menu.Key) is not { } shown)
        {
            if (around.Select(a => known.Find(n => n.Key == a.Key)).FirstOrDefault(n => n is not null) is not { } from) return false;
            menu.IsInHangingMenu = true;
            from.Add(shown = menu);
        }
        int menus = 0;
        Fill(shown, parts);
        return true;

        bool IsIn(ControlNode part, ControlNode of) => part.Box is { } box && of.Box!.Value.Contains(box.Center) && window?.Contains(box.Center) != false;

        void Fill(ControlNode one, IReadOnlyList<ControlNode> its)
        {
            menus++;
            bool hasOpen = its.Any(p => p.IsExpanded == true);
            var before = one.Children.ToList();
            one.Children.Clear();
            foreach (var part in its)
            {
                if (part.Type == UiaType.Menu)
                {
                    if (part.Box is null || menus >= MostMenus || !(hasOpen || open.Contains(part.Key))) continue;
                    part.IsInHangingMenu = true;
                    one.Add(part);
                    Fill(part, partsOf(part));
                }
                else if (before.Find(b => b.Key == part.Key) is { } same)
                {
                    same.IsInHangingMenu = true;
                    one.Add(same);
                }
                else if (IsIn(part, one))
                {
                    part.IsInHangingMenu = true;
                    one.Add(part);
                }
            }
        }
    }
}
