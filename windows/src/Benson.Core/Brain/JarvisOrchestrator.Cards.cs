using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>Talking about an open card, see <see cref="CardTalk"/>.</summary>
public sealed partial class JarvisOrchestrator
{
    private CancellationTokenSource? _cardTalkCts;
    /// <summary>The card that just closed was answered with what the user wants instead.</summary>
    private bool _cardAnsweredInWords;

    /// <summary>"What does that delete?", "actually, open my calendar", said while a card asks for permission.</summary>
    /// <param name="soundsLikeNo">There was a "not" in it, so it counts as a no when nobody can tell what was meant.</param>
    public void TakeCardWords(string said, bool soundsLikeNo)
    {
        if (_state.PendingConfirmation is not { IsMessage: false } card) return;
        var cts = new CancellationTokenSource();
        CancellationTokenSource? before;
        lock (_lock) (before, _cardTalkCts) = (_cardTalkCts, cts);
        try { before?.Cancel(); } catch (ObjectDisposedException) { }
        _state.CardTalk = _state.CardTalk with { IsThinking = true, Note = null };
        _ = Task.Run(async () =>
        {
            CardTalk.Meaning? meaning = null;
            try { meaning = await MeaningAsync(said, card, cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or LLMClientException or HttpRequestException or IOException or InvalidOperationException) { }
            lock (_lock)
            {
                // Allowed, denied or said more in the meantime: this is over.
                if (!ReferenceEquals(_cardTalkCts, cts)) return;
                _cardTalkCts = null;
            }
            cts.Dispose();
            if (!ReferenceEquals(_state.PendingConfirmation, card)) return;
            switch (meaning?.Kind)
            {
                case CardTalk.MeaningKind.Answer:
                    string answer = meaning.Value.Words;
                    _state.AppendLog("Answered below the card, which stays");
                    _state.CardTalk = _state.CardTalk.With(said, answer);
                    if (_state.SpeaksAloud && CardTalk.MaySayOutLoud(answer, VoiceLexicon.Active) && card.NamesNoButton(answer))
                        _tts.Speak(answer, _state.SpokenVoice, _setMicMuted);
                    break;
                case CardTalk.MeaningKind.SomethingElse:
                    DoInsteadOfCard(said);
                    break;
                case CardTalk.MeaningKind.NotForBenson:
                    _state.CardTalk = _state.CardTalk with { IsThinking = false };
                    _state.AppendLog("Said at the card, but not to Benson");
                    break;
                case null when soundsLikeNo:
                    _safety.Answer(false, p => _state.PendingConfirmation = p, _tts.Stop);
                    break;
                default:
                    _state.CardTalk = _state.CardTalk.With(said, CardTalk.NoAnswer);
                    break;
            }
        });
    }

    /// <summary>The card has its answer.</summary>
    private void EndCardTalk()
    {
        CancellationTokenSource? cts;
        lock (_lock) (cts, _cardTalkCts) = (_cardTalkCts, null);
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (_state.CardTalk.IsThinking) _state.CardTalk = _state.CardTalk with { IsThinking = false };
    }

    /// <summary>The step on the card is left out, and the task goes on with what the user said.</summary>
    private void DoInsteadOfCard(string said)
    {
        _state.AppendLog("You want something else, so that step is not done");
        bool goesOn = HasRunningTask;
        if (goesOn)
        {
            EnqueueSteeringNoteNow(said);
            lock (_lock) _cardAnsweredInWords = true;
        }
        // What an app asks stays for the user to answer: this is no answer to it.
        else _questions.End();
        _safety.ResolveConfirmation(false, p => _state.PendingConfirmation = p, _tts.Stop);
        if (!goesOn) HandleUserCommand(said);
    }

    /// <summary>True once, when the card that just closed was answered with something else to do.</summary>
    private bool TakeCardAnsweredInWords()
    {
        lock (_lock)
        {
            if (!_cardAnsweredInWords) return false;
            _cardAnsweredInWords = false;
        }
        _state.Phase = JarvisPhase.Thinking;
        _overlay.SyncStatusPillNow();
        return true;
    }

    private async Task<CardTalk.Meaning?> MeaningAsync(string said, PendingConfirmation card, CancellationToken ct)
    {
        if (ResolveProviderRoute() is not { } route || SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd)) return null;
        string Told(string text) => _state.EnablePrivacyShield ? PrivacyRedactor.RedactText(text) : text;
        string goal;
        lock (_lock) goal = _spokenCommand;
        string request = CardTalk.Request(
            Told(said), ConfirmCopy.For(card), Told(goal), _state.CardTalk.Exchanges, text => OrchestratorHelpers.SanitizeUntrustedPayload(Told(text)));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CardTalk.Limit);
        var reply = await route.Client.ExecutePlanStreamingAsync(new LLMRequestPayload(
            CardTalk.Prompt,
            [new ConversationMessage(ConversationRole.User, request)],
            route.ModelId,
            route.ApiKey,
            ModelTier.Fast,
            ReasoningEffortLevel.Lowest,
            route.CustomBaseUrl,
            route.IsLocal,
            ToolChoiceAuto: route.PrimaryClient is AnthropicClient ? true : null,
            SwitchedOff: SwitchedOffActions(),
            OnAskedAgain: LogAskedAgain,
            Command: _countedAs,
            IsBeside: true), static _ => { }, limit.Token).ConfigureAwait(false);
        _state.RecordUsage(reply.Usage.InputTokens, reply.Usage.CachedReadTokens, reply.Usage.OutputTokens, reply.Usage.EstimatedUsd,
            RollingUsageLedger.Paid(route.Label, reply.ModelUsed));
        return CardTalk.MeaningOf(reply.Plan);
    }
}
