using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.Vision;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Placing a press by its label on a screen known only from a picture: the button must win over the same word in
/// the text that explains it. Same cases as <c>OnScreenLabelTests.swift</c>.
/// </summary>
[TestFixture]
public sealed class OnScreenLabelSearchTests
{
    private static readonly RectD Screen = new(0, 0, 1000, 500);

    /// <summary>A line at a place in screen points, 7 wide per character and 16 high. Several spaces are a gap between controls.</summary>
    private static OcrLine Line(string text, double y, double x = 40)
    {
        var words = new List<OcrWord>();
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == ' ') { i++; continue; }
            int end = text.IndexOf(' ', i);
            if (end < 0) end = text.Length;
            words.Add(new OcrWord(text[i..end], Normalized(x + i * 7, y, (end - i) * 7, 16)));
            i = end;
        }
        return new OcrLine(text, Normalized(x, y, text.Length * 7, 16), 0.9f, words);
    }

    private static RectD Normalized(double x, double y, double w, double h) => new(x / 1000, y / 500, w / 1000, h / 500);

    [TestCase("Save", "Do you want to save the changes you made?", "Save")]
    [TestCase("Delete", "If you delete this list, everyone loses access to it.", "Delete…")]
    [TestCase("Reply", "Your reply will be sent to all 14 people", "↩ Reply")]
    [TestCase("Export", "Choose where the export should be stored.", "Export as PDF")]
    [TestCase("Continue", "To continue, accept the terms.", "[Continue]")]
    [TestCase("Sign in", "You need to sign in before you can post a comment", "Sign in >")]
    [TestCase("Speichern", "Möchtest du die Änderungen speichern, bevor du das Fenster schließt?", "Speichern")]
    [TestCase("削除", "この写真を削除しますか？", "削除")]
    [TestCase("Turn Off", "When you turn off sync, new photos stay on this device.", "Turn Off")]
    public void AControlsLabelWinsOverTheSameWordInText(string label, string text, string control)
    {
        var hit = PrivacyRedactor.SearchLines([Line(text, 100), Line(control, 160, 300)], label, Screen, false, new PointD(120, 105));
        Assert.That(hit, Is.Not.Null);
        Assert.That(hit!.Center.Y, Is.EqualTo(168).Within(0.01));
        Assert.That(hit.IsInsideLongerText, Is.False);
    }

    [Test]
    public void ARowOfButtonsReadAsOneLineIsTakenApart()
    {
        var lines = new[] { Line("Save your work before the meeting starts, or it is lost.", 100, 200), Line("Don't Save      Cancel      Save", 200, 200) };
        var save = PrivacyRedactor.SearchLines(lines, "Save", Screen, false, new PointD(210, 105));
        Assert.That(save!.Center.X, Is.EqualTo(200 + 28 * 7 + 14).Within(0.01), "the last button, not \"Don't Save\"");
        Assert.That(save.Center.Y, Is.EqualTo(208).Within(0.01));
    }

    [Test]
    public void ALastWordWrappedOntoItsOwnLineIsStillText()
    {
        var lines = new[] { Line("Are you sure that you really want to", 100), Line("archive", 120), Line("Archive", 180, 300) };
        Assert.That(PrivacyRedactor.SearchLines(lines, "Archive", Screen, false, new PointD(40, 125))!.Center.Y, Is.EqualTo(188).Within(0.01));
        var menu = new[] { Line("Save all of the open documents", 100), Line("Save", 128) };
        Assert.That(PrivacyRedactor.SearchLines(menu, "Save", Screen, false)!.Standing, Is.EqualTo(LabelStanding.Alone));
    }

    [Test]
    public void TheQuestionIsNotItsButtonAndLettersInAWordComeLast()
    {
        var trash = new[] { Line("Empty trash?", 100), Line("Empty trash", 160, 300) };
        Assert.That(PrivacyRedactor.SearchLines(trash, "Empty Trash", Screen, false, new PointD(60, 105))!.Center.Y, Is.EqualTo(168).Within(0.01));
        var book = new[] { Line("Book", 100), Line("Is that ok for you?", 140) };
        Assert.That(PrivacyRedactor.SearchLines(book, "OK", Screen, false, new PointD(50, 105))!.Center.Y, Is.EqualTo(148).Within(0.01));
    }

    [Test]
    public void AWordOnlyFoundInTextIsReportedAsSuch()
    {
        var hit = PrivacyRedactor.SearchLines([Line("By going on you accept the Terms of Service and the rules.", 100)], "terms of service", Screen, false);
        Assert.That(hit!.IsInsideLongerText, Is.True);
        Assert.That(PrivacyRedactor.SearchLines([Line("Delete account", 100)], "account", Screen, false)!.LabelText, Is.EqualTo("Delete account"));
    }
}
