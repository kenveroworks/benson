using System.Text.RegularExpressions;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public class SettingsLookTests
{
    private static readonly SettingsLook Look = SettingsLook.Shared;

    [Test]
    public void EveryPageAndFeatureHasWordsAndAnIcon()
    {
        var ids = SettingsText.InSidebar.Select(static p => p.Id()).Concat(Enum.GetValues<SettingsFeature>().Select(static f => f.Id())).ToList();
        foreach (string id in ids)
        {
            Assert.That(Look.Icons, Does.ContainKey(id));
            var icon = Look.Icons[id];
            Assert.That(Look.Tones[icon.Tone], Has.Count.EqualTo(5).And.All.Match("^#[0-9A-F]{6}$"), id);
            Assert.That(icon.Layers, Is.Not.Empty, id);
            foreach (var layer in icon.Layers)
            {
                Assert.That(layer.Color, Is.AnyOf("paper", "ink", "tone", "tint"), id);
                Assert.That(Look.ColorOf(icon, layer), Does.StartWith("#"));
                // Only what all three systems read the same way.
                Assert.That(layer.Path, Does.StartWith("M "), id);
                Assert.That(Regex.Replace(layer.Path, @"[0-9.\-\s]", ""), Does.Match("^[MLHVCQZ]+$"), id);
            }
        }
        foreach (var page in SettingsText.InSidebar) Assert.That((page.Title(), page.Summary()), Is.Not.EqualTo((string.Empty, string.Empty)));
        foreach (var feature in Enum.GetValues<SettingsFeature>())
        {
            Assert.That(feature.Title(), Is.Not.Empty);
            // Both have to fit on one line of its card, in the same size.
            Assert.That(feature.Summary(), Has.Length.InRange(8, 31), feature.ToString());
            Assert.That(feature.Say(), Has.Length.LessThanOrEqualTo(31), feature.ToString());
        }
        Assert.That(Enum.GetValues<SettingsFeature>().Where(static f => f.Say().Length == 0), Is.EqualTo(new[] { SettingsFeature.Phone, SettingsFeature.CallNotes, SettingsFeature.VoiceId }), "these have a switch");
    }

    [Test]
    public void TheMacHasTheSamePagesAndFeaturesInTheSameOrder()
    {
        Assert.That(Look.Pages.Select(static p => p.Id), Is.EqualTo(SettingsText.InSidebar.Select(static p => p.Id())));
        var features = Enum.GetValues<SettingsFeature>().Select(static f => f.Id()).ToList();
        Assert.That(Look.Features.Select(static f => f.Id), Is.EqualTo(features));
        string mac = MacSource.Read("App/Settings/SettingsCatalog.swift");
        Assert.That(Regex.Match(mac, @"enum SettingsFeature[^{]*\{\s*case ([A-Za-z, ]+)").Groups[1].Value.Split(',', StringSplitOptions.TrimEntries), Is.EqualTo(features));
    }

    [Test]
    public void TheMacSaysTheSame()
    {
        string mac = MacSource.Read("App/Settings/FeaturesSettingsPage.swift");
        foreach (var feature in Enum.GetValues<SettingsFeature>())
            foreach (var (title, words) in feature.Lines())
                Assert.That((mac.Contains(title, StringComparison.Ordinal), mac.Contains(words, StringComparison.Ordinal)), Is.EqualTo((true, true)), words);
    }

    [TestCase(null, UpdateState.Idle, false, ExpectedResult = "Benson 2.1.0")]
    [TestCase(null, UpdateState.Idle, true, ExpectedResult = "Benson 2.1.0 \u00B7 Up to date")]
    [TestCase(null, UpdateState.Downloading, true, ExpectedResult = "Benson 2.1.0 \u00B7 Updating\u2026")]
    [TestCase(null, UpdateState.Ready, true, ExpectedResult = "Benson 2.1.0 \u00B7 Update ready")]
    [TestCase(null, UpdateState.Refused, true, ExpectedResult = "Benson 2.1.0 \u00B7 Update refused")]
    [TestCase("v2.2.0", UpdateState.Manual, true, ExpectedResult = "Benson 2.1.0 \u00B7 Update available")]
    public string TheVersionSaysWhetherThereIsANewerOne(string? available, UpdateState state, bool wasChecked) => SettingsText.VersionLine("2.1.0", available, state, wasChecked);

    [Test]
    public void AnotherNameStandsInTheWords()
    {
        Assert.That(SettingsFeature.Phone.Summary(), Is.EqualTo($"Use {AssistantName.Current} from your phone."));
        Assert.That((SettingsText.OfPhones(false, 2), SettingsText.OfPhones(true, 0), SettingsText.OfPhones(true, 1), SettingsText.OfPhones(true, 3)),
            Is.EqualTo((SettingsText.Off, "On, no phone yet", "1 phone", "3 phones")));
    }
}
