namespace Benson.Core.Audio;

/// <summary>
/// When speech begins and ends, from how likely each window of sound is speech. The same rules as in sherpa-onnx, which
/// Benson uses wherever it can.
/// </summary>
public sealed class TalkRules(float threshold, long shortest, long mostInOne, int rate = 16_000)
{
    private long _now, _began, _length;
    private long? _ended;
    private bool _isSpeech;

    public bool Next(float chance, int samples)
    {
        // Speech that goes on and on is cut at the next short pause.
        bool isLong = _isSpeech && _length > mostInOne;
        float begin = isLong ? 0.9f : threshold;
        long silence = isLong ? rate / 10 : 0;
        bool was = _isSpeech;
        _now += samples;
        if (chance > begin)
        {
            _ended = null;
            if (_began == 0) _began = _now;
            else if (_now - _began >= shortest) _isSpeech = true;
        }
        else if (!_isSpeech) _began = 0;
        else if (chance <= Math.Max(begin - SttAudioHelpers.SileroNegativeThresholdOffset, 0.01f))
        {
            _ended ??= _now;
            if (_now - _ended >= silence) (_isSpeech, _began, _ended) = (false, 0, null);
        }
        _length = _isSpeech ? (was ? _length : 0) + samples : 0;
        return _isSpeech;
    }

    public void Reset() => (_now, _began, _ended, _length, _isSpeech) = (0, 0, null, 0, false);
}
