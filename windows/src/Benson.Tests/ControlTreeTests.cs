using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.Vision;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The list of controls that is made out of a window's tree on Windows, and what is private in it.</summary>
public class ControlTreeTests
{
    private static readonly RectD Screen = new(0, 0, 1000, 700);

    private static ControlNode N(int type, string name, double x, double y, double w = 80, double h = 24, params ControlNode[] inside) =>
        With(new ControlNode { Type = type, Name = name, Box = new RectD(x, y, w, h), Key = $"{type}/{name}/{x},{y}" }, inside);

    private static ControlNode With(ControlNode n, params ControlNode[] inside)
    {
        foreach (var child in inside) n.Add(child);
        return n;
    }

    private static ControlNode Button(string name, double x, double y, double w = 80) => N(UiaType.Button, name, x, y, w);

    private static ControlNode Field(string name, string value, double x, double y) =>
        new() { Type = UiaType.Edit, Name = name, Value = value, IsReadOnly = false, CanFocus = true, Box = new RectD(x, y, 200, 24), Key = $"field/{x},{y}" };

    private static ControlNode Window(params ControlNode[] inside) => N(UiaType.Window, "My app", 0, 0, 1000, 700, inside);

    private static ControlReading Read(params ControlNode[] inside) => ControlTree.Read(Window(inside), 100, Screen);

    private static AXNodeSnapshot Get(ControlReading r, string title) => r.Controls.Select(c => c.Snapshot).Single(s => s.Title == title);

    private static string[] Titles(ControlReading r) => [.. r.Controls.Select(c => c.Snapshot.Title)];

    // ---------------- private things ----------------

    [Test]
    public void APasswordFieldIsOnlyAPlaceToLeaveOut()
    {
        var r = Read(Button("Sign in", 10, 100), new ControlNode { Type = UiaType.Edit, Name = "Word", Value = "hunter2", IsPassword = true, IsReadOnly = false, Box = new RectD(10, 50, 200, 24) });
        Assert.That(Titles(r), Is.EqualTo(new[] { "Sign in" }));
        Assert.That(r.SecureRects, Is.EqualTo(new[] { new RectD(10, 50, 200, 24) }));
    }

    [Test]
    public void AFieldThatSoundsPrivateSaysNothing()
    {
        var r = Read(Field("API key", "abc123", 10, 50), N(UiaType.Text, "PIN", 10, 80, 30), Field("", "4711", 60, 80));
        Assert.That(r.Controls.Select(c => c.Snapshot).Where(s => s.Role == "Edit").Select(s => (s.Title, s.Value)), Is.EqualTo(new[] { (SensitiveFields.Title, (string?)null), (SensitiveFields.Title, null) }));
        Assert.That(r.SecureRects, Does.Contain(new RectD(10, 50, 200, 24)).And.Contain(new RectD(60, 80, 200, 24)));
    }

    [Test]
    public void ReadAgain_APrivateFieldStaysPrivate()
    {
        var field = Field("API key", "abc123", 10, 50);
        var before = Read(field).Controls[0].Snapshot;
        Assert.That(ControlTree.ReadAgain(field, before), Is.EqualTo(before));
        Assert.That(ControlTree.ReadAgain(Field("Renamed", "abc123", 10, 50), before) is { Title: SensitiveFields.Title, Value: null }, Is.True);
    }

    [TestCase("Shopping list", false)]
    [TestCase("Spinning", false)]
    [TestCase("PIN", true)]
    [TestCase("Enter your PIN here", true)]
    [TestCase("Old password", true)]
    [TestCase("", false)]
    public void TellsAPrivateFieldByItsName(string name, bool isPrivate) => Assert.That(SensitiveFields.Suggests(name), Is.EqualTo(isPrivate));

    /// <summary>A button or an entry in a menu holds nothing, so it keeps its name and can be pressed.</summary>
    [TestCase("Button", "Forgot password?", false)]
    [TestCase("MenuItem", "Pin to Quick access", false)]
    [TestCase("CheckBox", "Show token", false)]
    [TestCase("Edit", "API token", true)]
    [TestCase("Cell", "Password: blue", true)]
    [TestCase("Something new", "Passcode", true)]
    public void OnlyWhatHoldsSomethingIsHiddenForItsName(string role, string name, bool isHidden) => Assert.That(SensitiveFields.Hides(role, name), Is.EqualTo(isHidden));

    [Test]
    public void WhatIsOnlyPressedIsToldWhateverWordIsInIt()
    {
        var pin = N(UiaType.Button, "Pin to Quick access", 10, 50, 160);
        var forgot = N(UiaType.Hyperlink, "Forgot password?", 10, 80, 160, 24, N(UiaType.Text, "Forgot password?", 10, 82, 120, 18));
        var r = Read(pin, forgot, N(UiaType.MenuItem, "Change passphrase", 10, 110), N(UiaType.TabItem, "Passwords", 10, 140), Field("API token", "abc123", 10, 170));
        Assert.That(Titles(r), Is.EqualTo(new[] { "Pin to Quick access", "Forgot password?", "Change passphrase", "Passwords", SensitiveFields.Title }));
        Assert.That(r.Controls.Any(c => c.Snapshot.Value?.Contains("abc123") == true), Is.False);
        Assert.That(r.SecureRects, Is.EqualTo(new[] { new RectD(10, 170, 200, 24) }), "the picture shows the words on the link");
        Assert.That(ControlTree.ReadAgain(pin, Get(r, "Pin to Quick access")) is { Title: "Pin to Quick access" }, Is.True);
        var view = new RectD(0, 0, 900, 40);
        Assert.That(ControlTree.OutsideView([pin], view, 9, 9).Select(b => b.Snapshot.Title), Is.EqualTo(new[] { "Pin to Quick access" }));
        Assert.That(ControlTree.OutsideView([Field("API token", "abc123", 10, 170)], view, 9, 9), Is.Empty);
    }

    // The row of a list of passwords can be chosen by its name, and what is in it is neither told nor in the picture.
    [Test]
    public void WhatStandsInARowBesidesASecretNameStaysHidden()
    {
        ControlNode Row(string name, double y, params ControlNode[] inside) => With(new ControlNode { Type = UiaType.ListItem, Name = name, IsSelected = false, Box = new RectD(10, y, 400, 24), Key = name }, inside);
        var wifi = Row("Wi-Fi password", 50, N(UiaType.Text, "Wi-Fi password", 10, 50, 100), N(UiaType.Text, "hunter2", 200, 50, 100), Button("Copy", 330, 50, 60));
        var r = Read(N(UiaType.List, "", 10, 40, 400, 100, wifi, Row("Reset password", 80, N(UiaType.Text, "Reset password", 10, 80, 100))));
        Assert.That(Get(r, "Wi-Fi password").Value, Is.Null);
        Assert.That(Titles(r), Has.Member("Reset password").And.Member("Copy").And.No.Member("hunter2"));
        Assert.That(r.SecureRects, Is.EqualTo(new[] { new RectD(10, 50, 400, 24) }));
        Assert.That((ControlTree.IsSecret(wifi), ControlTree.SaysASecretBesides(wifi)), Is.EqualTo((false, true)), "so that its text is not read out either");
    }

    [Test]
    public void ALineOfAPageThatNobodyCanPressIsText()
    {
        var line = N(UiaType.ListItem, "Password: hunter2", 10, 50, 300);
        var page = With(new ControlNode { Type = UiaType.Document, Name = "Reset your password", Value = "https://example.com/reset", Box = new RectD(0, 40, 1000, 600), Key = "page" }, line, N(UiaType.Button, "Send", 10, 90));
        var r = Read(page);
        Assert.That(ControlTree.IsSecret(line), Is.True);
        Assert.That(Titles(r), Has.Member("Send").And.No.Member("Password: hunter2"));
        Assert.That(r.SecureRects, Is.EqualTo(new[] { new RectD(10, 50, 300, 24) }), "the page is not covered for its title");
    }

    // ---------------- fields ----------------

    [Test]
    public void AFieldIsCalledByTheWordsBesideItWhereverTheyAreInTheTree()
    {
        var r = Read(N(UiaType.Pane, "", 0, 40, 100, 200, N(UiaType.Group, "", 0, 40, 100, 30, N(UiaType.Group, "", 0, 40, 100, 30, N(UiaType.Text, "City", 10, 50, 60)))),
            N(UiaType.Pane, "", 100, 40, 300, 200, N(UiaType.Group, "", 100, 40, 300, 30, N(UiaType.Group, "", 100, 40, 300, 30, Field("", "Oslo", 110, 50)))));
        Assert.That(Get(r, "City") is { Role: "Edit", Value: "Oslo" } || r.Controls.Any(c => c.Snapshot is { Role: "Edit", Title: "City", Value: "Oslo" }), Is.True);
    }

    [Test]
    public void AFieldBesideAPrivateWordStaysPrivate()
    {
        var r = Read(N(UiaType.Pane, "", 0, 40, 100, 200, N(UiaType.Group, "", 0, 40, 100, 30, N(UiaType.Group, "", 0, 40, 100, 30, N(UiaType.Text, "Password", 10, 50, 60)))),
            N(UiaType.Pane, "", 100, 40, 300, 200, N(UiaType.Group, "", 100, 40, 300, 30, N(UiaType.Group, "", 100, 40, 300, 30, Field("", "hunter2", 110, 50)))));
        Assert.That(r.Controls.Select(c => c.Snapshot).Single(s => s.Role == "Edit") is { Title: SensitiveFields.Title, Value: null }, Is.True);
        Assert.That(r.SecureRects, Does.Contain(new RectD(110, 50, 200, 24)));
    }

    [Test]
    public void OnlyTheFieldOfADropDownInAToolBarNeedsEnter()
    {
        ControlNode Size(double y) => N(UiaType.ComboBox, "Font size", 10, y, 80, 24, new ControlNode { Type = UiaType.Edit, Value = "12", IsReadOnly = false, Box = new RectD(10, y, 60, 24), Key = $"size/{y}" });
        var r = Read(N(UiaType.ToolBar, "Formatting", 0, 40, 900, 30, Size(42)), Size(200), N(UiaType.ToolBar, "Find", 0, 400, 900, 30, Field("Find", "", 10, 402)));
        Assert.That(r.Controls.Select(c => c.Snapshot).Where(s => s.Role == "Edit").Select(s => (s.Y, s.NeedsEnter)), Is.EquivalentTo(new[] { (42, true), (200, false), (402, false) }));
    }

    [Test]
    public void ALongListKeepsItsFields()
    {
        var all = Enumerable.Range(0, 30).Select(i => Button($"B{i}", 10, 40 + i * 20)).Append(Field("Name", "", 300, 640)).ToArray();
        var r = ControlTree.Read(Window(all), 10, Screen);
        Assert.That(Titles(r), Is.EqualTo(Enumerable.Range(0, 9).Select(i => $"B{i}").Append("Name")));
    }

    [Test]
    public void WordsOnlyGetTheRoomThatControlsLeave()
    {
        ControlReading With(int buttons) => ControlTree.Read(Window([
            .. Enumerable.Range(0, buttons).Select(i => Button($"B{i}", 10 + i % 10 * 90, 40 + i / 10 * 20)),
            .. Enumerable.Range(0, 30).Select(i => N(UiaType.Text, $"Line {i}", 10 + i % 10 * 90, 640 + i / 10 * 16))]), ControlList.Most, Screen);
        Assert.That(Titles(With(100)).Count(t => t.StartsWith("Line")), Is.EqualTo(ControlList.Lines - 100));
        Assert.That(Titles(With(200)), Is.EqualTo(Enumerable.Range(0, 200).Select(i => $"B{i}")), "every control is read, however many there are");
    }

    [Test]
    public void TheDialogOnTopComesLast()
    {
        ControlNode Dialog(string name, nint window) => new() { Type = UiaType.Window, Name = name, IsDialog = true, Window = window, Box = new RectD(100, 100, 300, 200), Key = name };
        var r = ControlTree.Read(Window(Dialog("On top", 3), Dialog("Under it", 2)), 100, Screen, [3, 2, 1]);
        Assert.That(r.Dialogs.Select(d => d.Name), Is.EqualTo(new[] { "Under it", "On top" }));
    }

    // ---------------- what lies over what ----------------

    [Test]
    public void AMenuInAWindowOfItsOwnCoversWhatIsUnderIt()
    {
        var menu = new ControlNode { Type = UiaType.Menu, Window = 7, Box = new RectD(0, 40, 200, 300) };
        var root = Window(Button("Bold", 50, 100), Button("Print", 600, 100), With(menu, N(UiaType.MenuItem, "Save", 0, 45, 200), N(UiaType.MenuItem, "Close", 0, 70, 200)));
        var r = ControlTree.Read(root, 100, Screen, [7, 1]);
        Assert.That(Get(r, "Bold").IsCovered, Is.True);
        Assert.That(Get(r, "Print") is { IsCovered: false, InPopup: false }, Is.True);
        Assert.That(Get(r, "Save") is { IsCovered: false, InPopup: true }, Is.True);
    }

    // As VS Code tells it: the bar is 35 high, the menu begins one line above its lower edge, and all that is below "is not on screen".
    private static (ControlNode Root, ControlNode[] FromKeyboard, Dictionary<string, ControlNode[]> Parts) CodeWithItsMenuOpen(bool startsBelowTheBar = false, bool isScrolled = false)
    {
        ControlNode Item(string name, double x, double y, bool? isOpen = null) => new()
        {
            Type = UiaType.MenuItem, Name = name, Key = name, Box = new RectD(x, y, 300, 24), IsExpanded = isOpen, CanInvoke = true,
            IsOffscreen = isScrolled ? y > 130 : y > 35
        };
        ControlNode Menu(string key, double x, double y, double h, bool isOffscreen) => new() { Type = UiaType.Menu, Name = "File", Key = key, Box = new RectD(x, y, 300, h), IsOffscreen = isOffscreen };
        double top = startsBelowTheBar ? 36 : 34;
        var parts = new Dictionary<string, ControlNode[]>
        {
            ["menu"] = [Item("New File", 36, top), Item("Open File", 36, 58), Item("Share", 36, 300, false), Item("Preferences", 36, 473, true), Menu("submenu", 336, 473, 100, true), Item("Exit", 36, 760)],
            ["submenu"] = [Item("Settings", 336, 473), Item("Themes", 336, 497)]
        };
        var menu = Menu("menu", 36, top, 750, startsBelowTheBar);
        var file = N(UiaType.MenuItem, "File", 35, 0, 36, 35);
        if (!startsBelowTheBar) file.Add(With(menu, [.. parts["menu"].Where(p => !p.IsOffscreen)]));
        var bar = N(UiaType.MenuBar, "", 35, 0, 214, 35, file, N(UiaType.MenuItem, "Edit", 71, 0, 36, 35));
        var page = new ControlNode { Type = UiaType.Document, Name = "Code", Value = "vscode-file://app", Box = new RectD(0, 0, 1000, 700), Key = "page" };
        var root = Window(With(page, bar, N(UiaType.TreeItem, "part02.txt", 40, 56, 300)));
        return (root, [parts["submenu"][0], parts["menu"][4], Menu("menu", 36, top, 750, startsBelowTheBar), file, bar, page, root], parts);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void AMenuThatHangsOutOfItsBarIsListedAsItShows(bool startsBelowTheBar)
    {
        var (root, fromKeyboard, parts) = CodeWithItsMenuOpen(startsBelowTheBar);
        Assert.That(HangingMenu.Complete(root, fromKeyboard, Screen, m => parts[m.Key]), Is.True);
        var r = ControlTree.Read(root, 100, Screen);
        // The end of the menu is below the window.
        Assert.That(Titles(r), Is.EqualTo(new[] { "File", "New File", "Open File", "Share", "Preferences", "Settings", "Themes", "Edit", "part02.txt" }));
        Assert.That(Get(r, "Themes") is { InPopup: true, IsCovered: false }, Is.True);
        Assert.That(Get(r, "part02.txt").IsCovered, Is.True);
        var command = r.Controls.First(c => c.Snapshot.Title == "Open File");
        Assert.That(ControlTree.ReadAgain(command.Node, command.Snapshot), Is.Not.Null, "read again on its own it still is on screen");
    }

    // A long menu shows a part of itself, and what it calls hidden is hidden.
    [Test]
    public void AMenuThatScrollsIsLeftAsItIs()
    {
        var (root, fromKeyboard, parts) = CodeWithItsMenuOpen(isScrolled: true);
        Assert.That(HangingMenu.Complete(root, fromKeyboard, Screen, m => parts[m.Key]), Is.False);
        Assert.That(Titles(ControlTree.Read(root, 100, Screen)), Has.No.Member("Share"));
    }

    [Test]
    public void ABoxOnAPageIsNoOpenMenu()
    {
        var box = N(UiaType.CheckBox, "Remember me", 100, 100);
        var root = Window(N(UiaType.Group, "", 90, 90, 300, 200, box));
        Assert.That(HangingMenu.Complete(root, [box, .. box.Around()], Screen, _ => throw new InvalidOperationException("nothing is to be asked")), Is.False);
    }

    // The list on the left of Settings is a "window" with the "Back" button in its corner.
    [Test]
    public void APartBesideTheRestIsNoPopup()
    {
        var r = Read(Button("Back", 5, 5, 40), N(UiaType.Window, "", 0, 0, 300, 700, N(UiaType.ListItem, "System", 10, 60, 280), N(UiaType.ListItem, "Apps", 10, 90, 280)), Button("Display", 400, 60));
        Assert.That(r.Controls.Select(c => c.Snapshot).Any(s => s.InPopup || s.IsCovered), Is.False);
    }

    [Test]
    public void APartThatLiesOverOthersIsOne()
    {
        var r = Read(Button("Under it", 100, 62), Button("Beside it", 600, 62), N(UiaType.Window, "", 0, 0, 300, 700, N(UiaType.ListItem, "System", 10, 60, 280)));
        Assert.That(Get(r, "System").InPopup, Is.True);
        Assert.That(Get(r, "Under it").IsCovered, Is.True);
        Assert.That(Get(r, "Beside it").IsCovered, Is.False);
    }

    [Test]
    public void APartWithAHandleThatIsNoWindowOfTheDesktopIsOnlyAPart()
    {
        var part = new ControlNode { Type = UiaType.Window, Window = 5, Box = new RectD(0, 0, 1000, 700) };
        var r = ControlTree.Read(Window(Button("Close", 900, 5), With(part, Button("Next", 890, 7))), 100, Screen, [1]);
        Assert.That(r.Controls.Select(c => c.Snapshot).Any(s => s.InPopup || s.IsCovered), Is.False);
    }

    [Test]
    public void OnlyTheButtonsOfTheDialogOnTopAreAskedWhetherEnterPressesThem()
    {
        var asked = new List<string>();
        string[] Defaults(ControlReading r) => [.. r.WithDefaultButton(n => { asked.Add(n.Name); return n.Name == "Save"; }).Controls.Where(c => c.Snapshot.IsDefault).Select(c => c.Snapshot.Title)];
        var dialog = new ControlNode { Type = UiaType.Window, Name = "Save changes?", ClassName = "#32770", Box = new RectD(300, 200, 400, 200) };
        Assert.That(Defaults(Read(Button("Under it", 400, 250), Button("Beside it", 10, 50), With(dialog, Button("Save", 400, 350), Button("Don't save", 500, 350)))), Is.EqualTo(new[] { "Save" }));
        Assert.That(asked, Is.EqualTo(new[] { "Save", "Don't save" }));
        asked.Clear();
        Assert.That(Defaults(Read(Button("Save", 400, 350))), Is.Empty);
        Assert.That(asked, Is.Empty, "a window without a dialog has no such button");
    }

    [Test]
    public void ADialogIsToldWithItsNameAndPlace()
    {
        var dialog = new ControlNode { Type = UiaType.Window, Name = "Save changes?", ClassName = "#32770", Box = new RectD(300, 200, 400, 200) };
        var r = Read(Button("Under it", 400, 250), With(dialog, Button("Don't save", 500, 350)));
        Assert.That(r.Dialogs, Is.EqualTo(new[] { new OpenDialog("Save changes?", new RectD(300, 200, 400, 200)) }));
        Assert.That(Get(r, "Under it").IsCovered, Is.True);
        Assert.That(Get(r, "Don't save").InPopup, Is.True);
    }

    /// <summary>
    /// "Pick a colour" over "Character" over the window, with a list open that belongs to the dialog on top. Windows says of
    /// the controls behind that they are enabled. A page draws its own dialogs, and what is behind those can still be used.
    /// </summary>
    [Test]
    public void WhatIsBehindAWindowThatBlocksWaitsUntilItIsClosed()
    {
        ControlNode Dialog(string name, nint window, bool isModal, double x, params ControlNode[] inside) =>
            With(new ControlNode { Type = UiaType.Window, ClassName = "#32770", Name = name, Window = window, IsModal = isModal, Box = new RectD(x, 100, 300, 300), Key = name }, inside);
        (string, string?)[] Behind(params ControlNode[] inside) => [.. ControlTree.Read(Window(inside), 100, Screen, [9, 8, 7, 1]).Controls.Select(c => (c.Snapshot.Title, c.Snapshot.Behind)).Order()];

        var list = With(new ControlNode { Type = UiaType.Menu, Window = 9, Box = new RectD(520, 150, 100, 100), Key = "list" }, N(UiaType.MenuItem, "Red", 525, 155));
        var character = Dialog("Character", 7, true, 100, Button("Colour", 110, 110), Dialog("Pick a colour", 8, true, 500, Button("Fine", 510, 300)));
        Assert.That(Behind(Button("Bold", 10, 10), character, list), Is.EqualTo(new (string, string?)[] { ("Bold", "Pick a colour"), ("Colour", "Pick a colour"), ("Fine", null), ("Red", null) }));
        Assert.That(ControlTree.Read(Window(character), 100, Screen, [9, 8, 7, 1]).Dialogs.Select(d => (d.Name, d.Blocks)), Is.EqualTo(new[] { ("Character", true), ("Pick a colour", true) }));

        Assert.That(Behind(Button("Bold", 10, 10), Dialog("Find", 7, false, 100, Button("Next", 110, 110))), Is.EqualTo(new (string, string?)[] { ("Bold", null), ("Next", null) }));
        Assert.That(Behind(Button("Bold", 10, 10), Dialog("Cookies", 0, true, 100, Button("Accept", 110, 110))), Is.EqualTo(new (string, string?)[] { ("Accept", null), ("Bold", null) }));
    }

    [Test]
    public void ADialogDoesNotLieOverTheTitleBarItIsIn()
    {
        var dialog = new ControlNode { Type = UiaType.Pane, Name = "Format Cells", IsDialog = true, Box = new RectD(0, 0, 1000, 700) };
        var r = Read(N(UiaType.TitleBar, "Format Cells", 0, 0, 1000, 30, Button("Close", 950, 2, 40)), With(dialog, Button("OK", 500, 650)));
        Assert.That(Get(r, "Close").IsCovered, Is.False);
        Assert.That(Get(r, "OK").InPopup, Is.True);
    }

    [Test]
    public void WhenNotAllFits_TheOpenMenuStays()
    {
        var many = Enumerable.Range(0, 30).Select(i => Button($"B{i}", 500 + i % 5 * 90, 10 + i / 5 * 40)).ToList();
        many.Add(N(UiaType.Menu, "", 0, 40, 200, 300, N(UiaType.MenuItem, "Save", 0, 45, 200)));
        var r = ControlTree.Read(Window([.. many]), 5, Screen);
        Assert.That(r.Controls, Has.Count.EqualTo(5));
        Assert.That(Titles(r), Does.Contain("Save"));
    }

    // ---------------- drop-downs and buttons with a menu ----------------

    private static ControlNode DropDown(bool isOpen) => With(
        new ControlNode { Type = UiaType.ComboBox, Name = "Size", Value = "Medium", IsExpanded = isOpen, Box = new RectD(10, 50, 100, 24) },
        N(UiaType.List, "", 10, 74, 100, 60, N(UiaType.ListItem, "Small", 10, 76, 100, 20), N(UiaType.ListItem, "Medium", 10, 98, 100, 20)), Button("Open", 90, 50, 20));

    [Test]
    public void AClosedDropDownIsOneControl()
    {
        var r = Read(DropDown(false));
        Assert.That(r.Controls.Select(c => c.Snapshot).Single() is { Role: "ComboBox", Title: "Size", Value: "Medium", IsExpanded: false }, Is.True);
    }

    [Test]
    public void AnOpenOneHasItsOptionsInAPopup()
    {
        var r = Read(DropDown(true), Button("Under it", 20, 78, 60));
        Assert.That(Get(r, "Small").InPopup, Is.True);
        Assert.That(Get(r, "Under it").IsCovered, Is.True);
        Assert.That(Titles(r), Has.No.Member("Open"));
    }

    // The font dialog of Notepad.
    [Test]
    public void AListThatIsAlwaysShownIsRead()
    {
        var fonts = With(new ControlNode { Type = UiaType.ComboBox, Name = "Font:", IsExpanded = false, Box = new RectD(10, 50, 170, 180) },
            Field("Font:", "Consolas", 12, 52), N(UiaType.List, "Font:", 10, 74, 170, 150, N(UiaType.ListItem, "Consolas", 12, 76, 160, 20), N(UiaType.ListItem, "Corbel", 12, 96, 160, 20)));
        var r = Read(fonts);
        Assert.That(Titles(r), Is.EqualTo(new[] { "Font:", "Consolas", "Corbel" }));
        Assert.That(r.Controls.Any(c => c.Snapshot.InPopup), Is.False);
    }

    [Test]
    public void AButtonThatSaysItIsOpenWithNothingOpenIsNot()
    {
        var brushes = new ControlNode { Type = UiaType.SplitButton, Name = "Brushes", IsExpanded = true, CanInvoke = true, Box = new RectD(10, 10, 46, 38) };
        Assert.That(Get(Read(brushes), "Brushes").IsExpanded, Is.Null);
    }

    [Test]
    public void TheArrowBesideAButtonGetsANameOfItsOwn()
    {
        var r = Read(N(UiaType.Group, "", 10, 10, 60, 60, N(UiaType.SplitButton, "Paste", 10, 10, 42, 38), N(UiaType.SplitButton, "Paste", 10, 48, 42, 20)));
        Assert.That(Titles(r), Is.EqualTo(new[] { "Paste", "Paste options" }));
    }

    // ---------------- names and values ----------------

    [Test]
    public void AFieldIsCalledByItsLabelAndNotByWhatIsInIt()
    {
        var r = Read(N(UiaType.Text, "Font Size", 10, 50, 60), Field("12 pt", "12 pt", 80, 50));
        Assert.That(r.Controls.Select(c => c.Snapshot).Single() is { Role: "Edit", Title: "Font Size", Value: "12 pt" }, Is.True);
    }

    // The name box of LibreOffice: the drop-down is called "A1" as well, and "D4" a moment later.
    [Test]
    public void ADropDownCalledByItsValueGivesNoNameEither()
    {
        var box = With(new ControlNode { Type = UiaType.ComboBox, Name = "A1", Box = new RectD(10, 50, 100, 24) }, new ControlNode { Type = UiaType.Edit, Name = "A1", Value = "A1", IsReadOnly = false, Box = new RectD(12, 52, 80, 20) });
        Assert.That(Read(box).Controls.Select(c => c.Snapshot).Single() is { Role: "Edit", Title: "", Value: "A1" }, Is.True);
    }

    [Test]
    public void ARowTellsWhatIsInIt()
    {
        var row = N(UiaType.ListItem, "report", 10, 50, 600, 24,
            new ControlNode { Type = UiaType.Edit, Name = "Name", Value = "report", IsReadOnly = true, Box = new RectD(10, 50, 100, 24) },
            new ControlNode { Type = UiaType.Edit, Name = "Date modified", Value = "\u200E12/\u200E24/\u200E2026", IsReadOnly = true, Box = new RectD(200, 50, 100, 24) },
            new ControlNode { Type = UiaType.Edit, Name = "Size", Value = "3 KB", IsReadOnly = true, Box = new RectD(400, 50, 100, 24) });
        Assert.That(Read(row).Controls.Select(c => c.Snapshot).Single() is { Role: "ListItem", Title: "report", Value: "12/24/2026 | 3 KB" }, Is.True);
    }

    /// <summary>As Edge tells it. One box of a week has no text of its own, and an empty one is a zero all the same.</summary>
    [TestCase("0", 0, "--", false, null, null, Description = "it only says that it is empty")]
    [TestCase("0", 0, "yyyy", false, null, "yyyy")]
    [TestCase("07", 7, "--", false, "07", null)]
    [TestCase("00", 0, "--", false, "00", null, Description = "a zero of its own")]
    [TestCase("", 0, "", true, null, null, Description = "a number field with nothing in it")]
    [TestCase("", 0, "0.00", true, null, "0.00")]
    [TestCase("0", 0, "0.00", true, "0", null)]
    [TestCase("0", 0, "Children", false, "0", null, Description = "a counter with a tooltip")]
    [TestCase(null, 2.5, "", false, "2.5", null, Description = "the field of a program")]
    public void ANumberFieldTellsWhatItHoldsAndWhatItAsksFor(string? value, double number, string help, bool hasText, string? holds, string? asksFor)
    {
        ControlNode Box() => new() { Type = UiaType.Spinner, Name = "Week", Value = value, Number = number, HelpText = help, HasText = hasText, CanFocus = true, Box = new RectD(10, 50, 40, 18), Key = "box" };
        Tells(Get(Read(Box()), "Week"));
        Tells(ControlTree.ReadAgain(Box(), Get(Read(Box()), "Week") with { Value = "11" })!); // asked by itself

        void Tells(AXNodeSnapshot told)
        {
            Assert.That(told.Value, Is.EqualTo(holds));
            Assert.That(told.CompactLine(), asksFor is null ? Does.Not.Contain("hint=") : Does.Contain($"hint=\"{asksFor}\""));
        }
    }

    [Test]
    public void AnEmptyFieldTellsWhatItShowsInGreyAndNeverAsItsValue()
    {
        ControlNode Field(string name, string? value, string help) =>
            new() { Type = UiaType.Edit, Name = name, Value = value, HelpText = help, CanFocus = true, IsReadOnly = false, Box = new RectD(10, 50, 200, 24), Key = "field" };
        Assert.That(Get(Read(Field("Arrival", "", "dd/mm/yyyy")), "Arrival") is { Value: null, Hint: "dd/mm/yyyy" }, Is.True);
        Assert.That(Get(Read(Field("Arrival", "05/07/2027", "dd/mm/yyyy")), "Arrival").CompactLine(), Does.Contain("val=\"05/07/2027\"").And.Not.Contain("hint="));
        Assert.That(Get(Read(Field("", "", "Search or type an address")), "Search or type an address").Hint, Is.Null, "it is called by it already");
        Assert.That(Read(Field("PIN", "", "Four digits")).Controls.Single().Snapshot is { Title: SensitiveFields.Title, Hint: null }, Is.True, "nothing is told about a secret one");
    }

    [Test]
    public void SwitchesAndNumbersTellHowTheyStand()
    {
        var r = Read(new ControlNode { Type = UiaType.CheckBox, Name = "News", IsOn = true, Box = new RectD(10, 10, 20, 20) },
            new ControlNode { Type = UiaType.RadioButton, Name = "Post", IsSelected = false, Box = new RectD(10, 40, 20, 20) },
            With(new ControlNode { Type = UiaType.Slider, Name = "Volume", Number = 30, Box = new RectD(10, 70, 200, 20) }, Button("Page right", 120, 70, 80)));
        Assert.That(r.Controls.Select(c => (c.Snapshot.Title, c.Snapshot.Value)), Is.EqualTo(new[] { ("News", "on"), ("Post", "off"), ("Volume", "30") }));
    }

    [Test]
    public void AButtonWithAGlyphIsCalledByItsTooltip()
    {
        var glyph = new ControlNode { Type = UiaType.Button, Name = "\uE713", HelpText = "Settings\r\nChange how it looks", Box = new RectD(10, 10, 30, 30) };
        Assert.That(Titles(Read(glyph)), Is.EqualTo(new[] { "Settings" }));
    }

    [Test]
    public void WhatIsToldTwiceIsListedOnce()
    {
        var r = Read(N(UiaType.Pane, "", 0, 0, 500, 100, Button("Go", 10, 10), Button("Go", 11, 10)), Button("Go", 300, 10));
        Assert.That(Titles(r), Is.EqualTo(new[] { "Go", "Go" }));
    }

    // ---------------- a web page ----------------

    [Test]
    public void OnAPageOnlyWhatCanBeSeenOfAControlCounts()
    {
        var page = With(new ControlNode { Type = UiaType.Document, Name = "Order", Value = "https://example.com/order", Box = new RectD(0, 100, 1000, 600) },
            N(UiaType.Hyperlink, "Half out", 10, 690, 100, 40), N(UiaType.ListItem, "Only words", 10, 200, 100, 20), Button("Buy", 10, 300));
        var r = Read(Button("Back", 5, 50), page);
        Assert.That(r.Page?.Name, Is.EqualTo("Order"));
        Assert.That(r.PageHasContent, Is.True);
        Assert.That(Get(r, "Half out") is { Y: 690, H: 10 }, Is.True);
        Assert.That(Get(r, "Only words").Role, Is.EqualTo("Text"));
    }

    [Test]
    public void WhatIsOutsideThePictureComesTheNearestFirst()
    {
        ControlNode[] hidden =
        [
            Button("Third", 10, 1500), Button("First", 10, 800), N(UiaType.Text, "Words", 10, 820), Button("Second", 10, 900),
            Button("Far above", 10, -900), Button("Above", 10, 20), Button("Higher", 10, -40), Button("Skip to the content", -5000, 60), Button("Closed menu", 10, 400)
        ];
        var found = ControlTree.OutsideView(hidden, new RectD(0, 100, 1000, 600), 2, 2);
        Assert.That(found.Select(b => (b.Snapshot.Title, b.Snapshot.IsAbove)), Is.EqualTo(new[] { ("First", false), ("Second", false), ("Above", true), ("Higher", true) }));
        Assert.That(found.Select(b => b.Snapshot.Id), Is.Unique);
    }

    [Test]
    public void AControlThatIsGoneFromTheScreenIsGone()
    {
        var button = Button("Go", 10, 10);
        var before = Read(button).Controls[0].Snapshot;
        Assert.That(ControlTree.ReadAgain(button, before), Is.EqualTo(before));
        Assert.That(ControlTree.ReadAgain(new ControlNode { Type = UiaType.Button, Name = "Go", Box = new RectD(10, 10, 80, 24), IsOffscreen = true }, before), Is.Null);
    }

    // ---------------- sheets ----------------

    [Test]
    public void CellsAreToldAsASheet()
    {
        var table = N(UiaType.DataGrid, "Sales", 0, 100, 900, 500);
        for (int row = 1; row <= 3; row++)
            for (int column = 0; column < 4; column++)
                table.Add(new ControlNode { Type = UiaType.DataItem, Name = $"{(char)('A' + column)}{row}", Value = column == 0 ? $"line {row}" : "", Box = new RectD(column * 80, 100 + row * 20, 80, 20) });
        var root = Window(Field("Name Box", "$B$2:$C$3", 10, 60), table);
        var r = ControlTree.Read(root, 100, Screen);
        Assert.That(r.Cells, Has.Count.EqualTo(12));
        Assert.That(Titles(r), Is.EqualTo(new[] { "Name Box" }));
        string sheet = ControlTree.Sheet("Sales", r.Cells, CellAddress.Chosen(ControlTree.NameBox(root, table)?.Value))!;
        Assert.That(sheet, Does.StartWith("Sales, cells A1 to D3 on screen, B2:C3 selected").And.EndWith("1: A=line 1\n2: A=line 2\n3: A=line 3"));
    }

    [TestCase("B4", "B4")]
    [TestCase(" $b$4 ", "B4")]
    [TestCase("B4:C9", "B4:C9")]
    [TestCase("SUM", null)]
    [TestCase("12:30", null)]
    [TestCase("", null)]
    public void TellsWhichCellsAreChosen(string says, string? cells) => Assert.That(CellAddress.Chosen(says), Is.EqualTo(cells));

    [TestCase("file:///C:/bench/my%20list.ods - LibreOffice Spreadsheets", "my list.ods")]
    [TestCase("my list.ods - LibreOffice Calc", null)]
    public void ADocumentCalledByItsAddressTellsItsFile(string name, string? file) => Assert.That(ControlTree.FileIn(name)?.Split('/', '\\')[^1], Is.EqualTo(file));

    // ---------------- menus ----------------

    [TestCase("&New\tCtrl+N", "New", "ctrl+n")]
    [TestCase("Save &As...\tCtrl+Shift+S", "Save As...", "ctrl+shift+s")]
    [TestCase("Find && Replace", "Find & Replace", null)]
    [TestCase("ファイル(&F)", "ファイル", null)]
    [TestCase("Zoom &In\tCtrl+Plus", "Zoom In", null)]
    [TestCase("&Undo\tCtrl+Z", "Undo", "ctrl+z")]
    [TestCase("&Help\tF1", "Help", "f1")]
    public void AnEntryOfAnOldMenuIsANameAndItsKeys(string text, string name, string? keys) => Assert.That(MenuText.Split(text), Is.EqualTo((name, keys)));

    [TestCase("Settings Ctrl+,", "Settings")]
    [TestCase("Save As... Ctrl+Shift+S", "Save As...")]
    [TestCase("Open Folder... Ctrl+K Ctrl+O", "Open Folder...")]
    [TestCase("Save All Ctrl+K S", "Save All")]
    [TestCase("New File... Ctrl+Alt+Windows+N", "New File...")]
    [TestCase("Zoom In Ctrl++", "Zoom In")]
    [TestCase("Speichern Strg+S", "Speichern")]
    [TestCase("Rename... F2", "Rename...")]
    [TestCase("Go Back Alt+LeftArrow", "Go Back")]
    [TestCase("Open With C++", "Open With C++")]
    [TestCase("Notes+Tasks", "Notes+Tasks")]
    [TestCase("Show Notes+Tasks", "Show Notes+Tasks")]
    [TestCase("Ctrl+S", "Ctrl+S")]
    [TestCase("F2", "F2")]
    public void ACommandIsCalledWithoutItsKeys(string shown, string name)
    {
        Assert.That(MenuText.WithoutKeys(shown), Is.EqualTo(name));
        var r = Read(N(UiaType.MenuItem, shown, 10, 40, 200), Button(shown, 10, 90, 200));
        Assert.That(Titles(r), Is.EqualTo(new[] { name, shown }), "only what is in a menu");
    }

    // A letter alone is only the underlined one of the open menu.
    [TestCase("S", null)]
    [TestCase("Alt+F", null)]
    [TestCase("Shift+S", null)]
    [TestCase("Alt+F4", "alt+f4")]
    [TestCase("Shift+Ctrl+Del", "ctrl+shift+delete")]
    [TestCase("Ctrl+=", "ctrl+=")]
    [TestCase("Strg+S", null)]
    [TestCase("F25", null)]
    [TestCase(null, null)]
    public void OnlyKeysThatCanBePressedAreAShortcut(string? shown, string? keys) => Assert.That(MenuText.Shortcut(shown), Is.EqualTo(keys));

    // ---------------- the look at the pixels ----------------

    [Test]
    public void WhatMovesInAPlaceThatIsLeftOutIsNotSeen()
    {
        const int width = 640, height = 480;
        byte[] before = new byte[width * height * 4], after = new byte[width * height * 4];
        Paint(after, 100, 100, 60, 60);
        Paint(after, 500, 400, 40, 40);
        RectD bounds = new(0, 0, width, height), own = new(90, 90, 80, 80);
        var all = Print(after, null).MovedSince(Print(before, null));
        var rest = Print(after, [own]).MovedSince(Print(before, [own]));
        Assert.That(all.Any(own.Intersects), Is.True);
        Assert.That(rest, Is.Not.Empty);
        Assert.That(rest.Any(own.Intersects), Is.False);

        ScreenPrint Print(byte[] pixels, IReadOnlyList<RectD>? leftOut) => ScreenPrint.Of(pixels, width, height, width * 4, bounds, leftOut)!;
        static void Paint(byte[] pixels, int x, int y, int w, int h)
        {
            for (int row = y; row < y + h; row++) Array.Fill(pixels, (byte)255, (row * width + x) * 4, w * 4);
        }
    }

    // ---------------- lists that are open, and what is in them out of view ----------------

    private static ControlNode Entry(string name, double y, bool seen = true, int type = UiaType.ListItem) =>
        new() { Type = type, Name = name, IsSelected = false, IsOffscreen = !seen, Box = seen ? new RectD(10, y, 100, 20) : null, Key = $"entry/{name}" };

    [Test]
    public void AnOpenDropDownIsAListOneCanScrollIn()
    {
        var size = With(new ControlNode { Type = UiaType.ComboBox, Name = "Size", IsExpanded = true, Box = new RectD(10, 50, 100, 24), Key = "size" },
            N(UiaType.List, "", 10, 74, 100, 40, Entry("Small", 74), Entry("Medium", 94), Entry("Large", 114, seen: false)));
        Assert.That(Read(Button("Pay", 300, 50), size).OpenLists, Is.EqualTo(new[] { size }));
    }

    [Test]
    public void AListInADialogHasNotBeenOpened()
    {
        var dialog = With(new ControlNode { Type = UiaType.Window, Name = "Save as", IsDialog = true, Box = new RectD(0, 40, 400, 300), Key = "dialog" },
            N(UiaType.List, "Items", 10, 74, 100, 40, Entry("a.txt", 74), Entry("b.txt", 94), Entry("z.txt", 900, seen: false)), Button("Save", 300, 300));
        Assert.That(Read(Button("Pay", 500, 50), dialog).OpenLists, Is.Empty);
    }

    [Test]
    public void AMenuThatIsOpenIsAListOneCanScrollIn()
    {
        var menu = N(UiaType.Menu, "Bookmarks", 10, 74, 100, 40, Entry("News", 74, type: UiaType.MenuItem), Entry("Weather", 94, type: UiaType.MenuItem));
        Assert.That(Read(Button("Pay", 300, 50), menu).OpenLists, Is.EqualTo(new[] { menu }));
    }

    [Test]
    public void TheEntriesOfAListAreInItsGroupsToo_AndNotInItsSubmenus()
    {
        var list = N(UiaType.List, "", 10, 74, 100, 40,
            N(UiaType.Group, "Slow", 10, 74, 100, 40, Entry("Letter", 74), Entry("Parcel", 0, seen: false)),
            With(Entry("More", 94, type: UiaType.MenuItem), Entry("Inside", 94, type: UiaType.MenuItem)), Button("Close", 10, 120));
        Assert.That(ControlTree.EntriesOf(list).Select(e => e.Name), Is.EqualTo(new[] { "Letter", "Parcel", "More" }));
    }

    [Test]
    public void AnEntryOutOfViewHasThePlaceOfItsList()
    {
        var all = ControlTree.Unseen([Entry("Large", 0, seen: false), new ControlNode { Type = UiaType.ListItem, Name = "Drone", IsEnabled = false, Key = "drone" }, Entry("", 0, seen: false)], new RectD(10, 50, 100, 24));
        Assert.That(all.Select(a => a.Snapshot), Has.All.Matches<AXNodeSnapshot>(n => n is { IsOutOfView: true, InPopup: true, Role: "ListItem", Key: not null } && n.Frame == new RectD(10, 50, 100, 24)));
        Assert.That(all.Select(a => (a.Snapshot.Title, a.Snapshot.CanBeUsed)), Is.EqualTo(new[] { ("Large", true), ("Drone", false) }));
    }

    /// <summary>What Edge says: the entries are below the drop-down, and the window with the list has nothing in it.</summary>
    private static ControlReading PageWithOpenList(int entries, double listHeight)
    {
        var country = new ControlNode { Type = UiaType.ComboBox, Name = "Country", Value = "Entry 1", IsExpanded = true, Box = new RectD(88, 104, 102, 19), Key = "country" };
        for (int i = 0; i < entries; i++) country.Add(new ControlNode { Type = UiaType.ListItem, Name = $"Entry {i + 1}", IsSelected = i == 0, IsOffscreen = 128 + i * 24 > 700, Box = new RectD(89, 128 + i * 24, 82, 24), Key = $"entry/{i}" });
        var page = With(new ControlNode { Type = UiaType.Document, Name = "Shop", Value = "https://shop.example/", Box = new RectD(0, 80, 1000, 600), Key = "page" }, country, Button("Under it", 90, 140, 60), Button("Pay", 500, 140));
        var list = new ControlNode { Type = UiaType.Pane, Name = "", Window = 77, Box = new RectD(88, 127, 101, listHeight), Key = "list" };
        return Read(N(UiaType.Pane, "Browser", 0, 0, 1000, 700, page, list));
    }

    [Test]
    public void EntriesOfAPagesListThatAllShowHaveTheirPlaces()
    {
        var r = PageWithOpenList(entries: 3, listHeight: 74);
        Assert.That(Get(r, "Entry 3") is { InPopup: true, Frame.Top: 176 }, Is.True);
        Assert.That(Get(r, "Under it").IsCovered, Is.True);
    }

    [Test]
    public void EntriesOfAPagesListThatScrollsHaveNoPlace()
    {
        var r = PageWithOpenList(entries: 61, listHeight: 482);
        Assert.That(Titles(r).Where(t => t.StartsWith("Entry", StringComparison.Ordinal)), Is.Empty);
        Assert.That(r.OpenLists.Select(l => l.Name), Is.EqualTo(new[] { "Country" }));
        Assert.That(Get(r, "Under it").IsCovered, Is.True);
        Assert.That(Get(r, "Pay").IsCovered, Is.False);
        Assert.That(Get(r, "Country") is { IsExpanded: true, IsCovered: false }, Is.True);
    }

    /// <summary>A combo box of WinForms: it never says whether it is open. The field with the same words beside it is another one.</summary>
    [Test]
    public void ADropDownThatDoesNotSayItIsOpen_IsOpenWhenItsListShows()
    {
        ControlNode Paper(params ControlNode[] list) => With(new ControlNode { Type = UiaType.ComboBox, Name = "Paper", Value = "A4", Box = new RectD(300, 50, 200, 21), Key = "paper" }, list);
        Assert.That(Get(Read(Paper(N(UiaType.List, "Paper", 300, 71, 200, 60, N(UiaType.ListItem, "A4", 301, 72, 180, 14), N(UiaType.ListItem, "A5", 301, 86, 180, 14)))), "Paper").IsExpanded, Is.True);
        Assert.That(Get(Read(Paper()), "Paper").IsExpanded, Is.Null);
    }

    /// <summary>What WPF says: the entries that are out of view are not in the tree, but their words are, far below the list.</summary>
    [Test]
    public void WordsOfEntriesOutOfViewAreNotOnScreen()
    {
        var paper = With(new ControlNode { Type = UiaType.ComboBox, Name = "Paper", IsExpanded = true, Box = new RectD(300, 50, 200, 22), Key = "paper" },
            N(UiaType.Text, "Chosen now", 305, 52, 60, 16),
            N(UiaType.ListItem, "Entry 1", 300, 74, 180, 20, N(UiaType.Text, "Entry 1", 305, 76, 43, 16)), N(UiaType.ListItem, "Entry 2", 300, 94, 180, 20),
            N(UiaType.Text, "Entry 3", 305, 116, 43, 16), N(UiaType.Text, "Entry 30", 305, 656, 43, 16));
        Assert.That(Titles(Read(paper)).Where(t => t.StartsWith("Entry", StringComparison.Ordinal)), Is.EqualTo(new[] { "Entry 1", "Entry 2" }));

        var list = N(UiaType.List, "Files", 10, 50, 200, 60, N(UiaType.ListItem, "a.txt", 10, 50, 200, 20), N(UiaType.Text, "z.txt", 12, 400, 60, 16));
        Assert.That(Titles(Read(list)), Has.Member("a.txt").And.No.Member("z.txt"));
    }

    /// <summary>In WPF the entries have other numbers in the window that shows the list, and their words have the same.</summary>
    [Test]
    public void AListThatIsToldTwiceCountsOnce()
    {
        ControlNode Words(string text, double y) => new() { Type = UiaType.Text, Name = text, Box = new RectD(305, y, 43, 16), Key = "words/" + text };
        ControlNode Item(string text, double y, string key, params ControlNode[] inside) => With(new ControlNode { Type = UiaType.ListItem, Name = text, Box = new RectD(300, y, 180, 20), Key = key + text }, inside);
        var paper = With(new ControlNode { Type = UiaType.ComboBox, Name = "Paper", IsExpanded = true, Box = new RectD(300, 50, 200, 22), Key = "paper" }, Item("Entry 1", 74, "a", Words("Entry 1", 76)), Words("Entry 30", 656));
        var popup = With(new ControlNode { Type = UiaType.Window, Name = "", Window = 5, Box = new RectD(300, 72, 200, 60), Key = "popup" }, Item("Entry 1", 74, "b", Words("Entry 1", 76)), Words("Entry 30", 656));
        var r = ControlTree.Read(Window(popup, paper, Button("Under it", 310, 80)), 100, Screen, [5, 1]);
        Assert.That(Titles(r).Count(t => t.StartsWith("Entry", StringComparison.Ordinal)), Is.EqualTo(1));
        Assert.That(r.OpenLists.Select(l => l.Name), Is.EqualTo(new[] { "Paper" }));
        Assert.That(Get(r, "Under it").IsCovered, Is.True);
    }

    /// <summary>The sort dialog of LibreOffice: the value stood at a field that nobody can write in, and the model typed there.</summary>
    [Test]
    public void ADropDownWithAFieldThatOnlyShowsItsValueIsOneControl()
    {
        ControlNode Column(bool isReadOnly) => With(new ControlNode { Type = UiaType.ComboBox, Name = "Column", Box = new RectD(624, 196, 159, 23), Key = "column" },
            new ControlNode { Type = UiaType.Edit, Name = "Column", Value = "Name", IsReadOnly = isReadOnly, Box = new RectD(624, 196, 159, 23), Key = "shown" });
        Assert.That(Read(Column(isReadOnly: true)).Controls.Select(c => c.Snapshot).Single() is { Role: "ComboBox", Title: "Column", Value: "Name" }, Is.True);
        Assert.That(Read(Column(isReadOnly: false)).Controls.Select(c => c.Snapshot).Single() is { Role: "Edit", Title: "Column", Value: "Name" }, Is.True);
    }
}
