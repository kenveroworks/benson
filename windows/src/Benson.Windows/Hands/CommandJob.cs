using System.Diagnostics;
using System.Runtime.InteropServices;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

/// <summary>
/// Every program that comes from a command, also one whose own starter has ended: after "cmd /c start" nothing else tells
/// where it came from, and stopping the command would leave it running.
/// </summary>
internal static class CommandJob
{
    /// <summary>What ends them all. Null when Windows does not let them be held together.</summary>
    public static Action? Of(Process shell)
    {
        var job = Win32.CreateJobObjectW(IntPtr.Zero, null);
        // A program that asks to be left out, as some updaters do, would not start otherwise.
        var limits = new Win32.JOBOBJECT_EXTENDED_LIMIT_INFORMATION { LimitFlags = Win32.JOB_OBJECT_LIMIT_BREAKAWAY_OK };
        try
        {
            if (!job.IsInvalid && Win32.SetInformationJobObject(job, Win32.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf(limits)) && Win32.AssignProcessToJobObject(job, shell.SafeHandle))
                return () => Win32.TerminateJobObject(job, 1);
        }
        catch (InvalidOperationException) { } // it has ended already
        job.Dispose();
        return null;
    }
}
