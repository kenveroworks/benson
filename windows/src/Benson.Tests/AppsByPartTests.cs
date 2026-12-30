using System.Collections.Concurrent;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.WritingModel;

namespace Benson.Tests;

/// <summary>"Open notes" opens the app for notes that is here, and "open Notepad and Paint" opens both, without the AI.</summary>
[TestFixture]
public sealed class AppsByPartTests
{
    /// <summary>What a spell checker would call a word, of those said here.</summary>
    private sealed class Ordinary : IEverydayWords
    {
        private static readonly HashSet<string> Known =
            [.. "notes note security backup disk sound computer event remote server file files chat link music photo photos map maps drive start get media player page menu power camera text document viewer writer print game team clock tips epic steam zoom".Split(' ')];
        public bool? Contains(string word) => Known.Contains(word.ToLowerInvariant());
    }

    /// <summary>A usual Windows 11 at home.</summary>
    private static readonly string[] Home =
    [
        "Calculator", "Calendar", "Camera", "Character Map", "Clock", "Command Prompt", "Computer Management", "Control Panel", "Copilot", "Disk Cleanup", "Event Viewer", "Feedback Hub",
        "File Explorer", "FileZilla", "Game Bar", "Get Help", "Get Started", "Google Chrome", "Google Chat", "LinkedIn", "Local Security Policy", "Maps", "Media Player", "Microsoft Edge", "Microsoft Store", "Notepad",
        "OBS Studio", "OneDrive", "OneNote", "Outlook (classic)", "Outlook (new)", "Paint", "Phone Link", "Photos", "PowerPoint", "PowerShell 7 (x64)", "Recovery Drive", "Remote Desktop Connection",
        "Settings", "Snipping Tool", "Sound Recorder", "Spotify", "Sticky Notes", "System Configuration", "System Information", "Task Manager", "Task Scheduler", "Terminal",
        "Visual Studio 2022", "Visual Studio Code", "VLC media player", "Windows Backup", "Windows PowerShell", "Windows PowerShell (x86)", "Windows PowerShell ISE", "Windows Security", "Windows Server Backup",
        "Adobe Photoshop 2026", "Epic Games Launcher", "Docker Desktop", "WhatsApp", "Word", "Xbox", "Ubisoft Connect"
    ];

    /// <summary>GNOME with what people add to it.</summary>
    private static readonly string[] Gnome =
    [
        "Activity Monitor", "Android Studio", "Archive Manager", "Characters", "Disk Usage Analyzer", "Disks", "Document Viewer", "Files", "Firefox Web Browser", "GNU Image Manipulation Program", "LibreOffice", "LibreOffice Calc",
        "LibreOffice Draw", "LibreOffice Impress", "LibreOffice Writer", "Main Menu", "RStudio", "Rhythmbox", "Software Updater", "Text Editor", "Thunderbird Mail", "Tor Browser", "Transmission", "Video Player"
    ];

    private static string? Opened(string command, string[] installed, bool hasWords = true) =>
        OpenPhrases.App(command) is { } app ? AppsByPart.Match(app.Name, installed.Select(static n => new NamedThing(n, NamePlace.Mine, new(NamedTargetKind.App, n))),
            hasWords ? new Ordinary() : null, app.Words.StartsWith("my ", StringComparison.Ordinal), app.Kind == OpenedKind.App).Verdict.One?.Name : null;

    [TestCase("open notes", "Sticky Notes")]
    [TestCase("open my notes", "Sticky Notes")]
    [TestCase("open the sticky notes app", "Sticky Notes")]
    [TestCase("open note", "OneNote")]
    [TestCase("open photoshop", "Adobe Photoshop 2026")]
    [TestCase("launch obs", "OBS Studio")]
    [TestCase("open vlc", "VLC media player")]
    [TestCase("open docker", "Docker Desktop")]
    [TestCase("open epic games", "Epic Games Launcher")]
    [TestCase("open remote desktop", "Remote Desktop Connection")]
    [TestCase("open visual studio", "Visual Studio 2022")]
    [TestCase("open snipping", "Snipping Tool")]
    [TestCase("open security", "Windows Security")]
    [TestCase("open backup", "Windows Backup")]
    [TestCase("open powershell", "PowerShell 7 (x64)")]
    [TestCase("open windows powershell", "Windows PowerShell")]
    [TestCase("open the link app", "Phone Link")]
    [TestCase("open map", "Maps")]
    [TestCase("open my photo", "Photos")]
    [TestCase("open calc", "Calculator")]
    [TestCase("open calculators", "Calculator")]
    [TestCase("open ubisoft", "Ubisoft Connect")]
    public void APartOfANameIsEnough(string command, string app) => Assert.That(Opened(command, Home), Is.EqualTo(app));

    [TestCase("open libre office writer", "LibreOffice Writer")]
    [TestCase("open writer", "LibreOffice Writer")]
    [TestCase("open calc", "LibreOffice Calc")]
    [TestCase("open rhythm box", "Rhythmbox")]
    [TestCase("open thunderbird", "Thunderbird Mail")]
    [TestCase("open tor", "Tor Browser")]
    [TestCase("open my mail", "Thunderbird Mail")]
    public void AlsoOnLinux(string command, string app) => Assert.That(Opened(command, Gnome), Is.EqualTo(app));

    // Ordinary words, several that fit as well, what goes somewhere, and what is a page.
    [TestCase("open disk")]
    [TestCase("open sound")]
    [TestCase("open computer")]
    [TestCase("open my computer")]
    [TestCase("open event")]
    [TestCase("open file")]
    [TestCase("open link")]
    [TestCase("open chat")]
    [TestCase("open window")]
    [TestCase("open start")]
    [TestCase("open get")]
    [TestCase("open task")]
    [TestCase("open system")]
    [TestCase("open visual")]
    [TestCase("open drive")]
    [TestCase("open power")]
    [TestCase("open my games")]
    [TestCase("open my obs")]
    [TestCase("open outlook")]
    [TestCase("open tv")]
    [TestCase("go to notes")]
    [TestCase("start notes")]
    [TestCase("open notes and write hello")]
    public void AnythingElseIsNotGuessed(string command) => Assert.That(Opened(command, Home), Is.Null);

    [Test]
    public void WithoutAWordListOnlyTheLastWordCounts()
    {
        Assert.That(Opened("open obs", Home, hasWords: false), Is.Null);
        Assert.That(Opened("open notes", Home, hasWords: false), Is.EqualTo("Sticky Notes"));
        Assert.That(Opened("open epic games", Home, hasWords: false), Is.EqualTo("Epic Games Launcher"));
    }

    [Test]
    public void OfSeveralTheModelGetsTheNames()
    {
        var found = AppsByPart.Match("studio", Gnome.Append("Visual Studio").Select(static n => new NamedThing(n, NamePlace.Mine, new(NamedTargetKind.App, n))));
        Assert.That(found.Verdict.One, Is.Null);
        Assert.That(found.Verdict.Closest.Select(static t => t.Name), Is.EquivalentTo(new[] { "Android Studio", "Visual Studio" }));
    }

    // ---------------- several in one command ----------------

    [TestCase("open notepad and brave", "notepad+|brave")]
    [TestCase("open notepad, my calendar app and the calculator please", "notepad+|calendar|calculator")]
    [TestCase("open slack, and then open spotify", "slack+|spotify+")]
    [TestCase("launch Blender & Krita", "Blender+|Krita")]
    [TestCase("open notepad", null)]
    [TestCase("open notepad and write a long poem about the sea", null)]
    [TestCase("go to my notes and paint", null)]
    [TestCase("write to Anna and open notepad", null)]
    public void SeveralAreTakenApart(string command, string? parts) =>
        Assert.That(OpenPhrases.Several(command) is { } several ? string.Join('|', several.Select(static p => p.Name + (p.HasVerb ? "+" : ""))) : null, Is.EqualTo(parts));

    private static LoopTests.Desk Desk(out ConcurrentQueue<string> opened, params string[] installed)
    {
        var desk = new LoopTests.Desk(_ => [new(0, """{"plan":"Nothing is left to do.","actions":[],"done":true}""")]);
        var all = opened = new();
        desk.Tools.Installed.AddRange(installed);
        desk.Brain.EverydayWords = new Ordinary();
        desk.Tools.WhenAppOpened = name =>
        {
            if (installed.FirstOrDefault(i => BrowserUrlHelpers.CanonicalAppName(i) == BrowserUrlHelpers.CanonicalAppName(name)) is not { } app) return new(false, $"Application not found: {name}") { IsMissing = true };
            all.Enqueue(app);
            return new(true, $"Opened {app}");
        };
        return desk;
    }

    [CancelAfter(30_000)]
    [TestCase("open notes", "Sticky Notes")]
    [TestCase("open my notes", "Sticky Notes")]
    [TestCase("can you open my notes please?", "Sticky Notes")]
    [TestCase("open notepad and paint", "Notepad, Paint")]
    [TestCase("open notes and open obs", "Sticky Notes, OBS Studio")]
    [TestCase("open notepad, paint and the calculator", "Notepad, Paint, Calculator")]
    [TestCase("open browser", "Firefox")]
    [TestCase("open notepad for me please", "Notepad")]
    public async Task ItOpensWithoutTheModel(string command, string apps)
    {
        using var desk = Desk(out var opened, "Notepad", "Paint", "Calculator", "Sticky Notes", "OneNote", "OBS Studio", "Firefox", "Tor Browser");
        await desk.Do(command);
        Assert.That(string.Join(", ", opened), Is.EqualTo(apps));
        Assert.That(desk.Model.Requests, Is.Zero);
        Assert.That(desk.Questions, Is.Empty);
    }

    // The second is something to do, is not here, or could be another: then nothing is done before the model has looked.
    [CancelAfter(30_000)]
    [TestCase("open notepad and write")]
    [TestCase("open notepad and obs")]
    [TestCase("open notepad and gimp")]
    [TestCase("open notepad and youtube")]
    [TestCase("open the notes")]
    [TestCase("open a note")]
    [TestCase("open messages")]
    public async Task TheRestIsForTheModel(string command)
    {
        using var desk = Desk(out var opened, "Notepad", "LibreOffice Writer", "Sticky Notes", "OBS Studio");
        await desk.Do(command);
        Assert.That(opened, Is.Empty);
        Assert.That(desk.Model.Requests, Is.GreaterThan(0));
    }

    [Test, CancelAfter(30_000)]
    public async Task AHiddenAppStaysClosed()
    {
        using var desk = Desk(out var opened, "Notepad", "Sticky Notes");
        desk.State.ExcludedPrivacyApps = "Sticky Notes";
        await desk.Do("open notepad and open notes");
        Assert.That(opened, Is.Empty);
    }

    [Test, CancelAfter(30_000)]
    public async Task TheModelIsToldWhatIsInstalledInstead()
    {
        using var desk = new LoopTests.Desk(turn => turn == 1
            ? [new(0, """{"actions":[{"op":"open_app","target":"Notes"}]}""")]
            : [new(0, """{"plan":"Nothing is left to do.","actions":[],"done":true}""")]);
        desk.Tools.Installed.AddRange(["Notepad", "Sticky Notes"]);
        desk.Tools.WhenAppOpened = static name => new(false, $"Application not found: {name}") { IsMissing = true };
        await desk.Do("I would like to jot something down");
        Assert.That(desk.Told(), Does.Contain("Installed: \\\"Sticky Notes\\\" (app)").Or.Contain("Installed: \"Sticky Notes\" (app)"));
    }
}
