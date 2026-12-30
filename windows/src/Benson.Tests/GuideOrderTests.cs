using Benson.Core.Audio;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Next", "back" and "done" while a guide is on screen: they move it at once, and nothing else does. The same sentences as on the Mac.</summary>
[TestFixture]
public sealed class GuideOrderTests
{
    private static GuideOrder? Order(string said) => GuideOrders.Read(said, "Benson");

    [Test]
    public void WhatMovesAGuide()
    {
        foreach (string said in new[] { "next", "Next step.", "Benson, next", "next, next", "go to the next one", "Okay, next step please", "continue" })
            Assert.That(Order(said), Is.EqualTo(GuideOrder.Next), said);
        foreach (string said in new[] { "back", "go back", "Previous step.", "Benson, go back to the previous one" })
            Assert.That(Order(said), Is.EqualTo(GuideOrder.Back), said);
        foreach (string said in new[] { "done", "I'm done.", "Benson, done" })
            Assert.That(Order(said), Is.EqualTo(GuideOrder.Done), said);
    }

    [Test]
    public void EverythingElseIsSaidToBenson()
    {
        foreach (string said in new[]
                 {
                     "", "Benson", "the next tab", "next song", "go back to Safari", "what's next on my calendar", "next week", "is it done", "next and then done",
                     "open the next email", "step by step"
                 }) Assert.That(Order(said), Is.Null, said);
    }

    [Test, CancelAfter(60_000)]
    public async Task TheUserMovesItWithoutTheModel_AndInOtherWordsWithIt()
    {
        using var desk = new LoopTests.Desk(n => [new(0, n == 1
            ? """{"actions":[{"op":"guide_steps","steps":[{"label":"Save","x":100,"y":100},{"label":"Open","x":200,"y":100},{"label":"Close","x":300,"y":100}]}],"more_steps":false}"""
            : """{"actions":[{"op":"guide_steps","text":"next"}],"more_steps":false}""")]);
        await desk.Do("guide me through saving this");
        Assert.That(desk.Guide.StepProgressLabel, Is.EqualTo("1/3"), desk.Told());
        int asked = desk.Model.Requests;
        foreach (var (said, step) in new[] { ("next", "2/3"), ("Next step.", "3/3"), ("Benson, go back please", "2/3") })
        {
            desk.Brain.HandleUserCommand(said);
            Assert.That(desk.Guide.StepProgressLabel, Is.EqualTo(step), said);
        }
        Assert.That(desk.Model.Requests, Is.EqualTo(asked), "the model has nothing to do with it");

        desk.Brain.HandleUserCommand("show me what comes after that");
        await desk.Until(() => desk.Guide.StepProgressLabel == "3/3");
        Assert.That(desk.Model.Asked(asked + 1), Does.Contain("YOUR GUIDE IS ON SCREEN, at step 2/3"));

        desk.Brain.HandleUserCommand("I'm done");
        Assert.That(desk.Guide.IsActive, Is.False);
    }
}
