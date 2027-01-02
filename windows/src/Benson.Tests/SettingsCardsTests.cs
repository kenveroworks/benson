using Benson.Core;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture, NonParallelizable]
public class SettingsCardsTests
{
    private const string Pages = "App/Settings/";
    private readonly List<NameCheckTests.TempFolder> _folders = [];

    [TearDown]
    public void CleanUp()
    {
        foreach (var folder in _folders) folder.Dispose();
        _folders.Clear();
    }

    private AppState State()
    {
        var folder = new NameCheckTests.TempFolder();
        _folders.Add(folder);
        return folder.NewState(new InMemorySecretStore());
    }

    // At 744 wide the pages have 704 for their cards.
    [TestCase(11, 704, SettingsCards.OfFeature, ExpectedResult = 3)]
    [TestCase(10, 704, SettingsCards.OfFeature, ExpectedResult = 2)]
    [TestCase(12, 704, SettingsCards.OfFeature, ExpectedResult = 3)]
    [TestCase(4, 704, SettingsCards.Usual, ExpectedResult = 4)]
    [TestCase(3, 704, SettingsCards.Usual, ExpectedResult = 3)]
    [TestCase(4, 596, SettingsCards.Usual, ExpectedResult = 2)]
    [TestCase(2, 704, SettingsCards.OfQuestion, ExpectedResult = 2)]
    [TestCase(1, 704, SettingsCards.Usual, ExpectedResult = 1)]
    [TestCase(3, 80, SettingsCards.Usual, ExpectedResult = 1)]
    public int TheRowsComeOutEven(int cards, double width, double narrowest) => SettingsCards.Columns(cards, width, narrowest);

    [Test]
    public void EveryCardHasAnIconAndAShortLine()
    {
        var state = State();
        var cards = new[]
        {
            SettingsCards.CallsYou, SettingsCards.Personality, SettingsCards.OpenAtLogin, SettingsCards.UpdateItself, SettingsCards.Microphone(state, null), SettingsCards.Chimes, SettingsCards.Names,
            SettingsCards.VoiceSpeed, SettingsCards.HearsYou, SettingsCards.SeesScreen, SettingsCards.Clicks, SettingsCards.Keys, SettingsCards.HidesInShares, SettingsCards.Remembers,
            SettingsCards.DailyLimit, SettingsCards.WhoWasPaid, SettingsCards.ActivityLog, SettingsCards.SomethingWrong
        };
        foreach (var card in cards)
        {
            Assert.That(SettingsLook.Shared.Icons, Does.ContainKey(card.Icon), card.Title);
            // Beside its badge the name has to fit on one line.
            Assert.That(card.Title, Has.Length.InRange(3, 22));
            Assert.That(card.Detail, Does.EndWith("."));
        }
    }

    [Test]
    public void TheMacSaysTheSame()
    {
        void Says(string page, params string[] texts)
        {
            string mac = MacSource.Read(Pages + page).Replace("\\(AssistantName.current)", AssistantName.Current, StringComparison.Ordinal).Replace("this Mac", "this computer", StringComparison.Ordinal);
            foreach (string text in texts)
            {
                string swift = text.Replace("\u201C", "\\u{201C}", StringComparison.Ordinal).Replace("\u201D", "\\u{201D}", StringComparison.Ordinal)
                    .Replace("\u2019", "\\u{2019}", StringComparison.Ordinal).Replace("\u2026", "\\u{2026}", StringComparison.Ordinal);
                Assert.That(mac, Does.Contain($"\"{swift}\""), page);
            }
        }
        static string[] Of(params CardText[] cards) => [.. cards.SelectMany(static card => new[] { card.Icon, card.Title, card.Detail })];

        Says("GeneralSettingsPage.swift", [.. Of(SettingsCards.CallsYou, SettingsCards.Personality, SettingsCards.OpenAtLogin, SettingsCards.UpdateItself),
            .. SettingsCards.ShortcutCards.SelectMany(static card => new[] { card.Title, card.Detail }), SettingsCards.Shortcuts, SettingsCards.You, SettingsCards.ShowBar, SettingsCards.ShowBarDetail, SettingsCards.WriteIt]);
        Says("SettingsPictures.swift", SettingsCards.Bar, SettingsCards.TipInPicture, SettingsCards.Question, SettingsCards.QuestionText, SettingsCards.Deny, SettingsCards.Yes);
        Says("ShortcutRow.swift", SettingsCards.PressKeys, SettingsCards.LeavesKeys, SettingsCards.ClickToChange, SettingsCards.NoKey, SettingsCards.NoKeyForThis);
        Says("ModelKeysSettingsPage.swift", SettingsCards.WhichAI, SettingsCards.HowHard, SettingsCards.TurnedDown, SettingsCards.Approve, SettingsCards.Works, SettingsCards.Speed, SettingsCards.Care);
        Says("VoiceSettingsPage.swift", [.. Of(SettingsCards.Chimes, SettingsCards.Names, SettingsCards.VoiceSpeed), SettingsCards.YouSay, SettingsCards.ItListens, SettingsCards.ItAnswers, SettingsCards.Sound,
            SettingsCards.AnotherName, SettingsCards.ForExample, SettingsCards.ItsName, SettingsCards.Done, SettingsCards.TextOnly, SettingsCards.Add, SettingsCards.NameOrWord, SettingsCards.ChimesHelp, SettingsCards.ListensHelp,
            SettingsCards.Listens(5).Detail, SettingsCards.Says("hey benson", false).Title, SettingsCards.Says("hey benson", false).Detail, SettingsCards.Says("benson", false).Detail, SettingsCards.Says("athena", true).Detail,
            SettingsCards.Answers(true).Title, SettingsCards.Answers(true).Detail, SettingsCards.Answers(false).Title, SettingsCards.Answers(false).Detail]);
        Says("PrivacySettingsPage.swift", [.. Of(SettingsCards.HearsYou, SettingsCards.SeesScreen, SettingsCards.Clicks, SettingsCards.Keys, SettingsCards.HidesInShares, SettingsCards.Remembers),
            SettingsCards.WhatItCanDo, SettingsCards.WhenItAsks, SettingsCards.NeverLooksAt, SettingsCards.AsksFirst.Title, SettingsCards.AsksFirst.Detail, SettingsCards.AsksFirstHelp, SettingsCards.ToldNotToAsk,
            SettingsCards.HideExample, SettingsCards.Hide, SettingsCards.HiddenAlready, SettingsCards.HidesInSharesHelp, SettingsCards.RemembersHelp]);
        Says("ActivitySettingsPage.swift", [.. Of(SettingsCards.DailyLimit, SettingsCards.WhoWasPaid, SettingsCards.SomethingWrong), SettingsCards.ActivityLog.Title, SettingsCards.ActivityLog.Detail, SettingsCards.WhatItCosts,
            SettingsCards.WhatItDid, SettingsCards.ThisSession, SettingsCards.ThisSessionDetail, SettingsCards.Days30, SettingsCards.Days30Detail, SettingsCards.Days90, SettingsCards.Days90Detail, SettingsCards.NothingYet,
            SettingsCards.TimeWith, SettingsCards.Today, SettingsCards.TimeHelp, SettingsCards.Commands(1)]);
        Says("SettingsCards.swift", SettingsText.AdvancedTitle);
        Says("FeaturesSettingsPage.swift", SettingsText.HowItWorks, JarvisOrchestrator.NotesKeyTitle, JarvisOrchestrator.NotesKeyDetail);
        foreach (var level in Enum.GetValues<SimpleEffortLevel>()) MacSource.SaysToo("App/SettingsSupport.swift", $"\"{level.ShortDetail()}\"");
    }

    [Test]
    public void AdvancedSaysWhatIsInThere()
    {
        Assert.That(SettingsTab.General.Advanced(), Does.Contain("Push to talk").And.Contain("setup"));
        Assert.That(SettingsTab.Model.Advanced(), Does.Contain("keys"));
        // The Mac has choices here that these two do not.
        Assert.That(SettingsTab.Voice.Advanced(), Does.Not.Contain("Transcription").And.Not.Contain("echo"));
        Assert.That((SettingsTab.Features.Advanced(), SettingsTab.Usage.Advanced(), SettingsTab.About.Advanced()), Is.EqualTo(((string?)null, (string?)null, (string?)null)));
    }

    [Test]
    public void OpenRouterOffersThePicksAndTheWholeList()
    {
        var state = State();
        state.ProviderChoice = LLMProviderChoice.OpenRouter;
        state.OpenRouterModelId = OpenRouterCatalog.DefaultModel;
        var picks = SettingsCards.Models(state);
        Assert.That(picks.Select(static p => p.IsChosen), Is.EqualTo(new[] { true, false, false }));
        Assert.That((picks[0].Badge, picks[1].Badge, picks[2].Opens), Is.EqualTo(("Best", (string?)null, PickOpens.List)));

        picks[1].Choose!();
        Assert.That(state.OpenRouterModelId, Is.EqualTo(OpenRouterCatalog.HaikuModel));
        Assert.That(SettingsCards.Models(state)[1].IsChosen, Is.True);

        // One from the list stands on the last card itself.
        state.OpenRouterModelId = "openai/gpt-6.1-terra";
        picks = SettingsCards.Models(state);
        Assert.That(picks.Select(static p => p.IsChosen), Is.EqualTo(new[] { false, false, true }));
        Assert.That((picks[2].Id, picks[2].Opens), Is.EqualTo(("openai/gpt-6.1-terra", PickOpens.List)));
        Assert.That(picks[2].Name, Does.Contain("Terra"));
    }

    [TestCase(LLMProviderChoice.DeepSeek, 3)]
    [TestCase(LLMProviderChoice.Gemini, 3)]
    [TestCase(LLMProviderChoice.OpenAI, 2)]
    [TestCase(LLMProviderChoice.Anthropic, 2)]
    [TestCase(LLMProviderChoice.Auto, 2)]
    [TestCase(LLMProviderChoice.ChatGPT, 2)]
    [TestCase(LLMProviderChoice.Custom, 1)]
    public void EveryProviderHasItsModelsAndTheWayToTheOthers(LLMProviderChoice provider, int cards)
    {
        var state = State();
        state.ProviderChoice = provider;
        state.CustomModelId = "";
        var picks = SettingsCards.Models(state);
        Assert.That(picks, Has.Count.EqualTo(cards));
        Assert.That(picks[^1].Opens, Is.EqualTo(PickOpens.Advanced));
        Assert.That(picks.Count(static p => p.IsChosen), Is.EqualTo(cards == 1 ? 0 : 1));
        Assert.That(SettingsCards.Source(state).IsThere, Is.False);
        Assert.That(SettingsCards.Source(state).Button, Is.Not.Empty);

        // Their own model stands on a card as soon as there is one.
        if (provider != LLMProviderChoice.Custom) return;
        (state.CustomBaseUrl, state.CustomModelId) = ("http://localhost:11434/v1", "qwen3-vl");
        Assert.That(SettingsCards.Models(state)[0], Has.Property("Name").EqualTo("qwen3-vl").And.Property("IsChosen").True);
        Assert.That(SettingsCards.Source(state), Has.Property("Title").EqualTo("Connected to localhost").And.Property("IsThere").True);
    }

    [Test]
    public void AKeyThatWasTurnedDownIsSaidUntilTheNextTry()
    {
        var state = State();
        Assert.That(state.WasKeyTurnedDown, Is.False);
        state.LastHeardCommand = "open my mail";
        state.ShowReply("Your OpenRouter API key was rejected. Check that the key is correct and still active.", isError: true);
        Assert.That(state.WasKeyTurnedDown, Is.True);
        state.ForgetKeyProblem();
        Assert.That((state.WasKeyTurnedDown, state.LastErrorMessage), Is.EqualTo((false, (string?)null)));

        // Another problem says nothing about the key, and is not forgotten with it.
        state.ShowReply("You are offline.", isError: true);
        state.ForgetKeyProblem();
        Assert.That((state.WasKeyTurnedDown, state.LastErrorMessage), Is.EqualTo((false, "You are offline.")));
    }

    [Test]
    public void AModelThatAnsweredTodayHasAKeyThatWorks()
    {
        var state = State();
        Assert.That(state.HasAnsweredToday(LLMProviderChoice.OpenRouter), Is.False);
        state.RecordUsage(100, 0, 20, 0.002, "OpenRouter");
        Assert.That((state.HasAnsweredToday(LLMProviderChoice.OpenRouter), state.HasAnsweredToday(LLMProviderChoice.OpenAI), state.HasAnsweredToday(LLMProviderChoice.Custom)), Is.EqualTo((true, false, false)));
    }

    [Test]
    public void ThePicturesFollowTheirSettings()
    {
        Assert.That(new[] { 1, 15, 60, 240 }.Select(SettingsCards.RingShare), Is.EqualTo(new[] { 0.129, 0.5, 1, 1 }).Within(0.001));
        Assert.That((SettingsCards.RingText(5), SettingsCards.RingText(60)), Is.EqualTo(("5m", "1h")));
        Assert.That((SettingsCards.ShareOfLimit(1, 5), SettingsCards.ShareOfLimit(9, 5), SettingsCards.ShareOfLimit(1, 0)), Is.EqualTo((0.2, 1.0, 0.0)));
        Assert.That(SettingsCards.MicShape.Max(static share => SettingsCards.MicBarHigh(share, true, 1)), Is.LessThanOrEqualTo(SettingsCards.MicBarsHigh));
        Assert.That(SettingsCards.MicBarHigh(1, true, 1), Is.GreaterThan(SettingsCards.MicBarHigh(1, true, 0)));
        Assert.That((SettingsCards.FirstLetter(" whatsApp"), SettingsCards.FirstLetter("")), Is.EqualTo(("W", "?")));
        Assert.That(new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Alt, "B").Caps, Is.EqualTo(new[] { "Ctrl", "Alt", "B" }));
    }

    [Test]
    public void TheMicrophoneSaysWhetherItHears()
    {
        var state = State();
        state.IsWakeListeningEnabled = true;
        Assert.That(SettingsCards.Microphone(state, null).Detail, Is.EqualTo("It hears you now."));
        state.IsMuted = true;
        Assert.That(SettingsCards.Microphone(state, null).Detail, Is.EqualTo("Muted."));
        Assert.That(SettingsCards.Microphone(state, "No microphone found."), Is.EqualTo(new CardText("mic", "Microphone", "No microphone found.", IsProblem: true)));
    }
}
