using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class OpenWindowsTests
{
    private static readonly (string Name, string Id)[] StartMenu =
    [
        ("LibreOffice", "TheDocumentFoundation.LibreOffice.Startcenter"),
        ("LibreOffice Writer", "TheDocumentFoundation.LibreOffice.Writer"),
        ("LibreOffice Calc", "TheDocumentFoundation.LibreOffice.Calc"),
        ("Microsoft Edge", "MSEdge"),
        ("Shop", "MSEdge._crx_shop"),
        ("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        ("Zoom Workplace", "zoom.us.Zoom")
    ];

    private static readonly IReadOnlySet<string> Nothing = new HashSet<string>();

    private static OpenWindow Window(string title, string process, string id = "", string? app = null) =>
        new(title, new RunningAppInfo(4000 + title.Length, app ?? process, process, title.Length + 1), id);

    private static List<string> Of(AppToOpen app, params OpenWindow[] windows) => [.. OpenWindows.Of(app, windows, NameOf).Select(w => w.Title)];

    private static string NameOf(string id) => StartMenu.FirstOrDefault(a => a.Id == id).Name ?? string.Empty;

    // All parts of the office suite run in the one program "soffice.bin", so only the id of the window tells them apart.
    [Test]
    public void PartsOfAnOfficeSuiteAreToldApart()
    {
        OpenWindow[] open =
        [
            Window("plan.ods - LibreOffice Calc", "soffice.bin", "TheDocumentFoundation.LibreOffice.Calc"),
            Window("plan.odt - LibreOffice Writer", "soffice.bin", "TheDocumentFoundation.LibreOffice.Writer")
        ];
        Assert.That(Of(new AppToOpen(["LibreOffice Writer"], @"C:\Program Files\LibreOffice\program\swriter.exe"), open), Is.EqualTo(new[] { "plan.odt - LibreOffice Writer" }));
        Assert.That(Of(new AppToOpen(["LibreOffice Impress"], @"C:\Program Files\LibreOffice\program\simpress.exe"), open), Is.Empty);
    }

    [Test]
    public void AWebPageInstalledAsAnAppIsNotAWindowOfItsBrowser()
    {
        OpenWindow[] open = [Window("Shop", "msedge", "MSEdge._crx_shop"), Window("News - Microsoft Edge", "msedge", "MSEdge.UserData.Profile1")];
        Assert.That(Of(new AppToOpen(["Edge", "Microsoft Edge"], @"C:\Edge\msedge.exe"), open), Is.EqualTo(new[] { "News - Microsoft Edge" }));
        Assert.That(Of(new AppToOpen(["Shop"], string.Empty, "MSEdge._crx_shop"), open), Is.EqualTo(new[] { "Shop" }));
    }

    [Test]
    public void AProgramThatHandsOverToAnotherIsFoundByItsName() =>
        Assert.That(Of(new AppToOpen(["calc", "Calculator"], @"C:\Windows\System32\calc.exe"), Window("Calculator", "CalculatorApp", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")),
            Is.EqualTo(new[] { "Calculator" }));

    [Test]
    public void AnAppAskedForByTheStartOfItsNameIsFoundByItsProgram()
    {
        OpenWindow meeting = Window("Zoom Workplace", "Zoom", "zoom.us.Zoom", app: "Zoom Meetings");
        Assert.That(Of(new AppToOpen(["Zoom"], @"C:\Zoom\bin\Zoom.exe"), meeting), Is.EqualTo(new[] { "Zoom Workplace" }));
        Assert.That(Of(new AppToOpen(["Zoom"], @"C:\Other\zoomit.exe"), meeting), Is.Empty);
    }

    [Test]
    public void AProgramThatStartsUnderAnotherNameIsFoundByWhatItCallsItself() =>
        Assert.That(Of(new AppToOpen(["Notes"], @"C:\Notes\launcher.exe"), Window("Shopping", "notes-main", app: "Notes"), Window("Notes", "chrome", app: "Google Chrome")),
            Is.EqualTo(new[] { "Shopping" }));

    [Test]
    public void AWindowWithoutAnIdBelongsToItsProgram()
    {
        OpenWindow[] open = [Window("Untitled - Notepad", "notepad"), Window("notepad.exe - News", "chrome"), Window("plan.txt - Notepad", "Notepad", "an.id.that.no.menu.has")];
        Assert.That(Of(new AppToOpen(["Notepad"], @"C:\Windows\System32\notepad.exe"), open), Is.EqualTo(new[] { "Untitled - Notepad", "plan.txt - Notepad" }));
    }

    [Test]
    public void AnAppKnownOnlyByItsIdDoesNotTakeWindowsThatNothingIsKnownOf() =>
        Assert.That(Of(new AppToOpen(["Calculator"], string.Empty, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), Window("Something", "")), Is.Empty);

    [TestCase("plan.odt - LibreOffice Writer", "plan.odt", true)]
    [TestCase("plan.odt \u2014 Writer", "Plan.odt", true)]
    [TestCase("plan.odt", "plan.odt", true)]
    [TestCase("plan.odt - LibreOffice Writer", "plan.odt - LibreOffice Writer", true)]
    [TestCase("plan.odt - LibreOffice Writer", "plan", false)]
    [TestCase("Settings of the shop - Google Chrome", "Settings", false)]
    [TestCase("plan.odt - LibreOffice Writer", "", false)]
    [TestCase("*plan.txt - Notepad", "plan.txt", true)]
    [TestCase("\u25cf a.py - project - Visual Studio Code", "a.py", true)]
    [TestCase("*plan.txt - Notepad", "*plan.txt - Notepad", true)]
    [TestCase(".profile - Editor", ".profile", true)]
    [TestCase("***", "plan", false)]
    public void AWindowIsNamedByItsTitle(string title, string name, bool expected) =>
        Assert.That(OpenWindows.IsTitle(title, name), Is.EqualTo(expected));

    [Test]
    public void OnlyTitlesThatAreNobodysSecretAreTold()
    {
        OpenWindow[] others =
        [
            Window("plan.txt - Notepad", "notepad"), Window("", "notepad"), Window("News - Google Chrome", "chrome", app: "Google Chrome"),
            Window("Vault", "KeePassXC"), Window("Diary", "journal")
        ];
        Assert.That(OpenWindows.TitlesToTell(others, new HashSet<string> { "journal" }), Is.EqualTo(new[] { "plan.txt - Notepad" }));
        Assert.That(OpenWindows.TitlesToTell(others, Nothing), Is.EqualTo(new[] { "plan.txt - Notepad", "Diary" }));
    }

    [Test]
    public void NoMoreThanEightTitlesAreTold() =>
        Assert.That(OpenWindows.TitlesToTell(Enumerable.Range(1, 20).Select(i => Window($"{i}.txt - Notepad", "notepad")), Nothing), Has.Count.EqualTo(8));

    [Test]
    public void WhatIsSaidTellsWhetherAnythingMovedAndHowToGetTheOthers()
    {
        var switched = OpenWindows.CameForward("Notepad", wasInFront: false, ["a.txt - Notepad", "b.txt - Notepad"]);
        Assert.That(switched.Output, Is.EqualTo("Switched to Notepad. It has more windows, `open_app` with the title brings one forward: 'a.txt - Notepad', 'b.txt - Notepad'"));
        Assert.That((switched.Ok, switched.WasOpen, switched.WasInFront), Is.EqualTo((true, true, false)));

        var inFront = OpenWindows.CameForward("Notepad", wasInFront: true);
        Assert.That(inFront.Output, Is.EqualTo("Notepad is open and in front"));
        Assert.That((inFront.Ok, inFront.WasOpen, inFront.WasInFront), Is.EqualTo((true, true, true)));
    }
}
