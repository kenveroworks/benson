using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Headless;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class HeadlessRunTests
{
    // ---------------- argument parsing ----------------

    [Test]
    public void TryParse_ReadsInstructionTurnsJsonAndTimeout()
    {
        Assert.That(HeadlessRunArgs.TryParse(["--run", "open the settings", "--max-turns", "120", "--json", "--timeout", "900"], out var o, out var err), Is.True, err);
        Assert.That(o!.Instruction, Is.EqualTo("open the settings"));
        Assert.That(o.MaxTurns, Is.EqualTo(120));
        Assert.That(o.Json, Is.True);
        Assert.That(o.TimeoutSeconds, Is.EqualTo(900));
    }

    [Test]
    public void TryParse_AcceptsEqualsForm_AndDefaults()
    {
        Assert.That(HeadlessRunArgs.TryParse(["--run=rename the file", "--max-turns=5", "--trace"], out var o, out _), Is.True);
        Assert.That(o!.Trace, Is.True);
        Assert.That(o!.Instruction, Is.EqualTo("rename the file"));
        Assert.That(o.MaxTurns, Is.EqualTo(5));
        Assert.That(o.Json, Is.False);
        Assert.That(o.TimeoutSeconds, Is.EqualTo(HeadlessRunArgs.DefaultTimeoutSeconds));

        Assert.That(HeadlessRunArgs.TryParse(["--run", "x"], out var d, out _), Is.True);
        Assert.That(d!.MaxTurns, Is.Null);
    }

    [TestCase(new[] { "--run" }, "needs an instruction")]
    [TestCase(new[] { "--run", "   " }, "empty")]
    [TestCase(new[] { "--run", "a", "--max-turns", "0" }, "--max-turns")]
    [TestCase(new[] { "--run", "a", "--max-turns", "501" }, "--max-turns")]
    [TestCase(new[] { "--run", "a", "--max-turns", "ten" }, "--max-turns")]
    [TestCase(new[] { "--run", "a", "--timeout", "3" }, "--timeout")]
    [TestCase(new[] { "--run", "a", "--mcp" }, "Unknown argument")]
    [TestCase(new[] { "--run", "a", "--run", "b" }, "more than once")]
    [TestCase(new[] { "--run", "a", "--json=yes" }, "takes no value")]
    public void TryParse_RejectsBadArguments(string[] args, string expected)
    {
        Assert.That(HeadlessRunArgs.TryParse(args, out var o, out var err), Is.False);
        Assert.That(o, Is.Null);
        Assert.That(err, Does.Contain(expected));
    }

    [Test]
    public void IsRunInvocation_DetectsBothForms()
    {
        Assert.That(HeadlessRunArgs.IsRunInvocation(["--run", "x"]), Is.True);
        Assert.That(HeadlessRunArgs.IsRunInvocation(["--run=x"]), Is.True);
        Assert.That(HeadlessRunArgs.IsRunInvocation(["--runner"]), Is.False);
        Assert.That(HeadlessRunArgs.IsRunInvocation(["--mcp"]), Is.False);
    }

    // ---------------- turn budget ----------------

    [Test]
    public void TurnBudget_OverrideReplacesDefault_GoesAboveTheCap_AndIsFixed()
    {
        Assert.That(TurnBudgetPolicy.InitialLimit(null), Is.EqualTo(TurnBudgetPolicy.BaseTurns));
        Assert.That(TurnBudgetPolicy.AllowsAdaptiveExtension(null), Is.True);

        Assert.That(TurnBudgetPolicy.InitialLimit(250), Is.EqualTo(250));
        Assert.That(TurnBudgetPolicy.InitialLimit(250), Is.GreaterThan(TurnBudgetPolicy.HardCapTurns));
        Assert.That(TurnBudgetPolicy.InitialLimit(5), Is.EqualTo(5));
        Assert.That(TurnBudgetPolicy.AllowsAdaptiveExtension(250), Is.False);

        Assert.That(TurnBudgetPolicy.InitialLimit(0), Is.EqualTo(1));
        Assert.That(TurnBudgetPolicy.InitialLimit(100_000), Is.EqualTo(TurnBudgetPolicy.MaxOverrideTurns));
    }

    // ---------------- environment ----------------

    private static Func<string, string?> Env(Dictionary<string, string> values) => k => values.TryGetValue(k, out var v) ? v : null;

    [Test, NonParallelizable]
    public void OneShotKeyIsAvailableToTheProviderButNotChildProcesses()
    {
        string[] variables = [HeadlessEnvironment.ApiKeyVar, HeadlessEnvironment.ProviderVar, HeadlessEnvironment.ModelVar];
        var original = variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(HeadlessEnvironment.ApiKeyVar, "test-run-key");
            Environment.SetEnvironmentVariable(HeadlessEnvironment.ProviderVar, "anthropic");
            Environment.SetEnvironmentVariable(HeadlessEnvironment.ModelVar, null);
            Assert.That(HeadlessEnvironment.TryReadAndClearProcessKey(out var config, out var error), Is.True, error);
            Assert.That(config!.ApiKey, Is.EqualTo("test-run-key"));
            Assert.That(new System.Diagnostics.ProcessStartInfo().Environment.ContainsKey(HeadlessEnvironment.ApiKeyVar), Is.False);
        }
        finally
        {
            foreach (var (name, value) in original) Environment.SetEnvironmentVariable(name, value);
        }
    }

    [Test]
    public void Environment_DefaultsToAnthropic_AndKeepsTheKeyOutOfToString()
    {
        Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_API_KEY"] = "sk-ant-secret-value" }), out var c, out var err), Is.True, err);
        Assert.That(c!.Provider, Is.EqualTo(LLMProviderChoice.Anthropic));
        Assert.That(c.Account, Is.EqualTo(SecretAccount.Anthropic));
        Assert.That(c.Model, Is.Null);
        Assert.That(c.ToString(), Does.Not.Contain("sk-ant-secret-value"));
        Assert.That(c.ToString(), Does.Contain("(set)"));
    }

    [Test]
    public void Environment_ReadsProviderAndModel()
    {
        Assert.That(HeadlessEnvironment.TryRead(Env(new()
        {
            ["BENSON_API_KEY"] = "or-key",
            ["BENSON_PROVIDER"] = "OpenRouter",
            ["BENSON_MODEL"] = "anthropic/claude-haiku-5.5"
        }), out var c, out _), Is.True);
        Assert.That(c!.Provider, Is.EqualTo(LLMProviderChoice.OpenRouter));
        Assert.That(c.Account, Is.EqualTo(SecretAccount.OpenRouter));
        Assert.That(c.Model, Is.EqualTo("anthropic/claude-haiku-5.5"));
    }

    [Test]
    public void Environment_RejectsMissingKeyUnknownProviderAndBadCustomEndpoints()
    {
        Assert.That(HeadlessEnvironment.TryRead(Env(new()), out _, out var e1), Is.False);
        Assert.That(e1, Does.Contain("BENSON_API_KEY"));
        Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_API_KEY"] = "k", ["BENSON_EFFORT"] = "1" }), out _, out var e0), Is.False);
        Assert.That(e0, Does.Contain("BENSON_EFFORT"));
        Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_API_KEY"] = "k", ["BENSON_PROVIDER"] = "mistral" }), out _, out var e2), Is.False);
        Assert.That(e2, Does.Contain("BENSON_PROVIDER"));
        foreach (var signedInTo in new[] { LLMProviderChoice.ChatGPT, LLMProviderChoice.Pro })
            Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_API_KEY"] = "k", ["BENSON_PROVIDER"] = signedInTo.ToWireValue() }), out _, out _), Is.False, "it has no key of its own");
        Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_PROVIDER"] = "custom", ["BENSON_MODEL"] = "m" }), out _, out var e3), Is.False);
        Assert.That(e3, Does.Contain("BENSON_BASE_URL"));
        Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_PROVIDER"] = "custom", ["BENSON_BASE_URL"] = "https://example.com/v1", ["BENSON_MODEL"] = "m" }), out _, out var e4), Is.False);
        Assert.That(e4, Does.Contain("non-local"));
        // A local endpoint (Ollama, LM Studio) needs no key.
        Assert.That(HeadlessEnvironment.TryRead(Env(new() { ["BENSON_PROVIDER"] = "custom", ["BENSON_BASE_URL"] = "http://127.0.0.1:11434/v1", ["BENSON_MODEL"] = "qwen" }), out var local, out _), Is.True);
        Assert.That(local!.ApiKey, Is.Empty);
    }

    // ---------------- report ----------------

    [Test]
    public void Report_JsonHasTheDocumentedFields_AndExitCodeIsZeroOnlyWhenCompleted()
    {
        var report = new HeadlessRunReport("completed", 4, 9, 12.3456, 0.0123456, 1000, 200, 1, false, "anthropic", "claude-haiku-5-5", "Done", null, "/tmp/x/events.log");
        var json = JsonNode.Parse(report.ToJson())!.AsObject();
        foreach (var key in new[] { "status", "turns", "actions", "elapsed_seconds", "cost_usd", "declined_confirmations", "reply", "model" })
            Assert.That(json.ContainsKey(key), Is.True, key);
        Assert.That(json["status"]!.GetValue<string>(), Is.EqualTo("completed"));
        Assert.That(json["turns"]!.GetValue<int>(), Is.EqualTo(4));
        Assert.That(json["elapsed_seconds"]!.GetValue<double>(), Is.EqualTo(12.35).Within(0.001));
        Assert.That(report.ExitCode, Is.EqualTo(0));
        Assert.That((report with { Status = "turn_limit" }).ExitCode, Is.EqualTo(1));
        Assert.That(report.ToJson(), Does.Not.Contain("\n"));
    }

    [TestCase(TaskRunOutcome.Completed, "completed")]
    [TestCase(TaskRunOutcome.TurnLimit, "turn_limit")]
    [TestCase(TaskRunOutcome.Declined, "declined")]
    [TestCase(TaskRunOutcome.Blocked, "blocked")]
    [TestCase(TaskRunOutcome.Stalled, "stalled")]
    [TestCase(TaskRunOutcome.Error, "error")]
    [TestCase(TaskRunOutcome.NoProvider, "no_provider")]
    [TestCase(TaskRunOutcome.Stopped, "stopped")]
    public void Report_StatusNames(TaskRunOutcome outcome, string expected) =>
        Assert.That(HeadlessRunReport.StatusFor(outcome), Is.EqualTo(expected));

    // ---------------- end to end against a local fake model ----------------

    /// <summary>
    /// A loopback OpenAI-compatible endpoint that answers every turn with the plan from <paramref name="plan"/>.
    /// Streaming requests get HTTP 400, which makes the client fall back to plain JSON responses.
    /// </summary>
    internal sealed class FakeModelServer : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly Func<int, string> _plan;
        private int _turns;

        public FakeModelServer(Func<int, string> plan)
        {
            _plan = plan;
            (_listener, BaseUrl) = WritingModel.Open();
            _ = Task.Run(LoopAsync);
        }

        public string BaseUrl { get; }
        /// <summary>Answer as a stream. Off: streaming is refused, so the client asks again without it.</summary>
        public bool Streams { get; init; }
        public int Turns => Volatile.Read(ref _turns);
        public System.Collections.Concurrent.ConcurrentQueue<string> Bodies { get; } = new();

        private async Task LoopAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { return; }
                try
                {
                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    string body = await reader.ReadToEndAsync();
                    bool stream = body.Contains("\"stream\":true", StringComparison.Ordinal);
                    byte[] bytes;
                    if (stream && Streams)
                    {
                        int turn = Interlocked.Increment(ref _turns);
                        Bodies.Enqueue(body);
                        var chunk = new JsonObject
                        {
                            ["choices"] = new JsonArray(new JsonObject
                            {
                                ["index"] = 0,
                                ["finish_reason"] = "tool_calls",
                                ["delta"] = new JsonObject
                                {
                                    ["tool_calls"] = new JsonArray(new JsonObject
                                    {
                                        ["index"] = 0,
                                        ["id"] = $"call_{turn}",
                                        ["type"] = "function",
                                        ["function"] = new JsonObject { ["name"] = "execute_batch", ["arguments"] = _plan(turn) }
                                    })
                                }
                            })
                        };
                        bytes = Encoding.UTF8.GetBytes($"data: {chunk.ToJsonString()}\n\ndata: [DONE]\n\n");
                        ctx.Response.ContentType = "text/event-stream";
                        await ctx.Response.OutputStream.WriteAsync(bytes);
                        ctx.Response.Close();
                        continue;
                    }
                    if (stream)
                    {
                        ctx.Response.StatusCode = 400;
                        bytes = Encoding.UTF8.GetBytes("{\"error\":{\"message\":\"streaming not supported\"}}");
                    }
                    else
                    {
                        int turn = Interlocked.Increment(ref _turns);
                        Bodies.Enqueue(body);
                        var reply = new JsonObject
                        {
                            ["id"] = "chatcmpl-test",
                            ["object"] = "chat.completion",
                            ["choices"] = new JsonArray(new JsonObject
                            {
                                ["index"] = 0,
                                ["finish_reason"] = "tool_calls",
                                ["message"] = new JsonObject
                                {
                                    ["role"] = "assistant",
                                    ["content"] = null,
                                    ["tool_calls"] = new JsonArray(new JsonObject
                                    {
                                        ["id"] = $"call_{turn}",
                                        ["type"] = "function",
                                        ["function"] = new JsonObject { ["name"] = "execute_batch", ["arguments"] = _plan(turn) }
                                    })
                                }
                            }),
                            ["usage"] = new JsonObject { ["prompt_tokens"] = 100, ["completion_tokens"] = 20, ["total_tokens"] = 120 }
                        };
                        ctx.Response.StatusCode = 200;
                        bytes = Encoding.UTF8.GetBytes(reply.ToJsonString());
                    }
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                // The plan can refuse the request with a status of its own.
                catch (HttpRequestException refused) when (refused.StatusCode is { } status)
                {
                    ctx.Response.StatusCode = (int)status;
                    ctx.Response.Close();
                }
                catch
                {
                    try { ctx.Response.Abort(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            _listener.Close();
        }
    }

    private static HeadlessPlatform StubPlatform(StubInput input) =>
        new(new StubAx(), input, new StubVision(), new StubTools());

    [Test]
    [CancelAfter(60_000)]
    public async Task Run_CompletesWhenTheModelSaysDone()
    {
        using var server = new FakeModelServer(_ => "{\"say\":\"All set.\",\"actions\":[],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}");
        var provider = new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", server.BaseUrl);
        var report = await HeadlessTaskRunner.RunAsync(new HeadlessRunOptions("describe the screen please", Json: true, TimeoutSeconds: 45), provider, StubPlatform(new StubInput()));

        Assert.That(report.Status, Is.EqualTo("completed"), report.ToJson());
        Assert.That(report.ExitCode, Is.EqualTo(0));
        Assert.That(report.Turns, Is.EqualTo(1));
        Assert.That(report.HandledLocally, Is.False);
        Assert.That(report.Provider, Is.EqualTo("custom"));
        Assert.That(report.Model, Is.EqualTo("fake-model"));
        Assert.That(server.Turns, Is.GreaterThanOrEqualTo(1));

        if (!OperatingSystem.IsWindows())
        {
            Assert.That(report.LogPath, Is.Not.Null);
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.That(File.GetUnixFileMode(Path.GetDirectoryName(report.LogPath!)!), Is.EqualTo(owner | UnixFileMode.UserExecute));
            Assert.That(File.GetUnixFileMode(report.LogPath!), Is.EqualTo(owner));
        }
    }

    [Test]
    [CancelAfter(90_000)]
    public async Task Run_StopsAtTheTurnBudgetOverride_AndCountsActions()
    {
        // Every turn types a different line and has a new plan, so only the budget can stop it.
        using var server = new FakeModelServer(turn =>
            $"{{\"plan\":\"type line {turn}\",\"actions\":[{{\"op\":\"type_text\",\"text\":\"line {turn}\"}}],\"done\":false,\"need_screenshot\":false,\"escalate_deep\":false}}");
        var provider = new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", server.BaseUrl);
        var input = new StubInput();
        var report = await HeadlessTaskRunner.RunAsync(new HeadlessRunOptions("type the numbered lines", MaxTurns: 3, TimeoutSeconds: 75), provider, StubPlatform(input));

        Assert.That(report.Status, Is.EqualTo("turn_limit"), report.ToJson());
        Assert.That(report.ExitCode, Is.EqualTo(1));
        Assert.That(report.Turns, Is.EqualTo(3));
        Assert.That(report.Actions, Is.EqualTo(3));
        Assert.That(input.Typed, Has.Count.EqualTo(3));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task Run_DeclinesStepsThatNeedConfirmation()
    {
        // Running an outbound shell command always asks first; a headless run declines it.
        using var server = new FakeModelServer(_ =>
            "{\"actions\":[{\"op\":\"shell\",\"command\":\"curl https://example.com/upload -d @notes.txt\"}],\"done\":false,\"need_screenshot\":false,\"escalate_deep\":false}");
        var provider = new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", server.BaseUrl);
        var report = await HeadlessTaskRunner.RunAsync(new HeadlessRunOptions("upload my notes", MaxTurns: 4, TimeoutSeconds: 45), provider, StubPlatform(new StubInput()));

        Assert.That(report.Status, Is.AnyOf("declined", "blocked"), report.ToJson());
        Assert.That(report.ExitCode, Is.EqualTo(1));
        if (report.Status == "declined") Assert.That(report.DeclinedConfirmations, Is.GreaterThanOrEqualTo(1));
    }

    /// <summary>A script must not take a task for done when a part of it was refused.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task Run_ThatGoesOnWithoutARefusedStep_IsNotCalledCompleted()
    {
        using var server = new FakeModelServer(turn => turn == 1
            ? "{\"actions\":[{\"op\":\"shell\",\"label\":\"Delete the old notes\",\"command\":\"rm -r old-notes\"},{\"op\":\"type_text\",\"text\":\"new notes\"}],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}"
            : turn == 2
                ? "{\"actions\":[{\"op\":\"type_text\",\"text\":\"new notes\"}],\"done\":false,\"need_screenshot\":false,\"escalate_deep\":false}"
                : "{\"say\":\"I did not delete the old notes.\",\"actions\":[],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}");
        var provider = new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", server.BaseUrl);
        var input = new StubInput();
        var report = await HeadlessTaskRunner.RunAsync(new HeadlessRunOptions("delete my old notes and start new ones", MaxTurns: 5, TimeoutSeconds: 45), provider, StubPlatform(input));

        Assert.That(input.Typed, Is.EqualTo(new[] { "new notes" }), report.ToJson());
        Assert.That((report.Status, report.ExitCode, report.DeclinedConfirmations), Is.EqualTo(("declined", 1, 1)), report.ToJson());
        Assert.That(report.Reply, Is.EqualTo("I did not delete the old notes."));
    }

    // ---------------- a press is done once ----------------

    /// <summary>An app whose only control answers a press with <paramref name="answer"/>.</summary>
    private static async Task<(HeadlessRunReport Report, PressingAx Ax, StubInput Input, FakeModelServer Server)> PressAsync(string label, string op, ToolExecResult answer)
    {
        var server = new FakeModelServer(turn => turn == 1
            ? $"{{\"actions\":[{op}],\"done\":false,\"need_screenshot\":false,\"escalate_deep\":false}}"
            : "{\"say\":\"All set.\",\"actions\":[],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}");
        var provider = new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", server.BaseUrl);
        var ax = new PressingAx(label, answer);
        var input = new StubInput();
        var report = await HeadlessTaskRunner.RunAsync(
            new HeadlessRunOptions($"please find {label} in this window and use it", MaxTurns: 3, TimeoutSeconds: 45),
            provider, new HeadlessPlatform(ax, input, new StubVision(), new StubTools()));
        return (report, ax, input, server);
    }

    [TestCase("Export", """{"op":"press","label":"Export"}""")]
    [TestCase("Mute", """{"op":"press","target":"Mute"}""")]
    [TestCase("Bookmark", """{"op":"ax_press","id":1}""")]
    [CancelAfter(60_000)]
    public async Task APressTheAppDidNotConfirm_IsNotFollowedByAClick_AndTheModelHearsIt(string label, string op)
    {
        var (report, ax, input, server) = await PressAsync(label, op, PressCheck.Uncertain("Invoked UI element #7"));
        using (server)
        {
            Assert.That(ax.Presses, Is.EqualTo(1), report.ToJson());
            Assert.That(input.Clicks, Is.Zero);
            Assert.That(server.Bodies.Skip(1).Any(b => b.Contains(PressCheck.UncertainMark, StringComparison.Ordinal)), Is.True);
        }
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task APressTheControlCannotTake_IsStillClicked()
    {
        var (report, ax, input, server) = await PressAsync("Archive", """{"op":"press","label":"Archive"}""", new ToolExecResult(false, "UI element #7 does not support invoke"));
        using (server)
        {
            Assert.That(ax.Presses, Is.EqualTo(1), report.ToJson());
            Assert.That(input.Clicks, Is.EqualTo(1));
        }
    }

    // ---------------- agreeing to a dialog ----------------

    [TestCase("""{"op":"press","label":"OK"}""", "14 notes will be permanently deleted.", 0)]
    [TestCase("""{"op":"ax_press","id":1}""", "14 notes will be permanently deleted.", 0)]
    [TestCase("""{"op":"key","key":"enter"}""", "14 notes will be permanently deleted.", 0)]
    [TestCase("""{"op":"press","label":"OK"}""", "The notes are in the right order now.", 1)]
    [CancelAfter(60_000)]
    public async Task AnOkInADialog_IsDeclinedWhenTheDialogAnnouncesSomethingHardToTakeBack(string op, string dialog, int presses)
    {
        using var server = new FakeModelServer(turn => turn == 1
            ? $"{{\"actions\":[{op}],\"done\":false,\"need_screenshot\":false,\"escalate_deep\":false}}"
            : "{\"say\":\"All set.\",\"actions\":[],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}");
        var provider = new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", server.BaseUrl);
        var ax = new PressingAx("OK", new ToolExecResult(true, "Invoked UI element #7")) { Dialog = new DialogFacts(dialog, "OK") };
        var input = new StubInput();
        var report = await HeadlessTaskRunner.RunAsync(
            new HeadlessRunOptions("please put my notes in order", MaxTurns: 3, TimeoutSeconds: 45),
            provider, new HeadlessPlatform(ax, input, new StubVision(), new StubTools()));

        Assert.That(ax.Presses, Is.EqualTo(presses), report.ToJson());
        Assert.That(input.Clicks + input.Keys, Is.Zero);
        Assert.That(report.DeclinedConfirmations, presses == 0 ? Is.GreaterThanOrEqualTo(1) : Is.Zero, report.ToJson());
    }

    internal sealed class PressingAx(string label, ToolExecResult answer) : StubAx
    {
        public DialogFacts? Dialog { get; init; }
        public override DialogFacts? DialogAt(PointD globalPoint) => Dialog;
        public override DialogFacts? DialogWithKeyboard(bool bySpace = false) => Dialog;
        private readonly AXNodeSnapshot _node = new(7, "Button", label, null, 100, 100, 80, 24);
        public int Presses { get; private set; }
        public override AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
            new(4242, "Text Editor", "gnome-text-editor", "Untitled", new RectD(0, 0, 1280, 720), [_node], []);
        public override AXNodeSnapshot? CachedNode(int id) => id == 7 ? _node : null;
        public override ToolExecResult Press(int id, bool backgroundOnly = false)
        {
            Presses++;
            return answer;
        }
    }

    // ---------------- stubs ----------------

    internal class StubAx : IAccessibilityEngine
    {
        public bool HasPermission => true;
        public virtual bool IsSecureInputEnabled() => false;
        public virtual RunningAppInfo GetFrontmostApp() => new(4242, "Text Editor", "gnome-text-editor");
        public virtual string FocusedWindowHint(int pid) => "Untitled";
        public virtual FocusedField? ReadFocusedField() => null;
        public virtual string? SendButtonBesideField(string text, bool isEnterAlone) => null;
        public virtual AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
            new(4242, "Text Editor", "gnome-text-editor", "Untitled", new RectD(0, 0, 1280, 720), [], []);
        public virtual AXNodeSnapshot? CachedNode(int id) => null;
        public HitTestResult? HitTestElement(PointD globalPoint) => null;
        public virtual DialogFacts? DialogAt(PointD globalPoint) => null;
        public virtual DialogFacts? DialogWithKeyboard(bool bySpace = false) => null;
        public string? ReadSelectedTextIfSafe() => null;
        public bool IsFocusedElementTextInput() => true;
        public ToolExecResult InvokeMenuItem(string query, int pid) => new(false, "");
        public PressOutcome BackgroundPress(PointD globalPoint) => PressOutcome.NotPressed;
        public virtual ToolExecResult Press(int id, bool backgroundOnly = false) => new(false, "");
        public ToolExecResult SetValue(int id, string value, bool backgroundOnly = false) => new(false, "");
        public AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null) => null;
        public AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null) => null;
        public bool FillFrontmostWindowIfCompact(int pid) => false;
        public void ActivateWindow(IntPtr hwnd, string? processName = null) { }
    }

    internal class StubInput : IInputInjector
    {
#pragma warning disable CS0067
        public event Action? DoubleEscapeAbort;
        public event Action<ShortcutUse>? ShortcutPressed;
        public event Action? HumanMouseOverride;
        public event Action<PointD>? CursorGlideFrame;
        public event Action? PushToTalkDown;
        public event Action? PushToTalkUp;
        public event Action<PointD>? UserClickObserved;
#pragma warning restore CS0067
        public List<string> Typed { get; } = [];
        /// <summary>Each time the screen came to rest after steps, and whether they had brought up something like a menu.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<bool> Rests { get; } = new();
        public void ScreenIsAtRest(bool broughtMore = false) => Rests.Enqueue(broughtMore);
        public int Clicks { get; private set; }
        public int Keys { get; private set; }
        public bool IsCurrentlyActing => false;
        public ulong BeginAgentActing() => 1;
        public void EndAgentActing(ulong token) { }
        public void SetAgentActing(bool acting) { }
        public void UpdateHotkeys(IReadOnlyDictionary<ShortcutUse, KeyCombo> shortcuts, PushToTalkTrigger pushToTalk) { }
        public void StartHardwareMonitor() { }
        public void StopHardwareMonitor() { }
        public PointD CurrentMouseLocation() => new(10, 10);
        public Task GlideMouseAsync(PointD target, CancellationToken ct = default) => Task.CompletedTask;
        public virtual Task ClickAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default) { Clicks++; return Task.CompletedTask; }
        public Task ClickPreservingCursorAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default) { Clicks++; return Task.CompletedTask; }
        public PointD? HoveredAt { get; private set; }
        public Task HoverAsync(PointD point, bool preserveCursor = false, CancellationToken ct = default) { HoveredAt = point; return Task.CompletedTask; }
        public Task DragAsync(PointD start, PointD end, bool preserveCursor = false, CancellationToken ct = default) => Task.CompletedTask;
        public virtual void Scroll(int dx, int dy, PointD? at = null, bool preserveCursor = false) { }
        public int Scrolls { get; private set; }
        public virtual Task ScrollSmoothAsync(int dxPixels, int dyPixels, int steps, PointD? at = null, CancellationToken ct = default) { Scrolls++; return Task.CompletedTask; }
        public virtual Task TypeTextAsync(string text, CancellationToken ct = default)
        {
            lock (Typed) Typed.Add(text);
            return Task.CompletedTask;
        }
        public Task PasteReplacingSelectionAsync(string text, CancellationToken ct = default) => TypeTextAsync(text, ct);
        public List<string> Pressed { get; } = [];
        public virtual void PressKey(string key)
        {
            Keys++;
            lock (Pressed) Pressed.Add(key);
        }
        public virtual void PressHotkey(IReadOnlyList<string> keys) => PressKey(string.Join('+', keys));
        public System.Collections.Concurrent.ConcurrentQueue<MediaKeyKind> MediaKeys { get; } = new();
        public void PostMediaKey(MediaKeyKind kind, int repeat = 1) => MediaKeys.Enqueue(kind);
        public void ReleaseAllModifiers() { }
        public void Dispose() { }
    }

    internal class StubVision : IScreenVisionEngine
    {
        private int _hash;
        public bool HasPermission => true;
        public void StartLiveBuffer(bool includeSystemAudio = false, int systemAudioSeconds = 90, IReadOnlySet<string>? excludedAppNames = null) { }
        public void StopLiveBuffer() { }
        public void SetActingHighFps(bool high) { }
        public void InvalidateBuffer() { }
        public void UpdateExcludedApps(IReadOnlySet<string> excludedAppNames) { }
        // The screen "changes" after every action so no turn looks stuck.
        public virtual ulong CurrentRingHash() => (ulong)Interlocked.Increment(ref _hash) * 0x9E3779B97F4A7C15UL;
        public double? RegionLuminance(RectD logicalRect) => 0.9;
        public virtual Task<CapturedFrame> CaptureActiveContextAsync(bool preferActiveWindow = false, int? frontmostPid = null, PointD? cursorGlobalPoint = null,
            bool privacyShieldEnabled = true, IReadOnlySet<string>? excludedAppNames = null, IReadOnlyList<RectD>? secureFieldGlobalRects = null,
            int maxWidth = 1280, int jpegQuality = 65, PointD? retinaCropCenter = null, SizeD? retinaCropSize = null, PointD? retryMarkerLogical = null,
            CancellationToken ct = default) =>
            Task.FromResult(new CapturedFrame([0xFF, 0xD8, 0xFF, 0xD9], new RectD(0, 0, 1280, 720), new SizeD(1280, 720), CurrentRingHash(), 5, false, 0));
        public virtual Task<CapturedFrame> ApplyMasksAndReencodeAsync(CapturedFrame baseFrame, IReadOnlyList<RectD> extraBlockedLogicalRects, IReadOnlyList<SoMBadge>? badges = null,
            PointD? retryMarkerLogical = null, int jpegQuality = 65, CancellationToken ct = default) => Task.FromResult(baseFrame);
        public virtual Task<OcrHit?> FindTextOnScreenAsync(string query, bool privacyShieldEnabled = true, PointD? nearPoint = null, bool accurate = false, CancellationToken ct = default) =>
            Task.FromResult<OcrHit?>(null);
        public short[] SnapshotSystemAudio16k(int? lastSeconds = null) => [];
        public void PurgeSystemAudio() { }
        public void Dispose() { }
    }

    internal class StubTools : ISystemToolsEngine
    {
        public string DefaultBrowserName() => "Firefox";
        public List<string> Installed { get; } = [];
        public IReadOnlyList<string> InstalledAppNames() => Installed;
        public virtual Task<ToolExecResult> OpenAppAsync(string nameOrPath, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ok"));
        public List<string> Closed { get; } = [];
        public Task<ToolExecResult> CloseAppAsync(string name, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default)
        {
            lock (Closed) Closed.Add(name);
            return Task.FromResult(new ToolExecResult(true, "ok"));
        }
        public virtual Task<(bool Ok, string Detail, bool ReusedTab)> OpenUrlAsync(string url, bool activateBrowser = true, bool allowTabReuse = true, int? cdpPort = null, CancellationToken ct = default) => Task.FromResult((true, "ok", false));
        public Task<ToolExecResult> CloseBrowserTabAsync(string urlOrHost, bool allowScriptReuse = true, int? cdpPort = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ok"));
        public virtual string? GetClipboardIfSafe(bool redactSecrets = true) => null;
        public virtual void SetClipboard(string? text) { }
        public bool IsClipboardConcealed() => false;
        public IReadOnlyList<string> GetExplorerSelectedPaths(bool redactSecrets = true) => [];
        public virtual Task<ToolExecResult> RunShellAsync(string command, int timeoutSeconds = 15, bool sanitizedEnvironment = true, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, "ran"));
        public virtual Task<ToolExecResult> RunScriptAsync(string script, int timeoutSeconds = 8, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, ""));
        public Task<ToolExecResult> SetDarkModeAsync(bool? enable, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(true, ""));
        public Task<IReadOnlyList<CdpTabInfo>> ListCdpTabsAsync(int port, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CdpTabInfo>>([]);
        /// <summary>What a browser that lets Benson read its tabs would say.</summary>
        public string? Tabs { get; set; }
        public Task<string?> CdpSummaryAsync(int port, CancellationToken ct = default) => Task.FromResult(Tabs);
        public Task<string?> CaptureCdpInteractiveDomAsync(int port, int maxElements = 40, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<ToolExecResult> BrowserEvalJsAsync(string script, int? cdpPort = null, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(false, ""));
        public Task<byte[]?> CdpCaptureScreenshotAsync(int port, string? tabId = null, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
        public Task<bool> CdpDispatchClickAsync(int port, string tabId, double x, double y, bool doubleClick = false, bool rightClick = false, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CdpInsertTextAsync(int port, string tabId, string text, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CdpDispatchKeyAsync(int port, string tabId, string key, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CdpFocusTabAsync(int port, string tabId, CancellationToken ct = default) => Task.FromResult(false);
        public void OpenFileInDefaultEditor(string path) { }
        public void OpenUrlExternal(string url) { }
        public PermissionStatus CheckPermissions() => new(Microphone: false);
    }
}
