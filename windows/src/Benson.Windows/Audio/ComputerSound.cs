using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace Benson.Windows.Audio;

/// <summary>
/// What the computer plays, for the notes of a call: taken where the app that has the call plays it, which can be the
/// headset while everything else uses the loudspeakers. The sound goes on as before.
/// </summary>
internal sealed class ComputerSound : IDisposable
{
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(5);

    private readonly Action<short[]> _heard;
    private readonly Lock _lock = new();
    private readonly System.Threading.Timer _look;
    private readonly LinearPcm16kResampler _resampler = new();
    private WasapiLoopbackCapture? _capture;
    private string? _device;
    private bool _isOver;

    private ComputerSound(Action<short[]> heard)
    {
        _heard = heard;
        _look = new(_ => Follow(), null, BetweenLooks, BetweenLooks);
    }

    /// <summary>Null: there is nothing it could be played on.</summary>
    public static IDisposable? Hear(Action<short[]> heard)
    {
        var sound = new ComputerSound(heard);
        sound.Follow();
        if (sound._capture is not null) return sound;
        sound.Dispose();
        return null;
    }

    /// <summary>Goes along when the call moves to another device, and begins again when Windows has ended it.</summary>
    private void Follow()
    {
        lock (_lock)
        {
            if (_isOver) return;
            try
            {
                using var device = WhereTheCallPlays();
                if (device is null || (_capture is not null && device.ID == _device)) return;
                End();
                var capture = new WasapiLoopbackCapture(device);
                _resampler.Reset();
                capture.DataAvailable += Take;
                capture.RecordingStopped += Stopped;
                (_capture, _device) = (capture, device.ID);
                capture.StartRecording();
            }
            catch (Exception e) when (e is not OutOfMemoryException) { End(); }
        }
    }

    /// <summary>The device on which an app plays that has a microphone open too, else the usual one.</summary>
    private static MMDevice? WhereTheCallPlays()
    {
        using var all = new MMDeviceEnumerator();
        var listening = all.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).SelectMany(AppsAt).ToHashSet();
        MMDevice? found = null;
        foreach (var device in all.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            if (found is null && AppsAt(device).Exists(listening.Contains)) found = device;
            else device.Dispose();
        }
        return found ?? (all.HasDefaultAudioEndpoint(DataFlow.Render, Role.Communications) ? all.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications) : null);
    }

    private static List<uint> AppsAt(MMDevice device)
    {
        List<uint> apps = [];
        var sessions = device.AudioSessionManager.Sessions;
        for (int i = 0; i < (sessions?.Count ?? 0); i++)
        {
            using var session = sessions![i];
            if (session.State == AudioSessionState.AudioSessionStateActive && !session.IsSystemSoundsSession && session.GetProcessID != Environment.ProcessId) apps.Add(session.GetProcessID);
        }
        return apps;
    }

    private void Take(object? sender, WaveInEventArgs e)
    {
        short[] sound;
        lock (_lock)
        {
            if (_isOver || e.BytesRecorded <= 0 || sender is not WasapiLoopbackCapture capture || !ReferenceEquals(capture, _capture)) return;
            (_, sound) = _resampler.Process(e.Buffer, e.BytesRecorded, capture.WaveFormat);
        }
        if (sound.Length > 0) _heard(sound);
    }

    private void Stopped(object? sender, StoppedEventArgs e)
    {
        lock (_lock)
            if (ReferenceEquals(sender, _capture)) End();
    }

    private void End()
    {
        if (_capture is not { } capture) return;
        (_capture, _device) = (null, null);
        capture.DataAvailable -= Take;
        capture.RecordingStopped -= Stopped;
        // It waits for its own thread, which may be waiting for the lock in Take.
        _ = Task.Run(() => { try { capture.Dispose(); } catch (Exception e) when (e is not OutOfMemoryException) { } });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _isOver = true;
            _look.Dispose();
            End();
        }
    }
}
