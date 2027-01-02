using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>
/// Recording a voice for Voice ID, one sentence at a time. Each recording lasts until the person says they are done. The
/// window around it is up to each app. The same as <c>VoiceIDSetup</c> on the Mac.
/// </summary>
public sealed class VoiceIdSetup
{
    public enum Step { Recording, Checking, Finished, Problem }

    /// <summary>What the setup needs from the microphone and the saved voice.</summary>
    public sealed class Tools
    {
        public required Func<bool> Begin { get; init; }
        public required Action End { get; init; }
        public required Func<long> Cursor { get; init; }
        public required Func<long, short[]> Audio { get; init; }
        public required Action StartOver { get; init; }
        public required Action ForgetUnfinished { get; init; }
        public required Func<int> Count { get; init; }
        public required Func<short[], Task<VoiceId.RecordingResult>> Keep { get; init; }
        /// <summary>A new voice is complete.</summary>
        public required Action Finished { get; init; }

        public static Tools For(AppState state, WakeAndSttController ears) => new()
        {
            Begin = ears.BeginVoiceRecording,
            End = ears.EndVoiceRecording,
            Cursor = () => ears.RecordingCursor,
            Audio = ears.RecordedSince,
            StartOver = state.VoiceId.StartOver,
            ForgetUnfinished = state.VoiceId.ForgetUnfinished,
            Count = () => state.VoiceId.Recordings,
            Keep = speech => Task.Run(() => state.VoiceId.Add(speech)),
            Finished = () => state.UseVoiceId = true
        };
    }

    public const int Bars = 32;
    private const int MeterMs = 60, MeterSamples = MeterMs * 16;

    private readonly Tools _tools;
    private readonly bool _isNew;
    private readonly string _wakePhrase;
    private readonly object _lock = new();
    private readonly double[] _levels = new double[Bars];
    private long _start;
    private CancellationTokenSource? _meter;
    private bool _isClosed;

    /// <param name="adding">One more recording for a voice that is already set up.</param>
    public VoiceIdSetup(string wakePhrase, bool adding, Tools tools)
    {
        (_wakePhrase, _tools, _isNew) = (wakePhrase, tools, !adding);
        if (!adding) tools.StartOver();
        Count = tools.Count();
    }

    /// <summary>Something to draw again. Comes on any thread.</summary>
    public event Action? Changed;

    public Step Now { get; private set; } = Step.Recording;
    public string? Problem { get; private set; }
    public int Count { get; private set; }
    /// <summary>How loud it was lately, each from 0 to 1, the newest last.</summary>
    public IReadOnlyList<double> Levels { get { lock (_lock) return [.. _levels]; } }

    public bool IsExtra => Count >= VoiceId.Required;
    public string Title => IsExtra ? "Add a recording" : "Set up Voice ID";
    public string Progress => IsExtra ? $"{Count + 1} of up to {VoiceId.Most}" : $"{Count + 1} of {VoiceId.Required}";
    public string Sentence => $"\u201C{VoiceIdRecording.Sentence(Count, _wakePhrase)}\u201D";
    public string Hint => Now switch { Step.Problem => Problem ?? string.Empty, Step.Checking => "Got it\u2026", _ => VoiceIdRecording.Hint(Count) };
    public bool CanAddAnother => Count < VoiceId.Most;
    public static string DoneTitle => $"{AssistantName.Current} knows your voice";
    public string DoneDetail => CanAddAnother
        ? $"{Count} of up to {VoiceId.Most} recordings. A few more help, most of all when they sound different."
        : $"All {VoiceId.Most} recordings are done.";

    public const string SaidIt = "I\u2019ve Said It", TryAgain = "Try Again", Cancel = "Cancel", AddAnother = "Add Another", Done = "Done";

    private void Show(Step step, string? problem = null)
    {
        (Now, Problem) = (step, problem);
        Changed?.Invoke();
    }

    public void Record()
    {
        CancellationTokenSource meter;
        lock (_lock)
        {
            if (_isClosed || _meter is not null) return;
            meter = _meter = new CancellationTokenSource();
            Array.Clear(_levels);
        }
        if (!_tools.Begin())
        {
            StopMeter();
            Show(Step.Problem, $"{AssistantName.Current} can\u2019t hear you. Turn on listening and allow the microphone, then try again.");
            return;
        }
        _start = _tools.Cursor();
        Show(Step.Recording);
        _ = MeterAsync(meter.Token);
    }

    private async Task MeterAsync(CancellationToken ct)
    {
        long started = Environment.TickCount64;
        while (true)
        {
            try { await Task.Delay(MeterMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            double level = VoiceIdRecording.Level(_tools.Audio(Math.Max(_start, _tools.Cursor() - MeterSamples)));
            lock (_lock)
            {
                if (ct.IsCancellationRequested) return;
                Array.Copy(_levels, 1, _levels, 0, Bars - 1);
                _levels[^1] = level;
            }
            Changed?.Invoke();
            if (Environment.TickCount64 - started <= VoiceIdRecording.LongestSeconds * 1000) continue;
            _ = SaidAsync();
            return;
        }
    }

    /// <summary>"I've said it."</summary>
    public async Task SaidAsync()
    {
        if (Now != Step.Recording || !StopMeter()) return;
        var recorded = _tools.Audio(_start);
        Show(Step.Checking);
        _tools.End();
        if (VoiceIdRecording.SpeechIn(recorded) is not { } speech)
        {
            Show(Step.Problem, "I didn\u2019t hear enough of that. Read the whole sentence, then press the button.");
            return;
        }
        var result = await _tools.Keep(speech).ConfigureAwait(false);
        if (IsClosed)
        {
            _tools.ForgetUnfinished();
            return;
        }
        switch (result)
        {
            case VoiceId.RecordingResult.DifferentVoice:
                Show(Step.Problem, "That didn\u2019t sound like you. Check that nobody else is talking, then try again.");
                return;
            case VoiceId.RecordingResult.Failed:
                Show(Step.Problem, "That recording could not be saved. Try again.");
                return;
        }
        Count = _tools.Count();
        if (Count < VoiceId.Required)
        {
            Record();
            return;
        }
        if (Count == VoiceId.Required && _isNew) _tools.Finished();
        Show(Step.Finished);
    }

    private bool IsClosed { get { lock (_lock) return _isClosed; } }

    /// <summary>The window closed, at any point. A voice that was already set up stays as it was.</summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_isClosed) return;
            _isClosed = true;
        }
        if (StopMeter()) _tools.End();
        // While a recording is being checked, it is forgotten afterwards.
        if (Now != Step.Checking) _tools.ForgetUnfinished();
    }

    /// <summary>False when nothing was being recorded.</summary>
    private bool StopMeter()
    {
        CancellationTokenSource? meter;
        lock (_lock) (meter, _meter) = (_meter, null);
        meter?.Cancel();
        meter?.Dispose();
        return meter is not null;
    }
}
