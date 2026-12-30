using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Linux.Platform.AtSpi;
using NUnit.Framework;

namespace Benson.Linux.Tests;

public class WindowReaderTests
{
    [Test]
    public void TheDialogInUseLiesOverTheOnesItWasOpenedFrom()
    {
        Assert.That(Enumerable.Range(0, 3).Select(i => AtspiWindowReader.LayerOf(i, 3, under: 0)), Is.EqualTo(new[] { 0, 1, 2 }), "a window, its dialog and an open list");
        Assert.That(Enumerable.Range(0, 4).Select(i => AtspiWindowReader.LayerOf(i, 4, under: 2)), Is.EqualTo(new[] { 0, 1, -2, -1 }), "a dialog, its open list, and the two dialogs under it");
    }

    [TestCase("A1:C2", "A1:C2", 2, 1)]
    [TestCase("c5:a1", "A1:C5", 2, 4)]
    public void CellsNextToEachOtherAreARange(string asked, string range, int right, int down)
    {
        var cells = CellRange.Parse(asked);
        Assert.That(cells.ToString(), Is.EqualTo(range));
        Assert.That((cells!.Value.Right, cells.Value.Down), Is.EqualTo((right, down)));
    }

    [TestCase("A1")]
    [TestCase("10:30")]
    [TestCase("Note: B2")]
    public void OtherNamesAreNoRange(string name) => Assert.That(CellRange.Parse(name), Is.Null);

    [TestCase("2", "2:2", CellLines.Rows, 0, 0)]
    [TestCase("4:2", "2:4", CellLines.Rows, 0, 2)]
    [TestCase("b", "B:B", CellLines.Columns, 0, 0)]
    [TestCase("B:D", "B:D", CellLines.Columns, 2, 0)]
    public void ANumberIsARowAndALetterAColumn(string asked, string range, CellLines whole, int right, int down)
    {
        var lines = CellRange.ParseLines(asked);
        Assert.That(lines.ToString(), Is.EqualTo(range));
        Assert.That((lines!.Value.Whole, lines.Value.Right, lines.Value.Down), Is.EqualTo((whole, right, down)));
    }

    [TestCase("A1")]
    [TestCase("B2:C3")]
    [TestCase("2:B")]
    [TestCase("0")]
    [TestCase("Save")]
    [TestCase("1:2:3")]
    [TestCase("")]
    public void OtherNamesAreNoRowsOrColumns(string name) => Assert.That(CellRange.ParseLines(name), Is.Null);

    [TestCase("A1", 0, 0)]
    [TestCase("C7", 6, 2)]
    [TestCase("Z10", 9, 25)]
    [TestCase("AA10", 9, 26)]
    [TestCase("xfd1048576", 1048575, 16383)]
    public void ACellIsFoundByItsAddress(string name, int row, int column)
    {
        Assert.That(CellAddress.Parse(name), Is.EqualTo(new CellAddress(row, column)));
        Assert.That(CellAddress.Parse(name)!.Value.ToString(), Is.EqualTo(name.ToUpperInvariant()));
    }

    [TestCase("")]
    [TestCase(null)]
    [TestCase("Save")]
    [TestCase("12")]
    [TestCase("A")]
    [TestCase("A0")]
    [TestCase("B 2")]
    [TestCase("ABCD1")]
    [TestCase("A1:B2")]
    [TestCase("A12345678")]
    public void OtherNamesAreNoAddress(string? name) => Assert.That(CellAddress.Parse(name), Is.Null);

    [Test]
    public void ASheetIsWrittenRowByRowWithoutItsEmptyCells()
    {
        string text = SheetText.Write("Sheet1", [2, 3, 4], [0, 1, 2], "B4",
        [
            (2, [(0, "Item"), (2, "Price")]),
            (4, [(1, "two\nlines")])
        ]);
        Assert.That(text, Is.EqualTo("Sheet1, cells A3 to C5 on screen, B4 selected. `press`, `ax_set_value` or `draw` at a cell by its address (`target`: \"A3\"). `press` \"A3:B4\" marks several, \"4:4\" a whole row, \"B:B\" a whole column\n3: A=Item | C=Price\n5: B=two lines"));
    }

    [Test]
    public void AnEmptySheetSaysSo() =>
        Assert.That(SheetText.Write("", [0, 1], [0], "", []), Is.EqualTo("Sheet, cells A1 to A2 on screen, all empty. `press`, `ax_set_value` or `draw` at a cell by its address (`target`: \"A1\"). `press` \"A1:B2\" marks several, \"2:2\" a whole row, \"B:B\" a whole column"));

    [Test]
    public void ALargeSheetIsCutShort()
    {
        var rows = Enumerable.Range(0, 400).ToList();
        string text = SheetText.Write("S", rows, [0], "", rows.Select(r => (r, new List<(int, string)> { (0, new string('x', 200)) })).ToList());
        Assert.That(text.Length, Is.LessThan(6200));
        Assert.That(text, Does.EndWith("\n..."));
        Assert.That(text, Does.Not.Contain(new string('x', 61)));
    }

    private static AtspiNode Node(string name, double x, double y, double w, double h) => new() { Name = name, Box = new RectD(x, y, w, h) };

    [Test]
    public void WordsThatOnlyRepeatTheirButtonAreLeftOut()
    {
        var kept = AtspiWindowReader.WordsNotInControls(
            [Node("Add to basket", 110, 105, 80, 14), Node("Seed pack", 10, 20, 90, 14), Node("Seed pack", 10, 21, 90, 12), Node("12 left", 300, 105, 40, 14), Node("  ", 0, 0, 9, 9)],
            [Node("Add to basket", 100, 100, 100, 24)]).Select(n => n.Name);
        Assert.That(kept, Is.EqualTo(new[] { "Seed pack", "12 left" }));
    }

    [Test]
    public void GlyphsOfIconFontsAreNoWords()
    {
        Assert.That(AtspiWindowReader.WithoutIcons("\uEB51 Get started"), Is.EqualTo("Get started"));
        Assert.That(AtspiWindowReader.WithoutIcons("\uFFFC"), Is.Empty);
        Assert.That(AtspiWindowReader.WithoutIcons("Größe 日本"), Is.EqualTo("Größe 日本"));
    }

    [TestCase("file:///home/anna/my%20list.xlsx - LibreOffice Spreadsheets", "/home/anna/my list.xlsx")]
    [TestCase("file:///home/anna/a - b.odt - LibreOffice Text Document", "/home/anna/a - b.odt")]
    [TestCase("beds - LibreOffice Presentation", null)]
    [TestCase("https://example.com/a.xlsx - LibreOffice", null)]
    public void ADocumentIsKnownByItsFile(string name, string? path) => Assert.That(LinuxAccessibilityEngine.FileIn(name), Is.EqualTo(path));

    [Test]
    public void ADocumentWithoutAPathIsLookedUpAmongTheRecentFiles()
    {
        string list = Path.GetTempFileName();
        try
        {
            File.WriteAllText(list, """
                <?xml version="1.0" encoding="UTF-8"?>
                <xbel version="1.0">
                  <bookmark href="file:///home/anna/new/beds.pptx" added="2026-12-01T10:00:00Z" modified="2026-12-23T10:00:00Z" visited="2026-12-23T10:00:00Z">
                  </bookmark>
                  <bookmark href="file:///home/anna/old/beds.pptx" added="2026-12-01T10:00:00Z" modified="2026-12-02T10:00:00Z" visited="2026-12-02T10:00:00Z"/>
                  <bookmark href="file:///home/anna/Tom%20&amp;%20I.odt" added="2026-12-01T10:00:00Z" modified="2026-12-03T10:00:00Z" visited="2026-12-03T10:00:00Z"/>
                  <bookmark href="file:///home/anna/a.txt" added="2026-12-01T10:00:00Z" modified="2026-12-03T10:00:00Z" visited="2026-12-03T10:00:00Z"/>
                  <bookmark href="https://example.com/beds.pptx" added="2026-12-01T10:00:00Z" modified="2026-12-24T10:00:00Z" visited="2026-12-24T10:00:00Z"/>
                </xbel>
                """);
            var recent = new RecentFiles(list);
            Assert.That(recent.NamedIn("beds.pptx - LibreOffice Impress"), Is.EqualTo("/home/anna/new/beds.pptx"), "the newest of that name");
            Assert.That(recent.NamedIn("*Tom & I.odt - Writer"), Is.EqualTo("/home/anna/Tom & I.odt"));
            Assert.That(recent.NamedIn("data.txt - Editor"), Is.Null);
            Assert.That(recent.NamedIn("Untitled 1 - Writer"), Is.Null);
            Assert.That(new RecentFiles("/no/such/list").NamedIn("beds.pptx"), Is.Null);
        }
        finally { File.Delete(list); }
    }

    // What LibreOffice said in a window of 1850 by 1016 at (70, 64), before and after the mouse moved over it.
    [TestCase(70, 64, 1850, 991, true)]
    [TestCase(70, 89, 1850, 991, false)]
    [TestCase(70, 64, 1850, 1016, false)] // no menu bar of its own
    [TestCase(70, 64, 24, 1, false)]      // still being made larger
    [TestCase(70, 64, 1850, 700, false)]  // something else is under it
    public void TellsThatAWindowForgetsItsMenuBar(double x, double y, double w, double h, bool forgets) =>
        Assert.That(LinuxAccessibilityEngine.ForgetsItsMenuBar(new RectD(x, y, w, h), new RectD(70, 64, 1850, 1016)), Is.EqualTo(forgets));

    /// <summary>The controls of one group, as LibreOffice places them in its side bar.</summary>
    private static List<AtspiNode> Group(params (string Role, string Name, double X, double Width)[] parts)
    {
        var group = new AtspiNode { RoleName = "filler", ChildCount = parts.Length };
        return [.. parts.Select(p => new AtspiNode { RoleName = p.Role, Name = p.Name, Parent = group, Box = new RectD(p.X, 311, p.Width, 34) })];
    }

    [Test]
    public void AnArrowIsToldByTheButtonItBelongsTo()
    {
        List<AtspiNode> color = Group(("push button", "Font Color", 1530, 36), ("toggle button", "Menu", 1566, 18)), fromTheRight = Group(("toggle button", "Menu", 1512, 18), ("push button", "Underline", 1530, 36));
        List<AtspiNode>[] others =
        [
            Group(("push button", "Bold", 1530, 36), ("toggle button", "Italic", 1566, 36)),           // as wide: a button of its own
            Group(("push button", "Bold", 1530, 36), ("toggle button", "Menu", 1700, 18)),             // elsewhere
            Group(("push button", "Bold", 1530, 36), ("toggle button", "Menu", 1566, 18), ("push button", "Clear", 1584, 36)),
            Group(("push button", "", 1530, 36), ("toggle button", "Menu", 1566, 18)),
            Group(("push button", "Bold", 1530, 36), ("push button", "Menu", 1566, 18))
        ];
        AtspiWindowReader.NameArrows([.. color, .. fromTheRight, .. others.SelectMany(o => o)]);
        Assert.That(color.Select(n => (n.RoleName, n.Name)), Is.EqualTo(new[] { ("push button", "Font Color"), ("menu button", "Font Color options") }));
        Assert.That(fromTheRight[0].Name, Is.EqualTo("Underline options"));
        Assert.That(others.SelectMany(o => o).Any(n => n.Name.EndsWith("options") || n.RoleName == "menu button"), Is.False);
        Assert.That(AtspiRoles.Classify("menu button", editable: false).Role, Is.EqualTo("MenuButton"));
    }

    [Test]
    public void WhatAPaletteShowsTwiceIsToldOnce()
    {
        static List<AtspiNode> Tiles(double width, params string[] names)
        {
            var list = new AtspiNode { RoleName = "list" };
            return [.. names.Select(n => new AtspiNode { RoleName = "list item", Name = n, Parent = list, InPopup = true, Box = new RectD(0, 0, width, 18) })];
        }

        List<AtspiNode> recent = Tiles(18, "Yellow", "#7A97EF", "€"), palette = Tiles(18, "Black", "Red", "Yellow", "Blue", "€");
        Assert.That(AtspiWindowReader.ShownTwice([.. recent, .. palette]), Is.EquivalentTo(new[] { recent[0], recent[2] }));
        Assert.That(AtspiWindowReader.ShownTwice([.. Tiles(18, "05", "10", "15"), .. Tiles(18, "00", "05", "10", "15")]), Is.Empty, "hours and minutes");
        Assert.That(AtspiWindowReader.ShownTwice([.. Tiles(300, "Anna"), .. Tiles(300, "Anna", "Ben")]), Is.Empty, "two lists of rows");
        Assert.That(AtspiWindowReader.ShownTwice(Tiles(18, "Anna", "Anna")), Is.Empty, "one list");
    }

    /// <summary>The preferences of VLC as Qt tells them: rows and boxes that are scrolled away have their whole frame.</summary>
    [Test]
    public void OfWhatIsHalfScrolledAwayOnlyTheRestIsToldAndNothingOfWhatIsGone()
    {
        static AtspiNode In(AtspiNode? parent, string role, double x, double y, double w, double h) => new() { RoleName = role, Parent = parent, Depth = (parent?.Depth ?? -1) + 1, Box = new RectD(x, y, w, h) };
        var dialog = In(null, "dialog", 546, 224, 800, 700);
        var tree = In(In(dialog, "filler", 555, 233, 329, 625), "tree", 564, 296, 311, 553);
        var content = In(In(In(dialog, "filler", 890, 294, 445, 562), "filler", 890, 294, 431, 548), "filler", 890, 294, 464, 712);
        AtspiNode whole = In(tree, "table cell", 605, 810, 255, 27), cut = In(tree, "table cell", 605, 837, 255, 27), below = In(content, "check box", 899, 861, 230, 19), half = In(content, "check box", 899, 834, 211, 19), save = In(dialog, "push button", 1200, 890, 80, 24), shown = In(content, "check box", 899, 600, 211, 19);
        // Its list says that it is elsewhere, so that list is not believed.
        var astray = In(In(dialog, "list", 0, 0, 10, 10), "list item", 600, 700, 90, 20);
        var reader = new AtspiWindowReader(null!, null, 0) { IsQt = true };

        var hidden = reader.CutToWhatShows([whole, cut, shown, below, half, save, astray]);

        Assert.That(hidden, Is.EquivalentTo(new[] { below }));
        Assert.That(new[] { whole, cut, half, save, astray }.Select(n => n.Box), Is.EqualTo(new RectD?[] { new(605, 810, 255, 27), new(605, 837, 255, 12), new(899, 834, 211, 8), new(1200, 890, 80, 24), new(600, 700, 90, 20) }));
        Assert.That((cut.Within, save.Within), Is.EqualTo(((RectD?)new RectD(564, 296, 311, 553), (RectD?)null)));
        Assert.That(new AtspiWindowReader(null!, null, 0).ScrollsIn(half), Is.Empty, "in other programs such a group only holds things together");
    }

    /// <summary>In the settings of GNOME a row has no name, and the page that it opens has a heading with the same words.</summary>
    [Test]
    public void ARowIsCalledByTheFirstWordsInIt()
    {
        const ulong showing = 1UL << AtspiState.Showing;
        AtspiNode Part(string role, string name, AtspiNode? parent) => new() { RoleName = role, Name = name, Parent = parent, States = showing };
        var list = Part("list box", "", null);
        AtspiNode power = Part("list item", "", list), box = Part("filler", "", power), icon = Part("image", "battery", box), words = Part("label", "Power", box), more = Part("label", "80 %", box);
        AtspiNode dim = Part("list item", "", list), label = Part("label", "Dim screen", dim), toggle = Part("toggle switch", "", dim);
        AtspiNode named = Part("list item", "Sound", list), sound = Part("label", "Sound", named), heading = Part("heading", "Power", null);
        List<AtspiNode> nodes = [heading, list, power, box, icon, words, more, dim, label, toggle, named, sound];

        AtspiWindowReader.NameRows(nodes);

        Assert.That(power.Name, Is.EqualTo("Power"));
        Assert.That(dim.Name, Is.Empty, "these words say what the switch is for");
        Assert.That(nodes, Is.EqualTo(new[] { heading, list, power, box, icon, more, dim, label, toggle, named, sound }));
    }

    /// <summary>"Other options" in LibreOffice's search window: a button that says it is as large as all that is in it.</summary>
    [Test]
    public void WhatHasUnfoldedIsReadAndItsButtonIsTheLineAbove()
    {
        const ulong showing = 1UL << AtspiState.Showing, open = 1UL << AtspiState.Expanded;
        static AtspiNode Part(string role, AtspiNode? parent, ulong states, double y, double h) => new() { RoleName = role, Parent = parent, Depth = (parent?.Depth ?? 0) + 1, ChildCount = 1, States = showing | states, Box = new RectD(657, y, 682, h) };
        var options = Part("toggle button", null, open, 585, 209);
        var box = Part("check box", Part("filler", options, 0, 608, 186), 0, 664, 22);
        var other = Part("push button", null, 0, 800, 30);

        Assert.That(new[] { options, box, other, Part("toggle button", null, 0, 585, 23) }.Select(AtspiWindowReader.HasPartsToRead), Is.EqualTo(new[] { true, false, false, false }));
        AtspiWindowReader.CutToTheLineAbove([options, box, other]);

        Assert.That((options.Box, box.Box, other.Box), Is.EqualTo(((RectD?)new RectD(657, 585, 682, 79), (RectD?)new RectD(657, 664, 682, 22), (RectD?)new RectD(657, 800, 682, 30))));
    }

    /// <summary>Thunderbird puts a box into its label, and GIMP the zoom into its status bar.</summary>
    [Test]
    public void WhatStandsInALabelOrAStatusBarIsRead()
    {
        const ulong showing = 1UL << AtspiState.Showing;
        AtspiNode Part(string role, string name, AtspiNode? parent) => new() { RoleName = role, Name = name, Parent = parent, Depth = 2, ChildCount = 1, States = showing };
        AtspiNode label = Part("label", "Remember password", null), bar = Part("status bar", "", null);
        Assert.That(new[] { label, bar, Part("heading", "News", null), Part("scroll bar", "", null), Part("slider", "Volume", null) }.Select(AtspiWindowReader.HasPartsToRead), Is.EqualTo(new[] { true, true, true, false, false }));
        Assert.That(AtspiWindowReader.IsSaidAround(Part("static", "Remember", label)), Is.True);
        Assert.That(AtspiWindowReader.IsSaidAround(Part("label", "66.7 %", bar)), Is.False);
        Assert.That(AtspiWindowReader.IsSaidAround(Part("label", "News", Part("panel", "News", null))), Is.False);
    }

    /// <summary>The menus of LibreOffice as GTK tells them. None of them ever says that it is expanded.</summary>
    [Test]
    public void AnOpenMenuIsReadAndAClosedOneIsNot()
    {
        const ulong showing = 1UL << AtspiState.Showing, chosen = 1UL << AtspiState.Selected;
        static AtspiNode Part(string role, AtspiNode? parent, ulong states) => new() { RoleName = role, Parent = parent, Depth = (parent?.Depth ?? 0) + 1, ChildCount = 20, States = states };
        AtspiNode bar = Part("menu bar", null, showing), open = Part("menu", bar, showing | chosen), closed = Part("menu", bar, showing), closedWithin = Part("menu", open, showing), openWithin = Part("menu", open, showing | chosen);
        var rightClick = Part("menu", new AtspiNode { RoleName = "window", States = showing }, showing);
        Assert.That(new[] { open, closed, openWithin, closedWithin, rightClick, Part("menu", rightClick, showing) }.Select(AtspiWindowReader.HasPartsToRead), Is.EqualTo(new[] { true, false, true, false, true, false }));
    }

    [Test]
    public void AnOpenMenuLiesOverWhatIsBehindIt()
    {
        static AtspiNode Part(string role, AtspiNode? parent, double x, double y, double w, double h) => new() { RoleName = role, Parent = parent, Box = new RectD(x, y, w, h) };
        AtspiNode bar = Part("menu bar", null, 70, 64, 1826, 25), format = Part("menu", bar, 257, 64, 66, 25);
        AtspiNode text = Part("menu", format, 257, 89, 271, 25), bold = Part("menu item", text, 528, 89, 200, 25), last = Part("menu item", format, 257, 300, 271, 25), button = Part("push button", null, 300, 200, 36, 36);

        var open = AtspiWindowReader.OpenMenus([format, text, bold, last, button]);

        Assert.That(open, Is.EquivalentTo(new[] { (format, new RectD(257, 89, 271, 236)), (text, new RectD(528, 89, 200, 25)) }));
        Assert.That((bold.IsIn(text), bold.IsIn(format), last.IsIn(text), button.IsIn(format), format.IsIn(format)), Is.EqualTo((true, true, false, false, false)));
    }

    /// <summary>LibreOffice with "Pick a Color" over "Character". A page draws its own dialogs, and what is behind those can still be used.</summary>
    [Test]
    public void TheDialogOnTopBlocksWhatIsBehindIt()
    {
        static AtspiNode Dialog(string name, int layer, bool blocks = true, int depth = 0) =>
            new() { RoleName = "dialog", Name = name, Layer = layer, Depth = depth, States = blocks ? 1UL << AtspiState.Modal : 0, Box = new RectD(100, 100, 300, 200) };
        AtspiNode character = Dialog("Character", -1), colour = Dialog("Pick a Color", 0), find = Dialog("Find & Replace", 1, blocks: false), cookies = Dialog("Cookies", 0, depth: 6);
        Assert.That(new[] { AtspiWindowReader.Blocking([character, colour]), AtspiWindowReader.Blocking([find, character]), AtspiWindowReader.Blocking([find, cookies]) }, Is.EqualTo(new[] { colour, character, null }));
    }

    /// <summary>A menu, a list or suggestions of Chromium are windows without a title over the one with the page.</summary>
    [Test]
    public void ALittleWindowWithoutATitleIsAMenuOrAList()
    {
        var window = new RectD(0, 27, 1920, 1053);
        static AtspiNode Frame(string name, RectD box, int layer = 0) => new() { RoleName = "frame", Name = name, Box = box, Layer = layer };
        Assert.That(new[]
        {
            Frame("", new RectD(300, 200, 324, 420), layer: 1), Frame("", new RectD(300, 200, 324, 420)), Frame("", window), Frame("New Tab - Google Chrome", new RectD(300, 200, 324, 420)),
            new AtspiNode { RoleName = "dialog", Box = new RectD(300, 200, 324, 420), Layer = 1 }
        }.Select(w => AtspiWindowReader.IsPopupFrame(w, window)), Is.EqualTo(new[] { true, true, false, false, false }), "the second one has the keyboard, and so it is the window in front");
    }

    /// <summary>The window of the address bar's suggestions also encloses the address bar, and that of a menu its shadow.</summary>
    [Test]
    public void OnlyWhatShowsOfAListCoversSomething()
    {
        const ulong showing = 1UL << AtspiState.Showing;
        static AtspiNode Entry(string name, double x, double y, string role = "list item") => new() { RoleName = role, Name = name, States = showing, Box = new RectD(x, y, 1500, 36) };
        AtspiNode page = Entry("On the page", 10, 700), popup = new() { RoleName = "frame", Box = new RectD(168, 52, 1584, 416) };
        AtspiNode first = Entry("Weather", 184, 112), last = Entry("News", 184, 420), away = Entry("Scrolled away", 184, 900), words = Entry("Suggestions", 184, 80, role: "label");
        var reading = new WindowReading();
        reading.Nodes.AddRange([page, words, first, last, away]);

        AtspiWindowReader.KeepWhatShows(reading, popup, before: 1);

        Assert.That(reading.Nodes, Is.EqualTo(new[] { page, words, first, last }));
        Assert.That(popup.Box, Is.EqualTo(new RectD(184, 112, 1500, 344)));
        Assert.That(reading.OpenLists, Is.EqualTo(new[] { popup }));

        reading = new WindowReading();
        reading.Nodes.AddRange([page, words]);
        AtspiWindowReader.KeepWhatShows(reading, new AtspiNode { RoleName = "frame", Box = new RectD(168, 52, 1584, 416) }, before: 1);
        Assert.That(reading.Nodes, Is.EqualTo(new[] { page }), "a bubble with only words, such as the address of a link");
        Assert.That(reading.OpenLists, Is.Empty);
    }

    /// <summary>Chromium says of the entries where they would be if the list had room for all of them, also when it has been scrolled.</summary>
    [Test]
    public void TheEntriesOfAPagesDropDownHaveAPlaceOnlyWhenAllOfThemShow()
    {
        static AtspiNode Entry(string name, double y, double x = 139) => new() { RoleName = "menu item", Name = name, InPopup = true, Box = new RectD(x, y, 59, 24) };
        AtspiNode button = new() { RoleName = "push button", Name = "Send", Box = new RectD(139, 160, 59, 24) }, first = Entry("Albania", 142), last = Entry("Aluador", 238), far = Entry("Jorland", 1558), elsewhere = Entry("In another menu", 166, x: 700);
        static AtspiNode List() => new() { RoleName = "frame", Layer = 1, InPopup = true, Box = new RectD(138, 141, 77, 122) };

        var reading = new WindowReading();
        reading.Nodes.AddRange([button, first, last, elsewhere]);
        var list = List();
        AtspiWindowReader.PlaceEntries(reading, list);
        Assert.That(reading.Nodes, Is.EqualTo(new[] { button, first, last, elsewhere }));
        Assert.That(new[] { button.Layer, first.Layer, last.Layer, elsewhere.Layer }, Is.EqualTo(new[] { 0, 1, 1, 0 }), "they lie over the page");
        Assert.That(list.IsListOfPage, Is.True);

        reading = new WindowReading();
        reading.Nodes.AddRange([button, Entry("Albania", 142), Entry("Aluador", 238), far, elsewhere]);
        list = List();
        AtspiWindowReader.PlaceEntries(reading, list);
        Assert.That(reading.Nodes, Is.EqualTo(new[] { button, elsewhere }), "nobody knows how far it has been scrolled");
        Assert.That(list.IsListOfPage, Is.True);

        list = List();
        AtspiWindowReader.PlaceEntries(reading, list);
        Assert.That(list.IsListOfPage, Is.False, "a calendar, for example");
    }

    [Test]
    public void OfTwoMenuBarsTheOneOnScreenCounts()
    {
        static AtspiNode Bar(double height) => new() { RoleName = "menu bar", Box = new RectD(70, 64, 1826, height) };
        static AtspiNode Menu(AtspiNode bar, string name, double y) => new() { RoleName = "menu", Name = name, Parent = bar, Box = new RectD(257, y, 66, 21) };
        AtspiNode unseen = Bar(0), seen = Bar(25), other = Bar(25);
        AtspiNode file = Menu(unseen, "File", 64), format = Menu(unseen, "Format", 64), own = Menu(unseen, "Only here", 64), realFile = Menu(seen, "File", 89), realFormat = Menu(seen, "Format", 64), alone = Menu(other, "Alone", 64);

        Assert.That(AtspiWindowReader.UnseenMenuBar([file, format, own, realFile, realFormat, alone, new AtspiNode { RoleName = "push button", Name = "File" }]), Is.EquivalentTo(new[] { file, format }));
        Assert.That((realFile.Box!.Value.Y, realFormat.Box!.Value.Y), Is.EqualTo((64d, 64d)), "it says that it is lower than it is");
    }

    [TestCase("Play/Pause", "Play/Pause | Space | Media Play Pause", "Play/Pause | Space | Media Play Pause")]
    [TestCase("Next", "Play/Pause | Space | Media Play Pause", "Next")]
    [TestCase("Play", "Play/Pause | Space", "Play")]
    [TestCase("", "Search", "Search")]
    [TestCase("Save", "Save", "Save")]
    public void ARowKeepsTheNameItWasListedUnder(string own, string listed, string now) =>
        Assert.That(LinuxAccessibilityEngine.NameNow(own, new AXNodeSnapshot(1, "ListItem", listed, null, 0, 0, 100, 20)), Is.EqualTo(now));

    [Test]
    public void ADropDownInTwoPartsIsOne()
    {
        const ulong showing = 1UL << AtspiState.Showing;
        var box = new AtspiNode { RoleName = "filler", States = showing };
        AtspiNode Part(string role, ulong states, AtspiNode parent) => new() { RoleName = role, States = states, Parent = parent };
        var hidden = Part("combo box", 0, box);
        var button = Part("toggle button", showing, box);
        var typing = new AtspiNode { RoleName = "filler", States = showing };
        var hiddenToo = Part("combo box", 0, typing);
        var field = Part("text", showing, typing);
        var arrow = Part("toggle button", showing, typing);
        var alone = Part("toggle button", showing, new AtspiNode { RoleName = "tool bar", States = showing });

        AtspiWindowReader.JoinDropDowns([box, hidden, button, typing, hiddenToo, field, arrow, alone]);

        Assert.That((button.RoleName, button.PartOf), Is.EqualTo(("combo box", hidden)));
        Assert.That((field.RoleName, field.PartOf), Is.EqualTo(("text", hiddenToo)));
        Assert.That((arrow.RoleName, arrow.PartOf), Is.EqualTo(("toggle button", (AtspiNode?)null)));
        Assert.That((alone.RoleName, alone.PartOf), Is.EqualTo(("toggle button", (AtspiNode?)null)));
    }

    // ---------------- what has the keyboard in a browser ----------------

    private static AtspiRef At(string path) => new(":1.9", path);

    /// <summary>A window of Chromium in its order. More than one of its parts can say that it has the keyboard.</summary>
    private static async Task<string?> Keyboard(string[] says, bool hasBeenRead = false, bool isDialogInUse = false)
    {
        string[] window = ["/bars", "/bars/address", "/page", "/page/search", "/dialog", "/dialog/save", "/note", "/note/restore"];
        var found = await LinuxAccessibilityEngine.KeyboardInBrowserAsync(
            At(""), [At("/bars"), At("/page"), At("/dialog"), At("/note")],
            hasBeenRead ? [At("/bars/address"), At("/page"), At("/page/search"), At("/note/restore")] : [],
            at => Task.FromResult((says.Contains(at.Path) ? 1UL << AtspiState.Focused : 0) | (isDialogInUse && at.Path == "/dialog" ? 1UL << AtspiState.Active : 0)),
            at => Task.FromResult(at.Path == "/dialog"),
            (part, atMost) => Task.FromResult<List<AtspiRef>?>([.. window.Where(p => says.Contains(p) && p.StartsWith(part.Path + "/", StringComparison.Ordinal)).Take(atMost).Select(At)]));
        return found?.Path;
    }

    /// <summary>After a press in a page the field there goes on saying that it has the keyboard, and typing into the address bar was refused.</summary>
    [TestCase(true), TestCase(false)]
    public async Task TheAddressBarHasTheKeyboardAfterAPressInThePage(bool hasBeenRead)
    {
        Assert.That(await Keyboard(["/bars/address", "/page", "/page/search"], hasBeenRead), Is.EqualTo("/bars/address"));
        Assert.That(await Keyboard(["/page/search", "/note/restore"], hasBeenRead), Is.EqualTo("/page/search"), "a note beside the page says it too");
        Assert.That(await Keyboard([], hasBeenRead), Is.Null);
    }

    [Test]
    public async Task ADialogInUseHasTheKeyboard()
    {
        Assert.That(await Keyboard(["/bars/address", "/dialog/save"], isDialogInUse: true), Is.EqualTo("/dialog/save"));
        Assert.That(await Keyboard(["/bars/address"], hasBeenRead: true, isDialogInUse: true), Is.EqualTo("/dialog"), "nothing in it says so");
        Assert.That(await Keyboard(["/bars/address", "/dialog/save"]), Is.EqualTo("/bars/address"), "it is not in use");
    }
}
