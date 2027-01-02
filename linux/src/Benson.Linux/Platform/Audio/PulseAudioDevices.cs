using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Benson.Core.Abstractions;
using Benson.Linux.Platform.Tools;

namespace Benson.Linux.Platform.Audio;

/// <summary>
/// Microphones from the sound server (PulseAudio or PipeWire), read with pactl. Monitor sources (the
/// "what you hear" loopbacks) are left out. The parser is pure and unit-tested.
/// </summary>
internal sealed class PulseAudioDevices : IAudioInputDeviceProvider
{
    private static readonly string[] PactlPaths = ["/usr/bin/pactl", "/bin/pactl", "/usr/local/bin/pactl"];
    private (long At, IReadOnlyList<AudioInputDeviceInfo> Devices)? _cache;

    public static string? PactlBinary => PactlPaths.FirstOrDefault(File.Exists);

    public IReadOnlyList<AudioInputDeviceInfo> GetInputDevices()
    {
        if (_cache is { } c && Environment.TickCount64 - c.At < 3000) return c.Devices;
        var devices = Query();
        _cache = (Environment.TickCount64, devices);
        return devices;
    }

    public AudioInputDeviceInfo? GetDefaultInputDevice() => GetInputDevices().FirstOrDefault(d => d.IsDefault);

    public bool IsDefaultOutputBluetooth() => false;

    /// <summary>
    /// The sound is off or all the way down, or there is nothing to play it. Also when it can't be asked: a reply that
    /// nobody hears has to be shown.
    /// </summary>
    public static bool IsSoundOff() =>
        PactlBinary is not { } pactl
        || SoundIsOff(Run(pactl, ["get-sink-mute", "@DEFAULT_SINK@"]), Run(pactl, ["get-sink-volume", "@DEFAULT_SINK@"]));

    /// <summary>From "Mute: no" and "Volume: front-left: 26214 /  40% / -23.88 dB, front-right: ...".</summary>
    public static bool SoundIsOff(string? mute, string? volume)
    {
        if (mute is null || volume is null || mute.Contains("yes", StringComparison.OrdinalIgnoreCase)) return true;
        var levels = Regex.Matches(volume, @"(\d+)%");
        return levels.Count > 0 && levels.All(level => level.Groups[1].Value.All(digit => digit == '0'));
    }

    /// <summary>Whether another app plays something, also into headphones.</summary>
    public static bool IsAnotherAppPlaying() =>
        PactlBinary is { } pactl && Run(pactl, ["list", "sink-inputs"]) is { } streams && PlaysSomething(streams, Environment.ProcessId) &&
        PlaysSomething(streams, Environment.ProcessId, Run(pactl, ["list", "source-outputs"]) ?? string.Empty);

    /// <summary>
    /// From `pactl list sink-inputs`. "Corked" is what the sound server calls a stream that is paused. An app that is in
    /// <paramref name="listening"/> too (`pactl list source-outputs`) is in a call, which plays nothing.
    /// </summary>
    public static bool PlaysSomething(string streams, int ownPid, string listening = "")
    {
        var inCall = Running(listening, "Source Output").Where(static pid => pid.Length > 0).ToHashSet();
        return Running(streams, "Sink Input").Any(pid => pid != ownPid.ToString(CultureInfo.InvariantCulture) && !inCall.Contains(pid));
    }

    public static bool IsAnotherAppInCall() =>
        PactlBinary is { } pactl && Run(pactl, ["list", "source-outputs"]) is { } listening && Running(listening, "Source Output").Any() &&
        Run(pactl, ["list", "sink-inputs"]) is { } streams && HasCall(streams, listening, Environment.ProcessId);

    /// <summary>Whether an app plays sound and listens too. One that only listens records, and is in no call.</summary>
    public static bool HasCall(string streams, string listening, int ownPid) =>
        Running(listening, "Source Output").Where(pid => pid.Length > 0 && pid != ownPid.ToString(CultureInfo.InvariantCulture))
            .Intersect(Running(streams, "Sink Input")).Any();

    /// <summary>The process of every stream that runs. Empty for one that doesn't say.</summary>
    private static IEnumerable<string> Running(string streams, string kind) =>
        Regex.Split(streams, $@"^{kind} #\d+", RegexOptions.Multiline).Skip(1)
            .Where(static stream => Regex.IsMatch(stream, @"^\s*Corked: no\s*$", RegexOptions.Multiline))
            .Select(static stream => Regex.Match(stream, @"^\s*application\.process\.id = ""(\d+)""\s*$", RegexOptions.Multiline).Groups[1].Value);

    private static IReadOnlyList<AudioInputDeviceInfo> Query()
    {
        string? pactl = PactlBinary;
        if (pactl is null) return Array.Empty<AudioInputDeviceInfo>();
        string sources = Run(pactl, ["list", "sources"]) ?? string.Empty;
        string? defaultName = Run(pactl, ["get-default-source"])?.Trim();
        if (string.IsNullOrEmpty(defaultName))
        {
            string info = Run(pactl, ["info"]) ?? string.Empty;
            defaultName = ParseDefaultSourceFromInfo(info);
        }
        return ParseSources(sources, defaultName);
    }

    /// <summary>What everything is played on that asks for nothing else.</summary>
    internal static string? DefaultOutput() => PactlBinary is { } pactl ? Run(pactl, ["get-default-sink"])?.Trim() : null;

    private static string? Run(string exe, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            ProcessRunner.ScrubEnvironment(psi);
            psi.Environment["LC_ALL"] = "C";
            using var p = Process.Start(psi);
            if (p is null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(2000))
            {
                try { p.Kill(); } catch { }
                return null;
            }
            return p.ExitCode == 0 ? outTask.GetAwaiter().GetResult() : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseDefaultSourceFromInfo(string info)
    {
        foreach (var raw in info.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Default Source:", StringComparison.Ordinal))
                return line["Default Source:".Length..].Trim();
        }
        return null;
    }

    /// <summary>Parses `pactl list sources` (run with LC_ALL=C) into input devices.</summary>
    public static List<AudioInputDeviceInfo> ParseSources(string text, string? defaultName)
    {
        var result = new List<AudioInputDeviceInfo>();
        string? name = null, description = null, cls = null, bus = null, formFactor = null;
        bool isMonitor = false;

        void Flush()
        {
            if (name is not null && !isMonitor && !name.EndsWith(".monitor", StringComparison.Ordinal) && cls != "monitor")
            {
                bool bt = string.Equals(bus, "bluetooth", StringComparison.OrdinalIgnoreCase) || name.StartsWith("bluez_", StringComparison.Ordinal);
                bool builtIn = string.Equals(formFactor, "internal", StringComparison.OrdinalIgnoreCase) ||
                               (!bt && string.Equals(bus, "pci", StringComparison.OrdinalIgnoreCase));
                result.Add(new AudioInputDeviceInfo(name, string.IsNullOrWhiteSpace(description) ? name : description!, name == defaultName, bt, builtIn));
            }
            name = description = cls = bus = formFactor = null;
            isMonitor = false;
        }

        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            string t = line.Trim();
            if (t.StartsWith("Source #", StringComparison.Ordinal))
            {
                Flush();
                continue;
            }
            if (t.StartsWith("Name:", StringComparison.Ordinal)) name = t[5..].Trim();
            else if (t.StartsWith("Description:", StringComparison.Ordinal)) description = t[12..].Trim();
            else if (t.StartsWith("Monitor of Sink:", StringComparison.Ordinal)) isMonitor = t[16..].Trim() is { Length: > 0 } v && v != "n/a";
            else if (t.StartsWith("device.class = ", StringComparison.Ordinal)) cls = Unquote(t["device.class = ".Length..]);
            else if (t.StartsWith("device.bus = ", StringComparison.Ordinal)) bus = Unquote(t["device.bus = ".Length..]);
            else if (t.StartsWith("device.form_factor = ", StringComparison.Ordinal)) formFactor = Unquote(t["device.form_factor = ".Length..]);
        }
        Flush();
        return result;
    }

    private static string Unquote(string s) => s.Trim().Trim('"');
}
