using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The commands in an app's menus: what the model is told, and which one a name means.</summary>
public class MenuCommandTests
{
    private static MenuCommand C(string path, string? keys = null, bool enabled = true) => new(path.Split(" > "), enabled, keys);

    private static readonly MenuCommand[] Writer =
    [
        C("File"), C("File > New"), C("File > New > Text Document", "ctrl+n"), C("File > New > Spreadsheet"),
        C("File > Open…", "ctrl+o"), C("File > Save As…", "ctrl+shift+s"), C("File > Recent Documents"), C("File > Recent Documents > report.odt"),
        C("File > Export"), C("File > Export > PDF…"), C("File > Print…", "ctrl+p"),
        C("Edit"), C("Edit > Paste", "ctrl+v", enabled: false), C("Edit > Select All", "ctrl+a"),
        C("View"), C("View > Show/Hide Rulers"),
        C("Format"), C("Format > Paragraph…"), C("Format > Spacing"), C("Format > Spacing > Line Spacing: 1.5"), C("Format > Lists"), C("Format > Lists > More"), C("Format > Lists > More > Restart Numbering"),
        C("Window"), C("Window > notes.odt - Writer"), C("Window > New Window")
    ];

    [Test]
    public void TheModelGetsOneLineForEachMenu()
    {
        Assert.That(MenuCommand.Text(Writer, ["notes.odt - Writer"]), Is.EqualTo("""
            File: New > Text Document ctrl+n; New > Spreadsheet; Open… ctrl+o; Save As… ctrl+shift+s; Export > PDF…; Print… ctrl+p
            Edit: Select All ctrl+a
            View: Show/Hide Rulers
            Format: Paragraph…; Spacing > Line Spacing: 1.5
            Window: New Window
            """.ReplaceLineEndings("\n")));
        Assert.That(MenuCommand.Text([]), Is.Null);
        Assert.That(MenuCommand.Text([C("File")]), Is.Null);
    }

    [Test]
    public void WhatIsSwitchedOnIsTold()
    {
        MenuCommand[] view = [C("View"), C("View > Rulers", "ctrl+r") with { IsOn = true }, C("View > Status Bar")];
        Assert.That(MenuCommand.Text(view), Is.EqualTo("View: Rulers (on) ctrl+r; Status Bar"));
        Assert.That(MenuCommand.Find("View > Rulers", view).Index, Is.EqualTo(1));
    }

    [Test]
    public void WhenNotAllFits_WhatIsRightInAMenuAndHasKeysComesFirst()
    {
        string text = MenuCommand.Text(Writer, limit: 90)!;
        Assert.That(text.Length, Is.LessThanOrEqualTo(90));
        Assert.That(text, Does.Contain("Open… ctrl+o").And.Contain("Print… ctrl+p").And.Contain("Select All ctrl+a").And.Not.Contain("Spreadsheet").And.Not.Contain("Rulers"));
    }

    [TestCase("report.odt", false)]
    [TestCase("my plan.odt - Writer", false)]
    [TestCase("3: holiday.png-1.0", false)]
    [TestCase("~/notes", false)]
    [TestCase("/home/anna/list", false)]
    [TestCase("https://example.com", false)]
    [TestCase("Save As…", true)]
    [TestCase("Line Spacing: 1.5", true)]
    [TestCase("Export as .csv", true)]
    [TestCase("100%", true)]
    public void FilesAndAddressesAreNoCommands(string name, bool isCommand) =>
        Assert.That(MenuCommand.Text([C("File"), C($"File > {name}")]) is not null, Is.EqualTo(isCommand));

    [TestCase("Paragraph", "Format > Paragraph…")]
    [TestCase("Format > Paragraph…", "Format > Paragraph…")]
    [TestCase("file → export → pdf", "File > Export > PDF…")]
    [TestCase("File > PDF", "File > Export > PDF…")]
    [TestCase("File/Export/PDF", "File > Export > PDF…")]
    [TestCase("Show/Hide Rulers", "View > Show/Hide Rulers")]
    [TestCase("save as", "File > Save As…")]
    [TestCase("File > New > Text Document ctrl+n", "File > New > Text Document")]
    [TestCase("Print… ctrl+p", "File > Print…")]
    [TestCase("Edit > Paragraph", "Format > Paragraph…", Description = "the right item under the wrong menu")]
    [TestCase("Writer > File > Print", "File > Print…", Description = "behind the app's name")]
    public void ACommandIsFoundByItsNameOrTheWayToIt(string asked, string path)
    {
        var (index, problem) = MenuCommand.Find(asked, Writer);
        Assert.That(problem, Is.Null);
        Assert.That(Writer[index].FullPath, Is.EqualTo(path));
    }

    [TestCase("Save", "There is: 'File > Save As…'")]
    [TestCase("Edit > Paste", "greyed out")]
    [TestCase("Edit > Paragraf", "no menu command is called 'Edit > Paragraf'")]
    [TestCase("Export > Paste", "greyed out")]
    [TestCase("Turn into a boat", "no menu command is called 'Turn into a boat', so none was chosen")]
    [TestCase(" > ", "missing `target`")]
    public void AnotherOneIsNeverChosenInItsPlace(string asked, string why)
    {
        var (index, problem) = MenuCommand.Find(asked, Writer);
        Assert.That(index, Is.EqualTo(-1));
        Assert.That(problem, Does.Contain(why));
    }

    [Test]
    public void OfTwoWithOneName_TheMenuDecides()
    {
        MenuCommand[] menus = [C("Row"), C("Row > Insert"), C("Column"), C("Column > Insert"), C("Column > Delete", enabled: false), C("Row > Delete")];
        Assert.That(MenuCommand.Find("Insert", menus).Problem, Does.StartWith("2 menu commands are called 'Insert': 'Row > Insert', 'Column > Insert'"));
        Assert.That(MenuCommand.Find("Column > Insert", menus).Index, Is.EqualTo(3));
        Assert.That(MenuCommand.Find("Table > Insert", menus).Index, Is.EqualTo(-1), "two have that name, and the menu is neither");
        Assert.That(MenuCommand.Find("Delete", menus).Index, Is.EqualTo(5), "the only one that can be used");
    }

    [Test]
    public void TheNameOfTheAppIsNoCommand()
    {
        MenuCommand[] menus = [C("Writer > Settings…"), C("File > New", enabled: false), C("File > Print…")];
        var (index, why) = MenuCommand.Find("Writer", menus, "Writer");
        Assert.That(index, Is.EqualTo(-1), "it is no command");
        Assert.That(why, Is.EqualTo("'Writer' is the app and no menu command, so none was chosen. Put the command in `target`, with its menu, as in 'File > Print…'"));
        Assert.That(MenuCommand.Find("Writer", [.. menus, C("Help > Writer")], "Writer").Index, Is.EqualTo(3), "one that is called like the app is one");
        Assert.That(MenuCommand.Find("Writer", menus, "Mail").Problem, Does.Contain("Settings…"), "it is a menu");
    }

    [Test]
    public void AMenuItselfIsNamedWithWhatIsInIt()
    {
        var (index, problem) = MenuCommand.Find("Spacing", Writer);
        Assert.That(index == -1 || Writer[index].FullPath == "Format > Spacing", problem);
    }
}
