namespace Benson.Core.Images;

/// <summary>The picture on the user's desktop.</summary>
public interface IWallpaper
{
    /// <summary>The one they have now, as a PNG or JPEG no larger than <see cref="LongestSide"/>. Null when the system does not tell.</summary>
    Task<byte[]?> NowAsync(CancellationToken ct);

    /// <summary>On every display. The desktop goes on using the file itself. False when the system refuses it.</summary>
    bool Put(string file);

    /// <summary>As large as an image model looks at it.</summary>
    const int LongestSide = 2048;
}
