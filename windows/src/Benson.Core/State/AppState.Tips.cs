using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.State;

/// <summary>The hint under a reply (<see cref="Tip"/>).</summary>
public sealed partial class AppState
{
    private Tips? _tips;
    private string? _replyTip;

    public Tips Tips => LazyInitializer.EnsureInitialized(ref _tips, () => new(() => _settings.Tips, kept =>
    {
        _settings.Tips = kept;
        Persist();
    }));

    /// <summary>What stands small under the reply, and goes with it.</summary>
    public string? ReplyTip { get => _replyTip; private set => SetField(ref _replyTip, value); }

    /// <summary>The button on the reply belongs to a tip, so nothing is lost when the reply goes.</summary>
    public bool IsReplyButtonATips => ReplyTip is not null || (ReplyText is { } reply && Enum.GetValues<Tip>().Any(tip => tip.Text() == reply));

    /// <summary>Hangs a hint on the reply that is showing. Without one it comes up by itself. False when there is no place for it.</summary>
    public bool Show(Tip tip)
    {
        if (QuestionOnScreen is not null || IsReplyStreaming) return false;
        Action? follow = tip == Tip.Balanced ? () =>
        {
            ReasoningEffort = SimpleEffortLevel.Balanced.ToReasoningEffort();
            AppendLog("Effort: Balanced, from the tip");
        } : null;
        if (ReplyText is not { Length: > 0 } reply)
        {
            // It is no answer, so "say that again" does not mean it.
            string? last = LastReplyText;
            ShowReply(tip.Text(), 12, speak: false, actionLabel: tip.Button(), action: follow);
            LastReplyText = last;
            return true;
        }
        // One button is enough, and a reply that is only heard has no card.
        if (ReplyCardText is null || ReplyActionLabel is not null) return false;
        ReplyAction = follow;
        ReplyActionLabel = tip.Button();
        ReplyTip = tip.Text();
        Announce?.Invoke(tip.Text(), false);
        double reading = ReadingTime.Seconds($"{reply}\n{tip.Text()}");
        _replyReadUntil = DateTimeOffset.UtcNow.AddSeconds(reading);
        if (!_isReplyHoverPaused) ScheduleReplyAutoHide(reply, reading + (tip.Button() is null ? 0 : 3), IsReplyError);
        return true;
    }
}
