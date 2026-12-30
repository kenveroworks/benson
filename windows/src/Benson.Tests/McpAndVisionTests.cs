using System.Text.Json.Nodes;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.Vision;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class McpAndVisionTests
{
    private sealed class StubAx : IAccessibilityEngine
    {
        public bool HasPermission { get; init; } = true;
        public bool IsSecureInputEnabled() => false;
        public RunningAppInfo Front { get; init; } = new(1234, "Notepad", "notepad.exe");
        public RunningAppInfo GetFrontmostApp() => Front;
        public string? Field { get; init; }
        public FocusedField? ReadFocusedField() => Field is null ? null : new FocusedField(Field);
        public string FocusedWindowHint(int pid) => "Untitled - Notepad";
        public AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
            new(1234, "Notepad", "notepad.exe", "Untitled", new RectD(0, 0, 800, 600),
                [new AXNodeSnapshot(1, "Button", "Save", null, 10, 10, 60, 24)], []);
        public AXNodeSnapshot? CachedNode(int id) => id == 1 ? new AXNodeSnapshot(1, "Button", "Save", null, 10, 10, 60, 24) : null;
        public HitTestResult? HitTestElement(PointD globalPoint) => new(Front.Pid, Front.AppName, Front.ProcessName, "Button", ButtonTitle, new RectD(10, 10, 60, 24));
        public string ButtonTitle { get; init; } = "Save";
        public DialogFacts? Dialog { get; init; }
        public DialogFacts? DialogAt(PointD globalPoint) => Dialog;
        public DialogFacts? DialogWithKeyboard(bool bySpace = false) => Dialog;
        public string? ReadSelectedTextIfSafe() => null;
        public bool IsFocusedElementTextInput() => false;
        public ToolExecResult InvokeMenuItem(string query, int pid) => new(true, "ok");
        public PressOutcome BackgroundAnswer { get; init; } = PressOutcome.NotPressed;
        public PressOutcome BackgroundPress(PointD globalPoint) => BackgroundAnswer;
        public ToolExecResult Press(int id, bool backgroundOnly = false) => new(true, "pressed");
        public ToolExecResult SetValue(int id, string value, bool backgroundOnly = false) => new(true, "set");
        public AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null) => null;
        public AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null) => null;
        public bool FillFrontmostWindowIfCompact(int pid) => false;
        public void ActivateWindow(IntPtr hwnd, string? processName = null) { }
    }

    private sealed class StubInput : IInputInjector
    {
        public int Clicks { get; private set; }
        public event Action? DoubleEscapeAbort { add { } remove { } }
        public event Action<ShortcutUse>? ShortcutPressed { add { } remove { } }
        public event Action? HumanMouseOverride { add { } remove { } }
        public event Action<PointD>? CursorGlideFrame { add { } remove { } }
        public event Action? PushToTalkDown { add { } remove { } }
        public event Action? PushToTalkUp { add { } remove { } }
        public event Action<PointD>? UserClickObserved { add { } remove { } }
        public bool IsCurrentlyActing => false;
        public ulong BeginAgentActing() => 1;
        public void EndAgentActing(ulong token) { }
        public void SetAgentActing(bool acting) { }
        public void UpdateHotkeys(IReadOnlyDictionary<ShortcutUse, KeyCombo> shortcuts, PushToTalkTrigger pushToTalk) { }
        public void StartHardwareMonitor() { }
        public void StopHardwareMonitor() { }
        public PointD CurrentMouseLocation() => new(100, 200);
        public Task GlideMouseAsync(PointD target, CancellationToken ct = default) => Task.CompletedTask;
        public Task ClickAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default) { Clicks++; return Task.CompletedTask; }
        public Task ClickPreservingCursorAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default) { Clicks++; return Task.CompletedTask; }
        public Task HoverAsync(PointD point, bool preserveCursor = false, CancellationToken ct = default) => Task.CompletedTask;
        public Task DragAsync(PointD start, PointD end, bool preserveCursor = false, CancellationToken ct = default) => Task.CompletedTask;
        public void Scroll(int dx, int dy, PointD? at = null, bool preserveCursor = false) { }
        public Task ScrollSmoothAsync(int dxPixels, int dyPixels, int steps, PointD? at = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task TypeTextAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
        public Task PasteReplacingSelectionAsync(string text, CancellationToken ct = default) => Task.CompletedTask;
        public int Keys { get; private set; }
        public void PressKey(string key) => Keys++;
        public void PressHotkey(IReadOnlyList<string> keys) => Keys++;
        public void PostMediaKey(MediaKeyKind kind, int repeat = 1) { }
        public void ReleaseAllModifiers() { }
        public void Dispose() { }
    }

    private sealed class StubVision : IScreenVisionEngine
    {
        public bool HasPermission => true;
        public void StartLiveBuffer(bool includeSystemAudio = false, int systemAudioSeconds = 90, IReadOnlySet<string>? excludedAppNames = null) { }
        public void StopLiveBuffer() { }
        public void SetActingHighFps(bool high) { }
        public void InvalidateBuffer() { }
        public void UpdateExcludedApps(IReadOnlySet<string> excludedAppNames) { }
        public ulong CurrentRingHash() => 0;
        public double? RegionLuminance(RectD logicalRect) => 0.5;
        public string? InTheWay { get; init; }
        public string? InTheWayOfPictures(IReadOnlySet<string> excludedAppNames) => InTheWay;
        public Task<CapturedFrame> CaptureActiveContextAsync(bool preferActiveWindow = false, int? frontmostPid = null, PointD? cursorGlobalPoint = null, bool privacyShieldEnabled = true, IReadOnlySet<string>? excludedAppNames = null, IReadOnlyList<RectD>? secureFieldGlobalRects = null, int maxWidth = 1280, int jpegQuality = 65, PointD? retinaCropCenter = null, SizeD? retinaCropSize = null, PointD? retryMarkerLogical = null, CancellationToken ct = default) =>
            Task.FromResult(new CapturedFrame([0xFF, 0xD8, 0xFF], new RectD(0, 0, 1920, 1080), new SizeD(1280, 720), 42, 5, false, 0));
        public Task<CapturedFrame> ApplyMasksAndReencodeAsync(CapturedFrame baseFrame, IReadOnlyList<RectD> extraBlockedLogicalRects, IReadOnlyList<SoMBadge>? badges = null, PointD? retryMarkerLogical = null, int jpegQuality = 65, CancellationToken ct = default) => Task.FromResult(baseFrame);
        public Task<OcrHit?> FindTextOnScreenAsync(string query, bool privacyShieldEnabled = true, PointD? nearPoint = null, bool accurate = false, CancellationToken ct = default) => Task.FromResult<OcrHit?>(null);
        public short[] SnapshotSystemAudio16k(int? lastSeconds = null) => [];
        public void PurgeSystemAudio() { }
        public void Dispose() { }
    }

    private sealed class StubTools : ISystemToolsEngine
    {
        public string DefaultBrowserName() => "Microsoft Edge";
        public Task<ToolExecResult> OpenAppAsync(string nameOrPath, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "opened"));
        public Task<ToolExecResult> CloseAppAsync(string name, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "closed"));
        public Task<(bool Ok, string Detail, bool ReusedTab)> OpenUrlAsync(string url, bool activateBrowser = true, bool allowTabReuse = true, int? cdpPort = null, CancellationToken ct = default) => Task.FromResult((true, "opened", false));
        public Task<ToolExecResult> CloseBrowserTabAsync(string urlOrHost, bool allowScriptReuse = true, int? cdpPort = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "closed"));
        public string? GetClipboardIfSafe(bool redactSecrets = true) => null;
        public void SetClipboard(string? text) { }
        public bool IsClipboardConcealed() => false;
        public IReadOnlyList<string> GetExplorerSelectedPaths(bool redactSecrets = true) => [];
        public Task<ToolExecResult> RunShellAsync(string command, int timeoutSeconds = 15, bool sanitizedEnvironment = true, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ok"));
        public Task<ToolExecResult> RunScriptAsync(string script, int timeoutSeconds = 8, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ok"));
        public Task<ToolExecResult> SetDarkModeAsync(bool? enable, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ok"));
        public Task<IReadOnlyList<CdpTabInfo>> ListCdpTabsAsync(int port, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CdpTabInfo>>([]);
        public Task<string?> CdpSummaryAsync(int port, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> CaptureCdpInteractiveDomAsync(int port, int maxElements = 40, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<ToolExecResult> BrowserEvalJsAsync(string script, int? cdpPort = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ok"));
        public Task<byte[]?> CdpCaptureScreenshotAsync(int port, string? tabId = null, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<bool> CdpDispatchClickAsync(int port, string tabId, double x, double y, bool doubleClick = false, bool rightClick = false, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CdpInsertTextAsync(int port, string tabId, string text, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CdpDispatchKeyAsync(int port, string tabId, string key, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CdpFocusTabAsync(int port, string tabId, CancellationToken ct = default) => Task.FromResult(true);
        public void OpenFileInDefaultEditor(string path) { }
        public void OpenUrlExternal(string url) { }
        public PermissionStatus CheckPermissions() => new(true, true, true, true);
    }

    [Test]
    public async Task McpServer_InitializeListAndSafetyBlocks()
    {
        var server = new JarvisMcpServer(new StubAx(), new StubInput(), new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));

        var init = JsonNode.Parse((await server.HandleJsonRpcRequestAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}"""))!)!;
        Assert.That(init["result"]!["protocolVersion"]!.GetValue<string>(), Is.EqualTo("2024-11-05"));
        Assert.That(init["result"]!["serverInfo"]!["name"]!.GetValue<string>(), Is.EqualTo("benson-windows"));

        var notif = await server.HandleJsonRpcRequestAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.That(notif, Is.Null);

        var list = JsonNode.Parse((await server.HandleJsonRpcRequestAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}"""))!)!;
        Assert.That(list["result"]!["tools"]!.AsArray().Count, Is.EqualTo(11));

        var blocked = JsonNode.Parse((await server.HandleJsonRpcRequestAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"jarvis_open_app","arguments":{"app":"1Password"}}}"""))!)!;
        Assert.That(blocked["result"]!["isError"]!.GetValue<bool>(), Is.True);

        var secretUrl = JsonNode.Parse((await server.HandleJsonRpcRequestAsync("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"jarvis_open_url","arguments":{"url":"https://x.com?k=sk-ant-api03-1234567890abcdef1234"}}}"""))!)!;
        Assert.That(secretUrl["result"]!["isError"]!.GetValue<bool>(), Is.True);

        var snippet = JarvisMcpServer.McpConfigSnippet(@"C:\Benson\Benson.exe");
        Assert.That(snippet, Does.Contain("--mcp"));
    }

    [TestCase(PressOutcome.Pressed, 0, false)]
    [TestCase(PressOutcome.Uncertain, 0, true)]
    [TestCase(PressOutcome.NotPressed, 1, false)]
    public async Task McpServer_ClicksInTheBackgroundOnlyWhenTheControlWasCertainlyNotPressed(PressOutcome answer, int clicks, bool isError)
    {
        var input = new StubInput();
        var server = new JarvisMcpServer(new StubAx { BackgroundAnswer = answer }, input, new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));
        var reply = JsonNode.Parse((await server.HandleJsonRpcRequestAsync("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"benson_click","arguments":{"x":40,"y":20,"background":true}}}"""))!)!;
        Assert.That(input.Clicks, Is.EqualTo(clicks), reply.ToJsonString());
        Assert.That(reply["result"]!["isError"]?.GetValue<bool>() ?? false, Is.EqualTo(isError));
    }

    /// <summary>A date typed as one piece would end up in the wrong parts.</summary>
    [TestCase("2027-07-05", "2027-07-05", "now holds 2027-07-05")]
    [TestCase("05072027", "2027-07-05", "now holds 2027-07-05")]
    [TestCase("07", "", "Typed 2 chars")]
    [TestCase("45", "", "The day takes 1 to 31, so \"45\" was not typed.")]
    public async Task McpServer_WritesADateIntoTheFieldThatHasTheKeyboard(string text, string holds, string says)
    {
        var date = new FakeChromiumDate([DatePart.Day, DatePart.Month, DatePart.Year], tellsWhole: true);
        var app = new ScriptedApp(new WallClock()) { Dates = { ["arrival"] = date } };
        app.Set(new AXNodeSnapshot(0, DateField.Role, "Arrival", null, 100, 100, 160, 24, IsEnabled: true) { Key = "arrival" });
        date.Focus(0);
        var server = new JarvisMcpServer(app, new LoopTests.Hands(app), new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));
        var reply = JsonNode.Parse((await server.HandleJsonRpcRequestAsync(
            $$$"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"benson_type","arguments":{"text":"{{{text}}}"} } }"""))!)!;
        Assert.That(date.Holds, Is.EqualTo(holds), reply.ToJsonString());
        Assert.That(reply["result"]!["content"]![0]!["text"]!.GetValue<string>(), Does.Contain(says));
    }

    /// <summary>There is no card here to ask with, so another program cannot start a line in the Run box.</summary>
    [TestCase("benson_type", """{"text":"setup --all"}""", null, false)]
    [TestCase("benson_type", """{"text":"setup --all\n"}""", null, true)]
    [TestCase("benson_hotkey", """{"keys":["enter"]}""", "setup --all", true)]
    [TestCase("benson_hotkey", """{"keys":["enter"]}""", null, false)]
    public async Task McpServer_StartsNothingInTheRunBox(string tool, string arguments, string? field, bool refused)
    {
        var ax = new StubAx { Front = new RunningAppInfo(1234, "File Explorer", "explorer.exe"), Field = field };
        var server = new JarvisMcpServer(ax, new StubInput(), new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));
        var reply = JsonNode.Parse((await server.HandleJsonRpcRequestAsync(
            $$$"""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}} } }"""))!)!;
        Assert.That(reply["result"]!["isError"]?.GetValue<bool>() ?? false, Is.EqualTo(refused), reply.ToJsonString());
    }

    [TestCase("explorer.exe", "OK", "setup --all", true)]
    [TestCase("explorer.exe", "OK", null, false)]
    [TestCase("explorer.exe", "report.docx", "setup --all", false)]
    [TestCase("StartMenuExperienceHost.exe", "Setup, App", "setup", true)]
    public async Task McpServer_ClicksNothingThatStartsALine(string process, string button, string? field, bool refused)
    {
        var input = new StubInput();
        var ax = new StubAx { Front = new RunningAppInfo(1234, "Windows", process), ButtonTitle = button, Field = field };
        var server = new JarvisMcpServer(ax, input, new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));
        var reply = JsonNode.Parse((await server.HandleJsonRpcRequestAsync(
            """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"benson_click","arguments":{"x":40,"y":20} } }"""))!)!;
        Assert.That((reply["result"]!["isError"]?.GetValue<bool>() ?? false, input.Clicks), Is.EqualTo((refused, refused ? 0 : 1)), reply.ToJsonString());
    }

    [TestCase("benson_click", """{"x":40,"y":20}""", "The export will replace report.csv.", true)]
    [TestCase("benson_hotkey", """{"keys":["enter"]}""", "The export will replace report.csv.", true)]
    [TestCase("benson_click", """{"x":40,"y":20}""", "The export is ready.", false)]
    [TestCase("benson_hotkey", """{"keys":["enter"]}""", "The export is ready.", false)]
    public async Task McpServer_RefusesToAgreeToADialogThatAnnouncesSomethingHardToTakeBack(string tool, string arguments, string dialog, bool refused)
    {
        var input = new StubInput();
        var ax = new StubAx { ButtonTitle = "OK", Dialog = new DialogFacts(dialog, "OK") };
        var server = new JarvisMcpServer(ax, input, new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));
        var reply = JsonNode.Parse((await server.HandleJsonRpcRequestAsync(
            $$$"""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}} } }"""))!)!;
        Assert.That(input.Clicks + input.Keys, Is.EqualTo(refused ? 0 : 1), reply.ToJsonString());
        Assert.That(reply["result"]!["isError"]?.GetValue<bool>() ?? false, Is.EqualTo(refused));
    }

    private static async Task<(string Text, bool IsError)> Ask(string tool, StubAx? ax = null, StubVision? vision = null)
    {
        var server = new JarvisMcpServer(ax ?? new StubAx(), new StubInput(), vision ?? new StubVision(), new StubTools(), new InMemorySecretStore(),
            () => (true, PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps), false));
        var reply = JsonNode.Parse((await server.HandleJsonRpcRequestAsync(
            $$$"""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{} } }"""))!)!["result"]!;
        return (string.Join("\n", reply["content"]!.AsArray().Select(static c => c!["text"]?.GetValue<string>())), reply["isError"]?.GetValue<bool>() ?? false);
    }

    /// <summary>The other program would go looking for the browser otherwise.</summary>
    [TestCase("benson_desktop_context")]
    [TestCase("benson_screenshot")]
    public async Task McpServer_SaysWhichBrowserIsLeftOut(string tool)
    {
        const string note = "Left out: Brave Browser. Benson doesn't work on bank or password manager sites.";
        var brave = new RunningAppInfo(9797, "Brave Browser", "brave");
        Assert.That((await Ask(tool)).Text, Does.Not.Contain("Left out"));
        try
        {
            SensitiveSiteGuard.Shared.Report(brave, new BrowserTabAddress("https://vault.bitwarden.com/#/vault", true));
            var (text, isError) = await Ask(tool);
            Assert.That(text, Does.Contain(note));
            Assert.That(isError, Is.False);
        }
        finally
        {
            SensitiveSiteGuard.Shared.Forget(brave.Pid);
        }
    }

    [Test]
    public async Task McpServer_TakesNoPictureOfABrowserWhosePagesNobodyCanTell()
    {
        var blind = new StubAx { HasPermission = false };
        Assert.That((await Ask("benson_screenshot", blind)).IsError, Is.False, "no browser is on the screen");
        try
        {
            SensitiveSiteGuard.Shared.Configure(static () => new RunningAppInfo(1234, "Notepad", "notepad.exe"), static _ => BrowserTabAddress.Unknown,
                windowsFromTop: static () => [new WindowOnScreen(new RunningAppInfo(9797, "Brave Browser", "brave", 5), new RectD(0, 0, 800, 600))]);
            Assert.That(await Ask("benson_screenshot", blind), Is.EqualTo((JarvisMcpServer.CannotTellPages, true)));
            Assert.That((await Ask("benson_screenshot")).IsError, Is.False);
        }
        finally
        {
            SensitiveSiteGuard.Shared.Configure(null!, null!);
        }
    }

    /// <summary>Under Wayland nobody knows where the window of a hidden app is.</summary>
    [Test]
    public async Task McpServer_TakesNoPictureThatAHiddenAppMayBeIn()
    {
        var (text, isError) = await Ask("benson_screenshot", vision: new StubVision { InTheWay = "KeePassXC" });
        Assert.That((text, isError), Is.EqualTo((JarvisMcpServer.HiddenAppInTheWay, true)));
        Assert.That(text, Does.Not.Contain("KeePassXC"));
        Assert.That((await Ask("benson_desktop_context", vision: new StubVision { InTheWay = "KeePassXC" })).IsError, Is.False);
    }

    [Test]
    public void VisionMath_DHashLuminanceAndCoordMapping()
    {
        int w = 64, h = 64, stride = w * 4;
        var dark = new byte[h * stride];
        var light = new byte[h * stride];
        Array.Fill(light, (byte)255);
        Assert.That(VisionMath.ComputeRegionLuminanceBgra(dark, w, h, stride, new RectI(0, 0, w, h)), Is.LessThan(0.01));
        Assert.That(VisionMath.ComputeRegionLuminanceBgra(light, w, h, stride, new RectI(0, 0, w, h)), Is.GreaterThan(0.99));

        var grad = new byte[h * stride];
        var gradRev = new byte[h * stride];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte v = (byte)(x * 4);
                byte vr = (byte)(255 - x * 4);
                int idx = y * stride + x * 4;
                grad[idx] = v; grad[idx + 1] = v; grad[idx + 2] = v; grad[idx + 3] = 255;
                gradRev[idx] = vr; gradRev[idx + 1] = vr; gradRev[idx + 2] = vr; gradRev[idx + 3] = 255;
            }
        ulong h1 = VisionMath.ComputeDHashBgra(grad, w, h, stride);
        ulong h2 = VisionMath.ComputeDHashBgra(gradRev, w, h, stride);
        Assert.That(h1, Is.EqualTo(0UL));
        Assert.That(h2, Is.EqualTo(ulong.MaxValue));
        Assert.That(VisionMath.HammingDistance(h1, h2), Is.EqualTo(64));

        var frame = new CapturedFrame([], new RectD(1920, 0, 2560, 1440), new SizeD(1280, 720), h1, 1, false, 0);
        var logical = frame.ToLogicalPoint(640, 360);
        Assert.That(logical.X, Is.EqualTo(3200).Within(0.5));
        Assert.That(logical.Y, Is.EqualTo(720).Within(0.5));
        var back = frame.ToImagePoint(logical.X, logical.Y);
        Assert.That(back.X, Is.EqualTo(640).Within(0.5));
        Assert.That(back.Y, Is.EqualTo(360).Within(0.5));

        var displays = new List<RectD> { new(0, 0, 1920, 1080), new(1920, 0, 2560, 1440) };
        Assert.That(VisionMath.SelectDisplayIndex(displays, null, new PointD(2500, 300)), Is.EqualTo(1));
    }

    [Test]
    public void InputChordParser_PreservesLiteralPlusAndSurrogatePairs()
    {
        var tokens = InputChordParser.ParseChordTokens(["ctrl++"]);
        Assert.That(tokens, Is.EqualTo(new[] { "ctrl", "shift", "=" }));
        var chunks = InputChordParser.Utf16SafeChunks("hello 😀 world", 7);
        Assert.That(string.Concat(chunks), Is.EqualTo("hello 😀 world"));
        foreach (var c in chunks)
            Assert.That(char.IsHighSurrogate(c[^1]), Is.False);
    }

    [Test]
    public void ActionJournal_And_MemoryStore_WorkEndToEnd()
    {
        var entries = new List<ReversibleEntry>
        {
            ReversibleEntry.SwitchedFromApp("code.exe", "VS Code"),
            ReversibleEntry.OpenedUrl("https://github.com"),
            ReversibleEntry.TypedText(12),
            ReversibleEntry.ModifiedClipboard("old1"),
            ReversibleEntry.ModifiedClipboard("old2")
        };
        Assert.That(ActionJournal.Summarize(entries), Is.EqualTo("1 tab, typed text, clipboard"));
        var plan = ActionJournal.RewindPlan(entries);
        Assert.That(plan, Is.EqualTo(new[] { "restore_clipboard:old2", "ctrl_z", "close_tab:https://github.com", "activate_app:code.exe" }));

        var tmp = Path.Combine(Path.GetTempPath(), $"benson-mem-{Guid.NewGuid():N}.md");
        try
        {
            var store = new JarvisMemoryStore(tmp);
            Assert.That(store.LoadPromptSnippet(), Is.Null);
            store.AppendBullet("My key is sk-ant-api03-1234567890abcdef1234");
            var snap = store.LoadPromptSnippet();
            Assert.That(snap, Does.Contain("[REDACTED_SECRET]"));
            Assert.That(snap, Does.Not.Contain("sk-ant"));
            store.Clear();
            Assert.That(store.LoadPromptSnippet(), Is.Null);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    [Test]
    public void MemoryThatIsOff_IsNeitherReadNorAddedTo()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"benson-mem-{Guid.NewGuid():N}.md");
        try
        {
            bool on = true;
            var store = new JarvisMemoryStore(tmp) { IsOn = () => on };
            Assert.That(store.AppendBullet("I prefer Thunderbird"), Is.Not.Null);
            Assert.That(store.LoadPromptSnippet(), Is.EqualTo("- I prefer Thunderbird"));

            on = false;
            Assert.That(store.LoadPromptSnippet(), Is.Null);
            Assert.That(store.AppendBullet("My team is in Lisbon"), Is.Null);

            on = true;
            Assert.That(store.LoadPromptSnippet(), Is.EqualTo("- I prefer Thunderbird"));

            // Clearing works either way.
            on = false;
            store.Clear();
            on = true;
            Assert.That(store.LoadPromptSnippet(), Is.Null);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
