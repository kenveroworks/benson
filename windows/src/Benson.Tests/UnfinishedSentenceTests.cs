using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A pause in the middle of a sentence, and one question for a text and the Enter that sends it.</summary>
[TestFixture]
public sealed class UnfinishedSentenceTests
{
    [TestCase("the main problem with the design is")]
    [TestCase("tell Marcus that")]
    [TestCase("let the team know that")]
    [TestCase("write to Priya and say that")]
    [TestCase("my two favourite colours are")]
    [TestCase("the reason it failed was that")]
    [TestCase("I moved the meeting because")]
    [TestCase("the old one was faster than.")]
    [TestCase("message Dana and mention that.")]
    [TestCase("what I like about it most is that")]
    [TestCase("how they explained it was that")]
    [TestCase("what you should know is")]
    [TestCase("I'd like a playlist called")]
    [TestCase("make a new folder and have it named")]
    public void SentencesThatNeedMoreAreOpen(string text)
    {
        Assert.That(UnfinishedSentence.EndsOpen(text), Is.True);
        var context = new VoiceEndpointPolicy.Context(UsingEarlybird: true);
        Assert.That(VoiceEndpointPolicy.TargetSilenceMs(text, context),
            Is.GreaterThan(VoiceEndpointPolicy.TargetSilenceMs("tell Marcus the build is ready", context)));
    }

    [TestCase("what is that")]
    [TestCase("show me where it is")]
    [TestCase("yes it is")]
    [TestCase("don't say that")]
    [TestCase("why did you say that")]
    [TestCase("explain that")]
    [TestCase("what kind of dog is that")]
    [TestCase("how they did that")]
    [TestCase("what it is")]
    [TestCase("click on that")]
    [TestCase("did he say that")]
    [TestCase("tell me what the weather is")]
    [TestCase("remind me who these people are")]
    [TestCase("what is that song called")]
    public void CompleteSentencesAreNot(string text) => Assert.That(UnfinishedSentence.EndsOpen(text), Is.False);

    [Test]
    public void TheRestOfAMessageNeedsNoName()
    {
        Assert.That(UnfinishedSentence.IsRest("Send Leo a message saying the demo went well", 2.0), Is.True);
        Assert.That(UnfinishedSentence.IsRest("the thing I noticed is that", 5.0), Is.True);
        Assert.That(UnfinishedSentence.IsRest("open Spotify", 0.5), Is.False);
        Assert.That(UnfinishedSentence.IsRest("tell the group I'm on my way", 12.0), Is.False);
        Assert.That(UnfinishedSentence.IsRest("the thing I noticed is that", 12.0), Is.False);
    }

    private static SafetyRisk? AfterReading(ActionStep step, SafetyOutboundContext context) =>
        SafetyGate.EvaluateRisk(step, "Windows Terminal", "WindowsTerminal", webTainted: true, outbound: context);

    [Test]
    public void OneYesCoversATextAndTheEnterThatSendsIt()
    {
        var enter = new ActionStep { Op = "key", Key = "enter" };
        var typed = new SafetyOutboundContext(RecentTypedText: "The build failed again");
        Assert.That(AfterReading(new ActionStep { Op = "type_text", Text = "The build failed again" }, new()), Is.Not.Null);
        Assert.That(AfterReading(enter, typed)?.Preview, Is.EqualTo("The build failed again"), "the card shows what Enter sends");
        Assert.That(AfterReading(enter, new()), Is.Not.Null, "nothing is known to be typed");
        var allowed = typed with { TypedTextAllowed = true };
        Assert.That(AfterReading(enter, allowed), Is.Null);
        Assert.That(AfterReading(new ActionStep { Op = "hotkey", Keys = ["ctrl", "v"] }, allowed), Is.Not.Null, "the yes was to that text only");
    }
}
