using System.Threading.Channels;

namespace Benson.Core.Brain;

/// <summary>
/// Benson watches while the user shows it a task: takes what their hands do in the order they do it, and reads the screen in the
/// quiet moments between. Nothing is read while it is paused.
/// </summary>
internal sealed class Showing
{
    /// <summary>So long without anything, and the user has forgotten it.</summary>
    public const int IdleMs = 10 * 60_000;

    private readonly Channel<object> _comes = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly ShownTask _task;
    private readonly Action<int> _changed;
    private readonly Action _forgotten;
    private readonly Task _reader;
    private volatile bool _isPaused;

    /// <param name="changed">The user has done or said something, and there are so many steps now.</param>
    /// <param name="forgotten">Nothing has happened for long, or the notes are full: it should end.</param>
    public Showing(ShownTask task, Action<int> changed, Action forgotten)
    {
        (_task, _changed, _forgotten) = (task, changed, forgotten);
        _reader = Task.Run(ReadAsync);
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused == value) return;
            _isPaused = value;
            _comes.Writer.TryWrite(value ? Break.Begins : Break.Ends);
        }
    }

    private enum Break { Begins, Ends }

    public void Take(HandMove move)
    {
        if (!_isPaused) _comes.Writer.TryWrite(move);
    }

    public void Say(string words)
    {
        if (!_isPaused) _comes.Writer.TryWrite(words);
    }

    /// <summary>Ends it. What has come so far is still noted.</summary>
    public async Task<ShownTask> EndAsync()
    {
        _comes.Writer.TryComplete();
        await _reader.ConfigureAwait(false);
        return _task;
    }

    private async Task ReadAsync()
    {
        Guarded(_task.Begin);
        bool isOut = false, isTold = false;
        int count = 0;
        while (true)
        {
            int? look = isOut ? null : _task.NextLookIn();
            using var wait = new CancellationTokenSource(look ?? IdleMs);
            object? came = null;
            try
            {
                if (!await _comes.Reader.WaitToReadAsync(wait.Token).ConfigureAwait(false)) break;
                _comes.Reader.TryRead(out came);
            }
            catch (OperationCanceledException) { }
            switch (came)
            {
                case HandMove move: Guarded(() => _task.Take(move)); break;
                case string words: Guarded(() => _task.Say(words)); break;
                case Break.Begins:
                    Guarded(_task.End);
                    isOut = true;
                    break;
                case Break.Ends:
                    Guarded(_task.Begin);
                    isOut = false;
                    break;
                case null when look is not null: Guarded(_task.Look); break;
                case null when !isTold:
                    isTold = true;
                    _forgotten();
                    break;
            }
            if (came is not null || _task.Count != count) _changed(count = _task.Count);
            if (_task.IsFull && !isTold)
            {
                isTold = true;
                _forgotten();
            }
        }
        if (!isOut) Guarded(_task.End);
    }

    /// <summary>An app that does not answer costs one line of the notes and not all of them.</summary>
    private static void Guarded(Action step)
    {
        try { step(); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}
