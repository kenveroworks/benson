using Benson.Core.Accessibility;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What an empty field shows in grey. The same cases are in FieldHintTests.swift.</summary>
[TestFixture]
public class FieldHintTests
{
    [TestCase("dd/mm/yyyy", "Arrival", "dd/mm/yyyy")]
    [TestCase(" 0.00\n", "Price", "0.00")]
    [TestCase("such as  Oslo", "City", "such as Oslo")]
    [TestCase("Search the web", "Search", "Search the web")]
    [TestCase("Search", "Search", null)]
    [TestCase("dd/mm/yyyy", "Arrival (dd/mm/yyyy)", null)]
    [TestCase("--", "Week", null)]
    [TestCase("", "City", null)]
    [TestCase("the \"short\" name", "Name", null)]
    [TestCase("Write here what the driver has to know about the way", "Remarks", null)]
    [TestCase(null, "City", null)]
    public void AHintIsToldWhenItSaysMoreThanTheName(string? shown, string name, string? hint) => Assert.That(FieldHint.Of(shown, name), Is.EqualTo(hint));

    [TestCase("0", "--", true)]
    [TestCase("0", "yyyy", true)]
    [TestCase("0", " MM ", true)]
    [TestCase("0", "TT", true)]
    [TestCase("00", "--", false)]
    [TestCase("7", "--", false)]
    [TestCase("0", "Children", false)]
    [TestCase("0", "0", false)]
    [TestCase("0", "00", false)]
    [TestCase("0", "", false)]
    [TestCase(null, "--", false)]
    [TestCase("0", null, false)]
    public void AZeroBesideAMaskIsAnEmptyBox(string? number, string? shown, bool isEmpty) => Assert.That(FieldHint.IsEmpty(number, shown), Is.EqualTo(isEmpty));

    [Test]
    public void TheHintStandsInTheListAsAHint()
    {
        var field = new AXNodeSnapshot(5, "Edit", "Arrival", null, 10, 20, 200, 24) { Hint = "dd/mm/yyyy" };
        Assert.That(field.CompactLine(), Does.Contain("\"Arrival\" hint=\"dd/mm/yyyy\"").And.Not.Contain("val="));
        Assert.That((field with { Value = "05/07/2027" }).CompactLine(), Does.Contain("val=\"05/07/2027\"").And.Not.Contain("hint="), "only while nothing is in it");
    }
}
