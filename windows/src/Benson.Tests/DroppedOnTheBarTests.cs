using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A file, a picture or some text dropped on the bar waits there for a question.</summary>
[TestFixture]
public sealed class DroppedOnTheBarTests
{
    private string _folder = string.Empty;

    [SetUp] public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("benson-drops-").FullName;
    [TearDown] public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    private string Put(string name, string text = "")
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Test]
    public void WhatStandsOnEachOne()
    {
        var report = DroppedThing.File(Put("Quarterly report.pdf"));
        Assert.That((report.Title, report.Kind, report.IsPicture), Is.EqualTo(("Quarterly report", "PDF", false)));
        var picture = DroppedThing.File(Put("cat.JPG"));
        Assert.That((picture.Title, picture.IsPicture), Is.EqualTo(("cat", true)));
        var folder = DroppedThing.File(_folder + Path.DirectorySeparatorChar);
        Assert.That((folder.Name, folder.Kind), Is.EqualTo((Path.GetFileName(_folder), "Folder")));
        var words = DroppedThing.Words("  A long sentence that was marked in a page and dragged up here.  ")!;
        Assert.That((words.Title, words.Kind, words.Text), Is.EqualTo(("A long sentence that was marked", "Text", "A long sentence that was marked in a page and dragged up here.")));
        Assert.That(DroppedThing.Words("  \n "), Is.Null);
    }

    /// <summary>It would look lost if it went the moment the user asks.</summary>
    [Test]
    public void ItStaysInSightUntilTheAnswerIsThere()
    {
        var drop = new BarDrop();
        drop.Add([DroppedThing.Words("report")!]);
        drop.Begin(drop.Take());
        Assert.That((drop.Items.Count, drop.Shown.Items.Count, drop.Shown.IsInUse), Is.EqualTo((0, 1, true)));
        drop.Add([DroppedThing.Words("other")!]);
        Assert.That((drop.Shown.Items.Single().Name, drop.Shown.IsInUse), Is.EqualTo(("other", false)), "what waits for the next question");
        drop.Begin(drop.Take());
        drop.Answered();
        Assert.That(drop.Shown.Items, Is.Empty);
    }

    [Test]
    public void ItWaitsForOneQuestion()
    {
        double now = 0;
        var drop = new BarDrop(() => now);
        int changes = 0;
        drop.Changed += () => changes++;
        var cat = new DroppedThing("cat.png", "/x/cat.png");
        drop.Add([new("a.txt", "/x/a.txt"), cat]);
        drop.Add([new("a.txt", "/x/a.txt")]);
        Assert.That(drop.Items.Select(item => item.Name), Is.EqualTo(new[] { "a.txt", "cat.png" }), "the same file once");
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(drop.Line, Is.EqualTo(BarDrop.Ask));
        Assert.That(drop.PictureAskedAbout(), Is.Null, "nothing was asked yet");

        Assert.That(drop.Take(), Has.Count.EqualTo(2));
        Assert.That((drop.Items.Count, drop.Line, drop.Take().Count), Is.EqualTo((0, (string?)null, 0)));
        now = 100;
        Assert.That(drop.PictureAskedAbout(), Is.EqualTo(cat));
        now = 100 + BarDrop.FollowUpSeconds;
        Assert.That(drop.PictureAskedAbout(), Is.Null);

        drop.Add([cat]);
        drop.Take();
        drop.Forget();
        Assert.That(drop.PictureAskedAbout(), Is.Null, "a new conversation");
        drop.Add(Enumerable.Range(0, 9).Select(i => new DroppedThing($"{i}.txt", $"/x/{i}.txt")));
        Assert.That(drop.Items.Select(item => item.Title), Is.EqualTo(new[] { "4", "5", "6", "7", "8" }));
        drop.Remove(drop.Items[0].Id);
        Assert.That(drop.Items, Has.Count.EqualTo(4));
    }

    [Test]
    public void TheyLieInRows()
    {
        DroppedThing File(int i) => new($"{i}.pdf", $"/x/{i}.pdf");
        DroppedThing Picture(int i) => new($"{i}.png", $"/x/{i}.png");
        int[] Rows(params DroppedThing[] items) => [.. BarDrop.Rows(items).Select(row => row.Count)];
        Assert.That(Rows(), Is.Empty);
        Assert.That(Rows(File(1), File(2), File(3)), Is.EqualTo(new[] { 2, 1 }));
        Assert.That(Rows(Picture(1), Picture(2), Picture(3), Picture(4), Picture(5)), Is.EqualTo(new[] { 5 }));
        Assert.That(Rows(File(1), Picture(2), Picture(3), File(4)), Is.EqualTo(new[] { 3, 1 }));
    }

    [Test]
    public async Task TheAIGetsWordsAsTextAndThePictureAsAPicture()
    {
        var drop = new BarDrop { ReadPicture = (path, side) => path.EndsWith("bad.png", StringComparison.Ordinal) ? throw new IOException() : new BarDrop.Picture([1, 2], side, 9) };
        var told = await drop.TellAsync([DroppedThing.File(Put("bad.png")), DroppedThing.File(Put("cat.png")), DroppedThing.File(Put("dog.png")),
            DroppedThing.File(Put("note.txt", "Rain on Tuesday")), DroppedThing.Words("Bring an umbrella")!]);
        Assert.That(told!.Note, Does.Contain("5 things"));
        Assert.That(told.List, Does.Contain("Rain on Tuesday").And.Contain("Bring an umbrella").And.Contain("cat.png)").And.Contain(": the picture that is attached"));
        Assert.That(told.List.Split("a picture, not attached"), Has.Length.EqualTo(3), "one cannot be read, and one is enough");
        Assert.That(told.Picture, Is.EqualTo(new BarDrop.Picture(told.Picture!.Jpeg, BarDrop.PictureSide, 9)));
        Assert.That(told.NoteWith(hasScreen: true), Does.Contain("the second picture"));
        Assert.That(await drop.TellAsync([]), Is.Null);
    }
}
