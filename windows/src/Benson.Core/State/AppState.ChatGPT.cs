using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>What the user chose for their ChatGPT plan, and whether they are signed in.</summary>
public sealed partial class AppState
{
    private bool _hasChatGPTSignIn;
    private ChatGPTSession? _chatGPT;

    /// <summary>The one place that hands out ChatGPT tokens: each refresh token works once.</summary>
    public ChatGPTSession ChatGPT
    {
        get => LazyInitializer.EnsureInitialized(ref _chatGPT, () => new(new ChatGPTVault(_secrets), onChange: RefreshSecretStatus, log: AppendLog));
        internal set => _chatGPT = value;
    }

    public bool HasChatGPTSignIn
    {
        get => _hasChatGPTSignIn;
        internal set
        {
            if (SetField(ref _hasChatGPTSignIn, value)) OnPropertyChanged(nameof(HasUsablePrimaryProvider));
        }
    }

    /// <summary>Takes a provider from a list that has OpenAI once. How OpenAI was used last, by key or on the plan, comes back.</summary>
    public void PickProvider(LLMProviderChoice picked) =>
        ProviderChoice = picked == LLMProviderChoice.OpenAI && (_settings.OpenAIUsesPlan ?? (HasChatGPTSignIn && !HasOpenAIKey))
            ? LLMProviderChoice.ChatGPT : picked;

    /// <summary>The model on the user's ChatGPT plan, one of <see cref="ChatGPTModels"/>.</summary>
    public string ChatGPTModelId
    {
        get => _settings.ChatGPTModelId;
        set
        {
            if (_settings.ChatGPTModelId == value) return;
            _settings.ChatGPTModelId = value;
            Persist();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChatGPTModel));
        }
    }

    /// <summary>Sooner answers that use more of the plan. Only some models have it.</summary>
    public bool ChatGPTFastMode
    {
        get => _settings.ChatGPTFastMode;
        set
        {
            if (_settings.ChatGPTFastMode == value) return;
            _settings.ChatGPTFastMode = value;
            Persist();
            OnPropertyChanged();
        }
    }

    /// <summary>What the signed-in account may use, from the last time OpenAI was asked.</summary>
    public IReadOnlyList<ChatGPTPlanModel> ChatGPTModels => _settings.ChatGPTModels;
    public ChatGPTPlanModel? ChatGPTModel => ChatGPTModels.FirstOrDefault(model => model.Id == ChatGPTModelId);

    public ChatGPTPlanOptions ChatGPTPlanOptions => new(ChatGPTModel?.Efforts, ChatGPTFastMode && ChatGPTModel?.OffersFastMode == true);

    /// <summary>Takes over a new list, and another model when the chosen one is no longer on it.</summary>
    public void TakeChatGPTModels(IReadOnlyList<ChatGPTPlanModel> models)
    {
        _settings.ChatGPTModels = [.. models];
        Persist();
        OnPropertyChanged(nameof(ChatGPTModels));
        OnPropertyChanged(nameof(ChatGPTModel));
        ChatGPTModelId = ChatGPTPlanCatalog.Selection(ChatGPTModelId, models);
    }

    /// <summary>This computer, as OpenAI asks each app to name the place it runs in. Random, and it says nothing about the user.</summary>
    public string ChatGPTHostId()
    {
        lock (_usageLock)
        {
            if (_settings.ChatGPTHostId is { } saved && saved.StartsWith("urn:uuid:", StringComparison.Ordinal)) return saved;
            string made = $"urn:uuid:{Guid.NewGuid()}";
            _settings.ChatGPTHostId = made;
            SettingsStore.Save(_settings, _settingsPath);
            return made;
        }
    }

    /// <summary>True once: at the first sign-in ever, Benson says what is used from now on.</summary>
    internal bool TakeChatGPTWelcome()
    {
        if (!HasChatGPTSignIn || _settings.ChatGPTWelcomed) return false;
        _settings.ChatGPTWelcomed = true;
        Persist();
        return true;
    }
}
