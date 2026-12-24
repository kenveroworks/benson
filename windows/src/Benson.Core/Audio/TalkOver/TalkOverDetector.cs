using System.Numerics;
using System.Text.Json;

namespace Benson.Core.Audio.TalkOver;

/// <summary>
/// Tells a person from what is left of Benson's own voice. It looks at what <see cref="EchoPathFilter"/> made of each
/// 16 ms block: how much of the microphone Benson's voice explains, frequency band by frequency band, and what is left.
/// Out come how likely somebody is speaking, and how much of each band to keep so that mostly the person remains.
///
/// A small recurrent network learned both from speech-like sound made by code: nobody's voice is in it. The numbers are
/// the Mac app's too: Resources/Shared/talk-over.json.
/// </summary>
internal sealed class TalkOverDetector
{
    public const int Bands = 32;
    public const int Inputs = Bands * 5 + 4;
    private const int Smoothing = 6;

    /// <summary>Edges of the bands in bins of 31.25 Hz: 60 Hz to 7.5 kHz.</summary>
    public static readonly int[] Edges =
    [
        2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 23, 26, 29, 32, 36, 40, 45, 50, 56, 62, 69, 77, 86, 96, 107, 119, 132, 147, 163, 181, 200, 220, 240
    ];

    /// <summary>
    /// Score, over the last 100 ms: above 0, more likely than not that somebody speaks. Gains: how much of each band to
    /// keep, 0 to 1, of the block <see cref="Weights.Ahead"/> before this one.
    /// </summary>
    public readonly record struct Result(float Score, float[] Gains);

    public sealed class Weights
    {
        public const string FileName = "talk-over.json";
        public int Middle, Memory, Ahead;
        public float[] InWeights = [], InBias = [], GateInput = [], GateMemory = [], GateInputBias = [], GateMemoryBias = [];
        public float[] ScoreWeights = [], ScoreBias = [], GainWeights = [], GainBias = [];

        private static readonly Lazy<Weights?> Embedded = new(() =>
        {
            using var stream = typeof(Weights).Assembly.GetManifestResourceStream("Benson.Shared." + FileName);
            if (stream is null) return null;
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return Read(bytes.ToArray());
        });

        /// <summary>The numbers that come with the app. Null when they are missing: Benson then stays deaf while it speaks.</summary>
        public static Weights? Bundled => Embedded.Value;

        /// <summary>Null for a file with the wrong shape.</summary>
        public static Weights? Read(byte[] json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.GetProperty("bands").GetInt32() != Bands) return null;
                var w = new Weights
                {
                    Middle = root.GetProperty("middle").GetInt32(), Memory = root.GetProperty("memory").GetInt32(), Ahead = root.GetProperty("ahead").GetInt32()
                };
                if (w.Ahead is < 0 or > 8 || w.Middle < 1 || w.Memory < 1) return null;
                var arrays = root.GetProperty("arrays");
                int n = w.Middle, k = w.Memory;
                w.InWeights = Array(arrays, "inWeights", n * Inputs);
                w.InBias = Array(arrays, "inBias", n);
                w.GateInput = Array(arrays, "gateInput", 3 * k * n);
                w.GateMemory = Array(arrays, "gateMemory", 3 * k * k);
                w.GateInputBias = Array(arrays, "gateInputBias", 3 * k);
                w.GateMemoryBias = Array(arrays, "gateMemoryBias", 3 * k);
                w.ScoreWeights = Array(arrays, "scoreWeights", k);
                w.ScoreBias = Array(arrays, "scoreBias", 1);
                w.GainWeights = Array(arrays, "gainWeights", Bands * k);
                w.GainBias = Array(arrays, "gainBias", Bands);
                return w;
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or InvalidDataException)
            {
                return null;
            }
        }

        private static float[] Array(JsonElement arrays, string name, int count)
        {
            var item = arrays.GetProperty(name);
            float scale = item.GetProperty("scale").GetSingle();
            byte[] bytes = item.GetProperty("values").GetBytesFromBase64();
            if (bytes.Length != 2 * count) throw new InvalidDataException(name);
            var values = new float[count];
            for (int i = 0; i < count; i++) values[i] = (short)(bytes[2 * i] | bytes[2 * i + 1] << 8) * scale;
            return values;
        }
    }

    private readonly Weights _w;
    private readonly float[] _state, _next, _z, _a, _b;
    private readonly float[] _lastEcho = new float[Bands], _quiet = new float[Bands], _recent = new float[Smoothing];
    private readonly float[] _x = new float[Inputs];
    private readonly float[] _m = new float[Bands], _e = new float[Bands], _h = new float[Bands], _missed = new float[Bands];
    private int _blocks;

    public TalkOverDetector(Weights weights)
    {
        _w = weights;
        _state = new float[weights.Memory];
        _next = new float[weights.Memory];
        _z = new float[weights.Middle];
        _a = new float[3 * weights.Memory];
        _b = new float[3 * weights.Memory];
    }

    /// <summary>
    /// One block. <paramref name="mic"/> is the power of the raw microphone per bin, <paramref name="learned"/> how many
    /// samples of Benson's voice the filter has learned from.
    /// </summary>
    public Result Judge(float[] mic, EchoPathFilter.Result block, int learned)
    {
        Levels(mic, _m);
        Levels(block.CleanPower, _e);
        Levels(block.EchoPower, _h);
        Levels(block.MissedPower, _missed);
        const int n = 5 * Bands;
        for (int i = 0; i < Bands; i++)
        {
            // Echo that lingers in the room, and what is there in the quiet moments.
            _lastEcho[i] = _blocks == 0 ? _h[i] : Math.Max(_h[i], _lastEcho[i] - 0.065f);
            _quiet[i] = _blocks == 0 ? _e[i] : Math.Min(_e[i], _quiet[i] + 0.004f);
            _x[i] = _e[i] - _m[i];
            _x[Bands + i] = _e[i] - _lastEcho[i];
            _x[2 * Bands + i] = _h[i] - _m[i];
            _x[3 * Bands + i] = _missed[i] - _e[i];
            _x[4 * Bands + i] = _e[i] - _quiet[i] - 1;
        }
        for (int i = 0; i < n; i++) _x[i] = Math.Clamp(_x[i] * 0.7f, -4, 4);
        // How far the filter has got, and how loud everything is.
        _x[n] = 2 * Math.Min(1, learned / 48_000f) - 1;
        _x[n + 1] = Loudness(mic);
        _x[n + 2] = Loudness(block.CleanPower);
        _x[n + 3] = Loudness(block.EchoPower);

        Step();
        _recent[_blocks % Smoothing] = Dot(_w.ScoreWeights, 0, _state) + _w.ScoreBias[0];
        _blocks++;
        var gains = new float[Bands];
        for (int i = 0; i < Bands; i++) gains[i] = Squash(Dot(_w.GainWeights, i * _w.Memory, _state) + _w.GainBias[i]);
        return new Result(_recent.Sum() / Smoothing, gains);
    }

    private static float Loudness(float[] power)
    {
        float sum = 0;
        for (int i = Edges[0]; i < Edges[Bands]; i++) sum += power[i];
        return Math.Clamp(0.7f * MathF.Log10(sum + 1e-6f), -4, 4);
    }

    private static void Levels(float[] power, float[] output)
    {
        for (int b = 0; b < Bands; b++)
        {
            float sum = 0;
            for (int i = Edges[b]; i < Edges[b + 1]; i++) sum += power[i];
            output[b] = MathF.Log10(sum / (Edges[b + 1] - Edges[b]) + 1e-8f);
        }
    }

    /// <summary>One step of the network: a layer, then a gated recurrent unit.</summary>
    private void Step()
    {
        int k = _w.Memory;
        for (int i = 0; i < _z.Length; i++) _z[i] = MathF.Tanh(Dot(_w.InWeights, i * Inputs, _x) + _w.InBias[i]);
        for (int i = 0; i < 3 * k; i++)
        {
            _a[i] = Dot(_w.GateInput, i * _z.Length, _z) + _w.GateInputBias[i];
            _b[i] = Dot(_w.GateMemory, i * k, _state) + _w.GateMemoryBias[i];
        }
        for (int i = 0; i < k; i++)
        {
            float reset = Squash(_a[i] + _b[i]), keep = Squash(_a[k + i] + _b[k + i]);
            _next[i] = (1 - keep) * MathF.Tanh(_a[2 * k + i] + reset * _b[2 * k + i]) + keep * _state[i];
        }
        _next.CopyTo(_state, 0);
    }

    private static float Squash(float v) => 1 / (1 + MathF.Exp(-v));

    /// <summary>One row of a matrix, from <paramref name="at"/> on, times a vector.</summary>
    private static float Dot(float[] matrix, int at, float[] v)
    {
        var sum = Vector<float>.Zero;
        int i = 0;
        for (; i <= v.Length - Vector<float>.Count; i += Vector<float>.Count) sum += new Vector<float>(matrix, at + i) * new Vector<float>(v, i);
        float total = Vector.Sum(sum);
        for (; i < v.Length; i++) total += matrix[at + i] * v[i];
        return total;
    }
}

/// <summary>Turns down the bands <see cref="TalkOverDetector"/> says are Benson's. The result runs one block (16 ms) behind.</summary>
internal sealed class TalkOverMask
{
    private const int N = EchoPathFilter.Block;
    private static readonly float[] Window = Enumerable.Range(0, EchoPathFilter.Size).Select(i => MathF.Sin(MathF.PI * (i + 0.5f) / EchoPathFilter.Size)).ToArray();
    /// <summary>For each bin, the band below its place, and how far it is on the way to the next one.</summary>
    private static readonly (int Band, float Part)[] Places = MakePlaces();

    private readonly float[] _before = new float[N], _overlap = new float[N];

    private static (int, float)[] MakePlaces()
    {
        int[] e = TalkOverDetector.Edges;
        const int last = TalkOverDetector.Bands - 1;
        float[] middle = Enumerable.Range(0, last + 1).Select(b => (e[b] + e[b + 1] - 1) / 2f).ToArray();
        return Enumerable.Range(0, EchoPathFilter.Bins).Select(bin =>
        {
            int next = System.Array.FindIndex(middle, m => m > bin);
            if (next < 0) return (last, 0f);
            return next == 0 ? (0, 0f) : (next - 1, (bin - middle[next - 1]) / (middle[next] - middle[next - 1]));
        }).ToArray();
    }

    public float[] Apply(float[] gains, float[] clean)
    {
        var frame = new float[EchoPathFilter.Size];
        for (int i = 0; i < N; i++)
        {
            frame[i] = _before[i] * Window[i];
            frame[N + i] = clean[i] * Window[N + i];
        }
        var re = new float[EchoPathFilter.Bins];
        var im = new float[EchoPathFilter.Bins];
        EchoPathFilter.Forward(frame, re, im);
        for (int i = 1; i < EchoPathFilter.Bins; i++)
        {
            var (band, part) = Places[i];
            float g = part == 0 ? gains[band] : gains[band] * (1 - part) + gains[band + 1] * part;
            re[i] *= g;
            im[i] *= g;
        }
        EchoPathFilter.Inverse(re, im, frame);
        var output = new float[N];
        for (int i = 0; i < N; i++)
        {
            output[i] = frame[i] * Window[i] + _overlap[i];
            _overlap[i] = frame[N + i] * Window[N + i];
        }
        clean.CopyTo(_before, 0);
        return output;
    }
}
