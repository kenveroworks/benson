using Benson.Core.Brain;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public class OwnFeaturesTests
{
    private static string? Note(string said, bool callNotes = false, bool? isRunning = null) =>
        OwnFeatures.Note(said, (SettingsFeature.Phone, false, null), (SettingsFeature.CallNotes, callNotes, isRunning), (SettingsFeature.Memory, true, null));

    [TestCase("turn on call notes")]
    [TestCase("Turn on call notes.")]
    [TestCase("can you please switch the notes in my calls on")]
    [TestCase("is call notes on?")]
    public void TheModelHearsThatItIsBensonsOwn(string said)
    {
        Assert.That(Note(said), Does.StartWith("YOUR OWN FEATURE: Call notes, off now."));
        Assert.That(Note(said), Does.Contain("only they can do that").And.Contain("take no step"));
        Assert.That(Note(said, callNotes: true), Does.Contain("Call notes, on now."));
    }

    /// <summary>A switch that is on says nothing about whether it listens at this moment.</summary>
    [Test]
    public void SwitchedOnIsNotRunning()
    {
        Assert.That(Note("are call notes on", callNotes: true, isRunning: false), Does.Contain("NOT running now"));
        Assert.That(Note("are call notes on", callNotes: true, isRunning: true), Does.Contain("running now").And.Not.Contain("NOT"));
        Assert.That(Note("are call notes on", callNotes: false, isRunning: false), Does.Contain("Call notes, off now."));
    }

    [TestCase("open notes")]
    [TestCase("call the dentist")]
    [TestCase("turn on dark mode")]
    [TestCase("")]
    [TestCase("write an email to the team about the call we had today and add the notes from the last meeting")]
    public void OtherWordsGetNoNote(string said) => Assert.That(Note(said), Is.Null);
}
