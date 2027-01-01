using Benson.Core.Audio;
using Microsoft.ML.OnnxRuntime;

namespace Benson.Windows.Audio;

/// <summary>
/// Silero, which tells speech from other sound, run with ONNX Runtime alone, for computers that refuse the speech library.
/// It goes by the same rules as that library.
/// </summary>
internal sealed class SileroNetwork : IHearsTalk
{
    private const int Rate = 16_000;
    private readonly InferenceSession _session;
    private readonly RunOptions _run = new();
    private readonly TalkRules _rules;
    private readonly float[] _sound, _first, _second;
    private readonly OrtValue _soundValue, _firstValue, _secondValue;

    public SileroNetwork(string model, int window, float threshold, float shortestSeconds, float mostInOneSeconds)
    {
        OnnxLibrary.ThrowIfMissing();
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        _session = new InferenceSession(model, options);
        _rules = new TalkRules(threshold, (long)(shortestSeconds * Rate), (long)(mostInOneSeconds * Rate), Rate);
        long[] size = [.. _session.InputMetadata["h"].Dimensions.Select(d => (long)Math.Max(1, d))];
        _sound = new float[window];
        _first = new float[size.Aggregate(1L, (a, b) => a * b)];
        _second = new float[_first.Length];
        _soundValue = OrtValue.CreateTensorValueFromMemory(_sound, [1, window]);
        _firstValue = OrtValue.CreateTensorValueFromMemory(_first, size);
        _secondValue = OrtValue.CreateTensorValueFromMemory(_second, size);
    }

    /// <summary>True while somebody speaks. Takes exactly one window of sound.</summary>
    public bool Hears(float[] window) => _rules.Next(Chance(window), window.Length);

    public void Reset()
    {
        Array.Clear(_first);
        Array.Clear(_second);
        _rules.Reset();
    }

    private float Chance(ReadOnlySpan<float> window)
    {
        window.CopyTo(_sound);
        using var said = _session.Run(_run, ["x", "h", "c"], [_soundValue, _firstValue, _secondValue], _session.OutputNames);
        said[1].GetTensorDataAsSpan<float>().CopyTo(_first);
        said[2].GetTensorDataAsSpan<float>().CopyTo(_second);
        return said[0].GetTensorDataAsSpan<float>()[0];
    }

    public void Dispose()
    {
        _soundValue.Dispose();
        _firstValue.Dispose();
        _secondValue.Dispose();
        _session.Dispose();
        _run.Dispose();
    }
}
