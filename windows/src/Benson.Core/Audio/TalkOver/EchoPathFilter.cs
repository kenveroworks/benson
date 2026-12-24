using System.Numerics;

namespace Benson.Core.Audio.TalkOver;

/// <summary>
/// Takes what the computer plays out of what the microphone hears, by learning the way from the speakers to the
/// microphone (delay, volume, room). Linear, so the user's own words are left as they are. A partitioned-block Kalman
/// filter in the frequency domain: it keeps learning while the user talks over the sound, and says how much it
/// explains. 16 kHz, in blocks of 256 samples (16 ms). The same as the Mac app's EchoPathFilter.swift.
/// </summary>
internal sealed class EchoPathFilter
{
    public const int Block = 256;
    public const int Size = 512;
    public const int Bins = 256;

    /// <summary>How many blocks of the past the path may reach into: 0.32 s, for a room and what is left of the delay.</summary>
    private const int Partitions = 20;
    /// <summary>How fast the path may change. Closer to 1: steadier; lower: quicker after the volume or the lid moves.</summary>
    private const float Memory = 0.997f;

    /// <summary>What one block came to.</summary>
    public sealed class Result
    {
        /// <summary>The microphone without the speakers.</summary>
        public readonly float[] Clean = new float[Block];
        /// <summary>Power per bin of the cleaned block, of the echo, and of the echo the filter expects to have missed.</summary>
        public readonly float[] CleanPower = new float[Bins];
        public readonly float[] EchoPower = new float[Bins];
        public readonly float[] MissedPower = new float[Bins];
    }

    private static readonly RealFourier Fourier = new(Size);

    // A ring over the partitions' ages: the spectrum of the newest block is at _newest.
    private readonly float[][] _historyRe = Rows(), _historyIm = Rows();
    private readonly float[][] _weightsRe = Rows(), _weightsIm = Rows(), _doubt = Rows();
    private int _newest;
    private readonly float[] _nearPower = new float[Bins];
    private readonly float[] _lastInput = new float[Block];
    private bool _started;
    private int _warmBlocks;
    private readonly float[] _micLevel = new float[Bins], _playedLevel = new float[Bins];
    private readonly float[] _frame = new float[Size], _time = new float[Size];
    private readonly float[] _re = new float[Bins], _im = new float[Bins], _errorRe = new float[Bins], _errorIm = new float[Bins];
    private readonly float[] _gain = new float[Bins], _stepRe = new float[Bins], _stepIm = new float[Bins];

    public EchoPathFilter() => Array.Fill(_nearPower, 1e-6f);

    private static float[][] Rows() => Enumerable.Range(0, Partitions).Select(_ => new float[Bins]).ToArray();

    /// <summary>One block of the microphone, and of what was played.</summary>
    public Result Process(ReadOnlySpan<float> mic, ReadOnlySpan<float> played)
    {
        _newest = (_newest + Partitions - 1) % Partitions;
        _lastInput.CopyTo(_frame, 0);
        played.CopyTo(_frame.AsSpan(Block));
        Fourier.Forward(_frame, _historyRe[_newest], _historyIm[_newest]);
        played.CopyTo(_lastInput);
        if (!_started) Start(mic);

        // The echo as the filter knows it.
        Array.Clear(_re);
        Array.Clear(_im);
        for (int p = 0; p < Partitions; p++)
        {
            int h = (_newest + p) % Partitions;
            MultiplyAdd(_historyRe[h], _historyIm[h], _weightsRe[p], _weightsIm[p], _re, _im);
        }
        Fourier.Inverse(_re, _im, _time);
        var result = new Result();
        var echo = new float[Block];
        _time.AsSpan(Block).CopyTo(echo);
        for (int i = 0; i < Block; i++) result.Clean[i] = mic[i] - echo[i];

        ForwardOfBlock(result.Clean, _errorRe, _errorIm);
        Power(_errorRe, _errorIm, result.CleanPower);

        // How much echo is still expected in there, from how unsure each weight is.
        var missed = result.MissedPower;
        for (int p = 0; p < Partitions; p++)
        {
            int h = (_newest + p) % Partitions;
            float[] xr = _historyRe[h], xi = _historyIm[h], d = _doubt[p];
            for (int i = 1; i < Bins; i++) missed[i] += (xr[i] * xr[i] + xi[i] * xi[i]) * d[i];
        }
        // Whatever the expected echo does not account for is the room and the user: the filter learns less then.
        for (int i = 1; i < Bins; i++) _nearPower[i] = 0.8f * _nearPower[i] + 0.2f * result.CleanPower[i];
        for (int i = 1; i < Bins; i++) _gain[i] = 1 / (0.5f * missed[i] + _nearPower[i] + 1e-9f);

        const float decay = Memory * Memory;
        for (int p = 0; p < Partitions; p++)
        {
            int h = (_newest + p) % Partitions;
            float[] xr = _historyRe[h], xi = _historyIm[h], d = _doubt[p], wr = _weightsRe[p], wi = _weightsIm[p];
            for (int i = 1; i < Bins; i++)
            {
                float g = d[i] * _gain[i];
                _stepRe[i] = g * (xr[i] * _errorRe[i] + xi[i] * _errorIm[i]);
                _stepIm[i] = g * (xr[i] * _errorIm[i] - xi[i] * _errorRe[i]);
            }
            // Only a response that starts in this partition and is over within it.
            Fourier.Inverse(_stepRe, _stepIm, _time);
            Array.Clear(_time, Block, Size - Block);
            Fourier.Forward(_time, _re, _im);
            for (int i = 1; i < Bins; i++)
            {
                float r = wr[i] + _re[i], m = wi[i] + _im[i];
                wr[i] = r;
                wi[i] = m;
                float xx = xr[i] * xr[i] + xi[i] * xi[i];
                float left = d[i] * (1 - 0.5f * d[i] * _gain[i] * xx);
                d[i] = decay * Math.Max(left, 0) + (1 - decay) * (r * r + m * m) + 1e-9f;
            }
        }
        ForwardOfBlock(echo, _re, _im);
        Power(_re, _im, result.EchoPower);
        return result;
    }

    /// <summary>Waits for a little sound to have been played, then sets how unsure the filter is of a path it knows nothing of.</summary>
    private void Start(ReadOnlySpan<float> mic)
    {
        var heard = new float[Bins];
        ForwardOfBlock(mic, _re, _im);
        Power(_re, _im, heard);
        var played = new float[Bins];
        Power(_historyRe[_newest], _historyIm[_newest], played);
        if (played.Sum() <= 1e-3f) return;
        for (int i = 1; i < Bins; i++)
        {
            _micLevel[i] += heard[i];
            _playedLevel[i] += played[i];
        }
        if (++_warmBlocks < 16) return;
        _started = true;
        for (int i = 1; i < Bins; i++)
        {
            // Neighbouring bins together: one bin of a quarter second says little.
            int lo = Math.Max(1, i - 6), hi = Math.Min(Bins - 1, i + 6);
            float m = 0, p = 0;
            for (int k = lo; k <= hi; k++)
            {
                m += _micLevel[k];
                p += _playedLevel[k];
            }
            float ratio = m / (p + 1e-9f);
            // Early parts of a room's response are the strong ones.
            for (int k = 0; k < Partitions; k++) _doubt[k][i] = ratio * (0.35f * MathF.Pow(0.7f, k) + 0.001f);
        }
    }

    /// <summary>The spectrum of one block with a block of silence before it.</summary>
    public static void ForwardOfBlock(ReadOnlySpan<float> block, float[] re, float[] im)
    {
        Span<float> frame = stackalloc float[Size];
        frame[..Block].Clear();
        block.CopyTo(frame[Block..]);
        Fourier.Forward(frame, re, im);
    }

    public static void Forward(ReadOnlySpan<float> frame, float[] re, float[] im) => Fourier.Forward(frame, re, im);

    public static void Inverse(float[] re, float[] im, float[] output) => Fourier.Inverse(re, im, output);

    public static void Power(float[] re, float[] im, float[] output)
    {
        for (int i = 0; i < Bins; i++) output[i] = re[i] * re[i] + im[i] * im[i];
    }

    private static void MultiplyAdd(float[] ar, float[] ai, float[] br, float[] bi, float[] re, float[] im)
    {
        int i = 0;
        for (; i <= Bins - Vector<float>.Count; i += Vector<float>.Count)
        {
            Vector<float> xr = new(ar, i), xi = new(ai, i), yr = new(br, i), yi = new(bi, i);
            (new Vector<float>(re, i) + xr * yr - xi * yi).CopyTo(re, i);
            (new Vector<float>(im, i) + xr * yi + xi * yr).CopyTo(im, i);
        }
        for (; i < Bins; i++)
        {
            re[i] += ar[i] * br[i] - ai[i] * bi[i];
            im[i] += ar[i] * bi[i] + ai[i] * br[i];
        }
    }
}
