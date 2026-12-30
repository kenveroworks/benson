using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What waits at the cursor of a terminal. The same cases as on the Mac.</summary>
[TestFixture]
public sealed class TerminalLineTests
{
    private const string Message = "please run the tests again, and tell me what fails";

    [TestCase("earlier words\n\u276F please run the tests again, and tell me what fails ", true)]
    [TestCase("\u2502 > please run the tests again, and tell \u2502\r\n\u2502   me what fails", true, Description = "over two lines, with a border")]
    [TestCase("\u276F please run the tests again, and tell me what fails\n\nOn it.\n\n\u276F ", false, Description = "it went")]
    [TestCase(">>> please run the tests again, and tell me what fails\n", false, Description = "it went, and nobody has answered yet")]
    [TestCase(">>> please run the tests again, and tell me what fails   \r\n   ", false, Description = "the same in Windows Terminal, which hands over the empty places of a line too")]
    [TestCase("Do you want to run this?\n\u276F 1. Yes", false, Description = "a question of the agent")]
    public void AMessageThatStandsAtTheCursorHasNotGone(string before, bool waits) => Assert.That(TerminalLine.Waits(Message, before), Is.EqualTo(waits));

    [Test]
    public void ATextWithoutLettersCannotBeKnownAgain()
    {
        Assert.That(TerminalLine.Waits("", "\u276F "), Is.False);
        Assert.That(TerminalLine.Waits("?!", "\u276F ?!"), Is.False);
    }

    [TestCase("open the garden page", "\u276F open the gar", false)]
    [TestCase("open the garden page", "\u276F open the garden page", true)]
    [TestCase("Open the garden page.", "\u276F Open the garden\n  page.", true)]
    [TestCase("\u00D6ffne die Seite \u00FCber G\u00E4rten", "\u276F \u00F6ffne die Seite \u00FCber G\u00E4rten", true)]
    [TestCase("\U00020BB7\u91CE\u5BB6\u3092\u958B\u3044\u3066", "\u276F \U00020BB7\u91CE\u5BB6\u3092\u958B\u3044\u3066", true, Description = "letters of two parts")]
    public void ATextHasArrivedWhenItsEndIsThere(string text, string before, bool arrived) => Assert.That(TerminalLine.HasArrived(text, before), Is.EqualTo(arrived));

    // ---------------- what Enter was pressed for ----------------

    [Test]
    public void ATextThatDidNotGoWaitsAgain()
    {
        var unsent = new UnsentText();
        unsent.Add("terminal", "an old one\n");
        unsent.Add("terminal", Message);
        Assert.That(unsent.SentLast("terminal"), Is.Null, "nothing was sent yet");
        Assert.That(unsent.Sends("terminal"), Is.EqualTo(Message));
        string typed = unsent.In("terminal");
        unsent.Sent("terminal");
        Assert.That(unsent.In("terminal"), Is.Empty);

        Assert.That(unsent.SentLast("terminal"), Is.EqualTo(Message));
        Assert.That(unsent.SentLast("editor"), Is.Null);
        unsent.DidNotGo("terminal");
        Assert.That(unsent.In("terminal"), Is.EqualTo(typed));
        Assert.That(unsent.SentLast("terminal"), Is.Null, "it waits, so it is no text that was sent");
    }

    [Test]
    public void NewWordsTakeThePlaceOfWhatWasSent()
    {
        var unsent = new UnsentText();
        unsent.Add("terminal", Message);
        unsent.Sends("terminal");
        unsent.Sent("terminal");
        unsent.Add("terminal", "something else");
        unsent.DidNotGo("terminal");
        Assert.That(unsent.In("terminal"), Is.EqualTo("something else"));
        unsent.Clear();
        Assert.That(unsent.SentLast("terminal"), Is.Null);
    }

    [Test]
    public void EnterWithNothingTypedForgetsWhatWasSent()
    {
        var unsent = new UnsentText();
        unsent.Add("terminal", Message);
        unsent.Sends("terminal");
        unsent.Sent("terminal");
        Assert.That(unsent.Sends("terminal"), Is.Null);
        Assert.That(unsent.SentLast("terminal"), Is.Null);
    }
}
