namespace Benson.Core.Brain;

/// <summary>How PowerShell is started for a command of the model.</summary>
public static class WindowsShell
{
    /// <summary>
    /// It writes in the code page of the console, which has no Chinese and often no euro sign, and its progress bars come as
    /// pages of XML when no console shows them.
    /// </summary>
    private const string First = "try { $ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false) } catch { }\n";

    /// <summary>What Windows tells every program about the machine and where its folders are. None of it is secret.</summary>
    private static readonly string[] Told =
    [
        "windir", "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "COMPUTERNAME", "USERNAME", "USERDOMAIN", "HOMEDRIVE", "HOMEPATH", "PUBLIC",
        "ALLUSERSPROFILE", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "LOCALAPPDATA", "APPDATA"
    ];

    /// <summary>What an encoded command gets wrong is written as XML, so the command is given as it is.</summary>
    public static string[] Arguments(string command) => ["-NoProfile", "-NonInteractive", "-Command", First + command];

    /// <summary>
    /// The variables that a command gets to see. Benson's own can hold a key, so only those named here are passed on. The
    /// system's folders come first, so that the name of one of its commands always runs that one, and then those with what
    /// has been installed: git, python, winget.
    /// </summary>
    public static Dictionary<string, string> Environment(Func<string, string?> own, string windows, string home, string temp, params IEnumerable<string?> paths)
    {
        string system = windows + @"\System32";
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = windows, ["SystemDrive"] = windows[..2], ["ComSpec"] = system + @"\cmd.exe", ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD"
        };
        foreach (string name in Told) if (own(name) is { Length: > 0 } value) env[name] = value;
        if (home.Length > 0) env["USERPROFILE"] = home;
        if (temp.Length > 0) env["TEMP"] = env["TMP"] = temp;
        var folders = paths.SelectMany(p => (p ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Select(f => f.Trim('"')).Where(f => f is [_, ':', '\\', ..]);
        env["PATH"] = string.Join(';', new[] { system, windows, system + @"\WindowsPowerShell\v1.0" }.Concat(folders).DistinctBy(f => f.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase));
        return env;
    }
}
