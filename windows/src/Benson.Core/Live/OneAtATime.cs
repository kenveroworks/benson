using System.Collections.Concurrent;

namespace Benson.Core.Live;

/// <summary>
/// Everything that happens in Live happens one after the other, in the order it came. The rest of Benson never waits for that:
/// it only hands something over, and what waits in there goes on in here.
/// </summary>
internal sealed class OneAtATime : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Work, object? With)> _work = new();
    private int _isWorking;

    public void Do(Action work) => Post(static work => ((Action)work!)(), work);

    public override void Post(SendOrPostCallback work, object? with)
    {
        _work.Enqueue((work, with));
        if (Interlocked.CompareExchange(ref _isWorking, 1, 0) == 0) ThreadPool.UnsafeQueueUserWorkItem(static all => all.WorkThrough(), this, preferLocal: false);
    }

    public override void Send(SendOrPostCallback work, object? with) => throw new NotSupportedException();

    public override SynchronizationContext CreateCopy() => this;

    private void WorkThrough()
    {
        var before = Current;
        SetSynchronizationContext(this);
        try
        {
            do
            {
                while (_work.TryDequeue(out var next))
                {
                    try { next.Work(next.With); }
                    catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
                }
                Volatile.Write(ref _isWorking, 0);
                // Something may have come in just before that.
            } while (!_work.IsEmpty && Interlocked.CompareExchange(ref _isWorking, 1, 0) == 0);
        }
        finally { SetSynchronizationContext(before); }
    }
}
