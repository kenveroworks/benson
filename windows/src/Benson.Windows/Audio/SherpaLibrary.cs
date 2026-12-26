using System.Runtime.InteropServices;
using SherpaOnnx;

namespace Benson.Windows.Audio;

/// <summary>
/// The only place that creates the speech library's classes. Windows may refuse to load the library: Smart App Control
/// does, and so can a company's rules. Its C# classes then throw in their constructor and once more when .NET cleans them
/// up, and that second one ends the whole app. So here the library is tried first.
/// </summary>
internal static class SherpaLibrary
{
    private static readonly string[] Needed =
    [
        "SherpaOnnxCreateVoiceActivityDetector", "SherpaOnnxDestroyVoiceActivityDetector",
        "SherpaOnnxCreateOfflineRecognizer", "SherpaOnnxDestroyOfflineRecognizer"
    ];

    private static readonly Lazy<string?> Answer = new(Load);

    /// <summary>For tests: a library that cannot be used, for the calls that come from the test.</summary>
    internal static readonly AsyncLocal<string?> Pretended = new();

    /// <summary>Why the library cannot be used, in one line, or null when it can. The system is asked only once, since
    /// Windows may show a message of its own each time it blocks a file.</summary>
    public static string? Problem => Pretended.Value ?? Answer.Value;

    /// <summary>What Settings says about it, or null when all is well.</summary>
    public static string? Note => Problem is null ? null
        : OperatingSystem.IsWindows()
            ? "The voice pack cannot load on this PC. Windows may be blocking it. Benson listens with its smaller speech engine instead."
            : "The voice pack cannot load on this computer. Benson listens with its smaller speech engine instead.";

    public static VoiceActivityDetector Detector(VadModelConfig config, float bufferSeconds)
    {
        ThrowIfUnusable();
        return new VoiceActivityDetector(config, bufferSeconds);
    }

    public static OfflineRecognizer Recognizer(OfflineRecognizerConfig config)
    {
        ThrowIfUnusable();
        return new OfflineRecognizer(config);
    }

    private static void ThrowIfUnusable()
    {
        if (Problem is { } problem) throw new DllNotFoundException(problem);
    }

    private static string? Load()
    {
        try
        {
            // Looked for in the same places as when the classes call it, also inside the single file that Benson ships as.
            // It stays loaded.
            IntPtr library = NativeLibrary.Load("sherpa-onnx-c-api", typeof(VoiceActivityDetector).Assembly, null);
            string? missing = Needed.FirstOrDefault(name => !NativeLibrary.TryGetExport(library, name, out _));
            return missing is null ? null : $"The speech library has no {missing}.";
        }
        catch (Exception e)
        {
            return e.Message.Split('\n', 2)[0].Trim();
        }
    }
}
