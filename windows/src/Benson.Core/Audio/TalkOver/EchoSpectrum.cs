namespace Benson.Core.Audio.TalkOver;

/// <summary>A Fourier transform of real samples, for a power-of-two length.</summary>
internal sealed class RealFourier
{
    private readonly int _half;
    private readonly int[] _swap;
    private readonly float[] _cos, _sin, _splitCos, _splitSin;

    public RealFourier(int size)
    {
        Size = size;
        _half = size / 2;
        _swap = new int[_half];
        int bits = int.Log2(_half);
        for (int i = 0; i < _half; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
            _swap[i] = r;
        }
        _cos = new float[_half / 2];
        _sin = new float[_half / 2];
        for (int i = 0; i < _cos.Length; i++)
        {
            _cos[i] = (float)Math.Cos(2 * Math.PI * i / _half);
            _sin[i] = (float)Math.Sin(2 * Math.PI * i / _half);
        }
        _splitCos = new float[_half];
        _splitSin = new float[_half];
        for (int i = 0; i < _half; i++)
        {
            _splitCos[i] = (float)Math.Cos(2 * Math.PI * i / size);
            _splitSin[i] = (float)Math.Sin(2 * Math.PI * i / size);
        }
    }

    public int Size { get; }

    /// <summary>Bins 0 to size/2 - 1. The first one (the average) is left at zero: nothing here needs it.</summary>
    public void Forward(ReadOnlySpan<float> x, float[] re, float[] im)
    {
        for (int i = 0; i < _half; i++)
        {
            int k = _swap[i];
            re[k] = x[2 * i];
            im[k] = x[2 * i + 1];
        }
        Turn(re, im, inverse: false);
        // The even and odd samples went in as one complex signal: take them apart.
        for (int i = 1, j = _half - 1; i <= j; i++, j--)
        {
            float er = 0.5f * (re[i] + re[j]), ei = 0.5f * (im[i] - im[j]);
            float ox = 0.5f * (im[i] + im[j]), oy = -0.5f * (re[i] - re[j]);
            float ci = _splitCos[i], si = _splitSin[i];
            float tr = ox * ci + oy * si, ti = oy * ci - ox * si;
            re[i] = er + tr;
            im[i] = ei + ti;
            if (i == j) break;
            // The mirrored bin: the same two halves, with the other sign.
            re[j] = er - tr;
            im[j] = ti - ei;
        }
        re[0] = 0;
        im[0] = 0;
    }

    /// <summary>Back to samples. The spectrum is left as it is.</summary>
    public void Inverse(float[] re, float[] im, float[] output)
    {
        var a = new float[_half];
        var b = new float[_half];
        for (int i = 1; i < _half; i++)
        {
            int j = _half - i;
            float er = 0.5f * (re[i] + re[j]), ei = 0.5f * (im[i] - im[j]);
            float dr = 0.5f * (re[i] - re[j]), di = 0.5f * (im[i] + im[j]);
            float ci = _splitCos[i], si = _splitSin[i];
            // The odd samples' spectrum, turned back.
            float ox = dr * ci - di * si, oy = di * ci + dr * si;
            int k = _swap[i];
            a[k] = er - oy;
            b[k] = ei + ox;
        }
        Turn(a, b, inverse: true);
        float scale = 1f / _half;
        for (int i = 0; i < _half; i++)
        {
            output[2 * i] = a[i] * scale;
            output[2 * i + 1] = b[i] * scale;
        }
    }

    private void Turn(float[] re, float[] im, bool inverse)
    {
        for (int length = 2; length <= _half; length *= 2)
        {
            int half = length / 2, step = _half / length;
            for (int at = 0; at < _half; at += length)
            {
                for (int k = 0, w = 0; k < half; k++, w += step)
                {
                    float c = _cos[w], s = inverse ? _sin[w] : -_sin[w];
                    int p = at + k, q = p + half;
                    float r = re[q] * c - im[q] * s, i = re[q] * s + im[q] * c;
                    re[q] = re[p] - r;
                    im[q] = im[p] - i;
                    re[p] += r;
                    im[p] += i;
                }
            }
        }
    }
}
