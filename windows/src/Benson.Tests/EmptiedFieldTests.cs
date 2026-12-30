using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What is said about a field that was emptied. The same cases are in EmptiedFieldTests.swift.</summary>
[TestFixture]
public class EmptiedFieldTests
{
    [TestCase("Ada", "", false, true, "X is empty now")]
    [TestCase("Ada", " \n", false, true, "X is empty now")]
    [TestCase(null, "", false, true, "X is empty now")]
    [TestCase("Ada", null, false, true, "emptied X. What is in it now cannot be read")]
    [TestCase("Ada", "Ada", false, false, "X still holds 'Ada'")]
    [TestCase("Ada and Grace", "and Grace", false, false, "X still holds 'and Grace'")]
    [TestCase("Ada", "Your name", false, true, "emptied X, which shows 'Your name' now")]
    [TestCase(null, "Your name", false, true, "emptied X, which shows 'Your name' now")]
    [TestCase("7", "0", true, true, "emptied X, which shows '0' now")]
    [TestCase("10", "0", true, true, "emptied X, which shows '0' now")]
    [TestCase("10 cm", "0 cm", true, true, "emptied X, which shows '0 cm' now")]
    [TestCase("10", "1", true, false, "X still holds '1'")]
    [TestCase("10", "0", false, false, "X still holds '0'")]
    [TestCase("7", "1", true, true, "emptied X, which shows '1' now")]
    public void ItIsSaidWhatIsLeft(string? was, string? left, bool isNumber, bool ok, string says) =>
        Assert.That(EmptiedField.Told("X", was, left, isNumber), Is.EqualTo((ok, says)));
}
