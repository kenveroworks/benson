using Benson.Core.Models;
using Benson.Linux.Platform.DBus;
using Benson.Linux.Platform.Input;
using Benson.Linux.Platform.Tools;
using Tmds.DBus.Protocol;

namespace Benson.Linux.Platform.Portal;

/// <summary>
/// Global shortcuts on Wayland through the GlobalShortcuts portal (GNOME 48 and later, KDE Plasma 5.27 and
/// later). The desktop shows its own dialog to confirm the keys. Only shortcuts are available this way:
/// Wayland does not let an app watch other keys or the mouse.
/// </summary>
internal sealed class PortalShortcutsMonitor : IInputMonitor
{
    private const string Iface = "org.freedesktop.portal.GlobalShortcuts";
    private DBusConnection? _bus;
    private string? _session;
    private int _binds;
    private readonly SemaphoreSlim _binding = new(1, 1);
    private volatile bool _disposed;
    private IDisposable? _activated;

    public string Name => "Wayland (GlobalShortcuts portal)";
    public bool SeesGlobalInput => false;
    public bool ReportPointerMotion { get; set; }

    public event Action<MonitorKey, bool>? KeyChanged { add { } remove { } }
    public event Action<PointD>? HumanPointerMoved { add { } remove { } }
    public event Action<PointD>? HumanButtonPressed { add { } remove { } }
    public event Action<ShortcutUse>? HotkeyPressed;
    public event Action<IReadOnlyList<ShortcutUse>>? Refused;

    /// <summary>The name the desktop remembers each shortcut by, so it must not change.</summary>
    public static string IdFor(ShortcutUse use) => use switch
    {
        ShortcutUse.OnOff => "on-off",
        ShortcutUse.Mute => "mute",
        ShortcutUse.Notes => "notes",
        ShortcutUse.VoiceId => "voice-id",
        ShortcutUse.Talk => "command-bar",
        _ => "stop"
    };

    private static string DescriptionFor(ShortcutUse use) => use switch
    {
        ShortcutUse.OnOff => "Turn Benson on or off",
        ShortcutUse.Mute => "Mute the microphone",
        ShortcutUse.Notes => "Take notes of this call, and again for the summary",
        ShortcutUse.VoiceId => "Turn Voice ID on or off",
        ShortcutUse.Talk => "Talk to Benson (twice to type)",
        _ => "Stop Benson"
    };

    public static async Task<bool> IsSupportedAsync()
    {
        using var bus = await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
        return bus is not null && await PortalRequests.GetVersionAsync(bus, Iface).ConfigureAwait(false) is > 0;
    }

    public void Start()
    {
        try { StartAsync().Wait(TimeSpan.FromSeconds(20)); } catch { }
    }

    private async Task StartAsync()
    {
        _bus ??= await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
        if (_bus is null || _activated is not null) return;
        var rule = new MatchRule { Type = MessageType.Signal, Interface = Iface, Member = "Activated" };
        _activated = await _bus.WatchSignalAsync(rule, static (Message m, object? _) =>
        {
            var r = m.GetBodyReader();
            string session = r.ReadObjectPathAsString();
            string id = r.ReadString();
            return (session, id);
        }, e =>
        {
            if (e.session != Volatile.Read(ref _session)) return;
            foreach (var use in Enum.GetValues<ShortcutUse>())
                if (IdFor(use) == e.id) HotkeyPressed?.Invoke(use);
        }).ConfigureAwait(false);
    }

    private static async Task<string?> NewSessionAsync(DBusConnection bus)
    {
        var created = await PortalRequests.CallAsync(bus, Iface, "CreateSession", "a{sv}", (ref MessageWriter _) => { },
            [new PortalOption("session_handle_token", PortalRequests.NewToken("bensonkeys"))], TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (created is not { Ok: true } || !created.Results.TryGetValue("session_handle", out var h)) return null;
        if (h.Type == VariantValueType.Variant) h = h.GetVariantValue();
        return h.Type == VariantValueType.ObjectPath ? h.GetObjectPathAsString() : h.GetString();
    }

    /// <summary>The desktop asks the user first, so the answer comes later, as <see cref="Refused"/>.</summary>
    public IReadOnlyList<ShortcutUse> SetHotkeys(IReadOnlyList<HotkeyBinding> bindings)
    {
        if (_bus is not { } bus) return bindings.Select(b => b.Use).ToList();
        int latest = Interlocked.Increment(ref _binds);
        _ = Task.Run(async () =>
        {
            await _binding.WaitAsync().ConfigureAwait(false);
            try
            {
                if (latest != Volatile.Read(ref _binds) || _disposed) return;
                IReadOnlyList<ShortcutUse> refused;
                try { refused = await BindAsync(bus, bindings).ConfigureAwait(false); }
                catch { refused = bindings.Select(b => b.Use).ToList(); }
                if (latest == Volatile.Read(ref _binds)) Refused?.Invoke(refused);
            }
            finally { _binding.Release(); }
        });
        return [];
    }

    /// <summary>Shortcuts can be bound once in a session, so other keys need a new one.</summary>
    private async Task<IReadOnlyList<ShortcutUse>> BindAsync(DBusConnection bus, IReadOnlyList<HotkeyBinding> bindings)
    {
        if (_session is { } old)
        {
            Volatile.Write(ref _session, null);
            try { await bus.CallVoidAsync(PortalRequests.Destination, old, "org.freedesktop.portal.Session", "Close", null, null).ConfigureAwait(false); } catch { }
        }
        if (bindings.Count == 0) return [];
        if (await NewSessionAsync(bus).ConfigureAwait(false) is not { } session) return bindings.Select(b => b.Use).ToList();
        Volatile.Write(ref _session, session);
        var answer = await PortalRequests.CallAsync(bus, Iface, "BindShortcuts", "oa(sa{sv})sa{sv}",
            (ref MessageWriter w) =>
            {
                w.WriteObjectPath(session);
                var arr = w.WriteArrayStart(DBusType.Struct);
                foreach (var b in bindings)
                {
                    w.WriteStructureStart();
                    w.WriteString(IdFor(b.Use));
                    PortalRequests.WriteOptions(ref w,
                    [
                        new PortalOption("description", DescriptionFor(b.Use)),
                        new PortalOption("preferred_trigger", PortalTrigger(b))
                    ]);
                }
                w.WriteArrayEnd(arr);
                w.WriteString(string.Empty);
            }, [], TimeSpan.FromMinutes(2)).ConfigureAwait(false);
        return answer is { Ok: true } ? [] : bindings.Select(b => b.Use).ToList();
    }

    /// <summary>Shortcut in the portal's trigger syntax (XDG shortcuts spec), for example CTRL+SHIFT+space.</summary>
    public static string PortalTrigger(HotkeyBinding b)
    {
        var parts = new List<string>();
        if (b.Ctrl) parts.Add("CTRL");
        if (b.Alt) parts.Add("ALT");
        if (b.Shift) parts.Add("SHIFT");
        if (b.Super) parts.Add("LOGO");
        parts.Add(KeySyms.XkbName(b.Keysym));
        return string.Join("+", parts);
    }

    public void Stop()
    {
        _activated?.Dispose();
        _activated = null;
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _bus?.Dispose();
    }
}

/// <summary>
/// GNOME custom keyboard shortcuts that run "benson --talk", "--stop", "--on-off", "--mute", "--notes" and "--voice-id", with the keys the user chose.
/// This is how the shortcuts work on GNOME releases without the GlobalShortcuts portal, and it works on X11 too.
/// </summary>
internal static class GnomeShortcuts
{
    public const string ListSchema = "org.gnome.settings-daemon.plugins.media-keys";
    public const string ItemSchema = "org.gnome.settings-daemon.plugins.media-keys.custom-keybinding";
    public const string BasePath = "/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/";

    public static readonly (string Id, string Name, string Flag, ShortcutUse Use)[] Shortcuts =
    [
        ("benson-command-bar", "Benson: talk", "--talk", ShortcutUse.Talk),
        ("benson-stop", "Benson: stop", "--stop", ShortcutUse.Stop),
        ("benson-on-off", "Benson: turn on or off", "--on-off", ShortcutUse.OnOff),
        ("benson-mute", "Benson: mute the microphone", "--mute", ShortcutUse.Mute),
        ("benson-notes", "Benson: take notes", "--notes", ShortcutUse.Notes),
        ("benson-voice-id", "Benson: turn Voice ID on or off", "--voice-id", ShortcutUse.VoiceId)
    ];

    /// <summary>"&lt;Control&gt;&lt;Alt&gt;b". Empty for what the user wants no key for.</summary>
    public static string Binding(IReadOnlyDictionary<ShortcutUse, KeyCombo> keys, ShortcutUse use) =>
        !keys.TryGetValue(use, out var combo) || LinuxInputInjector.BindingFor(use, combo) is not { } b ? string.Empty
            : string.Concat(b.Ctrl ? "<Control>" : "", b.Alt ? "<Alt>" : "", b.Shift ? "<Shift>" : "", b.Super ? "<Super>" : "", KeySyms.XkbName(b.Keysym));

    /// <summary>Parses a gsettings string array such as "['/a/', '/b/']" or "@as []".</summary>
    public static List<string> ParseList(string value)
    {
        var result = new List<string>();
        string v = (value ?? string.Empty).Trim();
        if (v.StartsWith("@as", StringComparison.Ordinal)) v = v[3..].Trim();
        v = v.Trim('[', ']');
        foreach (var part in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string item = part.Trim('\'', '"');
            if (item.Length > 0) result.Add(item);
        }
        return result;
    }

    public static string FormatList(IEnumerable<string> items) =>
        "[" + string.Join(", ", items.Select(i => $"'{i.Replace("'", string.Empty, StringComparison.Ordinal)}'")) + "]";

    /// <summary>The list with Benson's entries added once, keeping every existing entry and its order.</summary>
    public static List<string> WithBensonEntries(IReadOnlyList<string> existing)
    {
        var list = existing.ToList();
        foreach (var s in Shortcuts)
        {
            string path = BasePath + s.Id + "/";
            if (!list.Contains(path)) list.Add(path);
        }
        return list;
    }

    public static async Task<(bool Ok, string Detail)> InstallAsync(string executable, IReadOnlyDictionary<ShortcutUse, KeyCombo> keys)
    {
        string? gsettings = ProcessRunner.FindOnPath("gsettings");
        if (gsettings is null) return (false, "gsettings is not available on this desktop.");
        var current = await ProcessRunner.RunAsync(gsettings, ["get", ListSchema, "custom-keybindings"], TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        if (current.ExitCode != 0) return (false, "This desktop does not use GNOME keyboard shortcuts.");
        var list = WithBensonEntries(ParseList(current.Stdout));
        var set = await ProcessRunner.RunAsync(gsettings, ["set", ListSchema, "custom-keybindings", FormatList(list)], TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        if (set.ExitCode != 0) return (false, "Could not update the shortcut list.");
        foreach (var s in Shortcuts)
        {
            string schema = $"{ItemSchema}:{BasePath}{s.Id}/";
            await ProcessRunner.RunAsync(gsettings, ["set", schema, "name", s.Name], TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            await ProcessRunner.RunAsync(gsettings, ["set", schema, "command", $"{Autostart.QuoteExec(executable)} {s.Flag}"], TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            await ProcessRunner.RunAsync(gsettings, ["set", schema, "binding", Binding(keys, s.Use)], TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        var added = Shortcuts.Where(s => Binding(keys, s.Use).Length > 0).Select(s => $"{keys[s.Use].Name} ({KeyCombo.Label(s.Use)})");
        return (true, $"In GNOME's keyboard shortcuts now: {string.Join(", ", added)}. Press this again after you choose other keys.");
    }
}
