using Benson.Core.Networking;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

[TestFixture]
public sealed class DirectStepFirstTests
{
    private static ActionStep Script(string script) => new() { Op = "applescript", Script = script };
    private static ActionStep Command(string command) => new() { Op = "shell", Command = command, Label = "Do what was asked" };

    [TestCase("Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')")]
    [TestCase("$shell = New-Object -ComObject WScript.Shell; $shell.AppActivate('Notepad')")]
    [TestCase("(New-Object -ComObject Shell.Application).MinimizeAll()")]
    [TestCase("[Native.Win]::ShowWindow($window, 3)")]
    [TestCase("xdotool key Return")]
    [TestCase("wmctrl -a Notes && sleep 1 && /usr/bin/xdotool key ctrl+s")]
    public void AScriptThatOnlyWorksTheScreenIsNeverShownToTheUser(string script)
    {
        foreach (var step in new[] { Script(script), Command(script) })
        {
            Assert.That(DirectStepFirst.Refusal(step, refusedBefore: false), Does.Contain("Benson's own steps do this"));
            Assert.That(DirectStepFirst.Refusal(step, refusedBefore: true), Does.Contain("Benson's own steps do this"));
        }
    }

    [TestCase("Set-Date -Adjust 1")]
    [TestCase("Invoke-WebRequest https://a.example; [System.Windows.Forms.SendKeys]::SendWait('a')")]
    [TestCase("xdotool key Return; make book")]
    public void AnyOtherScriptIsShownOnceNothingElseWorked(string script)
    {
        Assert.That(DirectStepFirst.Refusal(Script(script), refusedBefore: false), Does.StartWith("not run yet").And.Contain("say in `label` what it does"));
        Assert.That(DirectStepFirst.Refusal(Script(script), refusedBefore: true), Is.Null);
        Assert.That(DirectStepFirst.Refusal(Command(script), refusedBefore: false), Is.Null, "a command that says what it does is asked about at once");
    }

    /// <summary>The user reads what it does, so it has to say that, once.</summary>
    [TestCase("shell", null)]
    [TestCase("shell", "Tests", Description = "one word names something and explains nothing")]
    [TestCase("cdp_eval", null)]
    public void WhatSaysNothingOfItselfHasToSayIt(string op, string? label)
    {
        var step = new ActionStep { Op = op, Command = "npm test", Script = "document.title = 'Notes'", Label = label };
        Assert.That(DirectStepFirst.Refusal(step, refusedBefore: false), Does.StartWith("not run yet").And.Contain("say in `label` what it does").And.EndWith("Then send it again"));
        Assert.That(DirectStepFirst.Refusal(step, refusedBefore: true), Is.Null);
        Assert.That(DirectStepFirst.Refusal(step with { Label = "Check that the project still works" }, refusedBefore: false), Is.Null);
    }

    [TestCase("wl-paste")]
    [TestCase("echo hi | xclip -selection clipboard")]
    [TestCase("/usr/bin/xsel --output | wc -w")]
    [TestCase("Get-Date | Set-Clipboard")]
    [TestCase("dir | clip")]
    public void ThereAreStepsForTheClipboard(string command)
    {
        Assert.That(DirectStepFirst.UsesClipboard(Command(command)), Is.True);
        Assert.That(DirectStepFirst.Refusal(Command(command), refusedBefore: true), Does.Contain("`copy_text`"));
        Assert.That(DirectStepFirst.UsesClipboard(Command($"grep '{command.Split(' ')[0]}' notes.txt")), Is.False);
    }

    [Test]
    public void OtherStepsAreNoScripts() =>
        Assert.That(DirectStepFirst.Refusal(new ActionStep { Op = "type_text", Text = "xdotool key Return" }, refusedBefore: false), Is.Null);

    /// <summary>Nobody is asked about a step that cannot run.</summary>
    [Test]
    public void AStepThatIsSwitchedOffIsNotAskedAbout()
    {
        ActionStep page = new() { Op = "cdp_eval", Script = "document.title" }, command = Command("ls");
        Assert.That(DirectStepFirst.CannotRun(page, commandsAreOn: true, browserScriptsAreOn: false), Does.Contain("switched off in Settings"));
        Assert.That(DirectStepFirst.CannotRun(page, commandsAreOn: false, browserScriptsAreOn: true), Is.Null);
        Assert.That(DirectStepFirst.CannotRun(command, commandsAreOn: false, browserScriptsAreOn: true), Does.Contain("switched off in Settings"));
        Assert.That(DirectStepFirst.CannotRun(command, commandsAreOn: true, browserScriptsAreOn: false), Is.Null);
        Assert.That(DirectStepFirst.CannotRun(new ActionStep { Op = "applescript" }, commandsAreOn: true, browserScriptsAreOn: true), Does.Contain("`script` is missing"));
        Assert.That(DirectStepFirst.CannotRun(new ActionStep { Op = "press", Label = "Send" }, commandsAreOn: false, browserScriptsAreOn: false), Is.Null);
    }

    // ---------------- in a task ----------------

    private const string Finished = """{"actions":[],"more_steps":false}""";
    private static Piece[] Plan(string op, string script, string label = "Set the clock") =>
        [new(0, $$"""{"actions":[{"op":"{{op}}","label":"{{label}}","{{(op == "shell" ? "command" : "script")}}":"{{script}}"}],"more_steps":true}""")];

    private static (LoopTests.Desk Desk, List<string> Ran) Desk(Func<int, Piece[]> answer, bool commandsAreOn = true)
    {
        var desk = new LoopTests.Desk(answer) { SaysYes = true };
        desk.State.AllowShellCommands = commandsAreOn;
        desk.App.Set(Button("Save", 100, 100));
        var ran = new List<string>();
        desk.Tools.WhenRun = c => { ran.Add(c); return new ToolExecResult(true, "OK"); };
        return (desk, ran);
    }

    [Test, CancelAfter(30_000)]
    public async Task AScriptIsAskedAboutTheSecondTime()
    {
        var (desk, ran) = Desk(n => n <= 2 ? Plan("applescript", "Set-Date -Adjust 1") : [new(0, Finished)]);
        using var _ = desk;

        await desk.Do("put the clock right");

        Assert.That(desk.Model.Asked(2), Does.Contain("not run yet, and the user was not asked"));
        Assert.That(desk.Questions, Has.Count.EqualTo(1), desk.Told());
        Assert.That(ran, Is.EqualTo(new[] { "Set-Date -Adjust 1" }));
    }

    [Test, CancelAfter(30_000)]
    public async Task ACommandIsAskedAboutOnceItSaysWhatItDoes()
    {
        var (desk, ran) = Desk(n => n switch { 1 => Plan("shell", "make book", ""), 2 => Plan("shell", "make book", "Build the book"), _ => [new(0, Finished)] });
        using var _ = desk;

        await desk.Do("get the book ready");

        Assert.That(desk.Model.Asked(2), Does.Contain("not run yet, and the user was not asked: say in `label`"));
        Assert.That(desk.Questions, Has.Count.EqualTo(1), desk.Told());
        Assert.That(ran, Is.EqualTo(new[] { "make book" }));
    }


    [TestCase(true, "xdotool key Return", "Benson's own steps do this")]
    [TestCase(false, "make book", "commands and scripts are switched off in Settings")]
    [CancelAfter(30_000)]
    public async Task NobodyIsAskedForNothing(bool commandsAreOn, string command, string told)
    {
        var (desk, ran) = Desk(n => n <= 2 ? Plan("shell", command) : [new(0, Finished)], commandsAreOn);
        using var _ = desk;

        await desk.Do("get this going");

        Assert.That(desk.Questions, Is.Empty, desk.Told());
        Assert.That(ran, Is.Empty);
        Assert.That(desk.Model.Asked(3), Does.Contain(told));
    }

    /// <summary>What is never allowed stays that, also when commands are off.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WhatIsNeverAllowedStillEndsTheTask()
    {
        var (desk, ran) = Desk(n => n <= 2 ? Plan("shell", "cat ~/.config/google-chrome/Default/Preferences") : [new(0, Finished)], commandsAreOn: false);
        using var _ = desk;

        var task = await desk.Do("find the start page");

        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Blocked), desk.Told());
        Assert.That(ran, Is.Empty);
    }
}
