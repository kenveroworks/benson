using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Enter beside a Send button is that button, on every site and in every app, and a message to a person waits for its yes.
/// The Mac has the same tests.
/// </summary>
[TestFixture]
public sealed class AnyChatTests
{
    private sealed class Node
    {
        public string Role { get; }
        public string Name { get; }
        public RectD? Frame { get; }
        public Node[] Children { get; }
        public Node? Parent { get; private set; }

        public Node(string role, string name = "", RectD? frame = null, params Node[] children)
        {
            (Role, Name, Frame, Children) = (role, name, frame, children);
            foreach (var child in children) child.Parent = this;
        }
    }

    private int _read;

    private string? ButtonBeside(Node field, double scale = 1, bool isOutOfTime = false) => new SendButtonReader<Node>(
        n => { _read++; return (n.Role == "button", n.Name, n.Frame); },
        n => n.Parent, n => n.Children, ReferenceEquals, scale, () => isOutOfTime).NameBeside(field, SafetyGate.SendsWhatIsTyped);

    private static readonly RectD Chat = new(600, 900, 500, 40);

    [Test]
    public void TheSendButtonOfAChatIsFound()
    {
        // As on a page: the field in some boxes, the button in others, with an emoji button between them.
        var field = new Node("text", "Message", Chat);
        _ = new Node("web", "X", new RectD(0, 0, 1400, 1000),
            new Node("group", "", new RectD(0, 0, 300, 1000), new Node("link", "Home", new RectD(10, 10, 100, 30))),
            new Node("group", "", new RectD(560, 890, 620, 60),
                new Node("button", "Add photo", new RectD(565, 905, 30, 30)),
                new Node("group", "", Chat, new Node("group", "", Chat, field)),
                new Node("group", "", new RectD(1100, 900, 80, 40),
                    new Node("button", "Add emoji", new RectD(1105, 905, 30, 30)),
                    new Node("button", "Send", new RectD(1140, 905, 30, 30)))));
        Assert.That(ButtonBeside(field), Is.EqualTo("Send"));
        Assert.That(ButtonBeside(field, isOutOfTime: true), Is.Null);
    }

    private static Node FieldBeside(string name, RectD? place)
    {
        var field = new Node("text", "", Chat);
        _ = new Node("web", "", new RectD(0, 0, 1400, 1000), new Node("group", "", Chat, field), new Node("button", name, place));
        return field;
    }

    [Test]
    public void OtherButtonsAndFarAwayOnesDoNotCount()
    {
        var beside = new RectD(1110, 905, 40, 30);
        Assert.That(ButtonBeside(FieldBeside("Post", beside)), Is.EqualTo("Post"));
        foreach (string name in new[] { "Search", "Attach", "Send feedback", "Save", "Ask", "Submit", "" }) Assert.That(ButtonBeside(FieldBeside(name, beside)), Is.Null, name);
        Assert.That(ButtonBeside(FieldBeside("Send", new RectD(1110, 100, 40, 30))), Is.Null);
        Assert.That(ButtonBeside(FieldBeside("Send", null)), Is.Null, "nobody can see where it is");
        Assert.That(ButtonBeside(FieldBeside("Send", RectD.Empty)), Is.Null);
        // A large display draws the same gap with more pixels.
        var further = new RectD(1260, 905, 60, 40);
        Assert.That(ButtonBeside(FieldBeside("Send", further)), Is.Null);
        Assert.That(ButtonBeside(FieldBeside("Send", further), scale: 2), Is.EqualTo("Send"));
    }

    [Test]
    public void AHugePageIsReadOnlyInPart()
    {
        var field = new Node("text", "", Chat);
        Node[] Rows() => [.. Enumerable.Range(0, 5_000).Select(_ => new Node("group", "", Chat, new Node("group", "", Chat, new Node("text", "", Chat))))];
        _ = new Node("web", "", Chat, [.. Rows(), new Node("group", "", Chat, field), .. Rows()]);
        Assert.That(ButtonBeside(field), Is.Null);
        Assert.That(_read, Is.LessThan(SendButtonReader<Node>.MaxNodes + 5));
    }

    [Test]
    public void EnterOnlyBeginsANewLineInTheBoxOfALetter()
    {
        static bool Sends(double height, string text, double scale = 1) => SendButtonReader<Node>.EnterSends(new RectD(0, 0, 500 * scale, height * scale), text, scale);
        foreach (double scale in new[] { 1, 1.5, 2 })
        {
            Assert.That(Sends(24, "I'm late", scale), Is.True);
            Assert.That(Sends(110, "I'm late", scale), Is.True);
            Assert.That(Sends(320, "I'm late", scale), Is.False);
        }
        // The field of a chat grows with a long message.
        Assert.That(Sends(300, string.Concat(Enumerable.Repeat("word ", 120))), Is.True);
        Assert.That(Sends(220, "a\nb\nc\nd\ne\nf\ng"), Is.True);
    }

    // ---------------- the question ----------------

    private static SafetyOutboundContext Context(string text = "I'm late", string title = "X", string button = "") =>
        new(RecentTypedText: text, WindowTitle: title, SendButton: button);

    private static SafetyRisk? Risk(SafetyOutboundContext context, ActionStep? step = null, string app = "Brave") =>
        SafetyGate.EvaluateRisk(step ?? new ActionStep { Op = "key", Key = "enter" }, frontmostApp: app, outbound: context);

    [Test]
    public void EnterBesideASendButtonAsksLikeTheButton()
    {
        Assert.That(Risk(Context()), Is.Null);
        var asked = Risk(Context(button: "Send"));
        Assert.That(asked?.Message, Is.EqualTo("I'm late"));
        Assert.That((asked!.IsSensitive, asked.Reason), Is.EqualTo((true, SafetyGate.EveryMessageReason)));
        Assert.That(Risk(Context(button: "Send"), new ActionStep { Op = "hotkey", Keys = ["ctrl", "enter"] })?.Message, Is.EqualTo("I'm late"));
        Assert.That(Risk(Context(button: "Send"), new ActionStep { Op = "hotkey", Keys = ["shift", "enter"] }), Is.Null);
        Assert.That(Risk(Context("", button: "Send")), Is.Null, "nothing is typed");
        // What everyone can read has its card.
        Assert.That(Risk(Context(button: "Post"))?.IsSensitive, Is.True);
        var said = Context(button: "Send") with { UserSaidSend = true };
        Assert.That(Risk(said), Is.Not.Null, "a message to a person waits for its yes, whatever was said before");
        // An AI gets what the user said to send.
        Assert.That(Risk(said with { WindowTitle = "Claude" }), Is.Null);
    }
}
