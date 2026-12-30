namespace Benson.Core.State;

/// <summary>
/// Whether the mouse holds a reply on the screen. It does once it is moved onto it. A mouse that lay there already when the
/// reply came up says nothing about whether somebody reads it.
/// </summary>
public sealed class ReplyHold
{
    private const double Bump = 4;
    private (double X, double Y)? _enteredAt;

    public bool IsHolding { get; private set; }

    public void Entered(double x, double y) => (_enteredAt, IsHolding) = ((x, y), false);

    /// <summary>In pixels of the screen, as the card itself may grow under the mouse.</summary>
    public bool Moved(double x, double y)
    {
        var from = _enteredAt ??= (x, y);
        return IsHolding |= Math.Sqrt((x - from.X) * (x - from.X) + (y - from.Y) * (y - from.Y)) > Bump;
    }

    public void Left() => (_enteredAt, IsHolding) = (null, false);
}
