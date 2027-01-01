using System.Runtime.InteropServices;

namespace Benson.Windows.Native;

/// <summary>
/// Windows gives a program that is not in front less of the processor, and on battery only the slow cores once none of its
/// windows shows. Benson is never in front while it works for somebody: what was said would take longer to write down, and
/// every step longer to take. So it asks for full speed while it listens to a command or works on one, and leaves it to
/// Windows while it sleeps, which saves battery. The same goes for the clock: it ticks every 15.6 ms, and each of the many
/// short pauses in a click, in typing and in scrolling lasted until the next tick.
/// </summary>
internal static class FullSpeed
{
    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 1, IgnoreTimerResolution = 4;
    private const uint FineMs = 1;
    private static readonly object Lock = new();
    private static bool _isFine;

    [StructLayout(LayoutKind.Sequential)]
    private struct ThrottlingState
    {
        public uint Version, ControlMask, StateMask;
    }

    /// <summary>False when Windows is too old to know it (before Windows 10, version 1709). Nothing changes then.</summary>
    public static bool Ask(bool isWanted)
    {
        lock (Lock)
        {
            if (isWanted != _isFine)
            {
                _isFine = isWanted;
                _ = isWanted ? timeBeginPeriod(FineMs) : timeEndPeriod(FineMs);
            }
            // Windows 10 knows only the first, and Windows 11 would leave the clock coarse for a program without a window in sight.
            return Throttle(isWanted ? ExecutionSpeed | IgnoreTimerResolution : 0) || (isWanted && Throttle(ExecutionSpeed));
        }
    }

    /// <summary>Named but not set means never slowed down. Not named means that Windows decides.</summary>
    private static bool Throttle(uint named)
    {
        var state = new ThrottlingState { Version = 1, ControlMask = named, StateMask = 0 };
        try { return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<ThrottlingState>()); }
        catch (EntryPointNotFoundException) { return false; }
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint ms);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint ms);

    [DllImport(Win32.Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr process, int kind, ref ThrottlingState state, uint size);

    [DllImport(Win32.Kernel32)]
    private static extern IntPtr GetCurrentProcess();
}
