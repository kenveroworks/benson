using Benson.Core.Accessibility;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

[TestFixture]
public sealed class ControlNumbersTests
{
    private readonly ControlNumbers _numbers = new();

    private Dictionary<string, int> Look(params AXNodeSnapshot[] nodes)
    {
        var list = _numbers.Number(new AccessibilitySnapshot(7, "App", "app", "Window", new RectD(0, 0, 1000, 800), [.. nodes.Select((n, i) => n with { Id = i + 1 })], []));
        Assert.That(list.Nodes.Select(n => n.Id), Is.EqualTo(Enumerable.Range(1, nodes.Length)), "the engine that read them knows them by these");
        return list.Nodes.ToDictionary(n => $"{n.Title}@{n.Y}", n => n.Number);
    }

    [SetUp]
    public void Forget() => _numbers.Clear();

    [Test]
    public void AControlKeepsItsNumber_AndNoOtherOneEverGetsIt()
    {
        var first = Look(Button("Cut", 10, 10), Button("Copy", 10, 40), Field("Font size", 300, 10));
        Assert.That(first.Values, Is.EqualTo(new[] { 1, 2, 3 }));

        var second = Look(Button("Paste", 10, 10), Button("Copy", 10, 70));
        Assert.That(second["Copy@70"], Is.EqualTo(first["Copy@40"]), "it only moved");
        Assert.That(first.Values, Does.Not.Contain(second["Paste@10"]), "it stands where another one was");

        var third = Look(Button("Copy", 10, 40), Field("Font size", 300, 10));
        Assert.That(third["Font size@10"], Is.EqualTo(first["Font size@10"]), "it was out of sight for a while");
        Assert.That(_numbers.OnlyOneNamed(first["Cut@10"])?.Title, Is.EqualTo("Cut"));
        Assert.That(_numbers.OnlyOneNamed(99), Is.Null);
    }

    [Test]
    public void APageThatIsDrawnAnewKeepsTheNumbersOfWhatHasItsOwnName()
    {
        AXNodeSnapshot Row(string name, int y, string key) => new(0, "Button", name, null, 800, y, 60, 20) { Key = key };
        var before = Look(Row("Select 12:30", 100, "a1"), Row("Select 18:20", 140, "a2"), Row("Delete", 180, "a3"), Row("Delete", 220, "a4"));
        var after = Look(Row("Select 18:20", 100, "b1"), Row("Delete", 140, "b2"), Row("Delete", 180, "b3"));

        Assert.That(after["Select 18:20@100"], Is.EqualTo(before["Select 18:20@140"]));
        // Which of the two is which cannot be told, so an old number is not given to the wrong one.
        Assert.That(before.Values, Does.Not.Contain(after["Delete@140"]).And.Not.Contain(after["Delete@180"]));
        Assert.That(_numbers.OnlyOneNamed(before["Delete@180"]), Is.Null);
    }

    [Test]
    public void AButtonThatChangesItsNameIsTheSameButton_AndAKeyThatIsUsedAgainIsNot()
    {
        AXNodeSnapshot At(string name, int y, string key) => new(0, "Button", name, null, 800, y, 60, 20) { Key = key };
        int play = Look(At("Play", 100, "k1"))["Play@100"];
        Assert.That(Look(At("Pause", 100, "k1"))["Pause@100"], Is.EqualTo(play));
        Assert.That(Look(At("Log out", 400, "k1"))["Log out@400"], Is.Not.EqualTo(play));
    }
}
