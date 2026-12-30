using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Ctrl+X Ctrl+S": shortcuts of two parts, as in Emacs, VS Code and Claude Code. The same as in <c>ShortcutsInARowTests.swift</c>.</summary>
[TestFixture]
public sealed class ShortcutsInARowTests
{
    [TestCase(new[] { "ctrl+x", "ctrl+s" }, new[] { "ctrl+x", "ctrl+s" })]
    [TestCase(new[] { "ctrl+x ctrl+s" }, new[] { "ctrl+x", "ctrl+s" })]
    [TestCase(new[] { "ctrl+x, ctrl+s" }, new[] { "ctrl+x", "ctrl+s" })]
    [TestCase(new[] { "ctrl", "x", "ctrl", "s" }, new[] { "ctrl+x", "ctrl+s" })]
    [TestCase(new[] { "ctrl+k", "s" }, new[] { "ctrl+k", "s" })]
    [TestCase(new[] { "ctrl+a", "return" }, new[] { "ctrl+a", "return" })]
    [TestCase(new[] { "ctrl", "t" }, new[] { "ctrl+t" })]
    [TestCase(new[] { "ctrl+shift", "t" }, new[] { "ctrl+shift+t" })]
    [TestCase(new[] { "ctrl shift+t" }, new[] { "ctrl+shift+t" })]
    [TestCase(new[] { "ctrl", "a", "shift" }, new[] { "ctrl+a+shift" })]
    [TestCase(new[] { "a", "ctrl" }, new[] { "a+ctrl" })]
    [TestCase(new[] { "ctrl+," }, new[] { "ctrl+," })]
    [TestCase(new[] { "ctrl", "," }, new[] { "ctrl+," })]
    [TestCase(new[] { "ctrl + k" }, new[] { "ctrl+k" })]
    [TestCase(new[] { "f5" }, new[] { "f5" })]
    [TestCase(new[] { "return" }, new[] { "return" })]
    public void ShortcutsAreTakenApart(string[] keys, string[] wanted) =>
        Assert.That(InputChordParser.Shortcuts(keys).Select(s => string.Join('+', s)), Is.EqualTo(wanted));

    [Test]
    public void NoKeysAreNoShortcut()
    {
        Assert.That(InputChordParser.Shortcuts([]), Is.Empty);
        Assert.That(InputChordParser.Shortcuts(["ctrl++"]).Single(), Is.EqualTo(new[] { "ctrl", "shift", "=" }));
    }

    /// <summary>What one of them would have asked about on its own is asked about in a row too.</summary>
    [Test]
    public void EachIsJudged()
    {
        static SafetyRisk? Risk(params string[] keys) =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "hotkey", Keys = [.. keys] }, frontmostApp: "Slack", frontmostProcessOrBundle: "slack",
                outbound: new SafetyOutboundContext(RecentTypedText: "See you at 5pm"));
        Assert.That(Risk("ctrl+k", "ctrl+a"), Is.Null);
        Assert.That(Risk("return"), Is.Not.Null, "sends");
        Assert.That(Risk("ctrl+a", "return")?.Reason, Is.EqualTo(Risk("return")!.Reason));
        Assert.That(Risk("ctrl+return", "ctrl+return")?.HardBlocked, Is.True, "one question is about one thing");
        Assert.That(SafetyGate.IsSendKeyAction(new ActionStep { Op = "hotkey", Keys = ["ctrl+a", "return"] }), Is.True);
        Assert.That(SafetyGate.IsSendKeyAction(new ActionStep { Op = "hotkey", Keys = ["ctrl+x", "ctrl+s"] }), Is.False);
    }
}
