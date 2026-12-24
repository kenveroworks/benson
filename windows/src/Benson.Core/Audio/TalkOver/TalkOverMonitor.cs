using System.Collections.Concurrent;

namespace Benson.Core.Audio.TalkOver;

/// <summary>What Benson plays, on the clock the microphone runs by: 16 kHz samples by the time they reach the speakers.</summary>
internal sealed class ReplyReference
{
    private const int Size = 1 << 17;
    /// <summary>
    /// Sound comes in by the buffer, and the clock is read when it does, a little early or late each time. Below this
    /// many samples the stream is taken to go on without a gap; how it runs against the microphone is found by listening.
    /// </summary>
    public const int Jitter = 1_600;
    private readonly float[] _ring = new float[Size];

    /// <summary>The position after the last sample known.</summary>
    public long End { get; private set; }

    public static long Position(double seconds) => (long)Math.Round(seconds * 16_000);

    public void Write(ReadOnlySpan<float> samples, long position)
    {
        long from = Math.Abs(position - End) <= Jitter ? End : position;
        for (long p = Math.Max(End, from - Size); p < from; p++) _ring[p & (Size - 1)] = 0;
        for (int i = 0; i < samples.Length; i++) _ring[(from + i) & (Size - 1)] = samples[i];
        End = from + samples.Length;
    }

    /// <summary>Silence where nothing was played.</summary>
    public float[] Read(long from, int count)
    {
        var output = new float[count];
        for (int i = 0; i < count; i++)
        {
            long p = from + i;
            if (p >= 0 && p < End && p >= End - Size) output[i] = _ring[p & (Size - 1)];
        }
        return output;
    }
}

/// <summary>
/// Runs <see cref="TalkOverSession"/> beside the voice loop while Benson speaks. The microphone stays closed for
/// everything else; only this hears it, together with the samples Benson plays. Once a person has the floor, their
/// speech goes on to the voice loop from its first word, still without Benson's voice until the room is quiet. The same
/// as the Mac app's TalkOverMonitor.
/// </summary>
internal sealed class TalkOverMonitor
{
    /// <summary>Without the played samples for this long, Benson is taken to be silent.</summary>
    private const double Patience = 0.35;
    /// <summary>After Benson's voice ends, the room and the speaker's delay still hold some of it.</summary>
    private const double EchoEnds = 0.5;

    private readonly TalkOverDetector.Weights? _weights;
    private readonly object _lock = new();

    // Under _lock.
    private bool _isListening, _isHandingOver, _hearsSpeech;
    private readonly Queue<(float[] Samples, long Position)> _inbox = new();
    private long _newest;
    private ReplyReference _reference = new();
    private Action<TalkOverEvent>? _onEvent;

    // Only in the work queue.
    private TalkOverSession? _session;
    private Action<float[]>? _sink;
    private long? _micAt;
    private long _lastPlayed;
    private readonly ConcurrentQueue<Action> _work = new();
    private int _isWorking;

    public TalkOverMonitor(TalkOverDetector.Weights? weights = null) => _weights = weights ?? TalkOverDetector.Weights.Bundled;

    /// <summary>Only while Benson speaks in samples that come through <see cref="Played"/>.</summary>
    public bool IsOn { get { lock (_lock) return _isListening || _isHandingOver; } }
    public bool IsGivingFloor { get { lock (_lock) return _isHandingOver; } }
    /// <summary>Somebody is speaking over Benson, and it is not decided yet whether to Benson.</summary>
    public bool IsUndecided { get { lock (_lock) return _isListening && _hearsSpeech; } }

    /// <summary>
    /// Starts listening for a reply; goes on if it is already. <paramref name="makeStream"/> gives a recognizer of its
    /// own. <paramref name="onEvent"/> is called on a worker thread, one event after the other.
    /// </summary>
    public bool Listen(Func<EarlybirdStream?> makeStream, Action<TalkOverEvent> onEvent)
    {
        if (_weights is null) return false;
        bool wasGiven, isNew;
        lock (_lock)
        {
            _onEvent = onEvent;
            wasGiven = _isHandingOver;
            isNew = !_isListening;
            _isListening = true;
            _isHandingOver = false;
        }
        Queue(() =>
        {
            if (wasGiven)
            {
                // Benson speaks again: whoever had the floor has been heard.
                _sink = null;
                _session?.Forget();
            }
            _session ??= new TalkOverSession(_weights, makeStream);
            if (isNew) _session.BeginReply();
        });
        return true;
    }

    public void Update(TalkOverContext context) => Queue(() => { if (_session is not null) _session.Context = context; });

    /// <summary>The sound output was opened anew: how far the microphone runs behind it has to be found again.</summary>
    public void OutputOpened()
    {
        lock (_lock) _reference = new ReplyReference();
        Queue(() =>
        {
            if (!IsGivingFloor) _session = null;
        });
    }

    /// <summary>The reply is over, or its voice gives no samples: nothing said from here on is this monitor's.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _isListening = false;
            if (!_isHandingOver)
            {
                _hearsSpeech = false;
                _inbox.Clear();
            }
        }
        Queue(() =>
        {
            if (IsGivingFloor) return;
            _session?.Forget();
            _micAt = null;
        });
    }

    /// <summary>What is being said right now does not count. What is said next does.</summary>
    public void ForgetSpeech() => Queue(() =>
    {
        if (!IsGivingFloor) _session?.Forget();
    });

    /// <summary>Benson plays this, at this time in seconds.</summary>
    public void Played(ReadOnlySpan<float> samples, double seconds)
    {
        bool hasGap;
        lock (_lock)
        {
            long position = ReplyReference.Position(seconds);
            hasGap = _reference.End > 0 && Math.Abs(position - _reference.End) > ReplyReference.Jitter;
            _reference.Write(samples, position);
        }
        if (hasGap) Queue(() => _session?.Doubt());
    }

    /// <summary>The microphone heard this at this time. True: this monitor passes it on, and nothing else may.</summary>
    public bool Hear(float[] samples, double seconds)
    {
        bool isOwner;
        lock (_lock)
        {
            if (!_isListening && !_isHandingOver) return false;
            long position = ReplyReference.Position(seconds);
            _inbox.Enqueue((samples, position));
            _newest = position + samples.Length;
            isOwner = _isHandingOver;
        }
        Queue(Work);
        return isOwner;
    }

    /// <summary>
    /// Benson stops speaking. True: somebody had the floor or was still speaking, and their words come through
    /// <see cref="GiveFloor"/>. While a question is open, only an answer already recognized as one gets that far: what is
    /// undecided may be a scrap of Benson reading out "say yes to allow", and must never answer it.
    /// </summary>
    public bool EndReply(bool isConfirming)
    {
        if (!IsGivingFloor && (isConfirming || !IsUndecided))
        {
            Stop();
            return false;
        }
        ClaimFloor();
        return true;
    }

    /// <summary>
    /// The person has the floor: from now on what the microphone hears goes through this monitor alone, until the room is
    /// quiet. It is kept until <see cref="GiveFloor"/>.
    /// </summary>
    public void ClaimFloor()
    {
        lock (_lock)
        {
            _isHandingOver = true;
            _isListening = false;
        }
    }

    /// <summary>
    /// Passes the person's speech on, from its first word. Once Benson's voice has died away, <see cref="Hear"/> returns
    /// false again.
    /// </summary>
    public void GiveFloor(Action<float[]> sink) => Queue(() =>
    {
        if (!IsGivingFloor) return;
        _sink = sink;
        if (_session?.HasFloor != true) _session?.GiveFloor();
        Work();
    });

    /// <summary>For tests: everything given so far has been worked through.</summary>
    internal void FinishWork()
    {
        using var done = new ManualResetEventSlim();
        Queue(() =>
        {
            Work();
            done.Set();
        });
        done.Wait();
    }

    /// <summary>One piece of work after the other, on a thread of the pool.</summary>
    private void Queue(Action work)
    {
        _work.Enqueue(work);
        if (Interlocked.CompareExchange(ref _isWorking, 1, 0) == 0) ThreadPool.UnsafeQueueUserWorkItem(static m => m.DrainQueue(), this, preferLocal: false);
    }

    private void DrainQueue()
    {
        do
        {
            while (_work.TryDequeue(out var next))
            {
                try { next(); }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
            }
            Volatile.Write(ref _isWorking, 0);
            // Something may have come in just before that.
        } while (!_work.IsEmpty && Interlocked.CompareExchange(ref _isWorking, 1, 0) == 0);
    }

    private void Work()
    {
        while (_session is { } session && Next() is { } next)
        {
            _micAt = next.Position + next.Mic.Length;
            if (Array.Exists(next.Played, v => Math.Abs(v) > 1e-4f)) _lastPlayed = _micAt.Value;
            var events = session.Process(next.Mic, next.Played);
            Action<TalkOverEvent>? handler;
            lock (_lock)
            {
                _hearsSpeech = session.HearsSpeech;
                handler = _isListening ? _onEvent : null;
            }
            foreach (var e in events) handler?.Invoke(e);
            if (_sink is not null && session.TakeFloor() is { Length: > 0 } audio) _sink(audio);
        }
        if (_sink is not { } sink || _micAt is not { } at || (at - _lastPlayed) / 16_000.0 < EchoEnds) return;
        // Benson's voice has died away. The last of the filtered audio, then the microphone itself.
        lock (_lock)
        {
            if (_inbox.Count > 0) return;
            if (_session?.EndFloor() is { Length: > 0 } rest) sink(rest);
            _isHandingOver = false;
            _hearsSpeech = false;
        }
        _sink = null;
        _micAt = null;
    }

    private (float[] Mic, float[] Played, long Position)? Next()
    {
        lock (_lock)
        {
            if (!_inbox.TryPeek(out var first)) return null;
            long expected = _micAt ?? first.Position;
            // A gap in the microphone's time means it stopped; a little is only when the buffer came in.
            long from = Math.Abs(first.Position - expected) <= ReplyReference.Jitter ? expected : first.Position;
            // The played samples of the same moment may be a little behind.
            if (_reference.End < from + first.Samples.Length && (_newest - first.Position) / 16_000.0 < Patience) return null;
            _inbox.Dequeue();
            return (first.Samples, _reference.Read(from, first.Samples.Length), from);
        }
    }
}
