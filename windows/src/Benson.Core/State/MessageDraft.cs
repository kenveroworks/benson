namespace Benson.Core.State;

/// <summary>
/// The message on its card while the user changes it there. What is typed in the app stays as it was until they press Send.
/// </summary>
public sealed class MessageDraft
{
    private volatile string? _words;

    /// <summary>Null: it is only shown.</summary>
    public string? Words
    {
        get => _words;
        set
        {
            if (_words == value) return;
            _words = value;
            Changed?.Invoke();
        }
    }

    public bool IsOpen => _words is not null;

    /// <summary>Comes on the thread that changed it.</summary>
    public event Action? Changed;

    /// <summary>
    /// A field draws line breaks and spaces its own way. Only what is written counts. All of their line breaks gone is another
    /// message, though.
    /// </summary>
    public static bool IsSame(string written, string typed) =>
        Parts(written).SequenceEqual(Parts(typed), StringComparer.Ordinal) && (!HasLines(written) || HasLines(typed));

    private static bool HasLines(string text) => text.AsSpan().Trim().IndexOfAny('\r', '\n') >= 0;

    private static string[] Parts(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
