using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// When the live screen capture runs. It is kept in memory so the first look at the screen is ready, which is only worth
/// its cost while Benson has something to do:
/// - on standby: stopped at once
/// - listening to a command, thinking, acting or asking: running
/// - on, with nothing to do: kept for at most <see cref="WarmTime"/>, then stopped until Benson is needed again
/// The Mac has the same rules in <c>ScreenCaptureResidency</c>.
/// </summary>
public sealed class LiveScreenBuffer(Action start, Action stop, Action<string> log, TimeSpan? warmTime = null) : IDisposable
{
    public static readonly TimeSpan WarmTime = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _warmTime = warmTime ?? WarmTime;
    private readonly object _lock = new();
    private CancellationTokenSource? _stopping;
    private string? _runningWith;

    /// <param name="settings">What the capture was started with. A change starts it again.</param>
    /// <param name="staysOn">Runs for as long as Benson is on (the recording of recent computer audio needs it).</param>
    public void Sync(bool isAwake, JarvisPhase phase, string settings, bool staysOn = false)
    {
        lock (_lock)
        {
            bool isWorking = phase is JarvisPhase.Listening or JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming;
            if (!isWorking && !isAwake)
            {
                StopLocked();
                return;
            }
            bool runs = isWorking || staysOn;
            if (_runningWith is null && !runs) return;
            if (_runningWith != settings)
            {
                _runningWith = settings;
                try { start(); }
                catch (Exception ex) { log($"Live buffer error: {ex.Message}"); }
            }
            if (runs) KeepLocked();
            else if (_stopping is null) StopLaterLocked();
        }
    }

    public void Stop()
    {
        lock (_lock) StopLocked();
    }

    public void Dispose() => Stop();

    private void StopLaterLocked()
    {
        var stopping = _stopping = new CancellationTokenSource();
        _ = Task.Delay(_warmTime, stopping.Token).ContinueWith(
            _ =>
            {
                lock (_lock)
                {
                    if (!ReferenceEquals(_stopping, stopping)) return;
                    StopLocked();
                }
                log($"Screen capture stopped after {_warmTime.TotalSeconds:0} s idle");
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }

    private void KeepLocked()
    {
        _stopping?.Cancel();
        _stopping = null;
    }

    private void StopLocked()
    {
        KeepLocked();
        if (_runningWith is null) return;
        _runningWith = null;
        try { stop(); }
        catch (Exception ex) { log($"Live buffer error: {ex.Message}"); }
    }
}
