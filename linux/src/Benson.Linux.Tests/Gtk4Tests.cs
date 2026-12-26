using System.Text.RegularExpressions;
using Benson.Core.Models;
using Benson.Linux.Platform.AtSpi;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>Windows of GTK 4 apps as they were told by real ones: two spaces more for what is in something, its role, name and place in the window, and what it says of itself.</summary>
public class Gtk4Tests
{
    private static readonly Version Now = new(4, 18, 6), Old = new(4, 6, 9);
    private static readonly Dictionary<string, int> States = new()
    {
        ["SELECTED"] = AtspiState.Selected, ["PRESSED"] = AtspiState.Pressed, ["EXPANDABLE"] = AtspiState.Expandable, ["EXPANDED"] = AtspiState.Expanded,
        ["FOCUSED"] = AtspiState.Focused, ["EDITABLE"] = AtspiState.Editable, ["CHECKED"] = AtspiState.Checked
    };

    private static List<AtspiNode> Window(string told, Version version)
    {
        var all = new List<AtspiNode>();
        var around = new Stack<(int Indent, AtspiNode Node)>();
        foreach (string line in told.Split('\n').Where(l => l.Trim().Length > 0))
        {
            int indent = line.Length - line.TrimStart().Length;
            var m = Regex.Match(line.Trim(), @"^([a-z ]+) '(.*)' \((-?\d+),(-?\d+),(\d+),(\d+)\) ?([A-Z,]*)$");
            Assert.That(m.Success, line);
            while (around.Count > 0 && around.Peek().Indent >= indent) around.Pop();
            var parent = around.Count > 0 ? around.Peek().Node : null;
            string[] says = m.Groups[7].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
            double At(int group) => double.Parse(m.Groups[group].Value);
            var node = new AtspiNode
            {
                RoleName = m.Groups[1].Value, Told = m.Groups[2].Value, Name = Gtk4Names.Clean(m.Groups[2].Value, version), Parent = parent, Depth = around.Count,
                Box = new RectD(At(3), At(4), At(5), At(6)), IsPopover = says.Contains("POPUP"),
                States = says.Where(States.ContainsKey).Aggregate(1UL << AtspiState.Showing, (states, s) => states | (1UL << States[s]))
            };
            if (parent is not null) parent.Parts = [.. parent.Parts, node];
            if (node.IsPopover && parent is not null) parent.HasPopover = true;
            around.Push((indent, node));
            all.Add(node);
        }
        return all;
    }

    private static List<string> Listed(string told, Version version)
    {
        var all = Window(told, version);
        Gtk4Names.DropClasses(all, version);
        Gtk4Names.Name(all);
        return [.. all.Where(n => !n.IsLeftOut && AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind is AtspiRoleKind.Interactive or AtspiRoleKind.ContentLeaf)
            .Select(n => $"{n.RoleName} '{n.Name}'{(n.Says is null ? "" : $" = '{n.Says}'")}{(n.Is(AtspiState.Expanded) ? " open" : "")}{(n.Is(AtspiState.Selected) ? " chosen" : "")}")];
    }

    [TestCase("""
        check box 'Dark mode' (736,110,205,62)
          panel '' (748,116,125,45)
            label 'Dark mode' (748,116,125,16)
            label 'Easier on the eyes at night' (748,135,125,26)
          panel '' (879,110,46,57)
            check box 'Dark mode' (879,125,46,26)
        """, "label 'Easier on the eyes at night'; check box 'Dark mode'", Description = "a switch in a row that is a switch itself")]
    [TestCase("""
        list item '' (736,110,205,62)
          label 'Wi-Fi' (748,116,125,16)
          check box '' (879,125,46,26)
        """, "check box 'Wi-Fi'", Description = "a switch that nobody has given a name")]
    [TestCase("""
        combo box 'Language' (736,227,205,55)
          panel '' (748,227,177,50)
            label 'Language' (748,244,96,16)
            panel '' (850,227,75,50)
              list '' (850,242,53,20)
                list item '' (850,242,53,20)
                  label 'English' (850,242,49,16)
        """, "combo box 'Language' = 'English'")]
    [TestCase("""
        combo box 'Size 1' (736,403,205,34) EXPANDABLE,EXPANDED
          toggle button 'Size 1' (736,403,205,34) PRESSED
            label 'Size 1' (736,403,45,24)
          list box '' (774,465,251,454) POPUP
            list '' (797,486,203,400)
              list item '' (803,486,191,34) FOCUSED,SELECTED
                label 'Size 1' (803,486,41,16)
              list item '' (803,520,191,34)
                label 'Size 2' (803,520,41,16)
        """, "combo box '' = 'Size 1' open; list item 'Size 1' chosen; list item 'Size 2'", Description = "it is called after what is chosen")]
    [TestCase("""
        list item 'Your name Your name' (736,282,205,55)
          panel '' (742,282,189,50)
            label 'Your name' (742,299,71,16)
            label 'Your name' (742,299,73,16)
            text 'Your name' (742,282,137,50) EDITABLE
        """, "text 'Your name'")]
    [TestCase("""
        push button 'More Inside more' (736,337,205,54) EXPANDABLE,EXPANDED
          label 'More' (748,354,177,16)
          push button 'Inside more' (748,374,177,34)
            label 'Inside more' (748,374,177,16)
        """, "push button 'More' open; push button 'Inside more'", Description = "a part that has unfolded is in its button")]
    [TestCase("""
        panel '' (706,0,57,34)
          grouping 'Grid View' (706,0,57,34)
            push button 'View Options' (706,0,34,34)
            separator '' (739,6,1,22)
            push button 'View Options' (740,0,23,34)
              toggle button 'View Options' (739,0,24,34)
        """, "push button 'Grid View'; menu button 'View Options'", Description = "a button and its arrow")]
    [TestCase("""
        table 'Content View' (180,46,710,504)
          table cell 'note 1.txt' (180,76,120,144) SELECTED
            table cell 'note 1.txt' (186,82,108,132)
              label 'note 1.txt' (186,190,108,16)
        """, "table cell 'note 1.txt' chosen", Description = "a file among icons")]
    [TestCase("""
        tree table 'Content View' (180,46,710,504)
          table row 'Name Size' (180,46,662,30)
            filler 'Name' (180,46,458,30)
              label 'Name' (180,46,36,24)
            filler 'Size' (638,46,63,30)
              label 'Size' (638,46,26,24)
          list '' (156,76,710,474)
            table row 'note 1.txt' (180,76,662,44) FOCUSED,SELECTED
              table cell 'note 1.txt note 1.txt' (180,76,458,44) SELECTED
                label 'note 1.txt' (212,76,414,32)
              table cell '12 bytes' (638,76,63,44)
                label '12 bytes' (638,76,50,32)
        """, "label 'Name'; label 'Size'; table row 'note 1.txt | 12 bytes' chosen", Description = "a file in a list with columns")]
    [TestCase("""
        list 'Sidebar' (0,46,180,504)
          list item 'Open Personal Folder' (6,46,168,36)
            grouping '' (6,46,168,36)
              image 'Home' (6,46,24,36)
              label 'Home' (30,46,116,36)
        """, "list item 'Home'", Description = "what a row shows says more than its name")]
    [TestCase("""
        list item 'Code word hunter2' (736,282,205,55)
          label 'Code word' (742,299,71,16)
          password text '' (742,282,137,50) EDITABLE
        """, "password text 'Code word'", Description = "the name of a row takes in what someone typed in it")]
    [TestCase("""
        list item 'Code word hunter2 Show' (736,282,205,55)
          password text 'Code word' (742,282,137,50) EDITABLE
          push button 'Show' (890,282,34,34)
            label 'Show' (890,282,34,34)
        """, "list item ''; password text 'Code word'; push button 'Show'")]
    public void AControlIsToldOnceAndByItsWords(string told, string listed) => Assert.That(string.Join("; ", Listed(told, Now)), Is.EqualTo(listed));

    [TestCase("""
        combo box 'GtkDropDown' (747,71,206,34)
          push button 'GtkToggleButton' (757,76,186,24)
            panel '' (757,76,164,24)
              filler 'GtkListItemWidget' (757,76,164,24)
                label 'Size 1' (757,76,38,24)
            filler 'GtkBuiltinIcon' (927,76,16,24)
        """, "combo box '' = 'Size 1'")]
    [TestCase("""
        push button 'GtkMenuButton' (746,6,34,34) EXPANDABLE,EXPANDED
          push button 'GtkMenuButton' (751,11,24,24) PRESSED
            panel '' (755,11,16,24)
          menu 'GtkPopoverMenu' (746,6,176,200) POPUP
            filler 'GtkPopoverContent' (770,40,128,140)
              menu item 'Rename…' (788,46,92,32) FOCUSED
                label 'Rename…' (788,46,69,32)
        """, "menu button '' open; menu ''; menu item 'Rename…'", Description = "its tooltip has the name")]
    [TestCase("""
        page tab list 'Tab list' (752,1676,196,37)
          page tab 'Tab' (768,1679,57,30) SELECTED
            label 'First tab' (768,1679,57,30)
          page tab 'Tab' (857,1679,75,30)
            label 'Second tab' (857,1679,75,30)
        """, "page tab 'First tab' chosen; page tab 'Second tab'")]
    [TestCase("""
        push button 'EditorSidebarButton' (6,6,34,34)
          image 'GtkImage' (12,12,16,16)
        """, "push button ''", Description = "an app's own kind of button")]
    public void BeforeVersion414ThingsWithoutANameAreCalledAfterTheirClass(string told, string listed) => Assert.That(string.Join("; ", Listed(told, Old)), Is.EqualTo(listed));

    [TestCase("_Cancel Cancel", true, "Cancel")]
    [TestCase("Con_nect Connect", false, "Connect")]
    [TestCase("GtkPaned", true, "")]
    [TestCase("GtkPaned", false, "GtkPaned")]
    [TestCase("Adwaita", true, "Adwaita")]
    [TestCase("bye bye", true, "bye bye")]
    [TestCase("snake_case name", true, "snake_case name")]
    public void WhatGtkAddsToANameIsTakenAway(string told, bool isOld, string name) => Assert.That(Gtk4Names.Clean(told, isOld ? Old : Now), Is.EqualTo(name));

    private static readonly double Menu = 24;
    private static RectD[] Entries(double x, double y, double width, int count) => [.. Enumerable.Range(0, count).Select(i => new RectD(x, y + i * 34, width, 34))];

    [Test]
    public void WhatAPlaceLeavesOutIsFoundByTheSizes()
    {
        RectD popover = new(774, 465, 251, 454), pane = new(797, 486, 205, 402), list = new(797, 486, 203, 400);
        Assert.That(AtspiWindowReader.RoomLeftOut(popover, [pane], Menu), Is.EqualTo(new PointD(0, 5)));
        Assert.That(AtspiWindowReader.RoomLeftOut(pane, [list], Menu), Is.EqualTo(new PointD(1, 1)));
        Assert.That(AtspiWindowReader.RoomLeftOut(list, Entries(803, 486, 191, 12), Menu), Is.EqualTo(new PointD(0, 6)), "12 of 29 entries, the last of them cut off");
        Assert.That(AtspiWindowReader.RoomLeftOut(list, Entries(803, 433, 191, 14), Menu), Is.EqualTo(new PointD(0, 6)), "the same when it is scrolled");
        Assert.That(AtspiWindowReader.RoomLeftOut(new RectD(10, 10, 200, 400), Entries(10, 10, 200, 14), Menu), Is.EqualTo(PointD.Zero), "a list that keeps nothing free");
        Assert.That(AtspiWindowReader.RoomLeftOut(new RectD(0, 0, 300, 200), [new RectD(0, 0, 80, 34)], Menu), Is.EqualTo(PointD.Zero), "a small thing in a large one is where it says");
        Assert.That(AtspiWindowReader.RoomLeftOut(popover, [], Menu), Is.EqualTo(PointD.Zero));
    }

    private static AtspiNode Part(RectD box, params AtspiNode[] parts) => new() { RoleName = "panel", Box = box, Parts = [.. parts] };

    [Test]
    public void PagesOfWhichOneIsSeenLieOverOneAnother()
    {
        var word = Part(new RectD(10, 10, 60, 16));
        AtspiNode main = Part(new RectD(776, 46, 116, 128), word), sub = Part(new RectD(776, 46, 116, 96), word), beside = Part(new RectD(900, 46, 116, 128), word);
        Assert.That(AtspiWindowReader.OverOneAnother([main, sub, beside]), Is.EqualTo(new[] { main, sub }));
        Assert.That(AtspiWindowReader.OverOneAnother([main, beside]), Is.Empty);
        Assert.That(AtspiWindowReader.OverOneAnother([word, Part(word.Box!.Value)]), Is.Empty, "a picture under some words");
        sub.IsPopover = true;
        Assert.That(AtspiWindowReader.OverOneAnother([main, sub]), Is.Empty, "a menu that has opened");
    }

    [Test]
    public void ADialogDrawnOverTheWholeWindowComesFirst()
    {
        var all = Window("""
            frame 'Notes' (0,0,900,800)
              push button 'New' (6,6,34,34)
              dialog 'Preferences' (0,0,900,800)
                panel '' (130,279,640,243)
                  push button 'Close' (730,285,34,34)
            """, Now);
        var reading = new WindowReading();
        AtspiWindowReader.FindSheets(all[0], reading);
        Assert.That(reading.Dialogs.Select(d => (d.Name, d.IsSheet, d.Blocks)), Is.EqualTo(new[] { ("Preferences", true, true) }));
        Assert.That(all.Select(n => n.Layer), Is.EqualTo(new[] { 0, 0, 1, 1, 1 }));

        all = Window("""
            frame 'Notes' (0,0,900,800)
              dialog 'Tips' (600,500,280,280)
            """, Now);
        reading = new WindowReading();
        AtspiWindowReader.FindSheets(all[0], reading);
        Assert.That(reading.Dialogs.Select(d => (d.Name, d.IsSheet, d.Blocks)), Is.EqualTo(new[] { ("Tips", false, false) }), "beside it the window can be used");
    }

    [Test]
    public void APlaceInTheWindowBecomesOneOnScreen()
    {
        nuint window = 5, menu = 6;
        var open = new Dictionary<nuint, PointD> { [window] = new(100, 50), [menu] = new(300, 200) };
        var places = new Gtk4Places(w => open.TryGetValue(w, out var at) ? at : null);
        AtspiRef frame = new(":1.7", "/frame"), entry = new(":1.7", "/entry"), stranger = new(":1.8", "/x");
        places.PutFront(frame, new Gtk4Places.Home(window, 0, 0, 1));
        places.Put(entry, new Gtk4Places.Home(menu, -20, 7, 2));

        Assert.That(places.OnScreen(new AtspiRef(":1.7", "/new"), new RectD(10, 20, 30, 40)), Is.EqualTo(new RectD(110, 70, 30, 40)), "what nobody has placed is in the window in front");
        Assert.That(places.OnScreen(entry, new RectD(30, 3, 50, 10)), Is.EqualTo(new RectD(320, 220, 100, 20)));
        Assert.That(places.OnScreen(stranger, new RectD(0, 0, 5, 5)), Is.Null);
        open.Remove(menu);
        Assert.That(places.OnScreen(entry, new RectD(30, 3, 50, 10)), Is.Null, "its menu has closed");

        var number = new Gtk4Places.Home(window, 0, 0, 1) { IsForNumber = true };
        Assert.That(number.OnScreen(new RectD(0, 0, 106, 34), PointD.Zero).Width, Is.EqualTo(38), "without its two buttons");
        Assert.That(number.OnScreen(new RectD(0, 0, 40, 100), PointD.Zero).Width, Is.EqualTo(40), "they are above and below");
        Assert.That(Gtk4Places.ScaleOf(new RectD(0, 0, 900, 700), new RectD(5, 5, 1801, 1400)), Is.EqualTo(2));
        Assert.That(Gtk4Places.ScaleOf(new RectD(0, 0, 900, 700), new RectD(5, 5, 640, 480)), Is.Zero);
    }

    [TestCase("●●●●●●●", "hunter2", true)]
    [TestCase("●●●●●●2", "hunter2", true, Description = "the letter typed last is shown for a moment")]
    [TestCase("•••", "•••", true, Description = "the inner part of a field tells only the dots")]
    [TestCase("aaa", "aaa", false)]
    [TestCase("Berlin", "Berlin", false)]
    [TestCase("Ber", "Berlin", false, Description = "only the first line is shown")]
    [TestCase("", "", false)]
    public void AFieldThatShowsDotsHidesWhatIsInIt(string shown, string holds, bool hides) => Assert.That(AtspiClient.AreDots(shown, holds), Is.EqualTo(hides));

    [TestCase(7u, "check box")]
    [TestCase(40u, "password text")]
    [TestCase(43u, "push button")]
    [TestCase(61u, "text")]
    [TestCase(999u, "unknown")]
    public void ARoleIsKnownByItsNumber(uint number, string name) => Assert.That(AtspiRoles.NameOf(number), Is.EqualTo(name));

    [Test]
    public void OnlyWhatIsAPressIsTakenForOne()
    {
        Assert.That(AtspiRoles.PickPressAction(["clipboard.copy", "menu.popup"], isExact: true), Is.EqualTo(-1), "a label has eight of these");
        Assert.That(AtspiRoles.PickPressAction(["listitem.scroll-to", "click"], isExact: true), Is.EqualTo(1));
    }
}
