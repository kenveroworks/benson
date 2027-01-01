using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Benson.Windows.Native;

/// <summary>
/// A pause of a few milliseconds that really is that short. The usual ones end with the clock of Windows, which ticks every
/// 15.6 ms, so the pointer took twice as long to get anywhere as it was meant to.
/// </summary>
internal static class ShortPause
{
    private const uint HighResolution = 2, AllAccess = 0x1F0003;

    public static async Task For(int ms, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timer = Begin(ms);
        // Before Windows 10, version 1803.
        if (timer is null)
        {
            await Task.Delay(ms, ct).ConfigureAwait(false);
            return;
        }
        var isOver = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = ThreadPool.RegisterWaitForSingleObject(timer, static (over, _) => ((TaskCompletionSource)over!).TrySetResult(), isOver, 1_000, executeOnlyOnce: true);
        try
        {
            await using var stop = ct.UnsafeRegister(static (over, token) => ((TaskCompletionSource)over!).TrySetCanceled(token), isOver);
            await isOver.Task.ConfigureAwait(false);
        }
        finally { waiting.Unregister(null); }
    }

    private static Timer? Begin(int ms)
    {
        var handle = CreateWaitableTimerEx(IntPtr.Zero, null, HighResolution, AllAccess);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        var timer = new Timer(handle);
        long due = -ms * 10_000L;
        if (SetWaitableTimer(handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) return timer;
        timer.Dispose();
        return null;
    }

    private sealed class Timer : WaitHandle
    {
        public Timer(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    [DllImport(Win32.Kernel32, CharSet = CharSet.Unicode, EntryPoint = "CreateWaitableTimerExW", SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport(Win32.Kernel32, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr routine, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
