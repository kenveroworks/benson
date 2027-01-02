using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>Voice ID in Settings. Called from the one test that builds windows.</summary>
public sealed partial class UiTests
{
    private sealed class VoiceModel : IVoiceModel
    {
        public bool IsReady { get; private set; }
        public bool IsInstalled => IsReady;
        public void WarmLoadIfCached() { }
        public Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default) => Task.FromResult(IsReady = true);
        public float[]? VoiceOf(ReadOnlySpan<short> pcm16k) => [1, 0];
        public void Dispose() { }
    }

    private void VoiceIdIsSetUpWithFiveSentences()
    {
        var secrets = new InMemorySecretStore();
        var state = StateOn(secrets);
        state.VoiceId.Model = new VoiceModel();
        bool isOpen = false, hears = true;
        long time = 0;
        // Half a second of quiet, then syllables.
        short[] said = [.. new short[8_000], .. Enumerable.Range(0, 64_000).Select(static i => (short)(6_000 * (0.35 + 0.65 * Math.Abs(Math.Sin(i / 1_777.0) * Math.Sin(i / 6_956.0))) * Math.Sin(i * 0.0668)))];
        var tools = new VoiceIdSetup.Tools
        {
            Begin = () => isOpen = true, End = () => isOpen = false, Cursor = () => time += 2_000, Audio = _ => hears ? said : new short[48_000],
            StartOver = state.VoiceId.StartOver, ForgetUnfinished = state.VoiceId.ForgetUnfinished, Count = () => state.VoiceId.Recordings,
            Keep = _ => Task.FromResult(state.VoiceId.Keep([1, 0])), Finished = () => state.UseVoiceId = true
        };
        var settings = new SettingsWindow(Host(state, secrets) with { VoiceId = tools });
        settings.Show();
        settings.Go(SettingsTab.Features);
        Dispatcher.UIThread.RunJobs();

        void Until(Func<bool> isSo, string what)
        {
            for (int i = 0; i < 200; i++)
            {
                Dispatcher.UIThread.RunJobs();
                if (isSo()) return;
                Thread.Sleep(20);
            }
            Assert.Fail($"Waited for: {what}. On the page: {string.Join(" | ", TextsOf(settings))}");
        }
        bool Shows(string text) => TextsOf(settings).Contains(text);

        // The switch on its card leads to the setup, because there is no voice to tell apart yet.
        var card = PartsOf(settings).OfType<Button>().Single(static b => b.Name == "FeatureCard" && b.Tag is SettingsFeature.VoiceId);
        Assert.That(TextsOf(card), Does.Contain(VoiceIdText.NotSetUp));
        PartsOf(settings).OfType<ToggleSwitch>().Single(static t => t.Name == "VoiceIdSwitch").IsChecked = true;
        Until(() => Shows("1 of 5"), "the first sentence");
        Assert.That((state.UseVoiceId, isOpen), Is.EqualTo((false, true)));
        PictureOf(settings, "voice-id-recording");

        // Nothing heard: it says so, and the sentence comes again.
        hears = false;
        Press(settings, VoiceIdSetup.SaidIt);
        Until(() => PartsOf(settings).OfType<Button>().Any(static b => b.Content as string == VoiceIdSetup.TryAgain && b.IsEffectivelyVisible), "the button to try again");
        hears = true;
        Press(settings, VoiceIdSetup.TryAgain);
        for (int sentence = 1; sentence <= VoiceId.Required; sentence++)
        {
            Until(() => Shows($"{sentence} of 5"), $"sentence {sentence}");
            Press(settings, VoiceIdSetup.SaidIt);
        }
        Until(() => Shows(VoiceIdSetup.DoneTitle), "the end");
        Assert.That((state.IsVoiceIdOn, isOpen), Is.EqualTo((true, false)));
        PictureOf(settings, "voice-id-done");
        Press(settings, VoiceIdSetup.Done);
        Until(() => Shows(VoiceIdText.Detail(state)), "what it knows now");
        PictureOf(settings, "voice-id-on");

        // Another page while it records: what was said is gone, and the voice stays as it was.
        Press(settings, VoiceIdText.AddRecording);
        Until(() => Shows("6 of up to 10"), "one more");
        settings.Go(SettingsTab.General);
        Dispatcher.UIThread.RunJobs();
        Assert.That((isOpen, state.VoiceId.Recordings), Is.EqualTo((false, 5)));

        // Deleting it takes a second click.
        settings.Go(SettingsTab.Features, SettingsFeature.VoiceId);
        Dispatcher.UIThread.RunJobs();
        Press(settings, VoiceIdText.Delete);
        Assert.That(state.VoiceId.HasVoice, Is.True);
        Press(settings, VoiceIdText.DeleteSurely);
        Assert.That((state.VoiceId.HasVoice, state.UseVoiceId), Is.EqualTo((false, false)));
        Until(() => Shows(VoiceIdText.SetUp) || PartsOf(settings).OfType<Button>().Any(static b => b.Content as string == VoiceIdText.SetUp && b.IsEffectivelyVisible), "the button to set it up");
        settings.DisposeWindow();
    }

    /// <summary>To look at, where a folder is named for them.</summary>
    private static void PictureOf(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("BENSON_UI_PICTURES") is not { Length: > 0 } folder) return;
        Dispatcher.UIThread.RunJobs();
        using var picture = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize((int)window.Bounds.Width * 2, (int)window.Bounds.Height * 2), new Avalonia.Vector(192, 192));
        picture.Render(window);
        picture.Save(Path.Combine(folder, $"{name}.png"));
    }
}
