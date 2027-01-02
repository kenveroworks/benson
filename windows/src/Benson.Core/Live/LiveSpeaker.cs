using System.Buffers.Binary;
using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio.TalkOver;

namespace Benson.Core.Live;

/// <summary>The voice of a live session.</summary>
public interface ILiveVoice
{
    /// <summary>It begins to be heard, or has finished.</summary>
    Action<bool> OnTurn { get; set; }
    /// <summary>16-bit samples, 24 kHz.</summary>
    void Play(byte[] samples);
    /// <summary>All of the answer is here.</summary>
    void AnswerEnded();
    /// <summary>Quiet at once. What was still to come of this answer is gone.</summary>
    void Hush();
    void Close();
}

/// <summary>A way to the speakers for what comes in pieces. It tells an <see cref="IReplyListener"/> everything it plays.</summary>
public interface IPiecePlayer : IDisposable
{
    /// <summary>At <see cref="ReplyOutput.Rate"/>. False: nothing can play. <paramref name="heard"/> is called once its last sample has been heard.</summary>
    bool Add(float[] samples, Action heard);
    /// <summary>Silent at once.</summary>
    void Clear();
}

/// <summary>
/// Collects the voice as it comes in over the network, so that a slow moment is not heard, and after one begins again only when
/// there is enough to go on with.
/// </summary>
internal sealed class LiveBuffer
{
    private const int Second = LiveMessage.Rate * 2;
    /// <summary>Before the first sound, and after the network was too slow: seconds.</summary>
    public const double First = 0.2, Again = 0.4;

    private readonly List<byte> _held = [];
    private bool _isFlowing;
    private double _needs = First;

    /// <summary>All of the answer is here.</summary>
    public bool IsWhole { get; private set; } = true;

    /// <summary>What can be played now, in whole samples.</summary>
    public byte[]? Add(byte[] samples)
    {
        if (IsWhole) (IsWhole, _isFlowing, _needs) = (false, false, First);
        _held.AddRange(samples);
        if (!_isFlowing && _held.Count < _needs * Second) return null;
        _isFlowing = true;
        return Take();
    }

    /// <summary>The rest, however little it is.</summary>
    public byte[]? End()
    {
        IsWhole = true;
        return Take();
    }

    /// <summary>Everything has been played, and there is more to come.</summary>
    public void RanDry() => (_isFlowing, _needs) = (false, Again);

    private byte[]? Take()
    {
        int whole = _held.Count / 2 * 2;
        if (whole == 0) return null;
        byte[] now = [.. _held[..whole]];
        _held.RemoveRange(0, whole);
        return now;
    }
}

/// <summary>Plays it as it comes in. Used only from within <see cref="LiveDesk"/>, where it was made.</summary>
internal sealed class LiveSpeaker(IPiecePlayer player, Action<string> log) : ILiveVoice
{
    /// <summary>
    /// So long it still counts as speaking while the network is slow: the microphone stays closed, or it would hear the rest of
    /// its own answer and take that for the user.
    /// </summary>
    private static readonly TimeSpan WaitsForMore = TimeSpan.FromSeconds(2);

    private readonly SynchronizationContext? _desk = SynchronizationContext.Current;
    private LiveBuffer _buffer = new();
    private Resampler _faster = new(LiveMessage.Rate, ReplyOutput.Rate);
    private int _pieces, _turn;
    private long? _dryAt;
    private bool _isSpeaking;

    public Action<bool> OnTurn { get; set; } = static _ => { };

    public void Play(byte[] samples)
    {
        if (_buffer.Add(samples) is { } now) Release(now);
    }

    public void AnswerEnded()
    {
        if (_buffer.End() is { } rest) Release(rest);
        else if (_pieces == 0) Finish();
    }

    public void Hush()
    {
        (_buffer, _faster) = (new(), new(LiveMessage.Rate, ReplyOutput.Rate));
        _turn++;
        (_pieces, _dryAt) = (0, null);
        player.Clear();
        Finish();
    }

    public void Close()
    {
        Hush();
        player.Dispose();
    }

    private void Release(byte[] samples)
    {
        int turn = _turn;
        if (!player.Add(_faster.Samples(Floats(samples)), () => Later(() => PieceEnded(turn))))
        {
            if (_pieces == 0) Finish();
            return;
        }
        if (_dryAt is { } since)
        {
            _dryAt = null;
            log($"Live: its voice waited {(int)Stopwatch.GetElapsedTime(since).TotalMilliseconds} ms for the network");
        }
        _pieces++;
        if (_isSpeaking) return;
        _isSpeaking = true;
        OnTurn(true);
    }

    private void Later(Action work)
    {
        if (_desk is null) work();
        else _desk.Post(static work => ((Action)work!)(), work);
    }

    private void PieceEnded(int turn)
    {
        if (turn != _turn || --_pieces > 0) return;
        if (_buffer.IsWhole) Finish();
        // The next words are only late.
        else _ = WaitForMoreAsync(turn);
    }

    private async Task WaitForMoreAsync(int turn)
    {
        _buffer.RanDry();
        long since = Stopwatch.GetTimestamp();
        _dryAt = since;
        await Task.Delay(WaitsForMore);
        if (turn == _turn && _pieces == 0 && _dryAt == since) Finish();
    }

    private void Finish()
    {
        if (!_isSpeaking) return;
        (_isSpeaking, _dryAt) = (false, null);
        OnTurn(false);
    }

    private static float[] Floats(byte[] samples)
    {
        var floats = new float[samples.Length / 2];
        for (int i = 0; i < floats.Length; i++) floats[i] = BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(2 * i)) / 32_768f;
        return floats;
    }
}
