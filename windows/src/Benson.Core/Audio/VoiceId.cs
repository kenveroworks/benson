using System.Diagnostics;
using System.Text.Json;
using Benson.Core.Abstractions;

namespace Benson.Core.Audio;

/// <summary>
/// The voice Benson was set up to act on. Kept for each microphone in a file that only the user may read: 256 numbers that
/// say how a voice sounds, never the sound itself. The same rules as <c>SpeakerVerifierController</c> on the Mac.
/// </summary>
public sealed class VoiceId
{
    /// <summary>Recordings that make a voice.</summary>
    public const int Required = 5;
    public const int Most = 10;
    /// <summary>From here on, a recording that is clearly someone else is told apart.</summary>
    public const int FewestToCompare = 3;
    /// <summary>Less like the voice so far than this, a recording is someone else.</summary>
    public const float DifferentVoice = 0.30f;
    private const float LearnsBy = 0.05f;
    /// <summary>With less speech than this there is nothing to compare.</summary>
    private const double ShortestSeconds = 0.25;

    public enum RecordingResult { Kept, DifferentVoice, Failed }

    private sealed record Saved(float[] Voice, int Recordings);

    private readonly object _lock = new();
    private readonly string? _file;
    private Dictionary<string, Saved>? _voices;
    private readonly Dictionary<string, List<float[]>> _unfinished = [];
    private double? _knownAt;

    /// <param name="file">Null keeps it in memory only.</param>
    public VoiceId(string? file) => _file = file;

    public IVoiceModel? Model { get; set; }
    /// <summary>Which microphone is in use. Another one hears the same voice a little differently.</summary>
    public Func<string?>? Microphone { get; set; }

    /// <summary>A voice was set up or deleted. Comes on any thread.</summary>
    public event Action? Changed;

    /// <summary>
    /// There is a voice to compare with, and the model is on this computer. While that is still loading nobody gets through
    /// because Benson has just been opened: the checks fail then.
    /// </summary>
    public bool IsReady => HasVoice && Model is { IsInstalled: true };

    public bool HasVoice { get { lock (_lock) return Voices.Count > 0; } }

    private string MicrophoneNow => Microphone?.Invoke() is { Length: > 0 } id ? id.Trim() : "default";

    private Dictionary<string, Saved> Voices => _voices ??= Read();

    private Dictionary<string, Saved> Read()
    {
        try
        {
            if (_file is not null && File.Exists(_file) && JsonSerializer.Deserialize<Dictionary<string, Saved>>(File.ReadAllBytes(_file)) is { } saved)
                return saved.Where(v => v.Value is { Voice.Length: > 0 } s && Length(s.Voice) > 0).ToDictionary(v => v.Key, v => v.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return [];
    }

    private bool Save() => _file is null || PrivateFile.Write(_file, stream => JsonSerializer.Serialize(stream, Voices));

    // MARK: Recordings

    /// <summary>Recordings the voice for this microphone has, those of an unfinished setup included.</summary>
    public int Recordings
    {
        get
        {
            string microphone = MicrophoneNow;
            lock (_lock) return _unfinished.TryGetValue(microphone, out var started) ? started.Count : Voices.TryGetValue(microphone, out var saved) ? saved.Recordings : 0;
        }
    }

    /// <summary>The next recordings make a new voice. The saved one stays until the new one is complete.</summary>
    public void StartOver() { string microphone = MicrophoneNow; lock (_lock) _unfinished[microphone] = []; }

    public void ForgetUnfinished() { lock (_lock) _unfinished.Clear(); }

    /// <summary>One more recording.</summary>
    public RecordingResult Add(ReadOnlySpan<short> speech) =>
        CallerVoice.Speech(speech) is { Length: > 0 } clip && Model?.VoiceOf(clip) is { } voice ? Keep(voice) : RecordingResult.Failed;

    /// <summary>The first five make the voice; each later one is averaged in. From the fourth on, none that is clearly someone else.</summary>
    internal RecordingResult Keep(float[] voice)
    {
        if (!(Length(voice) > 0)) return RecordingResult.Failed;
        string microphone = MicrophoneNow;
        lock (_lock)
        {
            Saved next;
            var before = Voices.GetValueOrDefault(microphone);
            if (_unfinished.TryGetValue(microphone, out var started))
            {
                if (started.Count >= FewestToCompare && Likeness(voice, Average(started)) < DifferentVoice) return RecordingResult.DifferentVoice;
                started.Add(voice);
                if (started.Count < Required) return RecordingResult.Kept;
                next = new(Average(started), started.Count);
            }
            else
            {
                if (before is null || before.Recordings >= Most) return RecordingResult.Failed;
                if (Likeness(voice, before.Voice) < DifferentVoice) return RecordingResult.DifferentVoice;
                next = new(Blend(before.Voice, voice, 1f / (before.Recordings + 1)), before.Recordings + 1);
            }
            Voices[microphone] = next;
            if (!Save())
            {
                if (before is null) Voices.Remove(microphone); else Voices[microphone] = before;
                if (started is not null) started.RemoveAt(started.Count - 1);
                return RecordingResult.Failed;
            }
            _unfinished.Remove(microphone);
        }
        Changed?.Invoke();
        return RecordingResult.Kept;
    }

    /// <summary>Deletes the voice, for every microphone.</summary>
    public void Delete()
    {
        lock (_lock)
        {
            Voices.Clear();
            _unfinished.Clear();
            _knownAt = null;
            try { if (_file is not null) File.Delete(_file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Save(); }
        }
        Changed?.Invoke();
    }

    // MARK: Who said it

    /// <summary>How long ago the voice was last known for certain, in seconds.</summary>
    public double? SecondsSinceKnown { get { lock (_lock) return _knownAt is { } at ? Now - at : null; } }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>Whether something that was said is in the voice that was set up. About 30 ms for two seconds of speech.</summary>
    /// <param name="heard">What the same sound was heard as already.</param>
    /// <param name="learns">What is surely that voice makes the saved one a little better.</param>
    public VoiceIdCheck Check(ReadOnlySpan<short> said, CallerVoice.Heard? heard = null, bool learns = false)
    {
        double seconds = VoiceIdRecording.VoiceIn(said)?.Seconds ?? 0;
        var voice = heard?.Voice;
        if (voice is null)
        {
            var speech = CallerVoice.Speech(said, atLeast: ShortestSeconds);
            if (speech.Length == 0) return new(VoiceIdCheck.Answer.Unsure, null, seconds);
            voice = Model?.VoiceOf(speech);
        }
        string microphone = MicrophoneNow;
        lock (_lock)
        {
            var check = VoiceIdCheck.Judge(voice is null ? null : LikenessLocked(voice, microphone), seconds);
            if (check.Is == VoiceIdCheck.Answer.Yes) _knownAt = Now;
            if (learns && check.IsWorthLearning && Voices.TryGetValue(microphone, out var saved))
            {
                Voices[microphone] = saved with { Voice = Blend(saved.Voice, voice!, LearnsBy) };
                Save();
            }
            return check;
        }
    }

    /// <summary>
    /// Against the voice saved for this microphone. One that Voice ID was not set up with hears the same person, so there the
    /// closest of the others counts.
    /// </summary>
    private float? LikenessLocked(float[] voice, string microphone)
    {
        if (Voices.TryGetValue(microphone, out var own) && own.Voice.Length == voice.Length) return Likeness(voice, own.Voice);
        var others = Voices.Values.Where(v => v.Voice.Length == voice.Length).Select(v => Likeness(voice, v.Voice)).ToList();
        return others.Count == 0 ? null : others.Max();
    }

    /// <summary>The newest answer with the one before it, then with the one before that as well.</summary>
    internal static IEnumerable<short[]> Together(short[] newest, IReadOnlyList<short[]> before)
    {
        for (int first = before.Count - 1; first >= 0; first--) yield return [.. before.Skip(first).SelectMany(b => b), .. newest];
    }

    private static double Length(float[] v)
    {
        double sum = 0;
        foreach (float x in v) sum += (double)x * x;
        return double.IsFinite(sum) ? Math.Sqrt(sum) : 0;
    }

    internal static float Likeness(float[] a, float[] b)
    {
        double lengths = Length(a) * Length(b), dot = 0;
        if (a.Length != b.Length || lengths < 1e-9) return 0;
        for (int i = 0; i < a.Length; i++) dot += (double)a[i] * b[i];
        return (float)Math.Clamp(dot / lengths, -1, 1);
    }

    private static float[] Average(IReadOnlyList<float[]> voices)
    {
        var sum = new float[voices[0].Length];
        foreach (var voice in voices)
        {
            double length = Length(voice);
            for (int i = 0; i < sum.Length && i < voice.Length; i++) sum[i] += (float)(voice[i] / length);
        }
        double all = Length(sum);
        return all > 0 ? [.. sum.Select(x => (float)(x / all))] : sum;
    }

    private static float[] Blend(float[] now, float[] with, float share)
    {
        double a = Length(now), b = Length(with);
        if (now.Length != with.Length || a <= 0 || b <= 0) return now;
        float[] mixed = [.. now.Select((x, i) => (float)((1 - share) * x / a + share * with[i] / b))];
        double length = Length(mixed);
        return length > 0 ? [.. mixed.Select(x => (float)(x / length))] : now;
    }
}
