using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

// Live: its line on the bar, and where it is switched on.
public sealed partial class UiTests
{
    [Test]
    public Task WhileLiveIsOn_TheBarSaysWhatGoesOn_AndEndEndsIt() => Ui(() =>
    {
        var (state, guide) = NewState();
        var bar = NewBar(state, guide);
        List<ShowingOrder> told = [];
        bar.OnShowing = told.Add;
        void Says(LiveSign sign, string words)
        {
            state.Live = sign;
            Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(bar).OfType<TextBlock>().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text), Does.Contain(words));
        }
        Says(new LiveSign(), "Connecting\u2026");
        Says(new LiveSign(LivePhase.Listening), "Live, listening");
        Says(new LiveSign(LivePhase.Speaking), "Live, talking");
        state.IsMuted = true;
        Says(new LiveSign(LivePhase.Listening), "Live, muted");
        state.IsMuted = false;
        Assert.That(PartsOf(bar).OfType<Button>().Any(static b => b is { Content: "Pause", IsEffectivelyVisible: true }), Is.False);
        PartsOf(bar).OfType<Button>().Single(static b => b is { Content: "End", IsEffectivelyVisible: true }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(told, Is.EqualTo(new[] { ShowingOrder.Done }));

        // Notes have the same button under their own name.
        state.Live = null;
        state.Notes = new(false);
        Dispatcher.UIThread.RunJobs();
        Assert.That(PartsOf(bar).OfType<Button>().Any(static b => b is { Content: "Done", IsEffectivelyVisible: true }), Is.True);
    });

    [Test]
    public Task LiveIsOfferedWithAKey_AndSwitchedOnWhereItsPriceStands() => Ui(() =>
    {
        var secrets = new InMemorySecretStore();
        var state = StateOn(secrets);
        var settings = new SettingsWindow(Host(state, secrets));
        settings.Show();
        settings.Go(SettingsTab.Features);
        Dispatcher.UIThread.RunJobs();
        Assert.That(settings.Features, Does.Not.Contain(SettingsFeature.Live), "without a key");
        state.HasOpenRouterKey = true;
        settings.Go(SettingsTab.Features, SettingsFeature.Memory);
        settings.Go(SettingsTab.Features);
        Dispatcher.UIThread.RunJobs();

        Button Card() => PartsOf(settings).OfType<Button>().Single(static b => b.Name == "FeatureCard" && b.Tag is SettingsFeature.Live);
        Assert.That(TextsOf(Card()), Does.Contain("Live").And.Contain(SettingsFeature.Live.Summary()).And.Contain("Off \u00B7 Beta"));
        double oneLine = PartsOf(settings).OfType<TextBlock>().First(static t => t.Text == SettingsFeature.Memory.Summary()).Bounds.Height;
        var summary = PartsOf(settings).OfType<TextBlock>().Single(static t => t.Text == SettingsFeature.Live.Summary());
        Assert.That((summary.Bounds.Height, summary.TextLayout.TextLines.Count), Is.EqualTo((oneLine, 1)));

        // The switch on the card leads to the page with the price, and switches nothing on by itself.
        PartsOf(settings).OfType<ToggleSwitch>().Single(static t => t.Name == "LiveSwitch").IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.That(state.UsesLive, Is.False);
        Assert.That(TextsOf(settings), Does.Contain(LiveText.Title).And.Contain(new LiveOffer(IsPro: false, HasKey: true, LiveModel.LiveOne).Price()).And.Contain(LiveModel.LiveOne.Privacy()));
        PartsOf(settings).OfType<ToggleSwitch>().Single(static t => t.Name == "UsesLive").IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.That(state.UsesLive, Is.True);
        var model = PartsOf(settings).OfType<ComboBox>().Single(static c => c.Name == "LiveModel");
        model.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.That(state.LiveModel, Is.EqualTo(LiveModel.Realtime));
        Assert.That(TextsOf(settings), Does.Contain(new LiveOffer(IsPro: false, HasKey: true, LiveModel.Realtime).Price()).And.Contain(LiveModel.Realtime.Privacy()).And.Contain("Voice"));
        model.SelectedIndex = 3;
        Dispatcher.UIThread.RunJobs();
        Assert.That(state.LiveModel, Is.EqualTo(LiveModel.Silent));
        Assert.That(TextsOf(settings), Does.Contain(new LiveOffer(IsPro: false, HasKey: true, LiveModel.Silent).Price()).And.Contain(LiveModel.Silent.Privacy()));

        settings.Go(SettingsTab.Features);
        Dispatcher.UIThread.RunJobs();
        Assert.That(TextsOf(Card()), Does.Contain("\u201Clive mode\u201D"));
        PartsOf(settings).OfType<ToggleSwitch>().Single(static t => t.Name == "LiveSwitch").IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.That(state.UsesLive, Is.False, "off needs no reading");
        settings.Close();
    });
}
