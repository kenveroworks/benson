using Benson.Core.Accessibility;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

public class ControlListTests
{
    private static AXNodeSnapshot At(string role, string name, int x, int y, int w, int h = 16) => new(0, role, name, null, x, y, w, h);

    // Places as in the settings of a real program: the names stand in one column, the fields in another.
    private static readonly AXNodeSnapshot[] Settings =
    [
        At("Text", "Force window style:", 100, 100, 80), At("ComboBox", "", 300, 98, 150, 20),
        At("Text", "Raise the window:", 100, 130, 120), At("ComboBox", "", 300, 128, 150, 20), At("ComboBox", "", 460, 128, 60, 20),
        At("CheckBox", "Resize", 100, 160, 90), At("Edit", "", 300, 158, 150, 20),
        At("Text", "Folder", 100, 200, 60), At("Edit", "", 104, 220, 200, 24),
        At("Text", "Notes", 100, 420, 60), At("Edit", "", 300, 300, 400, 250)
    ];

    [TestCase(1, "Force window style:")]
    [TestCase(3, "Raise the window:")]
    [TestCase(4, null, Description = "another field stands in between")]
    [TestCase(6, null, Description = "what stands there is a control of its own")]
    [TestCase(8, "Folder", Description = "right above it")]
    [TestCase(10, null, Description = "a page to write on")]
    public void AFieldWithoutANameIsCalledByTheWordsNextToIt(int field, string? name) => Assert.That(LabelBeside.Of(Settings[field], Settings), Is.EqualTo(name));

    [TestCase(100, 204, 80, 16, true, Description = "in front of it")]
    [TestCase(300, 180, 80, 16, true, Description = "above it")]
    [TestCase(300, 130, 80, 16, true, Description = "above it, with a hint in between")]
    [TestCase(290, 170, 200, 80, true, Description = "around it")]
    [TestCase(300, 90, 80, 16, false, Description = "too far above it")]
    [TestCase(300, 230, 80, 16, false, Description = "below it")]
    [TestCase(100, 180, 80, 16, false, Description = "above it, in another column")]
    [TestCase(470, 204, 80, 16, false, Description = "behind it")]
    public void WordsBelongToTheFieldTheyStandAt(int x, int y, int w, int h, bool isIts) =>
        Assert.That(LabelBeside.Belong(At("Text", "Width", x, y, w, h), At("Edit", "Width in centimetres", 300, 200, 150, 24)), Is.EqualTo(isIts));

    [Test]
    public void ABoxToTickHasItsWordsBehindIt() =>
        Assert.That(LabelBeside.Belong(At("Text", "Width", 330, 204, 80), At("CheckBox", "Width as in the picture", 300, 204, 20)), Is.True);

    private static string Fit(string all, int most) =>
        string.Join(" ", ControlList.Fit(all.Split(' '), most, c => (c.StartsWith('e') ? "Edit" : c.StartsWith('c') ? "ComboBox" : "Button", !c.EndsWith('-'), c.StartsWith('m'))));

    [TestCase("b1 b2- e3", 3, "b1 b2- e3", Description = "all of a short list, also what cannot be used now")]
    [TestCase("b1 b2- b3 b4 e5", 4, "b1 b3 b4 e5", Description = "what cannot be used now goes first")]
    [TestCase("b1 b2 b3 e4 c5", 3, "b1 e4 c5", Description = "a field that comes last stays")]
    [TestCase("e1- b2 b3 b4", 2, "e1- b2")]
    [TestCase("b1 e2 e3 m4 m5", 3, "e2 m4 m5", Description = "an open menu is what the next step is about")]
    public void AListThatIsTooLongLosesWhatThePictureShowsAnyway(string all, int most, string left) => Assert.That(Fit(all, most), Is.EqualTo(left));

    private static AccessibilitySnapshot Screen(params AXNodeSnapshot[] controls) =>
        new(7, "App", "app", "Window", new RectD(0, 0, 1000, 800), [.. controls.Select((n, i) => n with { Id = i + 1 })], []);

    [Test]
    public void ControlsThatDoNotFitAreToldByName()
    {
        var many = Enumerable.Range(1, 4).Select(i => At("Button", $"Tool {i}", i * 40, 20, 30)).ToList();
        many.AddRange([At("Button", "Tool 1", 40, 500, 30), At("Button", "Greyed out", 90, 500, 30) with { IsEnabled = false }, At("Button", "Font Color", 130, 500, 30), At("Button", "Font Color", 500, 500, 30),
            At("Button", "Behind the dialog", 200, 300, 60) with { IsCovered = true }, At("Text", "Only words", 10, 700, 90), At("Button", "…", 600, 500, 30)]);
        string all = Screen([.. many]).CompactPromptSummary();
        string cut = Screen([.. many]).CompactPromptSummary(lines: 4);
        Assert.That(all, Does.Contain("Button \"Font Color\" @(").And.Not.Contain("by name only"));
        Assert.That(cut.Split('\n')[1..].Select(l => l.Split('"')[1]).Take(4), Is.EqualTo(new[] { "Tool 1", "Tool 2", "Tool 3", "Tool 4" }));
        Assert.That(cut.Split('\n')[^1], Is.EqualTo("MORE CONTROLS IN THIS WINDOW, by name only (`press` finds them): 'Font Color'"));
    }

    [Test]
    public void ThePlaceOfTheWindowIsToldOnlyWithoutAPicture()
    {
        var screen = Screen(At("Button", "Save", 100, 200, 80));
        Assert.That(screen.CompactPromptSummary().Split('\n')[0].TrimEnd(), Does.EndWith("[0,0 1000x800]"));
        Assert.That(screen.CompactPromptSummary(imageLogicalBounds: new RectD(0, 0, 2000, 1600), imageEncodedSize: new SizeD(1000, 800)).Split('\n')[0].TrimEnd(), Does.EndWith("\"Window\""), "its pixels are not those of the picture");
    }
}
