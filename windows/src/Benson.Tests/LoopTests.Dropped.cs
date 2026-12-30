using Benson.Core.State;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

// What was dropped on the bar goes to the AI with the next request, and with no other.
public sealed partial class LoopTests
{
    [Test, CancelAfter(30_000)]
    public async Task WhatWasDroppedGoesWithTheNextRequest()
    {
        using var desk = new Desk(_ => [new(0, """{"say":"It is about rain.","actions":[],"more_steps":false}""")]);
        desk.App.Set(Button("Save", 100, 100));
        desk.State.Drop.ReadPicture = (_, side) => new BarDrop.Picture([1, 2, 3], side, 900);
        desk.State.Drop.Add([DroppedThing.Words("Rain on Tuesday")!, new("cat.png", "/nowhere/cat.png")]);
        Assert.That(desk.Model.Requests, Is.Zero, "nothing goes to the AI before the user asks");

        // It stays in sight while Benson looks at it, and goes when the answer is there.
        List<int> inSight = [];
        desk.State.Drop.Changed += () => inSight.Add(desk.State.Drop.Shown is { IsInUse: true, Items: var items } ? items.Count : 0);
        await desk.Do("what is this about?");

        Assert.That(desk.Model.Asked(1), Does.Contain("DROPPED ON THE BAR:").And.Contain("Rain on Tuesday").And.Contain("the second picture"), desk.Told());
        Assert.That(desk.Model.Pictures(1), Is.EqualTo(2), "the screen and the picture");
        Assert.That(desk.State.Drop.Items, Is.Empty);
        Assert.That(inSight, Does.Contain(2));
        Assert.That(desk.State.Drop.Shown.Items, Is.Empty);

        int before = desk.Model.Requests;
        // Do() waits for the first task only.
        desk.Brain.HandleUserCommand("and what colour is it?");
        await desk.Until(() => desk.Model.Asked(before + 1).Length > 0);

        Assert.That(desk.Model.Asked(before + 1), Does.Contain("attached once more"), desk.Told());
        Assert.That(desk.Model.Pictures(before + 1), Is.EqualTo(2));
    }

    /// <summary>"Open Brave" is done without the AI at once. With something on the bar it is a question about that.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WithSomethingOnTheBarNothingIsDoneWithoutTheAI()
    {
        using var desk = new Desk(_ => [new(0, Finished)]);
        desk.App.Set(Button("Save", 100, 100));
        desk.State.Drop.Add([DroppedThing.Words("The words")!]);

        await desk.Do("scroll down");

        Assert.That(desk.Model.Requests, Is.GreaterThan(0), desk.Told());
        Assert.That(desk.Model.Asked(1), Does.Contain("The words"));
    }

    /// <summary>What is called after passwords is not told before the user agrees, whichever way the model tries.</summary>
    [TestCase("notes.txt", 0)]
    [TestCase("passwords.txt", 1)]
    [CancelAfter(30_000)]
    public async Task ACommandOnADroppedFileIsSentToReadFile(string name, int questions)
    {
        string folder = Directory.CreateTempSubdirectory("benson-drop-").FullName;
        try
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, "sunny words");
            string command = System.Text.Json.JsonSerializer.Serialize(new { op = "shell", command = $"f='{path}'; tail -n 40 \"$f\"" });
            string read = System.Text.Json.JsonSerializer.Serialize(new { op = "read_file", path });
            using var desk = new Desk(n => n == 1 ? Plan(command) : n == 2 ? Plan(read) : [new(0, Finished)]);
            desk.App.Set(Button("Save", 100, 100));
            desk.State.AllowShellCommands = true;
            desk.State.Drop.Add([DroppedThing.File(path)]);

            await desk.Do("what is this about?");

            Assert.That(desk.Model.Asked(1), questions == 0 ? Does.Contain("sunny words") : Does.Not.Contain("sunny words").And.Contain("`read_file` asks the user first"), desk.Told());
            Assert.That(desk.Model.Asked(2), Does.Contain(questions == 0 ? BarDrop.ReadInstead : BarDrop.AskFirst), desk.Told());
            Assert.That(desk.Questions, Has.Count.EqualTo(questions), string.Join(" | ", desk.Questions));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>The user gave Benson that file, so reading more of it is no question. Another one still is.</summary>
    [TestCase("rain.txt", 0)]
    [TestCase("taxes.txt", 1)]
    [CancelAfter(30_000)]
    public async Task OnlyTheFileThatWasDroppedIsReadWithoutAsking(string reads, int questions)
    {
        string folder = Directory.CreateTempSubdirectory("benson-drop-").FullName;
        try
        {
            foreach (string name in new[] { "rain.txt", "taxes.txt" }) File.WriteAllText(Path.Combine(folder, name), $"The words of {name}");
            string step = System.Text.Json.JsonSerializer.Serialize(new { op = "read_file", path = Path.Combine(folder, reads) });
            using var desk = new Desk(n => n == 1 ? Plan(step) : [new(0, Finished)]);
            desk.App.Set(Button("Save", 100, 100));
            desk.State.Drop.Add([DroppedThing.File(Path.Combine(folder, "rain.txt"))]);

            await desk.Do("what is this about?");

            Assert.That(desk.Questions, Has.Count.EqualTo(questions), string.Join(" | ", desk.Questions));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
