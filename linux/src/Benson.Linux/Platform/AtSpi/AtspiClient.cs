using System.Collections.Concurrent;
using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Linux.Platform.DBus;
using Tmds.DBus.Protocol;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>An accessible object on the AT-SPI bus: the owning connection and its object path.</summary>
internal readonly record struct AtspiRef(string Bus, string Path)
{
    public const string NullPath = "/org/a11y/atspi/null";
    public bool IsNull => string.IsNullOrEmpty(Bus) || string.IsNullOrEmpty(Path) || Path == NullPath;
    public static readonly AtspiRef Desktop = new("org.a11y.atspi.Registry", "/org/a11y/atspi/accessible/root");
}

/// <summary>AT-SPI state bits (AtspiStateType).</summary>
internal static class AtspiState
{
    public const int Active = 1;
    public const int Busy = 3;
    public const int Checked = 4;
    public const int Collapsed = 5;
    public const int Defunct = 6;
    public const int Editable = 7;
    public const int Enabled = 8;
    public const int Expandable = 9;
    public const int Expanded = 10;
    public const int Focusable = 11;
    public const int Focused = 12;
    public const int Iconified = 15;
    public const int Modal = 16;
    public const int MultiLine = 17;
    public const int Pressed = 20;
    public const int Selectable = 22;
    public const int Selected = 23;
    public const int Sensitive = 24;
    public const int Showing = 25;
    public const int SingleLine = 26;
    public const int Visible = 30;
    public const int ManagesDescendants = 31;
    public const int IsDefault = 39;
    public const int Checkable = 41;
    public const int HasPopup = 42;
    public const int ReadOnly = 43;

    public static bool Has(ulong states, int bit) => bit is >= 0 and < 64 && (states & (1UL << bit)) != 0;

    public static ulong FromWords(uint[] words)
    {
        ulong v = 0;
        if (words.Length > 0) v |= words[0];
        if (words.Length > 1) v |= (ulong)words[1] << 32;
        return v;
    }
}

/// <summary>
/// Client for the AT-SPI accessibility bus (the Linux equivalent of UI Automation). It finds the bus
/// through org.a11y.Bus on the session bus and speaks the org.a11y.atspi interfaces directly.
/// </summary>
internal sealed class AtspiClient : IDisposable
{
    private const string AccessibleIface = "org.a11y.atspi.Accessible";
    private const string ComponentIface = "org.a11y.atspi.Component";
    private const string ActionIface = "org.a11y.atspi.Action";
    private const string TextIface = "org.a11y.atspi.Text";
    private const string EditableTextIface = "org.a11y.atspi.EditableText";
    private const string ValueIface = "org.a11y.atspi.Value";
    private const string DocumentIface = "org.a11y.atspi.Document";
    private const string CollectionIface = "org.a11y.atspi.Collection";
    private const string TableIface = "org.a11y.atspi.Table";
    private const string SelectionIface = "org.a11y.atspi.Selection";

    public static readonly TimeSpan CallTimeout = TimeSpan.FromMilliseconds(900);

    private readonly DBusConnection _bus;
    private readonly Dictionary<string, int> _pidCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Name, Version? Gtk4)> _toolkits = new(StringComparer.Ordinal);
    private bool _disposed;

    private AtspiClient(DBusConnection bus)
    {
        _bus = bus;
    }

    public bool IsConnected => !_disposed;

    /// <summary>Where the parts of GTK 4 apps are, which cannot say it themselves. Null where no window's place is known, as on Wayland.</summary>
    public Gtk4Places? Places { get; set; }

    /// <summary>
    /// Connects to the accessibility bus. When <paramref name="enableToolkits"/> is set, also sets
    /// org.a11y.Status.IsEnabled, which tells Chromium, Electron and Firefox to publish their trees
    /// (the same switch a screen reader flips).
    /// </summary>
    public static async Task<AtspiClient?> ConnectAsync(bool enableToolkits)
    {
        using var session = await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
        if (session is null) return null;
        string? address;
        try
        {
            address = await session.CallAsync(
                "org.a11y.Bus",
                "/org/a11y/bus",
                "org.a11y.Bus",
                "GetAddress",
                null,
                null,
                static (Message m, object? _) => m.GetBodyReader().ReadString(),
                TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        if (string.IsNullOrEmpty(address)) return null;

        if (enableToolkits)
        {
            try
            {
                await session.SetBoolPropertyAsync("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Status", "IsEnabled", true).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var a11y = await DBusConnection.ConnectAsync(address).ConfigureAwait(false);
        return a11y is null ? null : new AtspiClient(a11y);
    }

    public async Task<int> GetProcessIdAsync(string busName)
    {
        lock (_pidCache)
        {
            if (_pidCache.TryGetValue(busName, out int cached)) return cached;
        }
        int pid = await _bus.GetConnectionPidAsync(busName, CallTimeout).ConfigureAwait(false);
        if (pid > 0)
        {
            lock (_pidCache)
            {
                if (_pidCache.Count > 512) _pidCache.Clear();
                _pidCache[busName] = pid;
            }
        }
        return pid;
    }

    public async Task<List<AtspiRef>> GetChildrenAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetChildren", null, null, ReadRefArray, CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// The children of an object that is not known. None when there are more than a window or a menu ever has: an app
    /// makes an object for each one it is asked for, and a sheet has a billion.
    /// </summary>
    public async Task<List<AtspiRef>> GetFewChildrenAsync(AtspiRef obj, int atMost = 1000) =>
        await GetChildCountAsync(obj).ConfigureAwait(false) <= atMost ? await GetChildrenAsync(obj).ConfigureAwait(false) : [];

    /// <summary>
    /// Asks a window for its attributes. The answer does not matter: Chromium, and with it every Electron app,
    /// publishes an empty window until a client asks for this, because plain queries come from tools that need no tree.
    /// The screen reader flag would do the same but also starts the desktop's talking screen reader.
    /// </summary>
    public async Task WakeAsync(AtspiRef window)
    {
        try
        {
            await _bus.CallAsync(window.Bus, window.Path, AccessibleIface, "GetAttributes", null, null, static (Message _, object? _) => true, CallTimeout).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    /// <summary>What the app is built with, such as "gtk" or "Chromium". It is asked once: no other app ever gets the same address on the bus.</summary>
    public async Task<string> GetToolkitAsync(AtspiRef anyOfItsObjects)
    {
        const string application = "org.a11y.atspi.Application";
        if (_toolkits.TryGetValue(anyOfItsObjects.Bus, out var known)) return known.Name;
        if (await GetApplicationAsync(anyOfItsObjects).ConfigureAwait(false) is not { } app) return string.Empty;
        // An app built with GTK 4 answers for itself that it belongs to the desktop.
        if (app.Bus != anyOfItsObjects.Bus) app = anyOfItsObjects;
        string name = await GetStringPropertyAsync(app, application, "ToolkitName").ConfigureAwait(false);
        // GTK 3 writes its name in small letters.
        var gtk4 = name != "GTK" ? null : Version.TryParse(await GetStringPropertyAsync(app, application, "Version").ConfigureAwait(false), out var version) ? version : new Version(4, 0);
        if (name.Length > 0) _toolkits[anyOfItsObjects.Bus] = (name, gtk4);
        return name;
    }

    /// <summary>The version of GTK 4 that the app with this address is built with. Null for other apps, and as long as nobody has asked for its toolkit.</summary>
    public Version? Gtk4Of(string bus) => _toolkits.TryGetValue(bus, out var known) ? known.Gtk4 : null;

    public Task<AtspiRef?> GetChildAtIndexAsync(AtspiRef obj, int index) =>
        GetRefAsync(obj, AccessibleIface, "GetChildAtIndex", "i", (ref MessageWriter w) => w.WriteInt32(index));

    public Task<AtspiRef?> GetTableCellAsync(AtspiRef table, int row, int column) =>
        GetRefAsync(table, TableIface, "GetAccessibleAt", "ii", (ref MessageWriter w) =>
        {
            w.WriteInt32(row);
            w.WriteInt32(column);
        });

    /// <summary>The chosen item of a list or drop-down.</summary>
    public Task<AtspiRef?> GetSelectedChildAsync(AtspiRef obj) =>
        GetRefAsync(obj, SelectionIface, "GetSelectedChild", "i", (ref MessageWriter w) => w.WriteInt32(0));

    /// <summary>Nothing in this list, table or sheet is marked any more.</summary>
    public async Task<bool> ClearSelectionAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, SelectionIface, "ClearSelection", null, null,
                static (Message m, object? _) => m.GetBodyReader().ReadBool(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private async Task<AtspiRef?> GetRefAsync(AtspiRef obj, string iface, string member, string signature, BodyWriter body)
    {
        try
        {
            var r = await _bus.CallAsync(obj.Bus, obj.Path, iface, member, signature, body,
                static (Message m, object? _) =>
                {
                    var rd = m.GetBodyReader();
                    rd.AlignStruct();
                    return new AtspiRef(rd.ReadString(), rd.ReadObjectPathAsString());
                }, CallTimeout).ConfigureAwait(false);
            return r.IsNull ? null : r;
        }
        catch
        {
            return null;
        }
    }

    private async Task<int?> GetIntAsync(AtspiRef obj, string iface, string member, string? signature = null, BodyWriter? body = null)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, iface, member, signature, body,
                static (Message m, object? _) => (int?)m.GetBodyReader().ReadInt32(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public Task<int?> GetIndexInParentAsync(AtspiRef obj) => GetIntAsync(obj, AccessibleIface, "GetIndexInParent");

    public Task<int?> GetRowAtIndexAsync(AtspiRef table, int index) =>
        GetIntAsync(table, TableIface, "GetRowAtIndex", "i", (ref MessageWriter w) => w.WriteInt32(index));

    public Task<int?> GetColumnAtIndexAsync(AtspiRef table, int index) =>
        GetIntAsync(table, TableIface, "GetColumnAtIndex", "i", (ref MessageWriter w) => w.WriteInt32(index));

    /// <summary>
    /// Everything below an object that has one of the roles and, when asked, is (or is not) in one of the states, in
    /// document order. The app searches its own tree, so a whole web page costs one call. Null when it cannot.
    /// </summary>
    public async Task<List<AtspiRef>?> FindAsync(AtspiRef below, IReadOnlyList<int> roles, int? state, bool inState, int atMost, TimeSpan? limit = null)
    {
        try
        {
            return await _bus.CallAsync(below.Bus, below.Path, CollectionIface, "GetMatches", "(aiia{ss}iaiiasib)uib",
                (ref MessageWriter w) =>
                {
                    WriteRule(ref w, roles, state, inState);
                    w.WriteUInt32(InOrder);
                    w.WriteInt32(atMost);
                    w.WriteBool(true);
                }, ReadRefArray, limit ?? CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The same, for what comes after <paramref name="start"/> in the document. That has to be in <paramref name="within"/>,
    /// or the app goes on beyond it. Never ask for what comes before it that way: the app calls itself once for each part that it passes.
    /// </summary>
    public async Task<List<AtspiRef>?> FindAfterAsync(AtspiRef within, AtspiRef start, IReadOnlyList<int> roles, int? state, bool inState, int atMost)
    {
        try
        {
            var found = await _bus.CallAsync(within.Bus, within.Path, CollectionIface, "GetMatchesFrom", "o(aiia{ss}iaiiasib)uuib",
                (ref MessageWriter w) =>
                {
                    const uint wholeTree = 2;
                    w.WriteObjectPath(start.Path);
                    WriteRule(ref w, roles, state, inState);
                    w.WriteUInt32(InOrder);
                    w.WriteUInt32(wholeTree);
                    w.WriteInt32(atMost);
                    w.WriteBool(true);
                }, ReadRefArray, CallTimeout).ConfigureAwait(false);
            // It goes through the last part of the document twice.
            return [.. found.Distinct()];
        }
        catch
        {
            return null;
        }
    }

    private const uint InOrder = 1;

    private static void WriteRule(ref MessageWriter w, IReadOnlyList<int> roles, int? state, bool inState)
    {
        const int all = 1, any = 2, none = 3;
        w.WriteStructureStart();
        var states = new int[2];
        if (state is { } s) states[s / 32] = unchecked((int)(1u << (s % 32)));
        w.WriteArray(states);
        w.WriteInt32(inState ? all : none);
        ArrayStart attributes = w.WriteDictionaryStart();
        w.WriteDictionaryEnd(attributes);
        w.WriteInt32(all);
        var bits = new int[4];
        foreach (int role in roles) if (role is > 0 and < 128) bits[role / 32] |= unchecked((int)(1u << (role % 32)));
        w.WriteArray(bits);
        w.WriteInt32(roles.Count == 0 ? all : any);
        w.WriteArray(Array.Empty<string>());
        w.WriteInt32(all);
        w.WriteBool(false);
    }

    /// <summary>The words next to a field that say what it is for.</summary>
    public async Task<string> GetLabelAsync(AtspiRef obj)
    {
        try
        {
            var labels = await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetRelationSet", null, null,
                static (Message m, object? _) =>
                {
                    const uint labelledBy = 2;
                    var r = m.GetBodyReader();
                    var found = new List<AtspiRef>();
                    ArrayEnd end = r.ReadArrayStart(DBusType.Struct);
                    while (r.HasNext(end))
                    {
                        r.AlignStruct();
                        uint kind = r.ReadUInt32();
                        ArrayEnd targets = r.ReadArrayStart(DBusType.Struct);
                        while (r.HasNext(targets))
                        {
                            r.AlignStruct();
                            var target = new AtspiRef(r.ReadString(), r.ReadObjectPathAsString());
                            if (kind == labelledBy && !target.IsNull) found.Add(target);
                        }
                    }
                    return found;
                }, CallTimeout).ConfigureAwait(false);
            if (labels.Count == 0) return string.Empty;
            string name = await GetNameAsync(labels[0]).ConfigureAwait(false);
            // The words of an entry in a menu of GTK 4 are a label that has no name, only a text.
            return name.Length == 0 && Gtk4Of(obj.Bus) is not null ? await GetTextAsync(labels[0], 0, -1).ConfigureAwait(false) : name;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Scrolls whatever holds the control until it is on screen.</summary>
    public async Task<bool> ScrollIntoViewAsync(AtspiRef obj)
    {
        try
        {
            const uint anywhere = 6;
            return await _bus.CallAsync(obj.Bus, obj.Path, ComponentIface, "ScrollTo", "u",
                (ref MessageWriter w) => w.WriteUInt32(anywhere),
                static (Message m, object? _) => m.GetBodyReader().ReadBool(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The number of its role, by which <see cref="FindAsync"/> finds it. 0 when there is no answer.</summary>
    public async Task<uint> GetRoleAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetRole", null, null,
                static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return 0;
        }
    }

    public async Task<string> GetRoleNameAsync(AtspiRef obj)
    {
        try
        {
            if (Gtk4Of(obj.Bus) is not null)
            {
                uint number = await GetRoleAsync(obj).ConfigureAwait(false);
                if (number == 0) return string.Empty;
                string its = AtspiRoles.NameOf(number);
                return its switch
                {
                    // One of the options of a list has the number of a kind of dialog there.
                    "option pane" => "list item",
                    "text" when await DotsInAsync(obj).ConfigureAwait(false) is { Length: > 0 } => "password text",
                    _ => its
                };
            }
            string role = await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetRoleName", null, null,
                static (Message m, object? _) => m.GetBodyReader().ReadString(), CallTimeout).ConfigureAwait(false);
            // AT-SPI has given the push button a shorter name lately.
            return role == "button" ? "push button" : role;
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task<ulong> GetStatesAsync(AtspiRef obj)
    {
        try
        {
            ulong states = await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetState", null, null,
                static (Message m, object? _) => AtspiState.FromWords(m.GetBodyReader().ReadArrayOfUInt32()), CallTimeout).ConfigureAwait(false);
            // GTK 4 lists only what is not hidden, and until 4.14 it says of nothing but a window that it is showing.
            return Gtk4Of(obj.Bus) is not null && AtspiState.Has(states, AtspiState.Visible) ? states | (1UL << AtspiState.Showing) : states;
        }
        catch
        {
            return 0;
        }
    }

    public async Task<string[]> GetInterfacesAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetInterfaces", null, null,
                static (Message m, object? _) => m.GetBodyReader().ReadArrayOfString(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return [];
        }
    }

    public async Task<string> GetNameAsync(AtspiRef obj)
    {
        string told = await GetToldNameAsync(obj).ConfigureAwait(false);
        return Gtk4Of(obj.Bus) is { } version ? Gtk4Names.Clean(told, version) : told;
    }

    /// <summary>The name just as the app says it.</summary>
    public Task<string> GetToldNameAsync(AtspiRef obj) => GetStringPropertyAsync(obj, AccessibleIface, "Name");

    public async Task<string> GetDescriptionAsync(AtspiRef obj) => await GetStringPropertyAsync(obj, AccessibleIface, "Description").ConfigureAwait(false);

    /// <summary>What the toolkit adds about an element, such as <c>placeholder-text</c> or <c>xml-roles</c>.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetAttributesAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetAttributes", null, null,
                static (Message m, object? _) =>
                {
                    var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
                    var r = m.GetBodyReader();
                    var end = r.ReadDictionaryStart();
                    while (r.HasNext(end))
                    {
                        r.AlignStruct();
                        string name = r.ReadString();
                        attributes[name] = r.ReadString();
                    }
                    return attributes;
                }, CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    public async Task<int> GetChildCountAsync(AtspiRef obj)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, AccessibleIface, "ChildCount", CallTimeout).ConfigureAwait(false);
            return v.Type == VariantValueType.Int32 ? v.GetInt32() : 0;
        }
        catch
        {
            return 0;
        }
    }

    private async Task<string> GetStringPropertyAsync(AtspiRef obj, string iface, string prop)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, iface, prop, CallTimeout).ConfigureAwait(false);
            return v.Type == VariantValueType.String ? v.GetString() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>Screen (0) or window (1) relative extents.</summary>
    public async Task<RectD?> GetExtentsAsync(AtspiRef obj, uint coordType = 0)
    {
        // GTK 4 knows only where things are in their window.
        if (coordType == 0 && Places is { } places && Gtk4Of(obj.Bus) is not null)
            return await GetExtentsAsync(obj, 1).ConfigureAwait(false) is { } told ? places.OnScreen(obj, told) : null;
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, ComponentIface, "GetExtents", "u",
                (ref MessageWriter w) => w.WriteUInt32(coordType),
                static (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    r.AlignStruct();
                    int x = r.ReadInt32(), y = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32();
                    return (RectD?)new RectD(x, y, w, h);
                }, CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>What kind of layer it is drawn in: 7 for a window, 5 for a menu or a list that has opened, 3 for the parts of these.</summary>
    public async Task<uint> GetLayerAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, ComponentIface, "GetLayer", null, null, static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return 0;
        }
    }

    public async Task<AtspiRef?> GetAccessibleAtPointAsync(AtspiRef obj, int x, int y, uint coordType = 0)
    {
        try
        {
            var r = await _bus.CallAsync(obj.Bus, obj.Path, ComponentIface, "GetAccessibleAtPoint", "iiu",
                (ref MessageWriter w) =>
                {
                    w.WriteInt32(x);
                    w.WriteInt32(y);
                    w.WriteUInt32(coordType);
                },
                static (Message m, object? _) =>
                {
                    var rd = m.GetBodyReader();
                    rd.AlignStruct();
                    return new AtspiRef(rd.ReadString(), rd.ReadObjectPathAsString());
                }, CallTimeout).ConfigureAwait(false);
            return r.IsNull ? null : r;
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> GrabFocusAsync(AtspiRef obj)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, ComponentIface, "GrabFocus", null, null,
                static (Message m, object? _) => m.GetBodyReader().ReadBool(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public async Task<int> GetActionCountAsync(AtspiRef obj)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, ActionIface, "NActions", CallTimeout).ConfigureAwait(false);
            return v.Type == VariantValueType.Int32 ? v.GetInt32() : 0;
        }
        catch
        {
            return 0;
        }
    }

    public async Task<string> GetActionNameAsync(AtspiRef obj, int index)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, ActionIface, "GetName", "i",
                (ref MessageWriter w) => w.WriteInt32(index),
                static (Message m, object? _) => m.GetBodyReader().ReadString(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// The action that presses a control, and the keys that do the same as the app writes them. Asked for one by one:
    /// GetActions tells all of it in one answer, but LibreOffice 7.3 crashes on it and takes unsaved work along.
    /// </summary>
    public async Task<(int? Press, string Keys)> GetPressAndKeysAsync(AtspiRef obj)
    {
        int count = await GetActionCountAsync(obj).ConfigureAwait(false);
        if (count <= 0) return (null, string.Empty);
        int press = 0;
        if (count > 1) press = AtspiRoles.PickPressAction(await Task.WhenAll(Enumerable.Range(0, Math.Min(count, 8)).Select(i => GetActionNameAsync(obj, i))).ConfigureAwait(false));
        try
        {
            return (press, await _bus.CallAsync(obj.Bus, obj.Path, ActionIface, "GetKeyBinding", "i",
                (ref MessageWriter w) => w.WriteInt32(press),
                static (Message m, object? _) => m.GetBodyReader().ReadString(), CallTimeout).ConfigureAwait(false));
        }
        catch
        {
            return (press, string.Empty);
        }
    }

    /// <summary>
    /// Performs an action once. An app that opens a dialog may not answer until the dialog is closed, so no answer
    /// does not mean that nothing happened.
    /// </summary>
    public async Task<PressOutcome> DoActionAsync(AtspiRef obj, int index)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, ActionIface, "DoAction", "i",
                (ref MessageWriter w) => w.WriteInt32(index),
                static (Message m, object? _) => m.GetBodyReader().ReadBool(), TimeSpan.FromSeconds(2)).ConfigureAwait(false)
                ? PressOutcome.Pressed
                : PressOutcome.NotPressed;
        }
        catch (DBusException ex)
        {
            return ProvesNothingHappened(ex.ErrorName) ? PressOutcome.NotPressed : PressOutcome.Uncertain;
        }
        catch
        {
            return PressOutcome.Uncertain;
        }
    }

    /// <summary>D-Bus errors that say the call never reached a control that takes it.</summary>
    internal static bool ProvesNothingHappened(string? errorName)
    {
        const string prefix = "org.freedesktop.DBus.Error.";
        return errorName?.StartsWith(prefix, StringComparison.Ordinal) == true
            && errorName[prefix.Length..] is "UnknownMethod" or "UnknownObject" or "UnknownInterface" or "ServiceUnknown"
                or "NameHasNoOwner" or "InvalidArgs" or "AccessDenied" or "NotSupported";
    }

    /// <summary>What shows that an action did something: the control's name and state, and its app's windows.</summary>
    public async Task<Dictionary<string, string>> PressFactsAsync(AtspiRef obj, AtspiRef? app)
    {
        // A read that failed comes back empty and is left out: an app too busy to answer has not changed.
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        var name = await GetNameAsync(obj).ConfigureAwait(false);
        if (name.Length > 0) facts["name"] = name;
        var states = await GetStatesAsync(obj).ConfigureAwait(false);
        if (states != 0) facts["state"] = states.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (app is { } root)
        {
            int windows = await GetChildCountAsync(root).ConfigureAwait(false);
            if (windows > 0) facts["windows"] = windows.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return facts;
    }

    public async Task<bool> SetTextContentsAsync(AtspiRef obj, string text)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, EditableTextIface, "SetTextContents", "s",
                (ref MessageWriter w) => w.WriteString(text),
                static (Message m, object? _) => m.GetBodyReader().ReadBool(), TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> DeleteTextAsync(AtspiRef obj, int start, int end)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, EditableTextIface, "DeleteText", "ii",
                (ref MessageWriter w) =>
                {
                    w.WriteInt32(start);
                    w.WriteInt32(end);
                },
                static (Message m, object? _) => m.GetBodyReader().ReadBool(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// A document attribute (Document.GetAttributeValue), such as "DocURL" (Firefox) or "URI" (Chromium); empty
    /// when the object is not a document or does not say.
    /// </summary>
    public async Task<string> GetDocumentAttributeAsync(AtspiRef obj, string name)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, DocumentIface, "GetAttributeValue", "s",
                (ref MessageWriter w) => w.WriteString(name),
                static (Message m, object? _) => m.GetBodyReader().ReadString(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task<int> GetCharacterCountAsync(AtspiRef obj)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, TextIface, "CharacterCount", CallTimeout).ConfigureAwait(false);
            return v.Type == VariantValueType.Int32 ? v.GetInt32() : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>How many characters stand before the cursor. Null when the app does not say.</summary>
    public async Task<int?> GetCaretOffsetAsync(AtspiRef obj)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, TextIface, "CaretOffset", CallTimeout).ConfigureAwait(false);
            return v.Type == VariantValueType.Int32 && v.GetInt32() is >= 0 and var offset ? offset : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The text as it is shown: dots stay dots.</summary>
    public async Task<string> GetTextAsync(AtspiRef obj, int start, int end) =>
        (Gtk4Of(obj.Bus) is null ? null : await DotsInAsync(obj).ConfigureAwait(false)) ?? await GetTextInItAsync(obj, start, end).ConfigureAwait(false);

    /// <summary>
    /// What a field of GTK 4 shows when that is dots, null when it is anything else. Only one of the kinds of field that show
    /// dots there says that it is for passwords, and all others hand over what was typed. The words at one place in a field
    /// are told as they are shown. Empty when the app does not say what it shows, so that nobody is told more than that.
    /// </summary>
    private async Task<string?> DotsInAsync(AtspiRef field)
    {
        const uint line = 3;
        string shown;
        try
        {
            shown = await _bus.CallAsync(field.Bus, field.Path, TextIface, "GetStringAtOffset", "iu",
                static (ref MessageWriter w) =>
                {
                    w.WriteInt32(0);
                    w.WriteUInt32(line);
                },
                static (Message m, object? _) => m.GetBodyReader().ReadString(), CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
        int length = shown.EnumerateRunes().Count();
        return length > 0 && shown.EnumerateRunes().Distinct().Count() <= 2 && AreDots(shown, await GetTextInItAsync(field, 0, length + 1).ConfigureAwait(false)) ? shown : null;
    }

    /// <summary>
    /// Whether a field that holds one text and shows another, just as long and of one character, hides what is in it. The one
    /// typed last can be shown for a moment. The inner part of some fields tells only the dots, and then these say it.
    /// </summary>
    internal static bool AreDots(string shown, string holds)
    {
        const string dots = "●•✱✺"; // GTK takes the first of them that the font has
        return shown == holds ? shown.Length > 0 && shown.All(dots.Contains)
            : shown.EnumerateRunes().Count() == holds.EnumerateRunes().Count() && shown.EnumerateRunes().Distinct().Count() <= 2;
    }

    private async Task<string> GetTextInItAsync(AtspiRef obj, int start, int end)
    {
        try
        {
            return await _bus.CallAsync(obj.Bus, obj.Path, TextIface, "GetText", "ii",
                (ref MessageWriter w) =>
                {
                    w.WriteInt32(start);
                    w.WriteInt32(end);
                },
                static (Message m, object? _) => m.GetBodyReader().ReadString(), TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task<(int Start, int End)?> GetSelectionAsync(AtspiRef obj, int index = 0)
    {
        try
        {
            int n = await _bus.CallAsync(obj.Bus, obj.Path, TextIface, "GetNSelections", null, null,
                static (Message m, object? _) => m.GetBodyReader().ReadInt32(), CallTimeout).ConfigureAwait(false);
            if (n <= index) return null;
            return await _bus.CallAsync(obj.Bus, obj.Path, TextIface, "GetSelection", "i",
                (ref MessageWriter w) => w.WriteInt32(index),
                static (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    int s = r.ReadInt32();
                    int e = r.ReadInt32();
                    return ((int, int)?)(s, e);
                }, CallTimeout).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public Task<double?> GetCurrentValueAsync(AtspiRef obj) => GetNumberAsync(obj, "CurrentValue");

    /// <summary>The number in it, and the smallest and the largest that it takes.</summary>
    public async Task<(double? Number, double? Min, double? Max)> GetValueAndRangeAsync(AtspiRef obj)
    {
        var (number, min, max) = (GetNumberAsync(obj, "CurrentValue"), GetNumberAsync(obj, "MinimumValue"), GetNumberAsync(obj, "MaximumValue"));
        return (await number.ConfigureAwait(false), await min.ConfigureAwait(false), await max.ConfigureAwait(false));
    }

    private async Task<double?> GetNumberAsync(AtspiRef obj, string property)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, ValueIface, property, CallTimeout).ConfigureAwait(false);
            return v.Type == VariantValueType.Double ? v.GetDouble() : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> SetCurrentValueAsync(AtspiRef obj, double value)
    {
        try
        {
            await _bus.CallVoidAsync(obj.Bus, obj.Path, "org.freedesktop.DBus.Properties", "Set", "ssv",
                (ref MessageWriter w) =>
                {
                    w.WriteString(ValueIface);
                    w.WriteString("CurrentValue");
                    w.WriteVariantDouble(value);
                }, CallTimeout).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<AtspiRef?> GetApplicationAsync(AtspiRef obj)
    {
        try
        {
            var r = await _bus.CallAsync(obj.Bus, obj.Path, AccessibleIface, "GetApplication", null, null,
                static (Message m, object? _) =>
                {
                    var rd = m.GetBodyReader();
                    rd.AlignStruct();
                    return new AtspiRef(rd.ReadString(), rd.ReadObjectPathAsString());
                }, CallTimeout).ConfigureAwait(false);
            return r.IsNull ? null : r;
        }
        catch
        {
            return null;
        }
    }

    public async Task<AtspiRef?> GetParentAsync(AtspiRef obj)
    {
        try
        {
            var v = await _bus.GetPropertyAsync(obj.Bus, obj.Path, AccessibleIface, "Parent", CallTimeout).ConfigureAwait(false);
            if (v.Type != VariantValueType.Struct || v.Count < 2) return null;
            var r = new AtspiRef(v.GetItem(0).GetString(), v.GetItem(1).GetObjectPathAsString());
            return r.IsNull ? null : r;
        }
        catch
        {
            return null;
        }
    }

    private static List<AtspiRef> ReadRefArray(Message m, object? _)
    {
        var r = m.GetBodyReader();
        var list = new List<AtspiRef>();
        ArrayEnd end = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(end))
        {
            r.AlignStruct();
            string bus = r.ReadString();
            string path = r.ReadObjectPathAsString();
            var item = new AtspiRef(bus, path);
            if (!item.IsNull) list.Add(item);
        }
        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bus.Dispose();
    }
}
