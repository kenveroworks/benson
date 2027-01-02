using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The name someone gives their Benson shows wherever it speaks of itself, and the model knows it too. The same as on the Mac.</summary>
[TestFixture, NonParallelizable]
public sealed class AssistantNameTests
{
    [TearDown]
    public void BensonAgain() => AssistantName.Follow("benson");

    [TestCase("athena", "Athena")]
    [TestCase("hey athena", "Athena")]
    [TestCase("benson", "Benson")]
    [TestCase("hey benson", "Benson")]
    [TestCase("", "Benson")]
    public void TheNameIsTheWakePhraseWithoutItsHey(string phrase, string name)
    {
        AssistantName.Follow(phrase);
        Assert.That(AssistantName.Current, Is.EqualTo(name));
    }

    [Test]
    public void ItChangesWithTheSettings()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        AssistantName.Follow(state);
        Assert.That(AssistantName.Current, Is.EqualTo("Benson"));
        state.WakeWord = "hey athena";
        Assert.That(AssistantName.Current, Is.EqualTo("Athena"));
        state.WakeWord = "benson";
        Assert.That(AssistantName.Current, Is.EqualTo("Benson"));
    }

    [Test]
    public void ItSpeaksOfItselfByThatName()
    {
        AssistantName.Follow("athena");
        var question = new PendingConfirmation("Run shell: rm a b c", "Potentially destructive, privileged, or data-exfiltrating shell", "rm a b c");
        string[] texts =
        [
            SensitiveSites.BuiltInRefusal, SensitiveSites.HiddenByUserRefusal, KeyCombo.Label(ShortcutUse.Talk), KeyCombo.Label(ShortcutUse.OnOff),
            ScheduleText.Footer, ScheduleText.EmptyDetail, ScheduleText.Of(ScheduleProblem.NothingToDo), ConversationMemory.Detail, JarvisMemoryStore.Detail(isOn: true),
            HelperModels.Detail(LLMProviderChoice.Anthropic), HelperModels.Detail(LLMProviderChoice.OpenRouter), HelperModels.Note,
            SpendingGuard.CheckpointReason, SpendingGuard.DailyLimitReply(5), ScreenReaderWords.For(JarvisPhase.Sleeping, JarvisPhase.Listening)!, ScreenReaderWords.For(question),
            StatusPillPolicy.MicrophoneHint(isOpenMic: false, isMuted: false, isListeningEnabled: true, isPausedForLock: false),
            DiagnosticsReport.TrayAccessibilityLabel(JarvisPhase.Listening, listening: true, isMuted: false)
        ];
        foreach (string text in texts)
        {
            Assert.That(text, Does.Contain("Athena"));
            Assert.That(text, Does.Not.Contain("Benson"));
        }
        AssistantName.Follow("benson");
        Assert.That(HelperModels.Note, Does.Contain("Benson"), "it is not written down once and for all");
    }

    [Test]
    public void TheModelKnowsBothNames()
    {
        foreach (string prompt in new[] { JarvisPrompts.WindowsSystemPrompt, JarvisPrompts.LinuxSystemPrompt })
        {
            string named = JarvisPrompts.Named(prompt, "Athena");
            Assert.That(named, Does.StartWith("You are Athena (the name the user chose; the app is called Benson), a fast hands-free assistant"));
            Assert.That(named.Split("Benson"), Has.Length.EqualTo(2), "the other name is there once, to explain it");
            Assert.That(named, Does.Contain("kenveroworks/benson/main/README.md"), "the address stays as it is");
            Assert.That(named, Does.Contain("side talk not meant for Athena"));
            Assert.That(JarvisPrompts.Named(prompt, "Benson"), Is.EqualTo(prompt), "nothing changes for a Benson called Benson");
        }
        AssistantName.Follow("athena");
        Assert.That(CardTalk.Prompt, Does.StartWith("An assistant named Athena (the name the user chose; the app is called Benson)"));
        Assert.That(CardTalk.Prompt.Split("Benson"), Has.Length.EqualTo(2));
    }
}
