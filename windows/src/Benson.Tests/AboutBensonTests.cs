using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What Settings and the bar say about Benson: examples, links, and the licences of what is in it.</summary>
[TestFixture]
public sealed class AboutBensonTests
{
    [Test]
    public void ThePlaceholdersGoRound()
    {
        Assert.That(ThingsToTry.Placeholder(0, "Benson"), Is.EqualTo("Ask Benson anything\u2026"));
        int length = Enumerable.Range(1, 100).First(i => ThingsToTry.Placeholder(i, "Benson") == ThingsToTry.Placeholder(0, "Benson"));
        Assert.That(length, Is.GreaterThan(1));
        Assert.That(ThingsToTry.Placeholder(-1, "Benson"), Is.EqualTo(ThingsToTry.Placeholder(length - 1, "Benson")));
    }

    [TestCase("benson", "Benson")]
    [TestCase("hey benson", "Benson")]
    [TestCase(" Hey  Athena ", "Athena")]
    [TestCase("mister smith", "Mister Smith")]
    [TestCase("hey", "Hey")]
    [TestCase("heyward", "Heyward")]
    [TestCase("McKenzie", "McKenzie")]
    public void TheBarAsksForTheNameThePersonChose(string wakeWord, string name)
    {
        Assert.That(WakePhraseChoice.AssistantName(wakeWord), Is.EqualTo(name));
        Assert.That(ThingsToTry.Placeholder(0, name), Is.EqualTo($"Ask {name} anything\u2026"));
    }

    /// <summary>What is shown as the way to make a shortcut has to make one, whoever reads it out.</summary>
    [Test]
    public void TheExampleOfAShortcutMakesOne()
    {
        string typed = Enumerable.Range(0, 10).Select(i => ThingsToTry.Placeholder(i, "Benson")).First(p => p.Contains("when I say"));
        Assert.That(VoiceShortcutStore.ParseVoiceCommand(typed["Try: ".Length..]), Is.EqualTo(new ShortcutVoiceCommand("good morning", "open Mail")));
    }

    /// <summary>A form names the version, the system and the model, and nothing of what they said or own.</summary>
    [Test]
    public void TheFormsAreFilledInWithNothingPersonal()
    {
        string windows = AboutBenson.WindowsName(new Version(10, 0, 26200));
        string computer = AboutBenson.Computer("1.1.1", windows, LLMProviderChoice.Custom, "my-own/secret-model");
        Assert.That(computer, Is.EqualTo("Benson 1.1.1, Windows 11 build 26200, local or custom model"));
        Assert.That(AboutBenson.Bug.Address(computer).AbsoluteUri, Is.EqualTo(
            "https://github.com/kenveroworks/benson/issues/new?template=bug.yml&system=Benson%201.1.1%2C%20Windows%2011%20build%2026200%2C%20local%20or%20custom%20model"));
        Assert.That(AboutBenson.Feedback.Address("a & b").AbsoluteUri, Does.EndWith("?template=feedback.yml&system=a%20%26%20b"));
        foreach (var page in AboutBenson.Links.Where(l => l.Form is null))
            Assert.That(page.Address(computer).AbsoluteUri, Is.EqualTo(page.Url), "a page without a form learns nothing");
        Assert.That(AboutBenson.WindowsName(new Version(10, 0, 19045)), Is.EqualTo("Windows 10 build 19045"));
        Assert.That(AboutBenson.Computer("1.1.1", "Ubuntu 26.04 LTS", LLMProviderChoice.OpenRouter, OpenRouterCatalog.DeepSeekFlashModel),
            Is.EqualTo("Benson 1.1.1, Ubuntu 26.04 LTS, DeepSeek V4.1 Flash on OpenRouter"));
        Assert.That(AboutBenson.Computer("1.1.1", windows, LLMProviderChoice.Auto, string.Empty), Does.EndWith(", Anthropic"));
    }

    /// <summary>GitHub fills in a field by its name in the form.</summary>
    [Test]
    public void TheFormsAreThere_WithAFieldForTheComputer()
    {
        string[] forms = [.. AboutBenson.Links.Select(l => l.Form).OfType<string>()];
        Assert.That(forms, Has.Length.EqualTo(2));
        foreach (string form in forms)
            Assert.That(File.ReadAllText(Path.Combine(Root(), ".github", "ISSUE_TEMPLATE", form)), Does.Contain("id: system"), form);
    }

    [Test]
    public void EveryLicenceThatShipsIsNamed()
    {
        string root = Root();
        string[] windows = Files(Path.Combine(root, "windows", "resources", "LICENSES"));
        string[] linux = Files(Path.Combine(root, "linux", "resources", "LICENSES"));
        Assert.That(Named(isLinux: false), Is.EquivalentTo(windows));
        // Linux ships its own texts and those of what it shares with Windows.
        Assert.That(Named(isLinux: true), Is.SupersetOf(linux));
        Assert.That(Named(isLinux: true).Except(linux), Is.SubsetOf(windows));

        string project = File.ReadAllText(Path.Combine(root, "linux", "src", "Benson.Linux", "Benson.Linux.csproj"));
        foreach (string shared in Named(isLinux: true).Except(linux)) Assert.That(project, Does.Contain(shared), "it has to be copied next to Benson");
    }

    [Test]
    public void ALicenceIsOpenedOnlyWhereItIs()
    {
        using var folder = new NameCheckTests.TempFolder();
        var credit = new AboutBenson.Credit("A", "", "MIT", "A.txt");
        Assert.That(AboutBenson.LicencePath(credit, folder.Path), Is.Null);
        File.WriteAllText(Path.Combine(folder.Path, "A.txt"), "text");
        Assert.That(AboutBenson.LicencePath(credit, folder.Path), Is.EqualTo(Path.Combine(folder.Path, "A.txt")));
        Assert.That(AboutBenson.LicencePath(credit with { File = null }, folder.Path), Is.Null);
    }

    private static string[] Named(bool isLinux) => [.. AboutBenson.Credits(isLinux).Select(c => c.File).OfType<string>()];
    private static string[] Files(string folder) => [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f))];

    private static string Root()
    {
        var at = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "linux", "resources", "LICENSES"))) at = at.Parent;
        return at?.FullName ?? throw new DirectoryNotFoundException("The repository is not above the tests.");
    }
}
