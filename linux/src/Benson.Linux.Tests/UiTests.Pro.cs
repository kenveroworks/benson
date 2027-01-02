using Avalonia.Controls;
using Avalonia.Threading;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

public sealed partial class UiTests
{
    private void BensonProStandsWhereTheKeyWould()
    {
        var secrets = new InMemorySecretStore();
        var state = StateOn(secrets);
        string said = """{"plan":"pro","active":true,"commands":{"used":4,"of":900},"images":{"used":3,"of":25},"live":{"used":661,"of":3600},"extra":0}""";
        List<Uri> opened = [];
        Task<bool> Open(Uri url)
        {
            opened.Add(url);
            return Task.FromResult(false);
        }
        var settings = new SettingsWindow(Host(state, secrets) with { Pro = new BensonProAccount(state, secrets, Open, () => new HttpClient(new Answers(said))) });
        bool Shows(string name) => PartsOf(settings).OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);
        bool ShowsKey() => PartsOf(settings).OfType<TextBox>().Any(static b => b.Watermark == "Paste your API key" && b.IsEffectivelyVisible);
        void Wait(string words)
        {
            for (int tries = 0; tries < 300 && !TextsOf(settings).Contains(words); tries++)
            {
                Thread.Sleep(10);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.That(TextsOf(settings), Does.Contain(words));
        }
        settings.Show();

        // With another provider it is one card, and under Advanced one more name in the list.
        foreach (var (part, isCard) in new[] { (SettingsWindow.Part.Cards, true), (SettingsWindow.Part.Advanced, false) })
        {
            settings.Go(SettingsTab.Model, null, part);
            Dispatcher.UIThread.RunJobs();
            Assert.That((Shows("ProCard"), Shows("ProRow")), Is.EqualTo((isCard, false)), part.ToString());
        }
        Assert.That(PartsOf(settings).OfType<ComboBox>().Single(static c => c.Name == "ProviderCombo").Items.OfType<ComboBoxItem>().Select(static i => i.Content), Does.Contain(BensonPro.Name));

        // Signed out: what it is, and the way to it.
        state.ProviderChoice = LLMProviderChoice.Pro;
        settings.Go(SettingsTab.Model);
        Wait(BensonPro.Offer);
        Assert.That((Shows("ProCard"), Shows("SourceCard")), Is.EqualTo((true, false)));

        // Signed in: what is left, and no field for a key.
        secrets.Save("kv_made_up_for_a_test", SecretAccount.Pro);
        state.RefreshSecretStatus();
        settings.Go(SettingsTab.Model, null, SettingsWindow.Part.Advanced);
        Wait("4 of 900 AI commands and 3 of 25 images used this month.");
        Assert.That((Shows("ProRow"), ShowsKey()), Is.EqualTo((true, false)));
        Press(settings, BensonPro.Account);
        Assert.That(opened.Single().AbsoluteUri, Is.EqualTo("https://usebenson.com/account/"));

        // Live is included, with the two voices that come with it. It says where the sound goes before anybody turns it on.
        settings.Go(SettingsTab.Features, SettingsFeature.Live);
        Wait("Included in Benson Pro: 12 of 60 minutes used this month.");
        Assert.That(state.UsesLive, Is.False);
        Assert.That(TextsOf(settings), Does.Contain(state.LiveOffer.Privacy));
        Assert.That(PartsOf(settings).OfType<ComboBox>().Single(static c => c.Name == "LiveModel").ItemCount, Is.EqualTo(2));

        // Usage says what is left of the month. Dollars are for who pays somebody else, too.
        settings.Go(SettingsTab.Usage);
        Wait("Need more?");
        var figures = PartsOf(settings).OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible && t.Inlines is { Count: 2 }).Select(static t => t.Inlines!.Text);
        Assert.That(figures, Is.SupersetOf(new[] { "4 of 900", "3 of 25", "12 of 60 min" }));
        Assert.That(TextsOf(settings), Does.Not.Contain(SettingsCards.WhatItCosts).And.Not.Contain(SettingsCards.OwnKeys));
        Press(settings, BensonPro.GetMore);
        Assert.That(opened[^1].AbsoluteUri, Is.EqualTo("https://usebenson.com/account/"));
        state.RecordUsage(900, 0, 90, 0.02, "OpenRouter");
        settings.Go(SettingsTab.Usage);
        Wait(SettingsCards.OwnKeys);

        // With another provider it is one card below that one, and comes back with a click.
        state.ProviderChoice = LLMProviderChoice.OpenRouter;
        settings.Go(SettingsTab.Model);
        Dispatcher.UIThread.RunJobs();
        Assert.That((Shows("ProCard"), Shows("SourceCard")), Is.EqualTo((true, true)));
        Press(settings, BensonPro.UseIt);
        Assert.That(state.UsesPro, Is.True);

        // A first setup says the same, and signing out is for Settings.
        state.HasCompletedOnboarding = false;
        settings.Go(null);
        Wait("4 of 900 AI commands and 3 of 25 images used this month.");
        Assert.That(PartsOf(settings).OfType<Button>().Any(static b => Equals(b.Content, BensonPro.SignOut) && b.IsEffectivelyVisible), Is.False);
        state.HasCompletedOnboarding = true;
        settings.Go(SettingsTab.Model, null, SettingsWindow.Part.Advanced);
        Dispatcher.UIThread.RunJobs();
        Press(settings, BensonPro.SignOut);
        Assert.That((state.HasPro, secrets.Load(SecretAccount.Pro)), Is.EqualTo((false, (string?)null)));

        // A browser that does not open is said without a word about keys.
        settings.Go(SettingsTab.Model);
        Dispatcher.UIThread.RunJobs();
        Press(settings, BensonPro.Get);
        Wait("Sign-in did not finish. Try again.");
        Assert.That(opened[^1].GetLeftPart(UriPartial.Path), Is.EqualTo("https://usebenson.com/account/"));
        settings.DisposeWindow();
    }
}
