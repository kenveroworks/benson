using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>What an app asks before it closes or leaves something, see <see cref="QuestionLook"/>.</summary>
public sealed partial class JarvisOrchestrator
{
    private readonly QuestionLook _questions;
    /// <summary>The task that is over and still puts the bar in order. A card that came up now would go with it.</summary>
    private Guid? _endingTaskId;
    /// <summary>The task whose steps have changed something on screen.</summary>
    private Guid? _lastTaskOnScreen;

    /// <summary>A command is being made out or handed over.</summary>
    public Func<bool>? IsTakingWords { get; set; }

    /// <summary>The command, when it is the user's own and its steps are not those of a saved skill. Else empty.</summary>
    private string OwnCommandLocked => IsDoingSkillSteps ? string.Empty : _spokenCommand;

    /// <summary>Benson is at nothing else, and nobody is saying anything to it.</summary>
    private bool IsFreeToAsk
    {
        get
        {
            lock (_lock) if (_hasRunningTask || _endingTaskId is not null || _endCheckOf is not null) return false;
            return _state.PendingConfirmation is null && !IsHearingNewerWords && IsTakingWords?.Invoke() != true;
        }
    }

    private QuestionLook NewQuestionLook() => new(new QuestionLook.Means
    {
        Question = pid => Task.Run(() => _ax.QuestionOf(pid)),
        Press = (button, asked, pid) => Task.Run(() =>
        {
            _vision.InvalidateBuffer();
            return _ax.Answer(asked, button, pid);
        }),
        IsFree = () => IsFreeToAsk,
        LastAsked = () => { lock (_lock) return _askedUserAt; },
        AsksOnCards = () => _state.RequireVoiceConfirmation,
        Ask = AskForAppAsync,
        Say = AskInWords,
        Note = NoteOwnDoing
    });

    /// <summary>
    /// Something was told to close, or to load or leave a page. The app may ask first. The look for that goes on beside
    /// whatever comes next, so closing takes no longer than the keys do.
    /// </summary>
    private void LookForQuestion(int? pid)
    {
        if (pid is not > 0 || pid == Environment.ProcessId) return;
        string own;
        lock (_lock) own = OwnCommandLocked;
        _ = _questions.Begin(pid.Value, own);
    }

    /// <summary>What an app asks, on Benson's card. The card goes when <paramref name="ct"/> ends.</summary>
    /// <returns>Null when the user has said neither yes nor no.</returns>
    private async Task<bool?> AskForAppAsync(SafetyRisk risk, CancellationToken ct)
    {
        // A yes to a step says nothing about this, nor does this one about the next page of a browser that quits.
        _safety.TakeAllowedChoice();
        var asking = RequestConfirmationCoreAsync(risk);
        bool isYes;
        // By now the card is up. Whatever ends this from here on, or has just done so, takes it away again.
        using (ct.Register(() =>
        {
            _safety.TakeBack(risk, p => _state.PendingConfirmation = p, _tts.Stop);
            RestAfterCard();
        })) isYes = await asking.ConfigureAwait(false);
        _safety.TakeAllowedChoice();
        if (ct.IsCancellationRequested) return null;
        RestAfterCard();
        return isYes ? true : _safety.IsTurnedDown(risk) ? false : null;
    }

    /// <summary>No task goes on behind this card, so nothing else puts the bar in order after it.</summary>
    private void RestAfterCard()
    {
        lock (_lock) if (_hasRunningTask) return;
        if (_state.PendingConfirmation is not null || _state.Phase != JarvisPhase.Confirming) return;
        _state.LiveStatusText = string.Empty;
        _state.Phase = JarvisPhase.Sleeping;
        _overlay.SyncStatusPillNow();
    }

    /// <summary>Asks the user in the bar. What they say next is the answer.</summary>
    private void AskInWords(string question)
    {
        string told = PrivacyRedactor.RedactText(question);
        lock (_lock)
        {
            (_askedUserAt, _askedUser) = (DateTimeOffset.UtcNow, told);
            _lastAssistantInvitedReplyAt = DateTimeOffset.UtcNow;
            AddOwnWordsLocked($"Replied: {told}");
        }
        _state.AppendLog($"Jarvis: {told}");
        _state.ShowReply(question, 20);
    }

    /// <summary>Something that Benson did when no task was going on.</summary>
    private void NoteOwnDoing(string what)
    {
        string told = PrivacyRedactor.RedactText(what);
        _state.AppendLog(told);
        lock (_lock) AddOwnWordsLocked(told);
    }

    /// <summary>What Benson said or did by itself, for the model's next look at the conversation.</summary>
    private void AddOwnWordsLocked(string words)
    {
        if (_sessionMessages is [.., { Role: ConversationRole.Assistant } last]) _sessionMessages[^1] = new ConversationMessage(ConversationRole.Assistant, $"{last.Text}\n{words}");
        else _sessionMessages.Add(new ConversationMessage(ConversationRole.Assistant, words));
        SessionChangedLocked();
    }
}
