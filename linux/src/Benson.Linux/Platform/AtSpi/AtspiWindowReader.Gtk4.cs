using Benson.Core.Models;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>
/// The windows of GTK 4 apps. Every widget is told there, one in the other, so a window is deep and most of it says nothing.
/// All that is known of a part is asked for at once, and what cannot be seen goes with everything in it. An open menu or
/// list is a window of its own, and which one is known by its size. A dialog can be drawn in the window itself.
/// </summary>
internal sealed partial class AtspiWindowReader
{
    /// <summary>The version of GTK 4 that the app is built with. Null for all other apps.</summary>
    public Version? Gtk4 { get; init; }

    private const uint InWindow = 1;
    private const uint PopupLayer = 5;
    // Dialogs drawn in a window lie between that and the next, and open menus over all windows.
    private const int LayersOfWindow = 100;
    // Of more things than this side by side only those that show are asked for more than their place.
    private const int Crowd = 40;
    // An open list keeps some space above it that is part of its window, but not of the list.
    private const double MostGap = 8;
    private const double MostRoomInMenu = 24, MostRoomInQuestion = 48;
    // From this version on, the place of a thing leaves out what everything around it keeps free at its edges, and pages that
    // are not shown are no longer told.
    private static readonly Version LeavesOutRoom = new(4, 10);

    private int _layerOfMenus;

    private async Task<WindowReading> ReadGtk4Async(IReadOnlyList<AtspiRef> windows, int under, Version version)
    {
        var reading = new WindowReading();
        var roots = windows.Select((w, i) => new AtspiNode { Ref = w, Layer = LayerOf(i, windows.Count, under) * LayersOfWindow, Home = client.Places?.HomeOf(w) }).ToList();
        reading.OpenOver.AddRange(under > 0 ? roots : roots.Skip(1));
        _layerOfMenus = (windows.Count + 1) * LayersOfWindow;
        _popups = openPopups?.Invoke();

        var all = new List<AtspiNode>(256);
        var names = new List<Task>();
        for (var level = roots.ToList(); level.Count > 0 && all.Count < MaxNodes;)
        {
            bool isCrowd = level.Count > Crowd;
            if (isCrowd)
            {
                await InTimeAsync(PlacesAsync(level)).ConfigureAwait(false);
                level = await ThatShowAsync(level, version).ConfigureAwait(false);
            }
            if (level.Count > MaxNodes - all.Count) level = level[..(MaxNodes - all.Count)];
            var asked = Task.WhenAll(level.Select(n => LimitedAsync(() => AskAsync(n))));
            if (!await InTimeAsync(asked).ConfigureAwait(false))
            {
                reading.Incomplete = true;
                break;
            }
            if (level.Count(n => n.RoleName.Length == 0) * 4 > level.Count) reading.Incomplete = true;
            var showing = isCrowd ? null : (await ThatShowAsync(level, version).ConfigureAwait(false)).ToHashSet();

            var next = new List<AtspiNode>();
            foreach (var (n, its) in level.Zip(asked.Result))
            {
                if (showing?.Contains(n) == false || n.RoleName is "" or "tool tip" || n.Is(AtspiState.Defunct)) continue;
                n.Parent?.Parts.Add(n);
                all.Add(n);
                if (n.Depth == 0 && n.Is(AtspiState.Modal) && !IsDialogRole(n.RoleName)) n.RoleName = "dialog";
                if (SaysMoreByName(n)) names.Add(LimitedAsync(() => NameAsync(n, version)));
                if (its.Count == 0 || !HasPartsInGtk4(n)) continue;

                n.Parts = [];
                n.Area = n.IsPopover || n.Parent is null ? n.Box : n is { RoleName: "scroll pane", Box: { } pane } ? n.Parent.Area?.Intersect(pane) ?? pane : n.Parent.Area;
                n.MostRoom = n.IsPopover ? MostRoomInMenu : n is { RoleName: "alert", Depth: > 0 } ? MostRoomInQuestion : n.Parent?.MostRoom ?? 0;
                bool inPopup = n.InPopup || n.IsPopover || IsDialogRole(n.RoleName);
                foreach (var part in its) next.Add(new AtspiNode { Ref = part, Parent = n, Depth = n.Depth + 1, InPopup = inPopup, Layer = n.Layer, Home = n.Home });
            }
            level = next;
        }
        if (!await InTimeAsync(Task.WhenAll(names)).ConfigureAwait(false)) reading.Incomplete = true;

        // Until 4.6 a tooltip lies in the window like a part of it.
        var gone = all.Where(n => n is { Depth: 1, Told: "GtkTooltipWindow" }).ToList();
        if (version < LeavesOutRoom) gone.AddRange(await HiddenPagesAsync(all).ConfigureAwait(false));
        foreach (var n in gone) n.Parent!.Parts.Remove(n);
        if (gone.Count > 0) all = [.. all.Where(n => !gone.Exists(g => g == n || n.IsIn(g)))];

        Gtk4Names.DropClasses(all, version);
        await NameFromTooltipOrLabelAsync(all.Where(Gtk4Names.IsNameless)).ConfigureAwait(false);
        Gtk4Names.Name(all);
        await NameFromTooltipOrLabelAsync(all.Where(n => n is { Says: not null, IsLeftOut: false })).ConfigureAwait(false);

        foreach (var root in roots) FindSheets(root, reading);
        PutInPlace(all);
        foreach (var d in reading.Dialogs.Where(d => d.IsSheet))
            // The dialog is as large as the window. What is seen of it is the first thing in it that is smaller and holds something.
            d.Box = ByLevel(d).FirstOrDefault(n => n.Parts.Count > 0 && n.Box is { IsEmpty: false } box && d.Box is { } whole && !IsAsLarge(box, whole))?.Box ?? d.Box;
        reading.OpenOver.AddRange(reading.Dialogs.Where(d => d.IsSheet));
        reading.Nodes.AddRange(all.Where(n => !n.IsLeftOut));
        foreach (var popover in all.Where(n => n.IsPopover))
        {
            // Its window is wider than what can be seen of it, by its shadow.
            var parts = Gtk4Names.In(popover).Where(n => !n.IsLeftOut && n.Box is { IsEmpty: false } && AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind == AtspiRoleKind.Interactive).Select(n => n.Box!.Value).ToList();
            if (parts.Count == 0) continue;
            popover.Box = parts.Aggregate((a, b) => a.Union(b));
            reading.OpenOver.Add(popover);
        }
        return reading;
    }

    /// <summary>Asks for all that is needed of one part, and returns what is in it.</summary>
    private async Task<List<AtspiRef>> AskAsync(AtspiNode n)
    {
        var (role, states, parts) = (client.GetRoleNameAsync(n.Ref), client.GetStatesAsync(n.Ref), client.GetChildrenAsync(n.Ref));
        n.Box ??= await PlaceAsync(n).ConfigureAwait(false);
        (n.RoleName, n.States) = (await role.ConfigureAwait(false), await states.ConfigureAwait(false));
        return await parts.ConfigureAwait(false);
    }

    /// <summary>Where it is in the window. What was never laid out has numbers that mean nothing.</summary>
    private async Task<RectD?> PlaceAsync(AtspiNode n) =>
        await client.GetExtentsAsync(n.Ref, InWindow).ConfigureAwait(false) is not { } box ? null : box is { Width: < 1_000_000, Height: < 1_000_000 } ? box : RectD.Empty;

    private Task PlacesAsync(IEnumerable<AtspiNode> nodes) => Task.WhenAll(nodes.Select(n => LimitedAsync(async () => n.Box = await PlaceAsync(n).ConfigureAwait(false))));

    private async Task<bool> NameAsync(AtspiNode n, Version version)
    {
        n.Told = await client.GetToldNameAsync(n.Ref).ConfigureAwait(false);
        n.Name = Gtk4Names.Clean(WithoutIcons(n.Told), version);
        return true;
    }

    private static bool SaysMoreByName(AtspiNode n) =>
        n.Depth == 0 || IsDialogRole(n.RoleName) || n.RoleName == "grouping" || n is { Depth: 1, RoleName: "filler" } || AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind is AtspiRoleKind.Interactive or AtspiRoleKind.ContentLeaf;

    private static bool HasPartsInGtk4(AtspiNode n) =>
        n.Depth < MaxDepth && !AtspiRoles.IsPasswordRole(n.RoleName) && AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)) switch
        {
            { Kind: AtspiRoleKind.ContentLeaf or AtspiRoleKind.Ignored } => false,
            { Role: "ComboBox" } => true,
            { IsTextInput: true } or { Role: "Slider" or "Document" } => false,
            _ => true
        };

    /// <summary>
    /// Finds out which of these are menus or lists that have opened, and leaves out what is scrolled away or folded, which
    /// the app tells with a place outside of what can be seen or without any size.
    /// </summary>
    private async Task<List<AtspiNode>> ThatShowAsync(List<AtspiNode> level, Version version)
    {
        await FindPopoversAsync(level).ConfigureAwait(false);
        if (version >= LeavesOutRoom)
            foreach (var g in level.Where(n => !n.IsPopover && n.Parent is { MostRoom: > 0, Box: not null }).GroupBy(n => n.Parent!))
                g.Key.Room = RoomLeftOut(g.Key.Box!.Value, g.Select(n => n.Box).OfType<RectD>(), g.Key.MostRoom);
        return [.. level.Where(n => n.IsPopover || n.Box is not { } box || (!box.IsEmpty && (n.Parent?.Area is not { } area || box.Intersects(area))))];
    }

    /// <summary>
    /// What a thing keeps free on its left and above its parts, when it is only as large as these need it to be: half of what
    /// is left over. When more is left over than anyone keeps free there, nothing is known. The entries of a list that
    /// scrolls reach beyond it. It keeps as much free above them as it does beside them.
    /// </summary>
    internal static PointD RoomLeftOut(RectD around, IEnumerable<RectD> parts, double most)
    {
        var real = parts.Where(p => !p.IsEmpty).ToList();
        if (real.Count == 0) return PointD.Zero;
        double left = real.Min(p => p.X) - around.X, right = around.Right - real.Max(p => p.Right);
        double above = real.Min(p => p.Y) - around.Y, below = around.Bottom - real.Max(p => p.Bottom);
        double LeftOut(double before, double after) => before >= 0 && after > before && after - before <= most ? (after - before) / 2 : 0;
        bool scrolls = above < 0 || below < 0, isKnown = left >= 0 && right >= 0 && left + right <= most;
        return new PointD(LeftOut(left, right), !scrolls ? LeftOut(above, below) : isKnown ? (left + right) / 2 : 0);
    }

    private async Task FindPopoversAsync(List<AtspiNode> level)
    {
        if (_popups is not { Count: > 0 } open) return;
        static bool IsOf(AtspiNode n, RectD frame)
        {
            if (n.Box is not { IsEmpty: false } box) return false;
            int scale = n.Parent!.Home?.Scale ?? 1;
            return Math.Abs(frame.Width - box.Width * scale) <= scale && frame.Height - box.Height * scale is var gap && gap >= -scale && gap <= MostGap * scale;
        }
        // One that is just opening can have another size still. Then nobody knows where it is.
        static bool HangsOut(AtspiNode n) => n.Box is { IsEmpty: false } box && n.Parent!.Box is { } around && around.InsetBy(-2, -2) is var near && !(near.Contains(box.X, box.Y) && near.Contains(box.Right, box.Bottom));
        var likely = level.Where(n => n is { Depth: > 0, IsPopover: false } && (open.Exists(p => IsOf(n, p.Frame)) || HangsOut(n))).ToList();
        if (likely.Count == 0) return;
        await InTimeAsync(Task.WhenAll(likely.Select(n => LimitedAsync(async () => n.IsPopover = await client.GetLayerAsync(n.Ref).ConfigureAwait(false) == PopupLayer)))).ConfigureAwait(false);
        // A tooltip has a window of its own too, but the app tells it like a part of the window, in its corner.
        foreach (var tip in likely.Where(n => n is { IsPopover: false, Depth: 1 } && open.Exists(p => IsOf(n, p.Frame)))) tip.Box = RectD.Empty;
        foreach (var n in likely.Where(n => n.IsPopover))
        {
            n.Layer = _layerOfMenus++;
            var owner = n.Parent;
            while (owner is not null && AtspiRoles.Classify(owner.RoleName, owner.Is(AtspiState.Editable)).Kind != AtspiRoleKind.Interactive) owner = owner.Parent;
            if (owner is not null) owner.HasPopover = true;
            int i = open.FindIndex(p => IsOf(n, p.Frame));
            if (i < 0) n.Home = Gtk4Places.Nowhere;
            else
            {
                var ((window, frame), scale, box) = (open[i], n.Parent!.Home?.Scale ?? 1, n.Box!.Value);
                n.Home = new Gtk4Places.Home(window, (frame.Width / scale - box.Width) / 2 - box.X, frame.Height / scale - box.Height - box.Y, scale);
                open.RemoveAt(i);
            }
        }
    }

    private static bool IsAsLarge(RectD box, RectD whole) => box.Width >= whole.Width - 4 && box.Height >= whole.Height - 4;

    private static IEnumerable<AtspiNode> ByLevel(AtspiNode n)
    {
        for (var level = n.Parts; level.Count > 0; level = [.. level.Where(p => !p.IsPopover).SelectMany(p => p.Parts)])
            foreach (var part in level) yield return part;
    }

    /// <summary>The dialogs of a window. One that is drawn over all of it lies over everything else there, and has to be answered first.</summary>
    internal static void FindSheets(AtspiNode root, WindowReading reading)
    {
        if (IsDialogRole(root.RoleName)) reading.Dialogs.Add(root);
        int layer = root.Layer;
        foreach (var d in Gtk4Names.In(root).Where(n => IsDialogRole(n.RoleName)))
        {
            if (d.Box is { IsEmpty: false } box && root.Box is { } whole && IsAsLarge(box, whole))
            {
                (d.IsSheet, d.Layer) = (true, ++layer);
                d.States |= 1UL << AtspiState.Modal;
                foreach (var n in Gtk4Names.In(d)) n.Layer = layer;
            }
            reading.Dialogs.Add(d);
        }
    }

    /// <summary>Turns the places in the windows of the app into places on screen, and leaves behind how that is done for each part.</summary>
    private void PutInPlace(List<AtspiNode> all)
    {
        if (client.Places is not { } places) return;
        var origins = new Dictionary<nuint, PointD?>();
        foreach (var n in all)
        {
            if (n.Parent is { } around && !n.IsPopover) n.Home = around.Home is { } home ? home with { X = home.X + around.Room.X, Y = home.Y + around.Room.Y } : null;
            var own = (n.Home ?? Gtk4Places.Nowhere) with { IsForNumber = n.RoleName == "spin button" };
            if (!origins.TryGetValue(own.Window, out var origin)) origins[own.Window] = origin = places.OriginOf(own.Window);
            n.Box = origin is { } at && n.Box is { } told ? own.OnScreen(told, at) : null;
            places.Put(n.Ref, own);
        }
    }

    /// <summary>
    /// Until 4.10 the pages of a stack or a notebook that are not shown are told like the one that is, with the places they
    /// had. So they lie over one another, and what holds them knows which one is seen: it says what lies at a point.
    /// </summary>
    private async Task<List<AtspiNode>> HiddenPagesAsync(List<AtspiNode> all)
    {
        const int most = 3;
        var hidden = new List<AtspiNode>();
        var stacks = all.Select(n => (In: n, Pages: OverOneAnother(n.Parts))).Where(s => s.Pages.Count > 0).ToList();
        if (stacks.Count == 0) return hidden;
        var known = new Dictionary<AtspiRef, AtspiNode>();
        foreach (var n in all) known.TryAdd(n.Ref, n);
        foreach (var (stack, pages) in stacks)
        {
            if (hidden.Exists(h => h == stack || stack.IsIn(h))) continue;
            var places = pages.SelectMany(p => Gtk4Names.In(p).Prepend(p).Where(n => n.Parts.Count == 0 && n.Box is { IsEmpty: false }).Take(most)).Select(n => n.Box!.Value.Center).Distinct();
            var hits = Task.WhenAll(places.Select(at => LimitedAsync(() => KnownAtAsync(stack, at, known))));
            if (!await InTimeAsync(hits).ConfigureAwait(false)) break;
            var seen = hits.Result.Select(hit => pages.Find(p => hit is not null && (hit == p || hit.IsIn(p)))).OfType<AtspiNode>().ToHashSet();
            if (seen.Count > 0) hidden.AddRange(pages.Where(p => !seen.Contains(p)));
        }
        return hidden;
    }

    /// <summary>Those that take up the same room as another one beside them. Empty when none of them holds anything.</summary>
    internal static List<AtspiNode> OverOneAnother(IReadOnlyList<AtspiNode> parts)
    {
        if (parts.Count < 2 || !parts.Any(p => p.Parts.Count > 0)) return [];
        var pages = parts.Where(p => p is { IsPopover: false, Box.IsEmpty: false }).ToList();
        return [.. pages.Where(p => pages.Exists(q => q != p && p.Box!.Value.Intersect(q.Box!.Value).Area * 2 >= Math.Min(p.Box!.Value.Area, q.Box!.Value.Area)))];
    }

    private async Task<AtspiNode?> KnownAtAsync(AtspiNode around, PointD at, Dictionary<AtspiRef, AtspiNode> known)
    {
        var there = await client.GetAccessibleAtPointAsync(around.Ref, (int)at.X, (int)at.Y, InWindow).ConfigureAwait(false);
        for (int i = 0; i < 6 && there is { } found; i++)
        {
            if (known.TryGetValue(found, out var n)) return n;
            there = await client.GetParentAsync(found).ConfigureAwait(false);
        }
        return null;
    }
}
