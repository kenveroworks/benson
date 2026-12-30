using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Who is asked about DeepSeek V4.1 Flash over OpenRouter, what they read, and what a yes does (as OtherModelTests.swift).</summary>
[TestFixture]
public class OtherModelTests
{
    private NameCheckTests.TempFolder _folder = null!;
    private InMemorySecretStore _secrets = null!;

    [SetUp]
    public void Begin() => (_folder, _secrets) = (new(), new());

    [TearDown]
    public void End() => _folder.Dispose();

    /// <summary>An app with these keys saved.</summary>
    private AppState App(LLMProviderChoice provider, string model = OpenRouterCatalog.DefaultModel, params SecretAccount[] keys)
    {
        foreach (var account in keys) _secrets.Save("k", account);
        var state = _folder.NewState(_secrets);
        state.RefreshSecretStatus();
        state.OpenRouterModelId = model;
        state.ProviderChoice = provider;
        state.UpdateCards = new();
        return state;
    }

    private static void OnThisComputer(AppState state) => (state.CustomBaseUrl, state.CustomModelId) = ("http://localhost:11434/v1", "qwen");

    // ---------------- who is asked ----------------

    [Test]
    public void WhoeverWorksWithDeepSeekOverOpenRouterIsNotAsked()
    {
        var state = App(LLMProviderChoice.OpenRouter, keys: SecretAccount.OpenRouter);
        Assert.That(OtherModel.InUse(state), Is.Null);
        state.OpenRouterModelId = " DeepSeek/DeepSeek-V4.1-Flash-1214 ";
        Assert.That(OtherModel.InUse(state), Is.Null);
    }

    [Test]
    public void NobodyIsAskedBeforeAnythingWorks([Values] LLMProviderChoice provider) =>
        Assert.That(OtherModel.InUse(App(provider, OpenRouterCatalog.HaikuModel)), Is.Null);

    [Test]
    public void EverybodyElseIsAsked()
    {
        OtherModel? InUse(LLMProviderChoice provider, string model = OpenRouterCatalog.DefaultModel, params SecretAccount[] keys)
        {
            foreach (var account in Enum.GetValues<SecretAccount>()) _secrets.Delete(account);
            return OtherModel.InUse(App(provider, model, keys));
        }
        Assert.That(InUse(LLMProviderChoice.OpenRouter, OpenRouterCatalog.HaikuModel, SecretAccount.OpenRouter), Is.EqualTo(new OtherModel(OtherModelKind.Haiku)));
        Assert.That(InUse(LLMProviderChoice.OpenRouter, "openai/gpt-6-luna", SecretAccount.OpenRouter), Is.EqualTo(new OtherModel(OtherModelKind.OnOpenRouter)));
        Assert.That(InUse(LLMProviderChoice.Anthropic, keys: SecretAccount.Anthropic), Is.EqualTo(new OtherModel(OtherModelKind.OwnKey, NeedsSignIn: true)));
        Assert.That(InUse(LLMProviderChoice.OpenAI, keys: [SecretAccount.OpenAI, SecretAccount.OpenRouter]), Is.EqualTo(new OtherModel(OtherModelKind.OwnKey)));
        Assert.That(InUse(LLMProviderChoice.DeepSeek, keys: SecretAccount.DeepSeek), Is.EqualTo(new OtherModel(OtherModelKind.DeepSeekItself, NeedsSignIn: true)));
    }

    [Test]
    public void AModelOnTheirOwnComputerIsToldFromTheRest()
    {
        var own = new OtherModel(OtherModelKind.OwnComputer, NeedsSignIn: true);
        var alone = App(LLMProviderChoice.Custom);
        OnThisComputer(alone);
        Assert.That(OtherModel.InUse(alone), Is.EqualTo(own));
        alone.ProviderChoice = LLMProviderChoice.Anthropic;
        Assert.That(OtherModel.InUse(alone), Is.EqualTo(own), "it stands in for the key that is missing");
        var both = App(LLMProviderChoice.Custom, keys: SecretAccount.Anthropic);
        OnThisComputer(both);
        Assert.That(OtherModel.InUse(both), Is.EqualTo(own));
        both.ProviderChoice = LLMProviderChoice.Anthropic;
        Assert.That(OtherModel.InUse(both), Is.EqualTo(new OtherModel(OtherModelKind.OwnKey, NeedsSignIn: true)));
    }

    // ---------------- what they read ----------------

    [Test]
    public void HaikuKeepsItsWords()
    {
        var card = new UpdateCard(UpdateCardKind.OtherModel, new UpdateNotes(string.Empty));
        Assert.That(card.Message, Is.EqualTo("DeepSeek V4.1 Flash is ultrafast through OpenRouter and gets more right than Haiku in our tests. It costs a bit more per task, and runs only at American companies with zero data retention."));
        Assert.That(new[] { card.Title, card.Yes, card.No }, Is.EqualTo(new[] { "Switch to DeepSeek?", "Switch", "Keep Haiku" }));
    }

    [Test]
    public void EverybodyReadsWhatChangesForThem([Values] OtherModelKind kind, [Values] bool needsSignIn)
    {
        var card = new OtherModel(kind, needsSignIn);
        Assert.That(card.Message, Does.Contain("only at American companies with zero data retention").And.Not.Contain("\u2014"));
        Assert.That(card.Yes, Is.EqualTo(needsSignIn ? "Sign in" : "Switch"));
        Assert.That(card.Message.Contains("leave this computer"), Is.EqualTo(kind == OtherModelKind.OwnComputer));
        Assert.That(card.Message.Contains("on top of your ChatGPT plan"), Is.EqualTo(kind == OtherModelKind.ChatGPTPlan));
        if (kind is OtherModelKind.Haiku or OtherModelKind.OnOpenRouter) return;
        Assert.That(card.Message, Does.Contain("per use"));
        Assert.That(card.Message.Contains("needs an account at OpenRouter"), Is.EqualTo(needsSignIn));
    }

    // ---------------- after a yes ----------------

    private readonly List<string> _asked = [];
    private readonly List<ModelSwitchSaid> _said = [];

    private Task Yes(AppState state, Exception? answer = null, Action? whileAsking = null, bool opensBrowser = false)
    {
        _asked.Clear();
        _said.Clear();
        return new ModelSwitch(state, _secrets, _ => Task.FromResult(opensBrowser), _said.Add, key =>
        {
            _asked.Add(key);
            whileAsking?.Invoke();
            return answer is null ? Task.CompletedTask : Task.FromException(answer);
        }).RunAsync();
    }

    private static (LLMProviderChoice, string) InUse(AppState state) => (state.ProviderChoice, state.OpenRouterModelId);
    private static readonly (LLMProviderChoice, string) DeepSeek = (LLMProviderChoice.OpenRouter, OpenRouterCatalog.DefaultModel);

    [TestCase(OpenRouterCatalog.HaikuModel)]
    [TestCase("openai/gpt-6-luna")]
    public async Task OnOpenRouterItChangesAtOnce(string model)
    {
        var state = App(LLMProviderChoice.OpenRouter, model, SecretAccount.OpenRouter);
        await Yes(state);
        Assert.That(InUse(state), Is.EqualTo(DeepSeek));
        Assert.That((_asked.Count, _said.Count), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task WithAKeyItChangesOnceDeepSeekHasAnswered()
    {
        var state = App(LLMProviderChoice.Anthropic, OpenRouterCatalog.HaikuModel, SecretAccount.Anthropic, SecretAccount.OpenRouter);
        await Yes(state, whileAsking: () => Assert.That(state.ProviderChoice, Is.EqualTo(LLMProviderChoice.Anthropic), "not before"));
        Assert.That(InUse(state), Is.EqualTo(DeepSeek));
        Assert.That((_asked.Single(), _said.Single()), Is.EqualTo(("k", ModelSwitchSaid.Done)));
    }

    [TestCase(402, ModelSwitchSaid.NoCredit)]
    [TestCase(401, ModelSwitchSaid.KeyRefused)]
    [TestCase(503, ModelSwitchSaid.NoAnswer)]
    public async Task WhatWorksStaysWhenItComesToNothing(int status, ModelSwitchSaid said)
    {
        var state = App(LLMProviderChoice.Anthropic, keys: [SecretAccount.Anthropic, SecretAccount.OpenRouter]);
        await Yes(state, LLMClientException.HttpError(status, string.Empty));
        Assert.That(state.ProviderChoice, Is.EqualTo(LLMProviderChoice.Anthropic));
        Assert.That(_said, Is.EqualTo(new[] { said }));
        Assert.That(ModelSwitch.Text(said), Does.Contain("you keep your model"));
    }

    [Test]
    public async Task WithoutASignInNothingChanges()
    {
        var state = App(LLMProviderChoice.Anthropic, keys: SecretAccount.Anthropic);
        await Yes(state);
        Assert.That(state.ProviderChoice, Is.EqualTo(LLMProviderChoice.Anthropic));
        Assert.That((_asked.Count, _said.Single()), Is.EqualTo((0, ModelSwitchSaid.NoSignIn)));
    }

    [Test]
    public async Task WhatTheyPickedInTheMeantimeStays()
    {
        var state = App(LLMProviderChoice.Anthropic, keys: [SecretAccount.Anthropic, SecretAccount.DeepSeek, SecretAccount.OpenRouter]);
        await Yes(state, whileAsking: () => state.ProviderChoice = LLMProviderChoice.DeepSeek);
        Assert.That(state.ProviderChoice, Is.EqualTo(LLMProviderChoice.DeepSeek));
        Assert.That(_said, Is.Empty);
    }

    // ---------------- who knows it already ----------------

    [Test]
    public void LeavingDeepSeekCountsAsAnAnswer()
    {
        var state = App(LLMProviderChoice.OpenRouter, OpenRouterCatalog.HaikuModel, SecretAccount.OpenRouter);
        state.OpenRouterModelId = "openai/gpt-6-luna";
        Assert.That(state.UpdateCards.ModelIsDecided, Is.False, "from one other model to the next");
        state.OpenRouterModelId = OpenRouterCatalog.DefaultModel;
        Assert.That(state.UpdateCards.ModelIsDecided, Is.False);
        state.OpenRouterModelId = OpenRouterCatalog.HaikuModel;
        Assert.That(state.UpdateCards.ModelIsDecided, Is.True);

        state = App(LLMProviderChoice.OpenRouter, keys: SecretAccount.OpenRouter);
        state.ProviderChoice = LLMProviderChoice.ChatGPT;
        Assert.That(state.UpdateCards.ModelIsDecided, Is.True);

        state = App(LLMProviderChoice.Anthropic, keys: SecretAccount.OpenRouter);
        state.OpenRouterModelId = OpenRouterCatalog.HaikuModel;
        Assert.That(state.UpdateCards.ModelIsDecided, Is.False, "it was not in use");

        _secrets.Delete(SecretAccount.OpenRouter);
        state = App(LLMProviderChoice.OpenRouter);
        state.ProviderChoice = LLMProviderChoice.Anthropic;
        Assert.That(state.UpdateCards.ModelIsDecided, Is.False, "they never worked with it");
    }
}
