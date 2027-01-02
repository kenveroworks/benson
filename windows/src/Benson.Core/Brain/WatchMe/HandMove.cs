using Benson.Core.Models;

namespace Benson.Core.Brain;

public enum HandMoveKind { Press, RightPress, Drag, Typed, Keys, Scroll }

/// <summary>
/// Something a person did with the mouse or the keyboard while they show Benson a task. Which letter was typed is never in it:
/// a key that writes something only comes as <see cref="HandMoveKind.Typed"/>.
/// </summary>
/// <param name="Time">In the time of <see cref="Environment.TickCount64"/>.</param>
/// <param name="At">Where the mouse was, or where it began to drag.</param>
/// <param name="To">Where it let go.</param>
/// <param name="Keys">A key or a shortcut that writes nothing: "enter", or "ctrl" and "t".</param>
/// <param name="Turns">How far the wheel was turned, up is positive.</param>
public sealed record HandMove(HandMoveKind Kind, long Time, PointD At = default, PointD To = default, IReadOnlyList<string>? Keys = null, int Turns = 0)
{
    /// <summary>A mouse button that was let go this far away has dragged something.</summary>
    public const double DragPixels = 12;

    private static readonly HashSet<string> Named =
    [
        "enter", "tab", "escape", "up", "down", "left", "right", "home", "end", "pageup", "pagedown", "delete", "insert"
    ];

    /// <summary>What a key that went down stands for. Null for one that says nothing by itself, such as Shift.</summary>
    /// <param name="name">Its name, or for a key that writes something what is on it, in small letters.</param>
    /// <param name="writes">It writes something, or takes away what was written.</param>
    /// <param name="command">The keys held with it that make it a shortcut ("ctrl", "alt", "win"), without Shift.</param>
    public static HandMove? OfKey(string? name, bool writes, IReadOnlyList<string> command, bool shift, long time)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (writes && command.Count == 0) return new(HandMoveKind.Typed, time);
        bool isFunction = name.Length is 2 or 3 && name[0] == 'f' && name.Skip(1).All(char.IsAsciiDigit);
        if (!writes && !Named.Contains(name) && !isFunction) return null;
        List<string> keys = [.. command];
        if (shift) keys.Add("shift");
        keys.Add(name);
        return new(HandMoveKind.Keys, time, Keys: keys);
    }
}

/// <summary>Turns what a system tells of the mouse into moves: a button that was let go somewhere else has dragged.</summary>
public sealed class HandTeller(Action<HandMove> tell)
{
    private PointD? _from;

    public void Tell(HandMove? move)
    {
        if (move is not null) tell(move);
    }

    public void Down(PointD at, bool isRight, long time)
    {
        _from = isRight ? null : at;
        tell(new(isRight ? HandMoveKind.RightPress : HandMoveKind.Press, time, at));
    }

    public void Up(PointD at, long time)
    {
        if (_from is { } from && at.DistanceTo(from) > HandMove.DragPixels) tell(new(HandMoveKind.Drag, time, from, at));
        _from = null;
    }

    public void Wheel(int turns, long time)
    {
        if (turns != 0) tell(new(HandMoveKind.Scroll, time, Turns: turns));
    }
}
