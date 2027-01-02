namespace Benson.Core.State;

/// <summary>Benson is watching the user do a task: how many steps it has noted, and whether it looks away for the moment.</summary>
public sealed record ShowingSign(int Steps, bool IsPaused)
{
    /// <summary>What the bar says all the while.</summary>
    public string Text => IsPaused ? "Not watching" : Steps switch { 0 => "Watching you", 1 => "Watching, 1 step", _ => $"Watching, {Steps} steps" };
}

public sealed partial class AppState
{
    private ShowingSign? _showing;
    /// <summary>Null while Benson does not watch. The bar has a sign of its own as long as it does.</summary>
    public ShowingSign? Showing { get => _showing; set => SetField(ref _showing, value); }
}
