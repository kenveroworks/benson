namespace Benson.Core.Audio;

/// <summary>
/// Whether the user is in a call: another app plays sound and has the microphone open too. Then only Benson's name counts,
/// also with headphones on and while nobody says anything. It is asked while somebody talks, so it never waits: it tells
/// what was so a moment ago and looks again meanwhile.
/// </summary>
public sealed class CallWatch(Func<bool> look, TimeSpan? between = null, Func<DateTime>? clock = null)
{
    private readonly TimeSpan _between = between ?? TimeSpan.FromSeconds(1);
    private readonly Func<DateTime> _clock = clock ?? (static () => DateTime.UtcNow);
    private readonly Lock _lock = new();
    private DateTime _lookedAt = DateTime.MinValue;
    private bool _isLooking;
    private volatile bool _isInCall;

    public bool IsInCall()
    {
        lock (_lock)
        {
            if (_isLooking || _clock() - _lookedAt < _between) return _isInCall;
            _isLooking = true;
        }
        LastLook = Task.Run(() =>
        {
            bool found = false;
            try { found = look(); }
            catch (Exception) { /* No answer is no call. */ }
            lock (_lock) (_isInCall, _isLooking, _lookedAt) = (found, false, _clock());
        });
        return _isInCall;
    }

    internal Task LastLook { get; private set; } = Task.CompletedTask;
}
