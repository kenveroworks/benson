using System.Text.Json;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Runs the examples that the Mac's tests run too: <c>Tests/Shared/name-matching-cases.json</c>.</summary>
[TestFixture]
public sealed class NameMatchingTests
{
    private static JsonElement Cases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestCases", "name-matching-cases.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement;
    }

    [Test]
    public void EveryNameInTheSharedExamplesFitsAsWritten()
    {
        Assert.Multiple(() =>
        {
            foreach (var c in Cases().GetProperty("names").EnumerateArray())
            {
                string asked = c.GetProperty("asked").GetString()!, control = c.GetProperty("control").GetString()!;
                var fit = Enum.Parse<NameFit>(c.GetProperty("fit").GetString()!, ignoreCase: true);
                Assert.That(NameMatching.Fit(asked, control), Is.EqualTo(fit), $"\"{asked}\" for \"{control}\"");
            }
        });
    }

    [Test]
    public void EveryPressInTheSharedExamplesLandsAsWritten()
    {
        Assert.Multiple(() =>
        {
            foreach (var c in Cases().GetProperty("presses").EnumerateArray())
            {
                var nodes = c.GetProperty("controls").EnumerateArray().Select((n, i) => new AXNodeSnapshot(
                    i, n[0].GetString()!, n[1].GetString()!, n.GetArrayLength() > 6 ? n[6].GetString() : null,
                    n[2].GetInt32(), n[3].GetInt32(), n[4].GetInt32(), n[5].GetInt32(),
                    IsEnabled: n.GetArrayLength() > 7 && n[7].GetString() == "disabled" ? false : null)).ToList();
                string asked = c.GetProperty("asked").GetString()!, why = $"\"{asked}\": {c.GetProperty("why").GetString()}";
                var match = TargetResolver.BestMatch(
                    asked, nodes,
                    c.TryGetProperty("role", out var role) ? role.GetString() : null,
                    c.TryGetProperty("near", out var near) ? near.GetString() : null,
                    orLonger: c.GetProperty("seen").GetBoolean());
                int? press = c.GetProperty("press").ValueKind == JsonValueKind.Null ? null : c.GetProperty("press").GetInt32();
                Assert.That(match?.Node.Id, Is.EqualTo(press), why);
                if (c.TryGetProperty("tied", out var tied)) Assert.That(match?.Ties + 1, Is.EqualTo(tied.GetInt32()), why);
            }
        });
    }

    [Test]
    public void OfTwoRowsTheGreyedOutButtonAskedForDoesNotGiveWayToTheNextRow()
    {
        AXNodeSnapshot[] rows =
        [
            new(1, "Text", "report.pdf", null, 40, 100, 200, 20), new(2, "Button", "Delete", null, 600, 100, 80, 20, IsEnabled: false),
            new(3, "Text", "photo.jpg", null, 40, 140, 200, 20), new(4, "Button", "Delete", null, 600, 140, 80, 20)
        ];
        Assert.That(TargetResolver.BestMatch("Delete", rows, near: "report.pdf")!.Node.Id, Is.EqualTo(2));
        Assert.That(TargetResolver.BestMatch("Delete", rows)!.Node.Id, Is.EqualTo(4), "without a place, the one that can be pressed");
    }

    /// <summary>Some programs read the keys of a command out behind its name.</summary>
    [TestCase("Settings", "Settings Ctrl+Comma", NameFit.Part)]
    [TestCase("Keyboard Shortcuts", "Keyboard Shortcuts [Ctrl+K Ctrl+S]", NameFit.Part)]
    [TestCase("Save All", "Save All Ctrl+K S", NameFit.Part)]
    [TestCase("Einstellungen", "Einstellungen Strg+Komma", NameFit.Part)]
    [TestCase("Explorer", "Explorer (Ctrl+Shift+E)", NameFit.Part)]
    [TestCase("Settings Ctrl+Comma", "Settings Ctrl+Comma", NameFit.Same)]
    [TestCase("Save", "Save All Ctrl+K S", NameFit.Longer)]
    [TestCase("Notes", "Notes C++", NameFit.Longer)]
    [TestCase("Google", "Google+ Photos", NameFit.Longer)]
    [TestCase("Total", "Total A+B", NameFit.Longer)]
    public void TheKeysBehindANameAreNoPartOfIt(string asked, string name, NameFit fit) => Assert.That(NameMatching.Fit(asked, name), Is.EqualTo(fit));

    [TestCase("Line Color", 1)]
    [TestCase("Line color:", 2)]
    [TestCase("line color", null)]
    public void OfTwoNamesThatDifferInASignTheOneAsWrittenIsMeant(string name, int? id)
    {
        List<AXNodeSnapshot> buttons = [new(1, "Button", "Line Color", null, 0, 0, 80, 20), new(2, "Button", "Line color:", null, 0, 40, 80, 20)];
        var match = TargetResolver.BestMatch(name, buttons)!;
        Assert.That(match.Ties == 0 ? match.Node.Id : (int?)null, Is.EqualTo(id));
        var option = TargetResolver.OptionCalled(name, buttons)!;
        Assert.That(option.Ties == 0 ? option.Node.Id : (int?)null, Is.EqualTo(id));
    }

    [Test]
    public void AFailedPressCanSayWhatIsThereInstead()
    {
        AXNodeSnapshot[] nodes = [new(1, "Button", "Don't Save", null, 0, 0, 80, 30), new(2, "Button", "Cancel", null, 90, 0, 80, 30), new(3, "Text", "Save changes?", null, 0, 40, 80, 30)];
        Assert.That(TargetResolver.SimilarNames("Save", nodes), Is.EqualTo(new[] { "Don't Save" }));
    }

    /// <summary>What a name ends in says the same on every desktop and in every language.</summary>
    [TestCase("Format > Character...", true)]
    [TestCase("Speichern unter…", true)]
    [TestCase("Chose 'Bild > Größe ändern…'", true)]
    [TestCase("Preferences… Ctrl+Comma", true)]
    [TestCase("Character", false)]
    [TestCase("Loading... 3 of 5", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void ACommandThatEndsInAnEllipsisAsksForMore(string? name, bool asks) => Assert.That(NameMatching.AsksForMore(name), Is.EqualTo(asks));
}
