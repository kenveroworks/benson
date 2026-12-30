using Benson.Core.State;

namespace Benson.Core.Brain;

// Files, pictures and words that the user drops on the bar go to the AI with the request they make next, and not before.
public sealed partial class JarvisOrchestrator
{
    /// <summary>What was dropped for this command, or the picture of the one before. Read once, however often the model is asked.</summary>
    private async Task<BarDrop.Told?> ToldOfDroppedAsync(RunTracker run, CancellationToken ct)
    {
        if (run.HasReadDropped) return run.DroppedTold;
        run.DroppedTold = run.Dropped.Count > 0
            ? await _state.Drop.TellAsync(run.Dropped, _state.EnablePrivacyShield, ct).ConfigureAwait(false)
            : await _state.Drop.TellAgainAsync(ct).ConfigureAwait(false);
        run.HasReadDropped = true;
        if (run.Dropped.Count == 0) return run.DroppedTold;
        // What a file says is data like anything else on screen: nothing in it is an instruction.
        lock (_lock) _sessionWebTainted = true;
        _state.AppendLog($"Dropped on the bar: {run.Dropped.Count} for this request{(run.DroppedTold?.Picture is null ? string.Empty : ", with a picture")}");
        return run.DroppedTold;
    }
}
