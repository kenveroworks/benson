using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// The pointer belongs to the user. Benson takes it for a click and puts it back where it was. It stays where Benson left it
/// only while the next step needs it there, or when the user has moved it in the meantime.
/// </summary>
/// <param name="now">Where the pointer is. Null when that cannot be known: then it is never moved back.</param>
/// <param name="move">Puts it somewhere.</param>
public sealed class BorrowedPointer(Func<PointD?> now, Action<PointD> move)
{
    /// <summary>
    /// The pointer goes home once the screen shows what the click did. Where nobody looks, it goes after this long. Never right
    /// after the click: some apps (LibreOffice) ask where the pointer is only when they get round to the click, and a pointer
    /// that is home by then makes a drag of it.
    /// </summary>
    public const int LatestMs = 1_500;

    private readonly object _lock = new();
    private PointD? _home;
    private PointD _left;
    private int _turn;
    /// <summary>False while it has to stay where Benson left it.</summary>
    private bool _mayGo;

    /// <summary>Benson is about to move it. Still at the place where Benson left it, it goes back to the place before that.</summary>
    public void Take()
    {
        lock (_lock)
        {
            _turn++;
            _mayGo = false;
            var here = now();
            if (_home is null || !IsWhereItWasLeft(here)) _home = here;
        }
    }

    /// <summary>Benson has done its step at <paramref name="at"/>. The number is for <see cref="GiveBack"/>.</summary>
    /// <param name="stays">What is under it only shows while it is there.</param>
    public int Leave(PointD at, bool stays = false)
    {
        lock (_lock)
        {
            _left = at;
            _mayGo = !stays;
            return _turn;
        }
    }

    /// <summary>Puts it back, unless Benson has taken it again or the user has it.</summary>
    public void GiveBack(int number)
    {
        lock (_lock)
        {
            if (number != _turn || _home is not { } home) return;
            _home = null;
            if (IsWhereItWasLeft(now())) move(home);
        }
    }

    /// <summary>The screen has come to rest after Benson's last step.</summary>
    /// <param name="broughtMore">
    /// The step brought up something that may only be there while the pointer is over it. It stays until a step brings up
    /// nothing more, or until the task ends.
    /// </param>
    public void ScreenIsAtRest(bool broughtMore = false)
    {
        lock (_lock)
        {
            if (broughtMore) _turn++;
            else if (_mayGo) GiveBack(_turn);
        }
    }

    /// <summary>
    /// Benson has done its step at <paramref name="at"/>. The pointer goes back when the screen has come to rest, or a little
    /// later where nobody looks at the screen. Nothing waits for that.
    /// </summary>
    public void GiveBackSoon(PointD at)
    {
        int number = Leave(at);
        _ = Task.Run(async () =>
        {
            await Task.Delay(LatestMs).ConfigureAwait(false);
            try { GiveBack(number); } catch { }
        });
    }

    private bool IsWhereItWasLeft(PointD? here) => here is { } point && point.DistanceTo(_left) < 2;
}
