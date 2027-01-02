using Benson.Core.Audio.TalkOver;

namespace Benson.Core.Live;

/// <summary>
/// The pieces an <see cref="IPiecePlayer"/> has been given, until each has been heard. None is left waiting: Live would count as
/// speaking for ever.
/// </summary>
/// <param name="latencyMs">From a sample being handed over to it being heard, at most.</param>
public sealed class PiecesUnderway(int latencyMs)
{
    private readonly List<Action> _heard = [];

    public void Add(ReplyOutput output, float[] samples, Action heard)
    {
        lock (_heard) _heard.Add(heard);
        output.Add(samples, () =>
        {
            lock (_heard) if (!_heard.Remove(heard)) return;
            _ = Task.Delay(latencyMs).ContinueWith(_ => heard(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        });
    }

    /// <summary>They were silenced, and nobody waits for them.</summary>
    public void Forget() { lock (_heard) _heard.Clear(); }

    /// <summary>The output is gone, and the rest with it.</summary>
    public void Lost()
    {
        Action[] rest;
        lock (_heard)
        {
            rest = [.. _heard];
            _heard.Clear();
        }
        foreach (var heard in rest) heard();
    }
}
