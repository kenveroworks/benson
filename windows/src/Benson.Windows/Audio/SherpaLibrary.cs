using System.IO;
using System.Runtime.InteropServices;
using Benson.Core.Audio;
using Benson.Core.Networking;
using SherpaOnnx;

namespace Benson.Windows.Audio;

/// <summary>Turns a whole recording into words.</summary>
internal interface IHearsWords : IDisposable
{
    HeardSpeech Hear(float[] samples);
}

/// <summary>Tells speech from other sound, one window after the other.</summary>
internal interface IHearsTalk : IDisposable
{
    bool Hears(float[] window);
    void Reset();
}

/// <summary>
/// The only place that creates the speech library's classes. Windows may refuse to load the library: Smart App Control
/// does, and so can a company's rules. Its C# classes then throw in their constructor and once more when .NET cleans them
/// up, and that second one ends the whole app. So here the library is tried first, and where it is refused Benson runs the
/// same networks without it.
/// </summary>
internal static class SherpaLibrary
{
    private static readonly string[] Needed =
    [
        "SherpaOnnxCreateVoiceActivityDetector", "SherpaOnnxDestroyVoiceActivityDetector",
        "SherpaOnnxCreateOfflineRecognizer", "SherpaOnnxDestroyOfflineRecognizer",
        "SherpaOnnxCreateSpeakerEmbeddingExtractor", "SherpaOnnxDestroySpeakerEmbeddingExtractor"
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

    public static IHearsTalk Talk(VadModelConfig config, float bufferSeconds) => Problem is null
        ? new LibraryTalk(new VoiceActivityDetector(config, bufferSeconds))
        : new SileroNetwork(config.SileroVad.Model, config.SileroVad.WindowSize, config.SileroVad.Threshold,
            config.SileroVad.MinSpeechDuration, config.SileroVad.MaxSpeechDuration);

    public static IHearsWords Words(OfflineRecognizerConfig config) => Problem is null
        ? new LibraryWords(new OfflineRecognizer(config))
        : new ParakeetNetwork(Path.GetDirectoryName(config.ModelConfig.Tokens)!, config.FeatConfig.FeatureDim, config.ModelConfig.NumThreads);

    /// <summary>Only the library can do this one.</summary>
    public static SpeakerEmbeddingExtractor Voices(SpeakerEmbeddingExtractorConfig config)
    {
        ThrowIfUnusable();
        return new SpeakerEmbeddingExtractor(config);
    }

    internal static HeardSpeech Heard(string? text, string[]? pieces, float[]? starts, float[]? lengths) => new(
        CloudSttClient.CleanCloudTranscript(text ?? string.Empty, string.Empty),
        RecognizedWord.FromTokens(pieces, starts, lengths));

    private sealed class LibraryTalk(VoiceActivityDetector library) : IHearsTalk
    {
        public bool Hears(float[] window)
        {
            library.AcceptWaveform(window);
            bool isSpeech = library.IsSpeechDetected();
            while (!library.IsEmpty()) library.Pop();
            return isSpeech;
        }

        public void Reset() => library.Reset();
        public void Dispose() => library.Dispose();
    }

    private sealed class LibraryWords(OfflineRecognizer library) : IHearsWords
    {
        public HeardSpeech Hear(float[] samples)
        {
            using var stream = library.CreateStream();
            stream.AcceptWaveform(16_000, samples);
            library.Decode(stream);
            var result = stream.Result;
            return Heard(result.Text, result.Tokens, result.Timestamps, RecognizedWord.LengthsFromJson(Json(stream)));
        }

        public void Dispose() => library.Dispose();

        /// <summary>
        /// The result as the library writes it. The package's own Durations (1.12.20) reads the wrong place in memory and
        /// gives nonsense; here they are right.
        /// </summary>
        private static string? Json(OfflineStream stream)
        {
            IntPtr json = SherpaOnnxGetOfflineStreamResultAsJson(stream.Handle);
            if (json == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUTF8(json); }
            finally { SherpaOnnxDestroyOfflineStreamResultJson(json); }
        }
    }

    [DllImport("sherpa-onnx-c-api")]
    private static extern IntPtr SherpaOnnxGetOfflineStreamResultAsJson(IntPtr stream);

    [DllImport("sherpa-onnx-c-api")]
    private static extern void SherpaOnnxDestroyOfflineStreamResultJson(IntPtr json);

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
