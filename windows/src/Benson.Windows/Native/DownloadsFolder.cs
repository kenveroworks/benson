using System.IO;
using System.Runtime.InteropServices;

namespace Benson.Windows.Native;

/// <summary>The folder for downloads. The user may have moved it to another drive.</summary>
internal static class DownloadsFolder
{
    public static string Find()
    {
        IntPtr text = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out text) >= 0 && Marshal.PtrToStringUni(text) is { Length: > 0 } path) return path;
        }
        finally { Marshal.FreeCoTaskMem(text); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
}
