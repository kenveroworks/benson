namespace Benson.Core.Live;

/// <summary>Which pictures of the screen are worth sending: only those that show something new.</summary>
internal sealed class LiveEyes
{
    /// <summary>The least time between two looks. One more is taken when the user begins to speak.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    /// <summary>How small a picture is made to be compared.</summary>
    public const int Width = 64, Height = 40;
    /// <summary>Of 255. A blinking cursor or the clock stays below it at this size.</summary>
    private const int Differs = 7;

    private byte[]? _last;

    /// <param name="small">The picture in grey, <see cref="Width"/> by <see cref="Height"/>.</param>
    public bool IsNew(byte[] small)
    {
        var last = _last;
        _last = small;
        return last is null || last.Length != small.Length || last.Zip(small).Any(static p => Math.Abs(p.First - p.Second) > Differs);
    }
}
