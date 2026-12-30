using System.Text;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Windows takes 2,560 bytes in one entry, and a ChatGPT sign-in can be longer.</summary>
[TestFixture]
public sealed class LongSecretTests
{
    private sealed class Entries : ISecretEntries
    {
        public readonly Dictionary<string, string> Kept = [];
        /// <summary>After so many writes nothing is taken any more.</summary>
        public int WritesLeft = int.MaxValue;

        public bool Write(string name, string value)
        {
            Assert.That(Encoding.UTF8.GetByteCount(value), Is.LessThanOrEqualTo(2_560), name);
            if (WritesLeft-- <= 0) return false;
            Kept[name] = value;
            return true;
        }

        public string? Read(string name) => Kept.GetValueOrDefault(name);
        public bool Delete(string name) => Kept.Remove(name) || true;
        public string? Whole() => LongSecret.Whole(this, "x", Read("x"));
    }

    private static string Text(char letter, int length) => new(letter, length);

    [Test]
    public void AShortSecretIsOneEntryAsBefore()
    {
        var entries = new Entries();
        Assert.That(LongSecret.Save(entries, "x", "sk-test"), Is.True);
        Assert.That(entries.Kept, Is.EquivalentTo(new Dictionary<string, string> { ["x"] = "sk-test" }));
        Assert.That(entries.Whole(), Is.EqualTo("sk-test"));
        Assert.That(LongSecret.Whole(entries, "y", null), Is.Null);
    }

    [Test]
    public void ALongOneComesBackWhole()
    {
        var entries = new Entries();
        foreach (string value in (string[])[Text('a', 9_000), Text('b', 2_501), Text('\u00E9', 4_000), string.Concat(Enumerable.Repeat("\U0001F600 x", 2_000)), Text('c', 5_000)])
        {
            Assert.That(LongSecret.Save(entries, "x", value), Is.True);
            Assert.That(entries.Whole(), Is.EqualTo(value));
        }
        Assert.That(entries.Kept, Has.Count.EqualTo(3), "the parts of those before are gone");
        Assert.That(LongSecret.Save(entries, "x", "short"), Is.True);
        Assert.That(entries.Kept.Keys, Is.EqualTo(new[] { "x" }));
    }

    /// <summary>Each refresh token works once, so a save that breaks off must not cost the one that is kept.</summary>
    [Test]
    public void ASaveThatBreaksOffLeavesTheOldOneWhole()
    {
        string old = Text('o', 6_000), next = Text('n', 6_000);
        for (int writes = 0; writes <= 4; writes++)
        {
            var entries = new Entries();
            LongSecret.Save(entries, "x", old);
            entries.WritesLeft = writes;
            bool isSaved = LongSecret.Save(entries, "x", next);
            Assert.That(isSaved, Is.EqualTo(writes == 4), $"{writes} writes");
            Assert.That(entries.Whole(), Is.EqualTo(isSaved ? next : old), $"{writes} writes");
            Assert.That(entries.Kept, Has.Count.EqualTo(4), "nothing is left lying around");
        }
    }

    [Test]
    public void AMissingOrChangedPartIsNoSecret()
    {
        var entries = new Entries();
        LongSecret.Save(entries, "x", Text('a', 6_000));
        string part = entries.Kept.Keys.First(static name => name != "x");
        entries.Kept[part] = Text('z', 100);
        Assert.That(entries.Whole(), Is.Null);
        entries.Kept.Remove(part);
        Assert.That(entries.Whole(), Is.Null);
    }

    [Test]
    public void DeletingTakesEveryPart()
    {
        var entries = new Entries();
        LongSecret.Save(entries, "x", Text('a', 9_000));
        entries.Kept["other"] = "stays";
        Assert.That(LongSecret.Delete(entries, "x"), Is.True);
        Assert.That(entries.Kept.Keys, Is.EqualTo(new[] { "other" }));
        Assert.That(LongSecret.Delete(entries, "x"), Is.True, "it is gone already");
    }

    [Test]
    public void WhatIsFarTooLongIsNotTaken() => Assert.That(LongSecret.Save(new Entries(), "x", Text('a', 200_000)), Is.False);
}
