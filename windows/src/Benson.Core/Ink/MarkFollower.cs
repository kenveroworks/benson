using System.ComponentModel;
using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Ink;

/// <summary>A control or a piece of a page that Benson has marked.</summary>
public interface IMarkedThing
{
    /// <summary>Where it is now, and the part of its page that can be seen. No frame: it is no longer there.</summary>
    (RectD? Frame, RectD? View) Look();
}

/// <summary>How a mark has to move, and whether what it marks is scrolled out of sight.</summary>
public readonly record struct MarkMove(double Dx, double Dy, bool IsAway);

/// <summary>
/// Keeps marks (a circle, an arrow) on what they mark while the page is scrolled or the window moved. A picture that Benson
/// drew lies on the screen, not on a page: it stays.
/// </summary>
public sealed class MarkFollower
{
    private sealed class Mark(IMarkedThing thing, RectD from)
    {
        public readonly IMarkedThing Thing = thing;
        public readonly RectD From = from;
        public PointD Shift;
        public bool IsAway;
        public int Misses;
    }

    private readonly AppState _state;
    private readonly IAccessibilityEngine _ax;
    private readonly Action<Action> _onAppThread;
    private readonly TimeSpan _atRest, _moving;
    private int _runs;

    /// <param name="onAppThread">Where the drawings are changed, one change after the other.</param>
    public MarkFollower(AppState state, IAccessibilityEngine ax, Action<Action> onAppThread, TimeSpan? atRest = null, TimeSpan? moving = null)
    {
        (_state, _ax, _onAppThread) = (state, ax, onAppThread);
        (_atRest, _moving) = (atRest ?? TimeSpan.FromMilliseconds(120), moving ?? TimeSpan.FromMilliseconds(16));
        state.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.Drawings) && _state.Drawings.Any(item => item.IsOnTarget) && Interlocked.CompareExchange(ref _runs, 1, 0) == 0)
            _ = Task.Run(WatchAsync);
    }

    private async Task WatchAsync()
    {
        // Null: nothing was found under it, so it stays where it is.
        Dictionary<Guid, Mark?> marks = [];
        try
        {
            while (true)
            {
                var items = _state.Drawings.Where(item => item.IsOnTarget).ToList();
                if (items.Count == 0) return;
                foreach (var gone in marks.Keys.Except(items.Select(item => item.Id)).ToList()) marks.Remove(gone);
                foreach (var item in items.Where(item => !marks.ContainsKey(item.Id)))
                    marks[item.Id] = _ax.MarkedThingAt(SpotOf(item.Placed), _state.DrawingsOwnerPid) is { } thing && thing.Look().Frame is { IsEmpty: false } at ? new Mark(thing, at) : null;

                Dictionary<Guid, MarkMove> moves = [];
                HashSet<Guid> gones = [];
                foreach (var (id, mark) in marks)
                {
                    if (mark is null) continue;
                    var (frame, view) = mark.Thing.Look();
                    if (frame is not { IsEmpty: false } now)
                    {
                        // A long list takes away what is out of sight. One that never moved may only be slow to answer.
                        if (++mark.Misses == 3 && mark.Shift != PointD.Zero) gones.Add(id);
                        continue;
                    }
                    mark.Misses = 0;
                    var shift = Shift(mark.From, now);
                    double dx = shift.X - mark.Shift.X, dy = shift.Y - mark.Shift.Y;
                    bool isAway = shift != PointD.Zero && view is { IsEmpty: false } seen && !seen.Contains(mark.From.MidX + shift.X, mark.From.MidY + shift.Y);
                    if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5 && isAway == mark.IsAway) continue;
                    (mark.Shift, mark.IsAway) = (shift, isAway);
                    moves[id] = new(dx, dy, isAway);
                }
                if (gones.Count > 0) _onAppThread(() => _state.RemoveDrawings(gones));
                if (moves.Count > 0) _onAppThread(() => _state.MoveMarks(moves));
                await Task.Delay(moves.Count > 0 ? _moving : _atRest).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { _state.AppendLog($"Marks stay where they are: {ex.GetType().Name}"); }
        finally
        {
            Interlocked.Exchange(ref _runs, 0);
            // One that came in between.
            if (_state.Drawings.Any(item => item.IsOnTarget && !marks.ContainsKey(item.Id))) OnChanged(this, new(nameof(AppState.Drawings)));
        }
    }

    /// <summary>The point that a mark is about: an arrow's tip, the middle of anything else.</summary>
    public static PointD SpotOf(HUDDrawing item) =>
        item is { Kind: HUDDrawingKind.Arrow, EndX: { } x, EndY: { } y } ? new PointD(x, y) : Brain.DrawingsOnScreen.BoundsOf([item]).Center;

    /// <summary>At the edge of a page only the part in sight is told, so one side stands still there: the other one has moved.</summary>
    public static PointD Shift(RectD old, RectD now)
    {
        static double Further(double a, double b) => Math.Abs(a) >= Math.Abs(b) ? a : b;
        return new PointD(Further(now.X - old.X, now.X + now.Width - old.X - old.Width), Further(now.Y - old.Y, now.Y + now.Height - old.Y - old.Height));
    }
}
