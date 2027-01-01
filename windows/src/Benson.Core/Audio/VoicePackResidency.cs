namespace Benson.Core.Audio;

/// <summary>
/// When the voice pack (about 600 MB) is in memory. Loading it takes seconds on a PC, and the first command after a
/// pause waited for that. Now it stays for a while after Benson went to sleep, unless the PC has to save power.
/// The Mac has the same rules in <c>ParakeetResidency</c>.
/// </summary>
public sealed class VoicePackResidency(Action load, Action unload, TimeSpan? linger = null) : IDisposable
{
    private readonly object _lock = new();
    private CancellationTokenSource? _leaving;
    private bool _isLoaded;

    /// <param name="isNeeded">The voice pack is there, and commands are heard with it.</param>
    public void Sync(bool isAwake, bool isNeeded)
    {
        lock (_lock)
        {
            if (isAwake && isNeeded)
            {
                StayLocked();
                if (_isLoaded) return;
                _isLoaded = true;
                load();
                return;
            }
            if (!_isLoaded) return;
            var wait = !isNeeded ? TimeSpan.Zero : linger ?? TimeSpan.FromSeconds(VoicePowerPolicy.Current.ParakeetLingerSeconds);
            if (wait <= TimeSpan.Zero) LeaveLocked();
            else if (_leaving is null) LeaveLaterLocked(wait);
        }
    }

    /// <summary>Another voice pack, or none: nothing of the one before is in memory.</summary>
    public void Forget()
    {
        lock (_lock)
        {
            StayLocked();
            _isLoaded = false;
        }
    }

    public void Dispose() => Forget();

    private void LeaveLaterLocked(TimeSpan wait)
    {
        var leaving = _leaving = new CancellationTokenSource();
        _ = Task.Delay(wait, leaving.Token).ContinueWith(
            _ =>
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_leaving, leaving)) LeaveLocked();
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }

    private void StayLocked()
    {
        _leaving?.Cancel();
        _leaving = null;
    }

    private void LeaveLocked()
    {
        StayLocked();
        _isLoaded = false;
        unload();
    }
}
