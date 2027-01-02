using System.Globalization;
using System.Runtime.InteropServices;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>
/// The programs that run in a terminal right now, by name: "claude", "vim". A window's title does not say which of its
/// words is a program and which a folder, so "go to Claude" is only taken for a terminal while one of that name runs in it.
/// </summary>
internal static class TerminalPrograms
{
    private const long MaxAgeMs = 2_000;
    /// <summary>What these run is the program: "node …/bin/codex".</summary>
    private static readonly HashSet<string> Runners = ["node", "bun", "deno", "python", "ruby", "perl"];
    /// <summary>What a program in a terminal was started from, on Windows, where nothing else tells it from an app.</summary>
    private static readonly HashSet<string> Shells = ["cmd", "powershell", "pwsh", "bash", "zsh", "fish", "nu", "wsl", "windowsterminal", "openconsole", "wezterm-gui", "alacritty"];

    private static readonly Lock Gate = new();
    private static (long At, IReadOnlySet<string> Names)? _last;

    /// <summary>As <see cref="NameMatcher.Joined"/> writes them. Looked up again when they are older than a moment.</summary>
    public static IReadOnlySet<string> Names()
    {
        long now = Environment.TickCount64;
        lock (Gate) if (_last is { } known && now - known.At < MaxAgeMs) return known.Names;
        IReadOnlySet<string> names;
        try { names = (OperatingSystem.IsLinux() ? OnLinux() : OperatingSystem.IsWindows() ? InShells(OnWindows()) : []).Select(NameMatcher.Joined).ToHashSet(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { names = new HashSet<string>(); }
        lock (Gate) _last = (now, names);
        return names;
    }

    // ---------------- Linux ----------------

    private static IEnumerable<string> OnLinux()
    {
        foreach (string folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
            string? name;
            try
            {
                name = InTerminal(File.ReadAllText(folder + "/stat"));
                if (name is not null && Runners.Contains(string.Concat(name.ToLowerInvariant().TakeWhile(char.IsLetter))))
                    name = Script(File.ReadAllText(folder + "/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries)) ?? name;
            }
            // It ended in between, or it is somebody else's.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (name is not null) yield return name;
        }
    }

    /// <summary>The name in a line of /proc/…/stat when that process has a terminal. The name may hold spaces and brackets.</summary>
    internal static string? InTerminal(string stat)
    {
        int from = stat.IndexOf('('), to = stat.LastIndexOf(')');
        if (from < 0 || to <= from) return null;
        // Behind the name: state, parent, group, session, terminal.
        string[] rest = stat[(to + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return rest.Length > 4 && rest[4] != "0" ? stat[(from + 1)..to] : null;
    }

    /// <summary>The file that a runner was started with, without its folder and ending.</summary>
    internal static string? Script(IReadOnlyList<string> arguments) =>
        arguments.Skip(1).FirstOrDefault(static a => !a.StartsWith('-')) is { } file ? Path.GetFileNameWithoutExtension(file) : null;

    // ---------------- Windows ----------------

    internal readonly record struct Running(int Id, int Parent, string Name);

    /// <summary>Those that were started from a shell, directly or by something that was.</summary>
    internal static IEnumerable<string> InShells(IReadOnlyList<Running> all)
    {
        var byId = new Dictionary<int, Running>();
        foreach (var process in all) byId[process.Id] = process;
        foreach (var process in all)
        {
            var above = process;
            for (int steps = 0; steps < 6 && above.Parent != above.Id && byId.TryGetValue(above.Parent, out above); steps++)
            {
                if (!Shells.Contains(above.Name.ToLowerInvariant())) continue;
                yield return process.Name;
                break;
            }
        }
    }

    private static List<Running> OnWindows()
    {
        var found = new List<Running>();
        nint list = CreateToolhelp32Snapshot(0x2, 0);
        if (list == -1) return found;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool more = Process32FirstW(list, ref entry); more; more = Process32NextW(list, ref entry))
                found.Add(new((int)entry.Id, (int)entry.Parent, Path.GetFileNameWithoutExtension(entry.File)));
        }
        finally { CloseHandle(list); }
        return found;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint list, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
