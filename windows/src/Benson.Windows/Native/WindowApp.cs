using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Benson.Windows.Native;

/// <summary>Under which app the taskbar shows a window: its AppUserModelID.</summary>
internal static class WindowApp
{
    private static readonly Guid AllApps = new("1E87508D-89C2-42F0-8A7E-645A0F50CA58");
    private static readonly ConcurrentDictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the Start menu calls the app with this id; empty when it has none with it.</summary>
    internal static string NameOf(string id) => Names.Count < 500 ? Names.GetOrAdd(id, ReadNameOf) : ReadNameOf(id);

    /// <summary>The apps in the Start menu, by name and id.</summary>
    internal static List<(string Name, string Id)> All()
    {
        var apps = new List<(string, string)>();
        IShellItem? folder = null;
        IEnumShellItems? items = null;
        try
        {
            var wantedFolder = typeof(IShellItem).GUID;
            var wantedItems = typeof(IEnumShellItems).GUID;
            var asItems = new Guid("94F60519-2850-4924-AA5A-D15E84868039");
            if (SHGetKnownFolderItem(in AllApps, 0, IntPtr.Zero, in wantedFolder, out folder) != 0 || folder is null) return apps;
            if (folder.BindToHandler(IntPtr.Zero, in asItems, in wantedItems, out items) != 0 || items is null) return apps;
            while (apps.Count < 2000 && items.Next(1, out var item, IntPtr.Zero) == 0 && item is not null)
            {
                const uint asId = 0x80018001;
                if (item.GetDisplayName(0, out IntPtr name) == 0 && item.GetDisplayName(asId, out IntPtr id) == 0) apps.Add((Taken(name), Taken(id)));
                Marshal.ReleaseComObject(item);
            }
        }
        catch
        {
            // Those that were read until then are still right.
        }
        finally
        {
            if (items is not null) Marshal.ReleaseComObject(items);
            if (folder is not null) Marshal.ReleaseComObject(folder);
        }
        return apps;
    }

    private static string ReadNameOf(string id)
    {
        IShellItem? app = null;
        try
        {
            var wanted = typeof(IShellItem).GUID;
            if (SHCreateItemInKnownFolder(in AllApps, 0, id, in wanted, out app) != 0 || app is null) return string.Empty;
            return app.GetDisplayName(0, out IntPtr text) == 0 ? Taken(text) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            if (app is not null) Marshal.ReleaseComObject(app);
        }
    }

    private static string Taken(IntPtr text)
    {
        string taken = Marshal.PtrToStringUni(text) ?? string.Empty;
        Marshal.FreeCoTaskMem(text);
        return taken;
    }

    /// <summary>The id that the window itself has, otherwise that of the package its program came in; empty when there is neither.</summary>
    internal static string IdOf(IntPtr window, int pid)
    {
        try
        {
            string own = OwnIdOf(window);
            return own.Length > 0 ? own : PackageIdOf(pid);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string OwnIdOf(IntPtr window)
    {
        var wanted = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, in wanted, out var store) != 0 || store is null) return string.Empty;
        try
        {
            var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
            if (store.GetValue(in key, out var value) != 0) return string.Empty;
            const ushort VT_LPWSTR = 31;
            string id = value.Type == VT_LPWSTR ? Marshal.PtrToStringUni(value.Pointer) ?? string.Empty : string.Empty;
            _ = PropVariantClear(ref value);
            return id;
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    private static string PackageIdOf(int pid)
    {
        IntPtr process = pid > 0 ? Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid) : IntPtr.Zero;
        if (process == IntPtr.Zero) return string.Empty;
        try
        {
            uint length = 256;
            var id = new StringBuilder((int)length);
            return GetApplicationUserModelId(process, ref length, id) == 0 ? id.ToString() : string.Empty;
        }
        finally
        {
            Win32.CloseHandle(process);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void _VtblGap0_2();
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, in Guid handler, in Guid wanted, out IEnumShellItems? items);
        void _VtblGap0_1();
        [PreserveSig] int GetDisplayName(uint form, out IntPtr text);
    }

    [ComImport, Guid("70629033-E363-4A28-A567-0DB78006E6D7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, out IShellItem? item, IntPtr fetched);
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(in Guid folder, uint flags, IntPtr token, in Guid wanted, out IShellItem? found);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemInKnownFolder(in Guid folder, uint flags, string item, in Guid wanted, out IShellItem? found);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, in Guid wanted, out IPropertyStore? store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [DllImport(Win32.Kernel32, CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);
}
