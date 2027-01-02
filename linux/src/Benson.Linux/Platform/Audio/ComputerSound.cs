using System.Diagnostics;

namespace Benson.Linux.Platform.Audio;

/// <summary>
/// What the computer plays, for the notes of a call. PulseAudio and PipeWire offer the sound on its way to the speakers or
/// the headphones as a recording source of its own, and the sound goes on as before.
/// </summary>
internal sealed unsafe class ComputerSound : IDisposable
{
    private const string Source = "@DEFAULT_MONITOR@";
    private const int FrameSamples = 1_600;
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(5);

    private readonly Action<short[]> _heard;
    private volatile bool _isOver;

    private ComputerSound(Action<short[]> heard) => _heard = heard;

    /// <summary>Null: the sound server does not offer it.</summary>
    public static IDisposable? Hear(Action<short[]> heard)
    {
        var sound = new ComputerSound(heard);
        IntPtr first = Open();
        if (first == IntPtr.Zero) return null;
        new Thread(() => sound.Run(first)) { Name = "Benson.ComputerSound", IsBackground = true }.Start();
        return sound;
    }

    private void Run(IntPtr stream)
    {
        string? output = PulseAudioDevices.DefaultOutput();
        var bytes = new byte[FrameSamples * 2];
        long lookedAt = Stopwatch.GetTimestamp();
        while (!_isOver)
        {
            bool isRead = false;
            if (stream != IntPtr.Zero) fixed (byte* p = bytes) isRead = PulseSimple.pa_simple_read(stream, p, (nuint)bytes.Length, out _) >= 0;
            if (isRead && !_isOver)
            {
                var samples = new short[FrameSamples];
                Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
                _heard(samples);
            }
            // Headphones plugged in during the call: the sound goes another way now.
            if (isRead && Stopwatch.GetElapsedTime(lookedAt) < BetweenLooks) continue;
            lookedAt = Stopwatch.GetTimestamp();
            string? now = PulseAudioDevices.DefaultOutput();
            if (isRead && now == output) continue;
            output = now;
            if (stream != IntPtr.Zero) PulseSimple.pa_simple_free(stream);
            if (!isRead) Thread.Sleep(500);
            stream = _isOver ? IntPtr.Zero : Open();
        }
        if (stream != IntPtr.Zero) PulseSimple.pa_simple_free(stream);
    }

    private static IntPtr Open()
    {
        try
        {
            var spec = new PulseSimple.SampleSpec { format = PulseSimple.SampleS16LE, rate = 16_000, channels = 1 };
            var attr = new PulseSimple.BufferAttr { maxlength = uint.MaxValue, tlength = uint.MaxValue, prebuf = uint.MaxValue, minreq = uint.MaxValue, fragsize = FrameSamples * 2 };
            return PulseSimple.pa_simple_new(null, "Benson", PulseSimple.StreamRecord, Source, "Notes of your call", ref spec, IntPtr.Zero, ref attr, out _);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    public void Dispose() => _isOver = true;
}
