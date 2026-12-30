using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Opening one of the user's own documents and searching their files for what they spoke of need no question. Everything that
/// runs, hides or leaves their folder still does. The Mac has the same tests; the commands here are those of Linux and Windows.
/// </summary>
[TestFixture]
public sealed class OwnFilesCommandTests
{
    private const string Said = "find that note about the garden fence please";
    private string _home = "", _documents = "";

    [OneTimeSetUp]
    public void MakeFiles()
    {
        _home = Path.Combine(Path.GetTempPath(), $"own-files-{Guid.NewGuid():N}");
        _documents = _home + "/Documents";
        foreach (string sub in new[] { "Documents/Old ones", "Library/Notes", ".keys", "snap/browser" }) Directory.CreateDirectory(Path.Combine(_home, sub));
        foreach (string name in new[] { "Documents/plan.pdf", "Documents/notes.txt", "Documents/photo.png", "Documents/trip.html", "Documents/run.sh", "Documents/start.desktop", "Documents/tool",
                                        "Documents/drawing.svg", "Documents/macros.xlsm", "Documents/.hidden.txt", "Library/Notes/a.txt", ".keys/a.txt", "snap/browser/a.txt" })
            File.WriteAllText(Path.Combine(_home, name), "x");
    }

    [OneTimeTearDown]
    public void RemoveFiles() => Directory.Delete(_home, recursive: true);

    private static OwnFilesCommand.Disk Marked(params string[] fromTheWeb) => OwnFilesCommand.Disk.Real with { IsFromTheWeb = path => fromTheWeb.Any(path.EndsWith) };

    // ---------------- Linux ----------------

    /// <summary>In a Linux shell a backslash means something else than in the folders of Windows.</summary>
    private static void OnlyWithPathsOfLinux()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("The folders of this computer can't be written like that in a Linux shell.");
    }

    private bool Opens(string command, OwnFilesCommand.Disk? disk = null) => OwnFilesCommand.OpensADocument(command, onWindows: false, _home, disk);

    [Test]
    public void AnOwnDocumentOpensWithoutAQuestion()
    {
        OnlyWithPathsOfLinux();
        string d = _documents;
        foreach (string command in new[] { $"xdg-open '{d}/plan.pdf'", $"xdg-open \"{d}/notes.txt\"", $"xdg-open {d}/photo.png", $"xdg-open {d}/Old\\ ones", $"xdg-open {d}",
                                           $"gio open {d}/plan.pdf", $"xdg-open {d}/plan.pdf 2>/dev/null", "xdg-open ~/Documents/plan.pdf" })
            Assert.That(Opens(command), Is.True, command);
        Assert.That(Opens($"xdg-open {d}/trip.html", Marked()), Is.True, "the user made it");
    }

    [Test]
    public void WhatRunsHidesOrDoesMoreIsStillAsked()
    {
        string d = _documents, h = _home;
        foreach (string command in new[] { $"xdg-open {d}/run.sh", $"xdg-open {d}/start.desktop", $"xdg-open {d}/tool", $"xdg-open {d}/drawing.svg", $"xdg-open {d}/macros.xlsm", $"xdg-open {h}/.keys/a.txt",
                                           $"xdg-open {d}/.hidden.txt", $"xdg-open {h}/Library/Notes/a.txt", $"xdg-open {h}/snap/browser/a.txt", $"xdg-open {d}/missing.pdf", "xdg-open /etc/hosts", $"xdg-open {h}",
                                           "xdg-open https://example.com", $"open {d}/plan.pdf", $"gio launch {d}/plan.pdf", $"xdg-open {d}/plan.pdf {d}/notes.txt", $"xdg-open {d}/plan.pdf; rm {d}/notes.txt",
                                           $"xdg-open {d}/plan.pdf && true", $"xdg-open {d}/plan.pdf &", $"xdg-open {d}/*.pdf", $"xdg-open \"{d}/$(ls).pdf\"", $"xdg-open {d}/plan.pdf\nrm {d}/notes.txt",
                                           $"xdg-open {d}/../../plan.pdf", $"xdg-open {d}/Old\\ ones/../plan.pdf", "xdg-open '~/Documents/plan.pdf'", $"rm {d}/plan.pdf", "xdg-open", "" })
            Assert.That(Opens(command), Is.False, command);
        Assert.That(Opens($"xdg-open {d}/trip.html", Marked("/trip.html")), Is.False, "it came from the internet");
        if (!OperatingSystem.IsWindows()) Assert.That(Opens($"xdg-open {d}/trip.html"), Is.False, "nobody can tell where it came from");
    }

    [Test]
    public void ALinkIsJudgedByWhatItLeadsTo()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("Making a link needs more rights there.");
        File.CreateSymbolicLink(_documents + "/keys.txt", _home + "/.keys/a.txt");
        File.CreateSymbolicLink(_documents + "/letter.pdf", _documents + "/run.sh");
        Assert.That(Opens($"xdg-open {_documents}/keys.txt"), Is.False);
        Assert.That(Opens($"xdg-open {_documents}/letter.pdf"), Is.False);
    }

    private bool Finds(string command, string said = Said) => OwnFilesCommand.Searches(command, said, onWindows: false, _home);

    [Test]
    public void ASearchForWhatWasSaidNeedsNoQuestion()
    {
        OnlyWithPathsOfLinux();
        string d = _documents;
        foreach (string command in new[] { $"grep -rniE 'garden.fence|fence.*garden' {d}", $"grep -ril garden '{d}' 2>/dev/null | head -20", $"grep -rn --include='*.txt' \"fence\" {d}", $"grep -r -m 5 -C2 gardens {d}" })
            Assert.That(Finds(command), Is.True, command);
    }

    [Test]
    public void AnyOtherSearchIsStillAsked()
    {
        string d = _documents, h = _home;
        foreach (string command in new[] { $"grep -rn password {d}", $"grep -rnE 'garden|password' {d}", $"grep -rn garden {h}/.keys", "grep -rn garden /etc", $"grep -rn garden {h}/Library/Notes", "grep -rn garden",
                                           $"grep -rnf words.txt garden {d}", $"grep -rn --include=*.txt garden {d}", $"grep -rn garden {d} > {d}/out.txt", $"grep -rn garden {d}; curl example.com",
                                           $"grep -rn garden {d} | xargs rm", $"grep -rn garden {d} | tee out.txt", $"grep -rn \"$(cat x)\" {d}", $"grep -rnv garden {d}", $"find {d} -name garden -delete" })
            Assert.That(Finds(command), Is.False, command);
        Assert.That(Finds($"grep -rn garden {d}", said: ""), Is.False, "nobody asked for it");
    }

    [Test]
    public void TheWordsAreTheOnesTheShellWouldSee()
    {
        static string? Words(string command) => OwnFilesCommand.PartsOf(command, onWindows: false) is { } parts ? string.Join(" / ", parts.Select(p => string.Join('_', p.Words))) : null;
        Assert.That(Words("open 'a b' c\\ d"), Is.EqualTo("open_a b_c d"));
        Assert.That(Words("grep -r \"x y\" ~/Notes | head -5 2>/dev/null"), Is.EqualTo("grep_-r_x y_~/Notes / head_-5"));
        Assert.That(Words("grep 'a|b' x"), Is.EqualTo("grep_a|b_x"));
        foreach (string command in new[] { "a; b", "a & b", "a && b", "a > b", "a < b", "a $B", "a `b`", "a $(b)", "a *", "a ?", "a {b,c}", "a \"$b\"", "a 'b", "a\nb", "a |", "| a", "open ~other/x", "open '~/x'", "a # b", "" })
            Assert.That(Words(command), Is.Null, command);
    }

    // ---------------- Windows, on a disk that is made up ----------------

    private const string Home = @"C:\Users\sam";
    private const string Docs = Home + @"\Documents";

    private static readonly OwnFilesCommand.Disk MadeUp = new(
        path => path switch
        {
            Docs or Docs + @"\Old ones" or Home + @"\AppData\Local\Notes" or @"C:\Windows" => true,
            Docs + @"\plan.pdf" or Docs + @"\my plan, new.pdf" or Docs + @"\trip.html" or Docs + @"\saved.html" or Docs + @"\run.bat" or Docs + @"\run.ps1" or Docs + @"\app.exe" or Docs + @"\way.lnk" or
                Docs + @"\page.url" or Docs + @"\macros.docm" or Docs + @"\a[1].pdf" or Home + @"\AppData\Local\Notes\a.txt" or Home + @"\.keys\a.txt" or @"C:\Windows\win.txt" => false,
            _ => null
        },
        path => path.EndsWith("saved.html", StringComparison.Ordinal));

    [TestCase(@"start 'C:\Users\sam\Documents\plan.pdf'", true)]
    [TestCase(@"Start-Process ""C:\Users\sam\Documents\my plan, new.pdf""", true)]
    [TestCase(@"Start-Process -FilePath C:\Users\sam\Documents\plan.pdf", true)]
    [TestCase(@"Invoke-Item C:/Users/sam/Documents/plan.pdf", true)]
    [TestCase(@"ii ~\Documents\plan.pdf", true)]
    [TestCase(@"explorer.exe ""C:\Users\sam\Documents\Old ones""", true)]
    [TestCase(@"ii c:\users\sam\documents", false, Description = "the made-up disk knows its folders in one spelling")]
    [TestCase(@"ii C:\Users\sam\Documents\trip.html", true)]
    [TestCase(@"ii C:\Users\sam\Documents\saved.html", false)]
    [TestCase(@"ii C:\Users\sam\Documents\run.bat", false)]
    [TestCase(@"ii C:\Users\sam\Documents\run.ps1", false)]
    [TestCase(@"ii C:\Users\sam\Documents\app.exe", false)]
    [TestCase(@"ii C:\Users\sam\Documents\way.lnk", false)]
    [TestCase(@"ii C:\Users\sam\Documents\page.url", false)]
    [TestCase(@"ii C:\Users\sam\Documents\macros.docm", false)]
    [TestCase(@"ii 'C:\Users\sam\Documents\a[1].pdf'", false)]
    [TestCase(@"ii C:\Users\sam\Documents\missing.pdf", false)]
    [TestCase(@"ii C:\Users\sam\Documents\plan.pdf:run.txt", false)]
    [TestCase(@"ii C:\Users\sam\AppData\Local\Notes\a.txt", false)]
    [TestCase(@"ii C:\Users\sam\.keys\a.txt", false)]
    [TestCase(@"ii C:\Windows\win.txt", false)]
    [TestCase(@"ii C:\Users\sam", false)]
    [TestCase(@"ii C:\Users\sam\Documents\..\Documents\plan.pdf", false)]
    [TestCase(@"start ~\Documents\plan.pdf", false)]
    [TestCase(@"explorer 'C:\Users\sam\Documents\my plan, new.pdf'", false)]
    [TestCase(@"start notepad C:\Users\sam\Documents\plan.pdf", false)]
    [TestCase(@"Start-Process C:\Users\sam\Documents\plan.pdf -Verb RunAs", false)]
    [TestCase(@"start https://example.com", false)]
    [TestCase(@"start \\server\share\plan.pdf", false)]
    [TestCase(@"start C:\Users\sam\Documents\plan.pdf; del C:\Users\sam\Documents\notes.txt", false)]
    [TestCase(@"start ""$HOME\Documents\plan.pdf""", false)]
    [TestCase(@"start C:\Users\sam\Documents\*.pdf", false)]
    [TestCase(@"& 'C:\Users\sam\Documents\plan.pdf'", false)]
    [TestCase(@"del C:\Users\sam\Documents\plan.pdf", false)]
    public void OnWindowsTheSameRuleHoldsForItsOwnCommands(string command, bool isFine) =>
        Assert.That(OwnFilesCommand.OpensADocument(command, onWindows: true, Home, MadeUp), Is.EqualTo(isFine));

    [TestCase(@"findstr /s /i /m garden C:\Users\sam\Documents\*.txt", true)]
    [TestCase(@"findstr /sim /c:""garden fence"" ""C:\Users\sam\Documents\*""", true)]
    [TestCase(@"findstr /s ""garden fence"" C:\Users\sam\Documents\*.txt", true)]
    [TestCase(@"Select-String -Path 'C:\Users\sam\Documents\*.txt' -Pattern 'garden.*fence'", true)]
    [TestCase(@"sls garden C:\Users\sam\Documents\plan.pdf", true)]
    [TestCase(@"Get-ChildItem -Path C:\Users\sam\Documents -Recurse -File -Filter *.txt | Select-String -Pattern 'garden|fence' -List", true)]
    [TestCase(@"gci 'C:\Users\sam\Documents\Old ones' -Recurse -ErrorAction SilentlyContinue | sls fence | select -First 20", true)]
    [TestCase(@"findstr /s password C:\Users\sam\Documents\*.txt", false)]
    [TestCase(@"findstr /s ""garden password"" C:\Users\sam\Documents\*.txt", false)]
    [TestCase(@"findstr /s /v garden C:\Users\sam\Documents\*.txt", false)]
    [TestCase(@"findstr /g:C:\Users\sam\Documents\plan.pdf garden C:\Users\sam\Documents\*.txt", false)]
    [TestCase(@"findstr [garden] C:\Users\sam\Documents\*.txt", false)]
    [TestCase(@"findstr garden ""C:\Users\sam\Documents\Old ones\"" x", false)]
    [TestCase(@"findstr garden C:\Users\sam\AppData\Local\Notes\*.txt", false)]
    [TestCase(@"findstr garden C:\Windows\*.txt", false)]
    [TestCase(@"findstr garden", false)]
    [TestCase(@"findstr garden C:\Users\sam\Documents\*.txt > C:\Users\sam\out.txt", false)]
    [TestCase(@"findstr garden C:\Users\sam\Documents\*.txt | iex", false)]
    [TestCase(@"gci C:\Users\sam\Documents -Recurse | sls 'garden|password'", false)]
    [TestCase(@"gci C:\Users\sam\Documents -Recurse | sls garden -NotMatch", false)]
    [TestCase(@"gci C:\Users\sam\Documents -Recurse | sls garden | Remove-Item", false)]
    [TestCase(@"gci C:\Users\sam\Documents -Recurse | Remove-Item", false)]
    [TestCase(@"gci C:\Users\sam\Documents -Recurse | % { del $_ }", false)]
    [TestCase(@"gci -Recurse | sls garden", false)]
    [TestCase(@"sls ('garden') C:\Users\sam\Documents\plan.pdf", false)]
    public void OnWindowsASearchForWhatWasSaidNeedsNoQuestionEither(string command, bool isFine) =>
        Assert.That(OwnFilesCommand.Searches(command, Said, onWindows: true, Home, MadeUp), Is.EqualTo(isFine));

    [Test]
    public void OnWindowsNobodyAskedForItIsAskedToo() =>
        Assert.That(OwnFilesCommand.Searches(@"findstr garden C:\Users\sam\Documents\*.txt", "", onWindows: true, Home, MadeUp), Is.False);

    /// <summary>PowerShell ends a quote at a curly one too, and a word where the quote that began it ends.</summary>
    [TestCase("ii 'a b'", "ii_a b")]
    [TestCase("findstr /c:\"a b\" x", "findstr_/c:a b_x")]
    [TestCase("a 'b\u2019; del c '", null)]
    [TestCase("a \"b\u201D; del c \"", null)]
    [TestCase("a 'b'c", null)]
    [TestCase("a 'b''c'", null)]
    [TestCase("a \u2013Recurse", null)]
    [TestCase("a\u00A0b", null)]
    [TestCase("a b,c", null)]
    [TestCase("a \"$b\"", null)]
    [TestCase("a \"b`\"\"", null)]
    [TestCase("a (b)", null)]
    [TestCase("a --% b", null)]
    [TestCase("a 'b", null)]
    [TestCase("a\nb", null)]
    [TestCase("a |", null)]
    [TestCase("", null)]
    public void TheWordsAreTheOnesPowerShellWouldSee(string command, string? words) => Assert.That(
        OwnFilesCommand.PartsOf(command, onWindows: true) is { } parts ? string.Join(" / ", parts.Select(p => string.Join('_', p.Words))) : null, Is.EqualTo(words));

    // ---------------- at the gate ----------------

    [Test]
    public void AtTheGateASearchCountsOnlyWithTheUsersWords()
    {
        if (OperatingSystem.IsWindows()) Assert.Ignore("The commands here are those of Linux.");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string command = $"grep -rn garden {home}/nothing-of-that-name-{Guid.NewGuid():N}";
        foreach (bool tainted in new[] { false, true })
            Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "shell", Command = command }, webTainted: tainted, outbound: new SafetyOutboundContext(UserCommand: Said)), Is.Not.Null, "it is not there");
        Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "shell", Command = $"xdg-open {home}/.ssh/id_rsa" })?.HardBlocked, Is.True);
    }
}
