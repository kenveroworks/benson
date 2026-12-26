using System.Globalization;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>How large the picture of the screen is that goes to the model, and what it costs.</summary>
public static class ScreenshotPolicy
{
    /// <summary>Longest side of a picture that Anthropic's high-resolution tier takes.</summary>
    public const int HighResMaxLongEdge = 2576;

    /// <summary>Wide enough when the app lists its controls: the model goes by their names, and the picture shows where they are.</summary>
    public const int StandardWidth = 1280;

    /// <summary>
    /// When the picture is all there is to go by. Of the small targets in the test, 72 in 100 were hit at this width and 56
    /// at the other, for about 0.1 s more.
    /// </summary>
    public const int SharpWidth = 1920;

    /// <summary>JPEG quality (1-100) for standard and high-resolution screenshot tiers.</summary>
    public const int StandardJpegQuality = 65;
    public const int HighResJpegQuality = 80;

    /// <summary>Fractional JPEG quality (0.0-1.0) matching cross-platform encoder formulas.</summary>
    public const double StandardJpegQualityFraction = 0.65;
    public const double HighResJpegQualityFraction = 0.80;

    private static readonly string[] HighResTierFamilies =
    [
        "haiku-5", "sonnet-5", "opus-5", "fable-5", "mythos-5",
        "opus-4-7", "opus-4.7", "opus-4-8", "opus-4.8"
    ];

    /// <summary>
    /// Models on the high-resolution image tier (Claude Opus 4.7 and Claude 5 families).
    /// </summary>
    public static bool SupportsHighResTier(string? modelId)
    {
        var m = (modelId ?? string.Empty).ToLowerInvariant();
        foreach (var fam in HighResTierFamilies)
        {
            if (m.Contains(fam, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <param name="goesByPicture">The list of controls is missing or thin, the last click missed, or the model asked for a closer look.</param>
    public static int WidthFor(bool goesByPicture, string? modelId) =>
        goesByPicture && SupportsHighResTier(modelId) ? SharpWidth : StandardWidth;

    /// <summary>
    /// Anthropic's visual-token count for an image: one token per 28x28 pixel patch, rounded up per side.
    /// </summary>
    public static int EstimatedImageTokens(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return 0;
        int cols = (int)Math.Ceiling(width / 28.0);
        int rows = (int)Math.Ceiling(height / 28.0);
        return cols * rows;
    }

    /// <summary>
    /// Estimated base64 upload payload size in bytes for a JPEG byte length.
    /// </summary>
    public static int EstimatedBase64UploadBytes(int jpegBytes)
    {
        if (jpegBytes <= 0)
            return 0;
        return ((jpegBytes + 2) / 3) * 4;
    }

    /// <summary>
    /// One log line per attached screenshot so sizes, timings, and image tokens can be compared across settings.
    /// </summary>
    public static string MetricsLine(
        int width,
        int height,
        int bytes,
        int captureMs,
        double? encodeMs,
        bool highRes,
        bool reused)
    {
        int tokens = EstimatedImageTokens(width, height);
        string kb = Math.Round(bytes / 1024.0, MidpointRounding.AwayFromZero).ToString("F0", CultureInfo.InvariantCulture);
        string encode = encodeMs.HasValue
            ? $"encode {Math.Round(encodeMs.Value, MidpointRounding.AwayFromZero).ToString("F0", CultureInfo.InvariantCulture)} ms"
            : "encode cached";
        string source = reused ? "reused" : $"capture {captureMs} ms";
        string highResSuffix = highRes ? ", high-res" : string.Empty;
        return $"Screenshot {width}x{height} px, {source}, {encode}, {kb} KB, about {tokens} image tokens{highResSuffix}";
    }
}
