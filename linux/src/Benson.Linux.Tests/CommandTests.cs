using System.Diagnostics;
using Benson.Core.Brain;
using Benson.Linux.Platform.Tools;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>Commands of the model, run for real.</summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class CommandTests
{
    private const string Shell = "/bin/bash";

    private static Task<Benson.Core.Models.ToolExecResult> Run(string command, double seconds = 10, CancellationToken ct = default) =>
        CommandRun.RunAsync(ProcessRunner.ForCommand(Shell, command, null), TimeSpan.FromSeconds(seconds), ct);

    private static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.That(done(), Is.True, what);
    }

    [TestCase("echo hello; echo 'a \"b\" $HOME' | wc -c", true, "hello\n12")]
    [TestCase("true", true, "OK")]
    [TestCase("echo first; echo wrong >&2; exit 3", false, "first\nstderr: wrong")]
    [TestCase("exit 3", false, "it ended with exit code 3 and wrote nothing")]
    [TestCase("read -r answer; echo \"got '$answer'\"", true, "got ''")]
    [TestCase("python3 - <<'EOF'\nprint('é' * 3)\nEOF", true, "ééé")]
    public async Task ItSaysWhatACommandWrote(string command, bool ok, string written)
    {
        var result = await Run(command);
        Assert.That((result.Ok, result.Output), Is.EqualTo((ok, written)));
        Assert.That(result.StillRunning, Is.Null);
    }

    [Test]
    public async Task WhatACommandOpens_IsNotWaitedFor()
    {
        var clock = Stopwatch.StartNew();
        var result = await Run("sleep 30 & echo opened");
        Assert.That(result.Output, Is.EqualTo("opened"));
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(5000));
    }

    [Test]
    public async Task WhatACommandOpened_CanGoOnWriting_AlsoWhenBensonIsGone()
    {
        string file = Path.Combine(Path.GetTempPath(), $"benson-command-{Guid.NewGuid():N}");
        try
        {
            var start = ProcessRunner.ForCommand(Shell, $"(sleep 1; for i in 1 2 3; do echo late; echo late >&2; sleep 0.2; done; echo still here > {file}) & echo opened", null);
            (start.RedirectStandardOutput, start.RedirectStandardError, start.RedirectStandardInput) = (true, true, true);
            using (var shell = Process.Start(start)!)
            {
                Assert.That(await shell.StandardOutput.ReadLineAsync(), Is.EqualTo("opened"));
                await shell.WaitForExitAsync();
                // Nobody reads any more, as after the end of Benson.
                shell.StandardOutput.Close();
                shell.StandardError.Close();
            }
            await Until(() => File.Exists(file) && File.ReadAllText(file) == "still here\n", "it was ended by its own output");
        }
        finally { File.Delete(file); }
    }

    [Test]
    public async Task WhatTakesLong_GoesOn()
    {
        string mayEnd = Path.Combine(Path.GetTempPath(), $"benson-command-{Guid.NewGuid():N}");
        try
        {
            var result = await Run($"echo begun; until [ -e {mayEnd} ]; do sleep 0.05; done; echo ready", seconds: 0.5);
            Assert.That(result.Output, Is.EqualTo("begun"));
            File.WriteAllText(mayEnd, "");
            var end = await result.StillRunning!.End;
            Assert.That((end.Ok, end.Output), Is.EqualTo((true, "begun\nready")));
            Assert.That(result.StillRunning.SoFar(), Is.EqualTo("begun\nready"));
        }
        finally { File.Delete(mayEnd); }
    }

    [Test]
    public async Task StopEndsEverythingItStarted()
    {
        string file = Path.Combine(Path.GetTempPath(), $"benson-command-{Guid.NewGuid():N}");
        try
        {
            var result = await Run($"(while true; do echo x >> {file}; sleep 0.1; done); echo never", seconds: 0.5);
            result.StillRunning!.Stop();
            Assert.That((await result.StillRunning.End).Ok, Is.False);
            await Task.Delay(300);
            long size = new FileInfo(file).Length;
            await Task.Delay(500);
            Assert.That(new FileInfo(file).Length, Is.EqualTo(size));
        }
        finally { File.Delete(file); }
    }

    [TestCase("sleep 20", true)]
    [TestCase("sleep 1", false, Description = "what a command that has ended left open is the user's")]
    public async Task WhatHoldsItsProgramsTogetherEndsThemOnlyWhileItRuns(string command, bool endsAll)
    {
        int ended = 0;
        var result = await CommandRun.RunAsync(ProcessRunner.ForCommand(Shell, command, null), TimeSpan.FromSeconds(0.3), default, _ => () => ended++);
        if (!endsAll) await result.StillRunning!.End;
        result.StillRunning!.Stop();
        Assert.That(ended, Is.EqualTo(endsAll ? 1 : 0));
    }

    [Test]
    public async Task ACommandOfAStoppedTaskIsStopped()
    {
        using var stop = new CancellationTokenSource(300);
        var clock = Stopwatch.StartNew();
        var result = await Run("sleep 20; echo never", ct: stop.Token);
        Assert.That((result.Ok, result.Output), Is.EqualTo((false, "Command cancelled")));
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(5000));
    }

    [Test]
    public async Task ItStartsQuickly()
    {
        await Run("true");
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) await Run("true");
        TestContext.Out.WriteLine($"{clock.ElapsedMilliseconds / 20.0} ms for each command");
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(20 * 250));
    }
}
