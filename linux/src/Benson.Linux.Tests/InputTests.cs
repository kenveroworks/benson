using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.Platform.Input;
using Benson.Linux.Platform.Tools;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

[SetUpFixture]
public sealed class LinuxHostSetup
{
    [OneTimeSetUp]
    public void UseLinux() => Benson.Core.HostPlatform.Use(Benson.Core.HostOs.Linux);
}

[TestFixture]
public sealed class KeySymsTests
{
    [TestCase("enter", 0xff0dU)]
    [TestCase("Return", 0xff0dU)]
    [TestCase("esc", 0xff1bU)]
    [TestCase("tab", 0xff09U)]
    [TestCase("backspace", 0xff08U)]
    [TestCase("delete", 0xffffU)]
    [TestCase("pagedown", 0xff56U)]
    [TestCase("up", 0xff52U)]
    [TestCase("f1", 0xffbeU)]
    [TestCase("F12", 0xffc9U)]
    [TestCase("space", 0x20U)]
    [TestCase("a", 0x61U)]
    [TestCase("C", 0x63U)]
    [TestCase("7", 0x37U)]
    [TestCase("/", 0x2fU)]
    [TestCase("comma", 0x2cU)]
    [TestCase("volumeup", 0x1008FF13U)]
    public void MapsKeyNames(string token, uint expected)
    {
        Assert.That(KeySyms.TryMapKey(token, out uint k), Is.True);
        Assert.That(k, Is.EqualTo(expected));
    }

    [Test]
    public void MapsModifiers_CmdMeansCtrl_WinMeansSuper()
    {
        Assert.That(KeySyms.TryMapModifier("cmd", out var cmd) && cmd == KeySyms.ControlL);
        Assert.That(KeySyms.TryMapModifier("ctrl", out var ctrl) && ctrl == KeySyms.ControlL);
        Assert.That(KeySyms.TryMapModifier("option", out var alt) && alt == KeySyms.AltL);
        Assert.That(KeySyms.TryMapModifier("win", out var win) && win == KeySyms.SuperL);
        Assert.That(KeySyms.TryMapModifier("super", out var sup) && sup == KeySyms.SuperL);
        Assert.That(KeySyms.TryMapModifier("x", out _), Is.False);
    }

    [Test]
    public void UnicodeCodePoints_UseLatin1OrTheUnicodeKeysymRange()
    {
        Assert.That(KeySyms.ForCodePoint('A'), Is.EqualTo(0x41u));
        Assert.That(KeySyms.ForCodePoint('é'), Is.EqualTo(0xe9u));
        Assert.That(KeySyms.ForCodePoint('€'), Is.EqualTo(0x010020ACu));
        Assert.That(KeySyms.ForCodePoint(0x1F600), Is.EqualTo(0x0101F600u));
        Assert.That(KeySyms.ForCodePoint('\n'), Is.EqualTo(KeySyms.Return));
        Assert.That(KeySyms.ForCodePoint('\u0001'), Is.EqualTo(0u));
    }

    [Test]
    public void ParsesChords_LikeTheWindowsApp()
    {
        var (mods, keys) = KeySyms.ParseChord(["ctrl+shift+t"]);
        Assert.That(mods, Is.EqualTo(new[] { KeySyms.ControlL, KeySyms.ShiftL }));
        Assert.That(keys, Is.EqualTo(new[] { 0x74u }));

        var (m2, k2) = KeySyms.ParseChord(["cmd", "+"]);
        Assert.That(m2, Does.Contain(KeySyms.ControlL));
        Assert.That(m2, Does.Contain(KeySyms.ShiftL));
        Assert.That(k2, Is.EqualTo(new[] { (uint)'=' }));
    }

    [Test]
    public void CodePoints_KeepSurrogatePairsAndNormalizeNewlines()
    {
        var cps = KeySyms.CodePoints("a\r\nb\u00e9\U0001F600").ToList();
        Assert.That(cps, Is.EqualTo(new[] { 'a', '\n', 'b', 0xe9, 0x1F600 }));
    }
}

/// <summary>Records what the injector asks the backend to do.</summary>
internal sealed class RecordingBackend : IInputBackend
{
    public readonly List<string> Events = [];
    public PointD Pointer = new(100, 100);
    public bool Caps;
    public bool Held;
    /// <summary>As on X11 over the window in front. On Wayland it may never.</summary>
    public bool MayGoBack;
    public string Name => "recording";
    public bool IsAvailable => true;
    public PointD PointerPosition() => Pointer;
    public bool MayGoBackTo(PointD home) => MayGoBack;
    public void MovePointer(PointD point) { Pointer = point; lock (Events) Events.Add($"move {point.X:0},{point.Y:0}"); }
    public void Button(int button, bool down) { lock (Events) Events.Add($"button {button} {(down ? "down" : "up")}"); }
    public void Scroll(int verticalClicks, int horizontalClicks) { lock (Events) Events.Add($"scroll {verticalClicks} {horizontalClicks}"); }
    public void Key(uint keysym, bool down) { lock (Events) Events.Add($"key {keysym:x} {(down ? "down" : "up")}"); }
    public void TypeCodePoint(int codePoint) { lock (Events) Events.Add($"char {char.ConvertFromUtf32(codePoint)}"); }
    public void EndTyping() { }
    public void Flush() { }
    public bool IsCapsLockOn() => Caps;
    public bool HoldsModifier() => Held;
    public void Dispose() { }
}

internal sealed class FakeMonitor : IInputMonitor
{
    public string Name => "fake";
    public bool SeesGlobalInput { get; init; } = true;
    public bool ReportPointerMotion { get; set; }
    public event Action<MonitorKey, bool>? KeyChanged;
    public event Action<PointD>? HumanPointerMoved;
    public event Action<PointD>? HumanButtonPressed;
    public event Action<ShortcutUse>? HotkeyPressed;
    public event Action<IReadOnlyList<ShortcutUse>>? Refused;
    public IReadOnlyList<HotkeyBinding> Bindings { get; private set; } = [];
    public int Binds { get; private set; }
    public void Start() { }
    public void Stop() { }
    public IReadOnlyList<ShortcutUse> SetHotkeys(IReadOnlyList<HotkeyBinding> bindings)
    {
        Bindings = bindings;
        Binds++;
        return [];
    }
    public void Key(MonitorKey k, bool down) => KeyChanged?.Invoke(k, down);
    public void Move(PointD p) => HumanPointerMoved?.Invoke(p);
    public void Click(PointD p) => HumanButtonPressed?.Invoke(p);
    public void Hotkey(ShortcutUse id) => HotkeyPressed?.Invoke(id);
    public void Refuse(params ShortcutUse[] uses) => Refused?.Invoke(uses);
    public void Dispose() { }
}

[TestFixture]
public sealed class LinuxInputInjectorTests
{
    private static async Task<bool> Eventually(Func<bool> cond, int ms = 1500)
    {
        for (int waited = 0; waited < ms; waited += 20)
        {
            if (cond()) return true;
            await Task.Delay(20);
        }
        return cond();
    }

    [Test]
    public void Hotkey_PressesModifiersFirstAndReleasesInReverse()
    {
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, null);
        input.PressHotkey(["ctrl", "shift", "t"]);
        Assert.That(backend.Events, Is.EqualTo(new[]
        {
            "key ffe3 down", "key ffe1 down", "key 74 down", "key 74 up", "key ffe1 up", "key ffe3 up"
        }));
    }

    [Test]
    public async Task AKeyThatIsStillHeldIsLetGoFirst()
    {
        var backend = new RecordingBackend { Held = true };
        using var input = new LinuxInputInjector(backend, null);
        await input.TypeTextAsync("s");
        Assert.That(backend.Events, Has.Member($"key {KeySyms.SuperL:x} up"));
        Assert.That(backend.Events[^1], Is.EqualTo("char s"));

        backend.Events.Clear();
        input.PressHotkey(["ctrl", "s"]);
        Assert.That(backend.Events.IndexOf($"key {KeySyms.SuperL:x} up"), Is.InRange(0, backend.Events.IndexOf($"key {KeySyms.ControlL:x} down")));

        backend.Events.Clear();
        await input.ClickAsync(new PointD(300, 300));
        Assert.That(backend.Events.IndexOf($"key {KeySyms.SuperL:x} up"), Is.InRange(0, backend.Events.IndexOf("button 1 down")));
    }

    [Test]
    public async Task Typing_InChatApps_TurnsNewlinesIntoShiftEnter()
    {
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, null);
        input.SetFrontmostProvider(() => ("Slack", "slack", "general"));
        await input.TypeTextAsync("hi\nthere");
        Assert.That(backend.Events, Is.EqualTo(new[]
        {
            "char h", "char i", "key ffe1 down", "key ff0d down", "key ff0d up", "key ffe1 up", "char t", "char h", "char e", "char r", "char e"
        }));
    }

    [Test]
    public async Task Typing_InEditors_KeepsEnter_AndTurnsCapsLockOffWhileTyping()
    {
        var backend = new RecordingBackend { Caps = true };
        using var input = new LinuxInputInjector(backend, null);
        input.SetFrontmostProvider(() => ("Text Editor", "gnome-text-editor", "notes.txt"));
        await input.TypeTextAsync("a\nb");
        Assert.That(backend.Events.First(), Is.EqualTo("key ffe5 down"));
        Assert.That(backend.Events, Does.Contain("key ff0d down"));
        Assert.That(backend.Events.Last(), Is.EqualTo("key ffe5 up"));
        Assert.That(backend.Events.Count(e => e == "key ffe1 down"), Is.Zero);
    }

    private sealed class FakeClipboard(string? text, params string[] formats) : IClipboardBridge
    {
        public string? Text = text;
        public readonly List<string?> Set = [];
        public string? GetText() => Text;
        public void SetText(string? value) { Set.Add(value); Text = value; }
        public bool IsConcealed() => false;
        public IReadOnlyList<string> Formats() => formats;
    }

    [Test]
    public async Task SeveralLinesArePasted_AndTheClipboardComesBack()
    {
        var backend = new RecordingBackend();
        var clipboard = new FakeClipboard("mine", "TARGETS", "UTF8_STRING", "text/html");
        using var input = new LinuxInputInjector(backend, null) { Clipboard = () => clipboard };
        await input.TypeTextAsync("def f():\n    return 1\n");
        Assert.That(backend.Events, Is.EqualTo(new[] { "key ffe3 down", "key 76 down", "key 76 up", "key ffe3 up" }));
        Assert.That(clipboard.Set, Is.EqualTo(new[] { "def f():\n    return 1\n", "mine" }));
    }

    [TestCase("a\nb", true, "text/plain", TestName = "a terminal runs each line")]
    [TestCase("a\nb", false, "image/png", TestName = "a copied picture could not be put back")]
    [TestCase("a\n", false, "text/plain", TestName = "one line with Enter")]
    public async Task TheseLinesAreTyped(string text, bool inTerminal, string format)
    {
        var backend = new RecordingBackend();
        var clipboard = new FakeClipboard("mine", format);
        using var input = new LinuxInputInjector(backend, null) { Clipboard = () => clipboard, IsInTerminal = () => inTerminal };
        await input.TypeTextAsync(text);
        Assert.That(backend.Events[0], Is.EqualTo("char a"));
        Assert.That(clipboard.Set, Is.Empty);
    }

    [Test]
    public async Task Typing_IsBlockedInSecureFields()
    {
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, null);
        input.SetSecureInputProvider(() => true);
        await input.TypeTextAsync("hunter2");
        Assert.That(backend.Events, Is.Empty);
    }

    [Test]
    public async Task Click_GlidesThenPressesAndReleases()
    {
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, null);
        await input.ClickAsync(new PointD(600, 400), rightClick: true);
        Assert.That(backend.Pointer, Is.EqualTo(new PointD(600, 400)));
        Assert.That(backend.Events.TakeLast(2), Is.EqualTo(new[] { "button 3 down", "button 3 up" }));
        Assert.That(backend.Events.Count(e => e.StartsWith("move", StringComparison.Ordinal)), Is.GreaterThan(1));
    }

    [Test]
    public async Task ThePointerGoesBackAfterAClick_ButNotAfterAHover()
    {
        PointD user = new(100, 100), menu = new(300, 200), item = new(600, 400);
        var backend = new RecordingBackend { Pointer = user, MayGoBack = true };
        using var input = new LinuxInputInjector(backend, null);
        await input.HoverAsync(menu);
        input.ScreenIsAtRest();
        Assert.That(backend.Pointer, Is.EqualTo(menu), "what shows under it is still needed");
        await input.ClickAsync(item);
        Assert.That(backend.Pointer, Is.EqualTo(item), "the app still has to notice the click");
        input.ScreenIsAtRest();
        Assert.That(backend.Pointer, Is.EqualTo(user));
        await input.DragAsync(menu, item);
        input.ScreenIsAtRest(broughtMore: true);
        Assert.That(backend.Pointer, Is.EqualTo(item), "what it brought up may only be there while the pointer is");
        input.ScreenIsAtRest();
        Assert.That(backend.Pointer, Is.EqualTo(user));
        input.Scroll(0, -6, item);
        Assert.That(await Eventually(() => backend.Pointer == user, BorrowedPointer.LatestMs * 2), Is.True, "where nobody looks it goes by itself");

        backend.MayGoBack = false;
        await input.ClickAsync(item);
        input.ScreenIsAtRest();
        Assert.That(backend.Pointer, Is.EqualTo(item));
    }

    [Test]
    public async Task GoingBackIsNotTakenForTheUsersHand()
    {
        var monitor = new FakeMonitor();
        var backend = new RecordingBackend { Pointer = new PointD(800, 800), MayGoBack = true };
        using var input = new LinuxInputInjector(backend, monitor);
        int overrides = 0;
        input.HumanMouseOverride += () => Interlocked.Increment(ref overrides);
        ulong token = input.BeginAgentActing();
        await input.ClickAsync(new PointD(100, 100));
        input.ScreenIsAtRest();
        Assert.That(backend.Pointer, Is.EqualTo(new PointD(800, 800)));
        await Task.Delay(60);
        monitor.Move(new PointD(810, 805));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref overrides), Is.Zero, "it is back at 800,800");
        input.EndAgentActing(token);

        // It goes back after Benson has finished. Where it was put then says nothing about the next time.
        await input.ClickAsync(new PointD(100, 100));
        input.ScreenIsAtRest();
        Assert.That(backend.Pointer, Is.EqualTo(new PointD(800, 800)));
        token = input.BeginAgentActing();
        await Task.Delay(60);
        monitor.Move(new PointD(300, 300));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref overrides), Is.Zero, "Benson has not touched it yet");
        input.EndAgentActing(token);
    }

    [Test]
    public void ScrollConvertsLinesToWheelClicks()
    {
        Assert.That(LinuxInputInjector.LinesToWheelClicks(0), Is.Zero);
        Assert.That(LinuxInputInjector.LinesToWheelClicks(1), Is.EqualTo(1));
        Assert.That(LinuxInputInjector.LinesToWheelClicks(-6), Is.EqualTo(-2));
        Assert.That(LinuxInputInjector.LinesToWheelClicks(18), Is.EqualTo(6));
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, null);
        input.Scroll(0, -6);
        Assert.That(backend.Events, Is.EqualTo(new[] { "scroll -2 0" }));
    }

    [Test]
    public void WheelPlan_IsFrontLoadedAndSumsExactly()
    {
        var plan = LinuxInputInjector.WheelPlan(0, -10, 4);
        Assert.That(plan.Sum(p => p.Y), Is.EqualTo(-10));
        Assert.That(Math.Abs(plan[0].Y), Is.GreaterThanOrEqualTo(Math.Abs(plan[^1].Y)));
    }

    [Test]
    public async Task EscTwice_Aborts_ButNotWhenSlowOrModified()
    {
        var monitor = new FakeMonitor();
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        int aborts = 0;
        input.DoubleEscapeAbort += () => Interlocked.Increment(ref aborts);
        monitor.Key(MonitorKey.Escape, true);
        monitor.Key(MonitorKey.Escape, false);
        monitor.Key(MonitorKey.Escape, true);
        Assert.That(await Eventually(() => Volatile.Read(ref aborts) == 1), Is.True);

        monitor.Key(MonitorKey.Escape, true);
        await Task.Delay(400);
        monitor.Key(MonitorKey.Escape, true);
        await Task.Delay(100);
        Assert.That(Volatile.Read(ref aborts), Is.EqualTo(1));
    }

    [Test]
    public async Task HumanMouseMove_PausesOnlyWhileActingAndFarFromBensonsPointer()
    {
        var monitor = new FakeMonitor();
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, monitor);
        int overrides = 0;
        input.HumanMouseOverride += () => Interlocked.Increment(ref overrides);

        monitor.Move(new PointD(900, 900));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref overrides), Is.Zero, "not acting yet");

        ulong token = input.BeginAgentActing();
        Assert.That(monitor.ReportPointerMotion, Is.True);
        await input.ClickAsync(new PointD(100, 100));
        await Task.Delay(60);
        monitor.Move(new PointD(110, 105));
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref overrides), Is.Zero, "small jitter near Benson's pointer");
        monitor.Move(new PointD(500, 500));
        Assert.That(await Eventually(() => Volatile.Read(ref overrides) == 1), Is.True);
        Assert.That(input.IsCurrentlyActing, Is.False);
        input.EndAgentActing(token);
    }

    [Test]
    public async Task PushToTalk_RightAltDownAndUp()
    {
        var monitor = new FakeMonitor();
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        input.UpdateHotkeys(Keys((ShortcutUse.Talk, KeyCombo.CtrlShiftSpace), (ShortcutUse.Stop, KeyCombo.CtrlEsc)), PushToTalkTrigger.RightAlt);
        int down = 0, up = 0;
        input.PushToTalkDown += () => Interlocked.Increment(ref down);
        input.PushToTalkUp += () => Interlocked.Increment(ref up);
        monitor.Key(MonitorKey.AltRight, true);
        monitor.Key(MonitorKey.AltRight, false);
        Assert.That(await Eventually(() => Volatile.Read(ref down) == 1 && Volatile.Read(ref up) == 1), Is.True);
    }

    [Test]
    public async Task Hotkeys_AreRegisteredWithTheMonitor_AndFireTheirEvents()
    {
        var monitor = new FakeMonitor();
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        input.UpdateHotkeys(Keys((ShortcutUse.Talk, KeyCombo.Parse("AltJ")!), (ShortcutUse.Stop, KeyCombo.AltEsc)), PushToTalkTrigger.Off);
        input.StartHardwareMonitor();
        Assert.That(monitor.Bindings.Select(b => b.Display), Is.EqualTo(new[] { "Alt + J", "Alt + Esc" }));

        int bars = 0, aborts = 0;
        input.ShortcutPressed += _ => Interlocked.Increment(ref bars);
        input.DoubleEscapeAbort += () => Interlocked.Increment(ref aborts);
        monitor.Hotkey(ShortcutUse.Talk);
        monitor.Hotkey(ShortcutUse.Stop);
        Assert.That(await Eventually(() => Volatile.Read(ref bars) == 1 && Volatile.Read(ref aborts) == 1), Is.True);
    }

    [Test]
    public void HotkeyBindings_ForEachSetting()
    {
        var b = LinuxInputInjector.HotkeyBindingsFor(Keys((ShortcutUse.Talk, KeyCombo.CtrlShiftSpace)), isMuteActive: true);
        Assert.That(b, Has.Count.EqualTo(1));
        Assert.That(b[0].Display, Is.EqualTo("Ctrl + Shift + Space"));
        var c = LinuxInputInjector.HotkeyBindingsFor(Keys((ShortcutUse.Talk, KeyCombo.AltSpace), (ShortcutUse.Stop, KeyCombo.CtrlEsc)), isMuteActive: true);
        Assert.That(c.Select(x => x.Display), Is.EqualTo(new[] { "Alt + Space", "Ctrl + Esc" }));
        var d = LinuxInputInjector.HotkeyBindingsFor(Keys((ShortcutUse.Talk, KeyCombo.Parse("Win+PageUp")!), (ShortcutUse.Stop, KeyCombo.Parse("Shift+F5")!)), isMuteActive: true);
        Assert.That(d.Select(x => x.Display), Is.EqualTo(new[] { "Super + Page_Up", "Shift + F5" }));
    }

    private static Dictionary<ShortcutUse, KeyCombo> Keys(params (ShortcutUse Use, KeyCombo Keys)[] all) => all.ToDictionary(k => k.Use, k => k.Keys);

    [Test]
    public async Task TheMuteKeyIsOnlyTakenWhileBensonIsOn()
    {
        var monitor = new FakeMonitor();
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        input.UpdateHotkeys(new[] { ShortcutUse.OnOff, ShortcutUse.Mute, ShortcutUse.Talk, ShortcutUse.Stop }.ToDictionary(use => use, use => KeyCombo.Standard(use)!), PushToTalkTrigger.Off);
        input.StartHardwareMonitor();
        ShortcutUse[] Bound() => [.. monitor.Bindings.Select(b => b.Use)];
        Assert.That(Bound(), Is.EqualTo(new[] { ShortcutUse.OnOff, ShortcutUse.Talk, ShortcutUse.Stop }));

        input.SetMuteKeyActive(true);
        Assert.That(await Eventually(() => Bound().Contains(ShortcutUse.Mute)), Is.True);
        var pressed = new System.Collections.Concurrent.ConcurrentQueue<ShortcutUse>();
        input.ShortcutPressed += pressed.Enqueue;
        monitor.Hotkey(ShortcutUse.Mute);
        monitor.Hotkey(ShortcutUse.OnOff);
        Assert.That(await Eventually(() => pressed.Count == 2), Is.True);
        Assert.That(pressed, Is.EquivalentTo(new[] { ShortcutUse.Mute, ShortcutUse.OnOff }));

        input.SetMuteKeyActive(false);
        Assert.That(await Eventually(() => !Bound().Contains(ShortcutUse.Mute)), Is.True, "other apps get it again");
    }

    [Test]
    public async Task WhileTheUserChoosesKeys_NoShortcutDoesAnything()
    {
        var monitor = new FakeMonitor();
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        input.UpdateHotkeys(Keys((ShortcutUse.Talk, KeyCombo.CtrlShiftSpace), (ShortcutUse.Stop, KeyCombo.CtrlEsc)), PushToTalkTrigger.Off);
        input.StartHardwareMonitor();
        int stops = 0;
        input.DoubleEscapeAbort += () => Interlocked.Increment(ref stops);

        Assert.That(input.ChooseKeys(_ => { }), Is.False, "the window hears the keys itself");
        Assert.That(monitor.Bindings, Is.Empty);
        Assert.That(input.IsFree(KeyCombo.AltSpace), Is.True);
        Assert.That(monitor.Bindings, Is.Empty, "still choosing");
        monitor.Hotkey(ShortcutUse.Stop);

        input.ChooseKeys(null);
        Assert.That(monitor.Bindings, Has.Count.EqualTo(2));
        monitor.Hotkey(ShortcutUse.Stop);
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref stops), Is.Zero, "the key that was chosen is still down");
        await Task.Delay(800);
        monitor.Hotkey(ShortcutUse.Stop);
        Assert.That(await Eventually(() => Volatile.Read(ref stops) == 1), Is.True);
    }

    /// <summary>There the desktop holds the shortcuts, and may ask the user each time they change.</summary>
    [Test]
    public async Task OnWaylandTheDesktopIsAskedOnlyForOtherKeys()
    {
        var monitor = new FakeMonitor { SeesGlobalInput = false };
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        var keys = Keys((ShortcutUse.Talk, KeyCombo.CtrlShiftSpace), (ShortcutUse.Mute, KeyCombo.Parse("Ctrl+Alt+M")!));
        input.UpdateHotkeys(keys, PushToTalkTrigger.Off);
        input.StartHardwareMonitor();
        input.SetMuteKeyActive(true);
        input.UpdateHotkeys(keys, PushToTalkTrigger.Off);
        Assert.That(monitor.Binds, Is.EqualTo(1));
        Assert.That(monitor.Bindings.Select(b => b.Use), Does.Contain(ShortcutUse.Mute));

        input.ChooseKeys(_ => { });
        input.UpdateHotkeys(Keys((ShortcutUse.Talk, KeyCombo.Parse("Alt+J")!)), PushToTalkTrigger.Off);
        input.ChooseKeys(null);
        Assert.That(monitor.Binds, Is.EqualTo(2));
        Assert.That(monitor.Bindings.Select(b => b.Display), Is.EqualTo(new[] { "Alt + J" }), "the keys that were chosen work at once");

        int told = 0;
        input.RefusedHotkeysChanged += () => Interlocked.Increment(ref told);
        monitor.Refuse(ShortcutUse.Talk);
        Assert.That(await Eventually(() => Volatile.Read(ref told) == 1), Is.True, "its answer comes later");
        Assert.That(input.RefusedHotkeys, Is.EqualTo(new[] { ShortcutUse.Talk }));
    }

    [Test]
    public async Task AShortcutThatBensonPressesInAnApp_IsNotForBenson()
    {
        var monitor = new FakeMonitor();
        using var input = new LinuxInputInjector(new RecordingBackend(), monitor);
        input.UpdateHotkeys(Keys((ShortcutUse.Talk, KeyCombo.CtrlShiftSpace)), PushToTalkTrigger.Off);
        input.StartHardwareMonitor();
        int talks = 0;
        input.ShortcutPressed += _ => Interlocked.Increment(ref talks);
        input.PressHotkey(["ctrl+shift+space"]);
        monitor.Hotkey(ShortcutUse.Talk);
        await Task.Delay(50);
        Assert.That(Volatile.Read(ref talks), Is.Zero);
        monitor.Hotkey(ShortcutUse.Talk);
        Assert.That(await Eventually(() => Volatile.Read(ref talks) == 1), Is.True, "the next one is the user's");
    }

    [Test]
    public void KeysPressedInAWindow_AreReadForAShortcut()
    {
        const Avalonia.Input.KeyModifiers ctrl = Avalonia.Input.KeyModifiers.Control, alt = Avalonia.Input.KeyModifiers.Alt;
        Assert.That(PressedKeys.From(Avalonia.Input.Key.J, alt, "j")?.Name, Is.EqualTo("Alt + J"));
        Assert.That(PressedKeys.From(Avalonia.Input.Key.D7, ctrl | alt, "7")?.Name, Is.EqualTo("Ctrl + Alt + 7"));
        Assert.That(PressedKeys.From(Avalonia.Input.Key.F9, Avalonia.Input.KeyModifiers.Meta, null)?.Name, Is.EqualTo("Super + F9"));
        Assert.That(PressedKeys.From(Avalonia.Input.Key.Space, ctrl | Avalonia.Input.KeyModifiers.Shift, " "), Is.EqualTo(KeyCombo.CtrlShiftSpace));
        Assert.That(PressedKeys.From(Avalonia.Input.Key.OemComma, ctrl, "\u001f")?.Name, Is.EqualTo("Ctrl + ,"), "with Ctrl it types nothing");
        Assert.That(PressedKeys.From(Avalonia.Input.Key.LeftCtrl, ctrl, null), Is.Null, "only held");
        Assert.That(PressedKeys.From(Avalonia.Input.Key.NumPad4, alt, "4"), Is.Null);
    }

    [Test]
    public void MediaKeysUseXf86Keysyms()
    {
        var backend = new RecordingBackend();
        using var input = new LinuxInputInjector(backend, null);
        input.PostMediaKey(MediaKeyKind.VolumeUp, 2);
        Assert.That(backend.Events.Count(e => e == "key 1008ff13 down"), Is.EqualTo(2));
    }
}
