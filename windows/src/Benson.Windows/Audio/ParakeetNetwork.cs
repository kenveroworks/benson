using System.Globalization;
using System.IO;
using Benson.Core.Audio;
using Microsoft.ML.OnnxRuntime;

namespace Benson.Windows.Audio;

/// <summary>
/// NVIDIA's Parakeet TDT, run with ONNX Runtime alone, for computers that refuse the speech library. It reads the same
/// files and hears the same.
/// </summary>
internal sealed class ParakeetNetwork : IHearsWords
{
    private const int MostPerFrame = 10;
    private readonly InferenceSession _encoder, _decoder, _joiner;
    private readonly string[] _tokens;
    private readonly int _bands, _blank, _layers, _hidden;
    private readonly float _frame;
    private readonly RunOptions _run = new();

    public ParakeetNetwork(string folder, int bands, int threads)
    {
        OnnxLibrary.ThrowIfMissing();
        using var options = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        _encoder = new InferenceSession(Path.Combine(folder, "encoder.int8.onnx"), options);
        using var small = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        _decoder = new InferenceSession(Path.Combine(folder, "decoder.int8.onnx"), small);
        _joiner = new InferenceSession(Path.Combine(folder, "joiner.int8.onnx"), small);
        _bands = bands;
        _tokens = ReadTokens(Path.Combine(folder, "tokens.txt"));
        _blank = _tokens.Length - 1;
        var about = _encoder.ModelMetadata.CustomMetadataMap;
        _layers = int.Parse(about["pred_rnn_layers"], CultureInfo.InvariantCulture);
        _hidden = int.Parse(about["pred_hidden"], CultureInfo.InvariantCulture);
        _frame = int.Parse(about["subsampling_factor"], CultureInfo.InvariantCulture) / 100f;
    }

    public HeardSpeech Hear(float[] samples)
    {
        int frames = SpeechBands.FramesIn(samples.Length);
        if (frames < 2) return HeardSpeech.Nothing;
        using var bands = OrtValue.CreateTensorValueFromMemory(SpeechBands.Of(samples, _bands), [1, _bands, frames]);
        using var length = OrtValue.CreateTensorValueFromMemory(new long[] { frames }, [1]);
        using var encoded = _encoder.Run(_run, _encoder.InputNames, [bands, length], _encoder.OutputNames);
        var shape = encoded[0].GetTensorTypeAndShape().Shape;
        int size = (int)shape[1], steps = (int)shape[2];
        var sound = encoded[0].GetTensorDataAsSpan<float>();

        var tokens = new List<string>();
        var starts = new List<float>();
        var lengths = new List<float>();
        float[] now = new float[size];
        using var frame = OrtValue.CreateTensorValueFromMemory(now, [1, size, 1]);
        int[] word = [_blank];
        using var target = OrtValue.CreateTensorValueFromMemory(word, [1, 1]);
        using var one = OrtValue.CreateTensorValueFromMemory(new[] { 1 }, [1]);
        float[] zero1 = new float[_layers * _hidden], zero2 = new float[_layers * _hidden];
        using var begin1 = OrtValue.CreateTensorValueFromMemory(zero1, [_layers, 1, _hidden]);
        using var begin2 = OrtValue.CreateTensorValueFromMemory(zero2, [_layers, 1, _hidden]);
        var said = _decoder.Run(_run, _decoder.InputNames, [target, one, begin1, begin2], _decoder.OutputNames);
        try
        {
            for (int t = 0, here = 0; t < steps;)
            {
                for (int i = 0; i < size; i++) now[i] = sound[i * steps + t];
                int token, skip;
                using (var scores = _joiner.Run(_run, _joiner.InputNames, [frame, said[0]], _joiner.OutputNames))
                {
                    var score = scores[0].GetTensorDataAsSpan<float>();
                    token = Highest(score[.._tokens.Length]);
                    skip = Highest(score[_tokens.Length..]);
                }
                if (token != _blank)
                {
                    tokens.Add(_tokens[token]);
                    starts.Add(t * _frame);
                    lengths.Add(skip * _frame);
                    word[0] = token;
                    var next = _decoder.Run(_run, _decoder.InputNames, [target, one, said[2], said[3]], _decoder.OutputNames);
                    said.Dispose();
                    said = next;
                    here++;
                }
                if (skip > 0) (t, here) = (t + skip, 0);
                else if (token == _blank || here >= MostPerFrame) (t, here) = (t + 1, 0);
            }
        }
        finally { said.Dispose(); }
        return SherpaLibrary.Heard(string.Concat(tokens), [.. tokens], [.. starts], [.. lengths]);
    }

    private static int Highest(ReadOnlySpan<float> values)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++) if (values[i] > values[best]) best = i;
        return best;
    }

    /// <summary>One piece a line, then its number. "▁" stands for the space before a word.</summary>
    private static string[] ReadTokens(string path)
    {
        var rows = File.ReadLines(path).Where(l => l.Length > 0).Select(l => l.LastIndexOf(' ') is var at ? (Piece: l[..at], Number: int.Parse(l[(at + 1)..], CultureInfo.InvariantCulture)) : default).ToList();
        var all = new string[rows.Max(r => r.Number) + 1];
        foreach (var (piece, number) in rows) all[number] = piece.Replace('\u2581', ' ');
        return all;
    }

    public void Dispose()
    {
        _encoder.Dispose();
        _decoder.Dispose();
        _joiner.Dispose();
        _run.Dispose();
    }
}
