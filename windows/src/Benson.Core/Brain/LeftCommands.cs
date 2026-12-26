using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// The commands that had not ended when it was time to look again: an installation, a server, a program with a window.
/// They go on by themselves, and the model hears how each of them ended as soon as it has.
/// </summary>
public sealed class LeftCommands
{
    private const int Most = 6, MostWritten = 300;

    private sealed record Left(string Name, RunningCommand Command, Guid Task, bool HasWindow, long Since)
    {
        public long Seconds => (Environment.TickCount64 - Since) / 1000;
    }

    private readonly List<Left> _left = [];

    /// <param name="ranMs">How long it had been running by then.</param>
    public void Add(string name, RunningCommand command, Guid task, bool hasWindow, int ranMs)
    {
        lock (_left)
        {
            _left.Add(new Left(name, command, task, hasWindow, Environment.TickCount64 - ranMs));
            if (_left.Count > Most) _left.RemoveAt(0);
        }
    }

    /// <summary>What a pause in this task waits for. Null when nothing goes on that will end by itself.</summary>
    public Task? EndOfOne(Guid task)
    {
        lock (_left) return _left.Where(l => l.Task == task && !l.HasWindow).Select(l => (Task)l.Command.End).ToList() is { Count: > 0 } ends ? Task.WhenAny(ends) : null;
    }

    /// <summary>One line for each that has ended. It is told once.</summary>
    public List<string> TakeEnded()
    {
        lock (_left)
        {
            var ended = _left.Where(l => l.Command.End.IsCompleted).ToList();
            _left.RemoveAll(ended.Contains);
            return [.. ended.Where(l => l.Command.End.IsCompletedSuccessfully).Select(l => BatchExecutionPolicy.ResultLine(l.Name, $"it has ended, after {l.Seconds} s: {l.Command.End.Result.Output}", !l.Command.End.Result.Ok))];
        }
    }

    /// <summary>One line for each that goes on. A program whose window is open can be seen.</summary>
    public List<string> GoingOn()
    {
        lock (_left) return [.. _left.Where(l => !l.HasWindow && !l.Command.End.IsCompleted).Select(l => $"{l.Name}: still running after {l.Seconds} s.{Written(l.Command)}")];
    }

    /// <summary>The end of what it has written so far, for the model.</summary>
    public static string Written(RunningCommand command)
    {
        string all = command.SoFar();
        if (all.Length == 0) return " It has written nothing yet";
        return $" Written so far: {(all.Length <= MostWritten ? all : "… " + all[^MostWritten..])}";
    }

    public void StopOf(Guid task)
    {
        List<Left> stopped;
        lock (_left)
        {
            stopped = [.. _left.Where(l => l.Task == task)];
            _left.RemoveAll(l => l.Task == task);
        }
        foreach (var l in stopped) l.Command.Stop();
    }
}
