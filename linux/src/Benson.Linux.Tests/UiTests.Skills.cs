using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.Platform.Audio;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>The Skills page, and OpenAI on a ChatGPT plan. Both are called from the one test that builds windows.</summary>
public sealed partial class UiTests
{
    private sealed class Answers(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    private SettingsHost Host(AppState state, ISecretStore secrets, SkillEditing? skills = null, ChatGPTSignIn? chatGPT = null) => new(
        state, secrets, new JarvisMemoryStore(Path.Combine(_dir, $"{Guid.NewGuid():N}.md")), new PulseAudioDevices(),
        PlatformSummary: static () => "Session: test", Capabilities: static () => [], DiagnosticsText: static () => "diag", CopyToClipboard: static _ => { },
        OpenCommandBar: static () => { }, SetListening: static _ => { }, NewSession: static () => { }, DownloadParakeet: static () => { }, RemoveParakeet: static () => { },
        RetryMicrophone: static () => { }, MicFailure: static () => null, LaunchAtLogin: static () => false, SetLaunchAtLogin: static _ => true, UpdatesInstallWhenIdle: true,
        RestartToUpdate: static () => { }, InstallGnomeShortcuts: static () => Task.FromResult("ok"), RefusedShortcuts: static () => string.Empty, DesktopHoldsShortcuts: true,
        PreviewVoice: static () => { }, Quit: static () => { }, Skills: skills, ChatGPT: chatGPT);

    private AppState StateOn(ISecretStore secrets)
    {
        string sub = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sub);
        return new AppState(secrets, false, Path.Combine(sub, "settings.json"), Path.Combine(sub, "events.log")) { HasCompletedOnboarding = true };
    }

    private static void Press(ILogical root, string label)
    {
        root.GetLogicalDescendants().OfType<Button>().Distinct().Single(b => b.Content as string == label && b.IsEffectivelyVisible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static List<string> TextsOf(ILogical root) => [.. root.GetLogicalDescendants().OfType<TextBlock>().Distinct().Where(static t => t.IsEffectivelyVisible).Select(static t => t.Text ?? string.Empty)];

    private void TheSkillsPageMakesShowsAndDeletesASkill()
    {
        var secrets = new InMemorySecretStore();
        var state = StateOn(secrets);
        var skills = new SkillEditing(new SkillStore(Path.Combine(_dir, "skills.json"), () => state.UsesSkills), static () => "Firefox", static app => app);
        var settings = new SettingsWindow(Host(state, secrets, skills));
        settings.Show();
        // Its card on the Features page opens it, and "Features" leads back.
        settings.Go(SettingsTab.Features);
        Dispatcher.UIThread.RunJobs();
        PartsOf(settings).OfType<Button>().Single(static b => b.Name == "FeatureCard" && b.Tag is SettingsFeature.Skills).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var page = PartsOf(settings).OfType<SkillsPage>().Single();
        Assert.That(TextsOf(page), Does.Contain(SkillSettingsText.EmptyTitle).And.Contain(SkillSettingsText.Examples[0].Title));

        // Writing one: a name, two steps, and what is missing is said.
        Press(page, SkillSettingsText.New);
        TextBox Field(string name) => page.GetLogicalDescendants().OfType<TextBox>().Distinct().Single(f => AutomationProperties.GetName(f) == name);
        void Add(SkillStepKind kind)
        {
            var add = page.GetLogicalDescendants().OfType<Button>().Distinct().Single(static b => b.Content as string == "Add Step");
            ((MenuFlyout)add.Flyout!).Items.OfType<MenuItem>().Single(i => i.Header as string == kind.Title()).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Field("Name").Text = "Evening notes";
        int first = new SkillDraft().Steps.Count + 1;
        Add(SkillStepKind.OpenApp);
        Add(SkillStepKind.Type);
        Press(page, "Save");
        Assert.That(skills.Store.All(), Is.Empty, "a step says nothing yet");
        Field($"Step {first}, {SkillStepKind.OpenApp.Title()}").Text = "Notes";
        Field($"Step {first + 1}, {SkillStepKind.Type.Title()}").Text = "Today I";
        for (int extra = first - 1; extra > 0; extra--)
        {
            page.GetLogicalDescendants().OfType<Button>().Distinct().Single(b => AutomationProperties.GetName(b) == $"Remove step {extra}").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Press(page, "Save");
        Assert.That(skills.Store.All().Select(static s => (s.Name, s.Steps.Count)), Is.EqualTo(new[] { ("Evening notes", 2) }), string.Join(" | ", TextsOf(page)));
        Assert.That(TextsOf(page), Does.Contain("Evening notes").And.Contain("2 steps").And.Not.Contain(SkillSettingsText.EmptyTitle));

        // Its steps in plain words, starting by itself, and gone only after the question.
        Press(page, "Show");
        Assert.That(TextsOf(page), Has.Some.StartsWith("1. ").And.Some.StartsWith("2. "));
        page.GetLogicalDescendants().OfType<ToggleSwitch>().Distinct().Single(static t => AutomationProperties.GetName(t)?.EndsWith(SkillSettingsText.AutomaticTitle, StringComparison.Ordinal) == true).IsChecked = true;
        Assert.That(skills.Store.All()[0].UseAutomatically, Is.True);
        Press(page, "Delete\u2026");
        Assert.That(TextsOf(page), Does.Contain(SkillSettingsText.DeleteQuestion("Evening notes")));
        Press(page, "Cancel");
        Assert.That(skills.Store.All(), Has.Count.EqualTo(1));

        state.UsesSkills = false;
        Dispatcher.UIThread.RunJobs();
        Assert.That(TextsOf(page), Does.Not.Contain("Evening notes").And.Contain(SkillSettingsText.SwitchDetail(isOn: false, hasSkills: true)));
        state.UsesSkills = true;
        Dispatcher.UIThread.RunJobs();
        Press(page, "Delete\u2026");
        Press(page, "Delete");
        Assert.That(skills.Store.All(), Is.Empty);
        settings.DisposeWindow();
    }

    private void OpenAIRunsOnAKeyOrAPlan()
    {
        const string models = """
            {"models":[{"slug":"gpt-6-luna","display_name":"GPT-6 Luna","visibility":"list"},
             {"slug":"gpt-6.2-sol","display_name":"GPT-6.2 Sol","visibility":"list","service_tiers":[{"id":"priority"}]}]}
            """;
        var secrets = new InMemorySecretStore();
        var state = StateOn(secrets);
        state.ProviderChoice = LLMProviderChoice.OpenAI;
        var opened = new List<Uri>();
        SettingsWindow Open()
        {
            var signIn = new ChatGPTSignIn(state, url => { opened.Add(url); return Task.FromResult(false); }, new HttpClient(new Answers(models)));
            var window = new SettingsWindow(Host(state, secrets, chatGPT: signIn) with { OpenBrowser = url => { opened.Add(url); return Task.FromResult(true); } });
            window.Show();
            window.Go(SettingsTab.Model, null, SettingsWindow.Part.Advanced);
            return window;
        }
        var settings = Open();
        ComboBox Combo(string name) => PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == name);
        void PickProvider(string name) => Combo("ProviderCombo").SelectedItem = Combo("ProviderCombo").Items.OfType<ComboBoxItem>().Single(i => Equals(i.Content, name));
        ChatGPTPanel? Panel() => PartsOf(settings).OfType<ChatGPTPanel>().SingleOrDefault();
        bool ShowsKey() => PartsOf(settings).OfType<TextBox>().Any(static b => b.Watermark == "Paste your API key" && b.IsEffectivelyVisible);
        void Wait(Func<bool> until)
        {
            for (int tries = 0; tries < 300 && !until(); tries++)
            {
                Thread.Sleep(10);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.That(until(), Is.True);
        }

        // By key at first, and the rows of the plan only once that is chosen.
        Dispatcher.UIThread.RunJobs();
        Assert.That((Panel() is null, ShowsKey()), Is.EqualTo((true, true)));
        Combo("OpenAIAccessCombo").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.That(state.ProviderChoice, Is.EqualTo(LLMProviderChoice.ChatGPT));
        Assert.That(((ComboBoxItem)Combo("ProviderCombo").SelectedItem!).Content, Is.EqualTo("OpenAI"), "it stands in the list once");
        Assert.That(ShowsKey(), Is.False);
        Assert.That(TextsOf(Panel()!), Does.Contain(ChatGPTSignIn.SignedOutTitle).And.Contain("Signs in with your browser."));
        Assert.That(TextsOf(settings), Does.Contain(ChatGPTSignIn.PlanDetail));
        Press(Panel()!, ChatGPTSignIn.Title);
        Wait(() => TextsOf(Panel()!).Contains("Benson could not open your browser."));
        Assert.That(opened, Has.Count.EqualTo(1));

        // Signed in: the account, the models and what only some of them have.
        new ChatGPTVault(secrets).Save(new ChatGPTCredential("oaiapp_1", "user-1", "a1", "r1", DateTimeOffset.UtcNow.AddDays(1)));
        new ChatGPTVault(secrets).Save(new ChatGPTRegistration("oaiapp_1", "user-1", "a@example.com"));
        state.RefreshSecretStatus();
        settings.DisposeWindow();
        settings = Open();
        Wait(() => state.ChatGPTModels.Count == 2 && Combo("ChatGPTModelCombo").Items.Count == 2);
        Assert.That(TextsOf(Panel()!), Does.Contain(ChatGPTSignIn.SignedInTitle).And.Contain("Signed in as a@example.com.").And.Not.Contain(ChatGPTSignIn.FastModeTitle));
        Combo("ChatGPTModelCombo").SelectedIndex = 1;
        Wait(() => TextsOf(Panel()!).Contains(ChatGPTSignIn.FastModeTitle));
        Assert.That(state.ChatGPTModelId, Is.EqualTo("gpt-6.2-sol"));
        PartsOf(settings).OfType<ToggleSwitch>().Single(static t => AutomationProperties.GetName(t) == ChatGPTSignIn.FastModeTitle).IsChecked = true;
        Assert.That(state.ChatGPTPlanOptions.FastMode, Is.True);
        Press(Panel()!, ChatGPTSignIn.ManageUsage);
        Assert.That(opened[^1].AbsoluteUri, Is.EqualTo(ChatGPTOAuth.UsageUrl));

        // Another provider and back: OpenAI comes back the way it was used.
        PickProvider("Anthropic");
        Dispatcher.UIThread.RunJobs();
        Assert.That((state.ProviderChoice, Panel() is null), Is.EqualTo((LLMProviderChoice.Anthropic, true)));
        PickProvider("OpenAI");
        Dispatcher.UIThread.RunJobs();
        Assert.That((state.ProviderChoice, Panel() is null), Is.EqualTo((LLMProviderChoice.ChatGPT, false)));

        // A first setup says what is connected, or offers the plan above the key.
        state.HasCompletedOnboarding = false;
        settings.Rebuild();
        Wait(() => TextsOf(Panel()!).Contains("\u2713 Signed in to ChatGPT as a@example.com"));
        Assert.That(TextsOf(Panel()!), Does.Contain(ChatGPTSignIn.SetupDone));
        Assert.That(ShowsKey(), Is.False);
        new ChatGPTVault(secrets).Save((ChatGPTCredential?)null);
        state.RefreshSecretStatus();
        settings.Rebuild();
        Dispatcher.UIThread.RunJobs();
        Assert.That(ShowsKey(), Is.True);
        Assert.That(TextsOf(settings), Does.Contain("Or paste a key").And.Not.Contain(ChatGPTSignIn.AccessTitle));
        settings.DisposeWindow();
    }
}
