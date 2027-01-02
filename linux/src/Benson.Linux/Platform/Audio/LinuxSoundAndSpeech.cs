using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.Platform.Tools;
using Benson.Windows.Audio;

namespace Benson.Linux.Platform.Audio;

/// <summary>
/// The same warm-glass earcons as the Mac and Windows apps (synthesized, no sound files), played
/// through libpulse-simple on a background thread.
/// </summary>
internal sealed class LinuxSoundCuePlayer : ISoundCuePlayer
{
    private const double MasterGain = 0.24;
    private readonly AppState? _state;
    private readonly Dictionary<SoundCue, short[]> _cache = new();
    private readonly object _lock = new();
    private int _generation;
    private bool _disposed;

    public LinuxSoundCuePlayer(AppState? state)
    {
        _state = state;
    }

    public void Play(SoundCue cue, bool isAwaited = false)
    {
        if (_disposed || (!isAwaited && _state is { EnableChimes: false })) return;
        short[] pcm;
        int gen;
        lock (_lock)
        {
            if (!_cache.TryGetValue(cue, out pcm!))
            {
                pcm = Synthesize(cue);
                _cache[cue] = pcm;
            }
            gen = ++_generation;
        }
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            try { PulseSimple.PlayPcm16(pcm, 24_000, "Benson chime", () => _disposed || Volatile.Read(ref _generation) != gen); }
            catch { }
        }, null);
    }

    /// <summary>Fundamental plus soft second and third harmonics with overlapping exponential tails, 24 kHz mono.</summary>
    public static short[] Synthesize(SoundCue cue)
    {
        (double[] freqs, double noteStep, double ringDuration, double peakGain) = cue switch
        {
            SoundCue.Wake => (new[] { 587.33, 880.0 }, 0.055, 0.19, 0.78),
            SoundCue.Done => (new[] { 659.25, 987.77 }, 0.048, 0.17, 0.76),
            SoundCue.Confirm => (new[] { 523.25, 659.25, 783.99 }, 0.050, 0.20, 0.78),
            SoundCue.Abort => (new[] { 329.63, 220.0 }, 0.068, 0.21, 0.76),
            SoundCue.SessionClosed => (new[] { 440.0, 349.23 }, 0.070, 0.20, 0.36),
            _ => (new[] { 587.33, 880.0 }, 0.055, 0.19, 0.78)
        };
        const double sr = 24_000.0;
        int stepSamples = Math.Max(1, (int)Math.Round(sr * noteStep));
        int ringSamples = Math.Max(1, (int)Math.Round(sr * ringDuration));
        int total = stepSamples * Math.Max(0, freqs.Length - 1) + ringSamples;
        var mix = new double[total];
        const double attack = 0.004;
        double release = Math.Min(0.008, ringDuration * 0.25);
        double decayRate = 4.4 / Math.Max(0.01, ringDuration - attack);
        for (int idx = 0; idx < freqs.Length; idx++)
        {
            double f = freqs[idx];
            int offset = idx * stepSamples;
            for (int i = 0; i < ringSamples; i++)
            {
                double t = i / sr;
                double env = (t < attack ? Math.Sin(0.5 * Math.PI * (t / attack)) : 1.0)
                             * (t > attack ? Math.Exp(-decayRate * (t - attack)) : 1.0)
                             * (ringDuration - t < release ? Math.Max(0.0, (ringDuration - t) / release) : 1.0);
                mix[offset + i] += (Math.Sin(2 * Math.PI * f * t) + 0.22 * Math.Sin(4 * Math.PI * f * t) + 0.06 * Math.Sin(6 * Math.PI * f * t)) * env;
            }
        }
        double peak = mix.Max(Math.Abs);
        double scale = peak > 0 ? Math.Clamp(peakGain, 0, 0.85) * MasterGain / peak : 0;
        var pcm = new short[total];
        for (int i = 0; i < total; i++)
            pcm[i] = (short)Math.Clamp((int)Math.Round(mix[i] * scale * 32767.0), short.MinValue, short.MaxValue);
        return pcm;
    }

    public void Dispose()
    {
        _disposed = true;
        Interlocked.Increment(ref _generation);
    }
}

/// <summary>
/// Spoken replies with the voices that come with Benson (<see cref="ParadeeVoice"/>), with Voxtral (<see cref="VoxtralVoice"/>), or
/// with the desktop's speech service: speech-dispatcher (spd-say) when present, else espeak-ng. The microphone is muted while speaking so Benson never hears itself; only the part that listens for somebody
/// speaking over the reply hears it, together with what the computer plays (<see cref="PlayedSoundMonitor"/>).
/// </summary>
internal sealed class LinuxTtsPlayer : ITtsPlayer
{
    private static readonly string? SpdSay = new[] { "/usr/bin/spd-say", "/usr/local/bin/spd-say" }.FirstOrDefault(File.Exists);
    private static readonly string? Espeak = new[] { "/usr/bin/espeak-ng", "/usr/bin/espeak", "/usr/local/bin/espeak-ng" }.FirstOrDefault(File.Exists);

    private readonly object _lock = new();
    private readonly Queue<string> _toSay = new();
    private readonly StreamedReply _reply = new();
    private readonly MicrophoneGate _microphone = new();
    /// <summary>Somebody works on what there is to say.</summary>
    private bool _isSaying;
    private Process? _current;
    private VoxtralSound? _stream;
    private readonly ParadeeVoice _paradee;
    private readonly Action<string>? _log;
    private Action<bool>? _setMicMuted;
    private int _generation;
    private bool _disposed;
    private readonly PlayedSoundMonitor _played;
    private const int LongestWaitAfterGivingWayMs = 20_000;

    /// <summary>For tests: makes the sound of a sentence, and plays it, without a voice and without speakers.</summary>
    internal (Func<string, Task<short[]?>> Make, Func<short[], Func<bool>, bool> Play)? Stage { get; init; }

    /// <summary>How fast to speak, asked for each sentence.</summary>
    public Func<ReplyVoiceSpeed> Speed { get; set; } = () => ReplyVoiceSpeed.Normal;

    public LinuxTtsPlayer(Action<string>? log = null)
    {
        _log = log;
        _paradee = new ParadeeVoice(log: log);
        _played = new PlayedSoundMonitor(() => Listener);
    }

    public IReplyListener? Listener { get; set; }
    public VoxtralVoice? Voxtral { get; set; }

    public IPiecePlayer MakePiecePlayer(IReplyListener listener) => new PulsePiecePlayer(listener, _log);

    /// <summary>The desktop has a speech service.</summary>
    public static bool HasSystemVoice => SpdSay is not null || Espeak is not null;

    /// <summary>What speaks, for the status list.</summary>
    public string Describe(DarianVoiceChoice voice) =>
        voice.IsVoxtral() || voice.IsParadee() && _paradee.IsInstalled ? voice.DisplayName()
        : SpdSay is not null ? "speech-dispatcher"
        : Espeak is not null ? "eSpeak NG"
        : _paradee.IsInstalled ? "Benson's own voices" : "Not installed (speech-dispatcher)";

    public bool IsSpeaking
    {
        get
        {
            lock (_lock) return _isSaying;
        }
    }

    /// <summary>Darian voice binaries are Windows and Mac only; Benson's own voices are here too.</summary>
    public bool IsDarianBinaryAvailable(DarianVoiceChoice voice) => voice.IsVoxtral() || voice.IsParadee() && _paradee.IsInstalled;

    public void WarmUp(DarianVoiceChoice voice)
    {
        _paradee.WarmUp(voice);
        Voxtral?.WarmUp(voice);
    }

    private bool IsOwn(DarianVoiceChoice voice) => voice.IsParadee() && (Stage is not null || _paradee.IsInstalled);

    private bool CanSpeak(DarianVoiceChoice voice) => !_disposed && voice != DarianVoiceChoice.Off && (IsOwn(voice) || voice.IsVoxtral() && Voxtral is not null || HasSystemVoice);

    public void Speak(string text, DarianVoiceChoice voice, Action<bool>? setMicMuted = null)
    {
        if (!CanSpeak(voice)) return;
        var sentences = StreamingSentenceChunker.SpeakableSentences(text);
        if (sentences.Count == 0) return;
        Stop();
        lock (_lock) _reply.Forget();
        Say(sentences, voice, setMicMuted);
    }

    public void SpeakStreamingSnapshot(string snapshot, DarianVoiceChoice voice, Action<bool>? setMicMuted = null)
    {
        if (!CanSpeak(voice)) return;
        bool isNew;
        lock (_lock)
        {
            if (_reply.WasSilenced(snapshot)) return;
            isNew = !_reply.IsBeingWritten;
        }
        if (isNew)
        {
            Stop();
            lock (_lock) _reply.Begin();
        }
        IReadOnlyList<string> complete;
        lock (_lock) complete = _reply.Grow(snapshot);
        Say(complete, voice, setMicMuted);
    }

    public void FinishStreamingReply(string finalText, DarianVoiceChoice voice, Action<bool>? setMicMuted = null)
    {
        if (!CanSpeak(voice)) return;
        IReadOnlyList<string>? rest;
        lock (_lock) rest = _reply.Finish(finalText);
        if (rest is null) Speak(finalText, voice, setMicMuted);
        else Say(rest, voice, setMicMuted);
    }

    public void EndStreamingReplySilently()
    {
        lock (_lock) _reply.Forget();
    }

    /// <summary>Says these sentences after what is being said.</summary>
    private void Say(IReadOnlyList<string> sentences, DarianVoiceChoice voice, Action<bool>? setMicMuted)
    {
        int gen;
        lock (_lock)
        {
            foreach (string sentence in sentences) _toSay.Enqueue(sentence);
            if (_disposed || _isSaying || _toSay.Count == 0) return;
            (_isSaying, _setMicMuted, gen) = (true, setMicMuted, _generation);
        }
        _ = Task.Run(() => SayAllAsync(voice, gen));
    }

    private bool IsOver(int gen) => _disposed || Volatile.Read(ref _generation) != gen;

    private bool TryTake(int gen, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? sentence)
    {
        sentence = null;
        lock (_lock) return gen == _generation && _toSay.TryDequeue(out sentence);
    }

    /// <summary>What comes after this one.</summary>
    private string? Following(int gen)
    {
        lock (_lock) return gen == _generation && _toSay.TryPeek(out string? sentence) ? sentence : null;
    }

    /// <summary>The next sentence. Null: that was all, and the microphone opens.</summary>
    private string? NextOrEnd(int gen)
    {
        lock (_lock)
        {
            if (gen != _generation) return null;
            if (_toSay.TryDequeue(out string? sentence)) return sentence;
            _isSaying = false;
            _microphone.Want(closed: false);
        }
        _microphone.Apply(_setMicMuted);
        return null;
    }

    private bool CloseMicrophone(int gen)
    {
        lock (_lock)
        {
            if (gen != _generation) return false;
            _microphone.Want(closed: true);
        }
        _microphone.Apply(_setMicMuted);
        return true;
    }

    /// <summary>
    /// Says everything there is to say. One of Benson's own voices makes the next sentence while the last is still heard;
    /// the desktop's voice is given all there is so far at once. What the one cannot say, the other does.
    /// </summary>
    private async Task SayAllAsync(DarianVoiceChoice voice, int gen)
    {
        bool own = IsOwn(voice), isClosed = false, isDone = false;
        var voxtral = voice.IsVoxtral() ? Voxtral : null;
        (string Sentence, Task<short[]?> Sound)? next = null;
        try
        {
            while ((next?.Sentence ?? NextOrEnd(gen)) is { } sentence)
            {
                short[]? sound = null;
                VoxtralSound? stream = null;
                if (voxtral is not null)
                {
                    stream = voxtral.Render(sentence, voice);
                    lock (_lock) _stream = stream;
                    if (IsOver(gen))
                    {
                        stream.Dispose();
                        break;
                    }
                    if (!await stream.Pieces.WaitToReadAsync().ConfigureAwait(false)) stream = null;
                }
                else if (own)
                {
                    var making = next?.Sound ?? Make(sentence, voice);
                    next = null;
                    sound = await making.ConfigureAwait(false);
                }
                else
                {
                    while (TryTake(gen, out string? more)) sentence += " " + more;
                }
                if (IsOver(gen)) break;
                if (!isClosed && !(isClosed = CloseMicrophone(gen))) break;
                if (await HearsItselfAsync().ConfigureAwait(false)) Listener?.Speaking(sentence);
                if (stream is not null)
                {
                    var playing = Task.Run(() => Play(stream, () => IsOver(gen)));
                    while (!playing.IsCompleted)
                    {
                        if (Following(gen) is { } following) voxtral!.GetReady(following, voice);
                        await Task.WhenAny(playing, Task.Delay(50)).ConfigureAwait(false);
                    }
                    if (await playing.ConfigureAwait(false)) continue;
                }
                if (sound is not null)
                {
                    var playing = Task.Run(() => Play(sound, () => IsOver(gen)));
                    while (!playing.IsCompleted)
                    {
                        if (next is null && TryTake(gen, out string? following)) next = (following, Make(following, voice));
                        await Task.WhenAny(playing, Task.Delay(50)).ConfigureAwait(false);
                    }
                    if (await playing.ConfigureAwait(false)) continue;
                }
                if (HasSystemVoice && Stage is null && !IsOver(gen)) await SayWithDesktopVoiceAsync(sentence, gen).ConfigureAwait(false);
            }
            isDone = true;
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
        finally
        {
            if (!isDone) lock (_lock) { if (gen == _generation) _toSay.Clear(); }
            if (!isDone) NextOrEnd(gen);
        }
    }

    private Task<short[]?> Make(string sentence, DarianVoiceChoice voice) =>
        Stage is { } stage ? stage.Make(sentence) : _paradee.SayAsync(sentence, voice, speed: Speed());

    private bool Play(short[] sound, Func<bool> isOver) =>
        Stage is { } stage ? stage.Play(sound, isOver) : PulseSimple.PlayPcm16(sound, ParadeeVoice.Rate, "Benson", isOver);

    private bool Play(VoxtralSound sound, Func<bool> isOver)
    {
        var pieces = sound.Pieces.ReadAllAsync().ToBlockingEnumerable();
        return Stage is { } stage ? pieces.All(piece => stage.Play(piece, isOver)) : PulseSimple.PlayPcm16(pieces, VoxtralVoice.Rate, "Benson", isOver);
    }

    private async Task SayWithDesktopVoiceAsync(string text, int gen)
    {
        var psi = new ProcessStartInfo { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, RedirectStandardOutput = true };
        ProcessRunner.ScrubEnvironment(psi);
        if (SpdSay is not null)
        {
            psi.FileName = SpdSay;
            psi.ArgumentList.Add("-w");
            psi.ArgumentList.Add("-e");
            // From -100 to 100, where 0 is the pace the person chose for the computer.
            if (Speed() is var pace && pace != ReplyVoiceSpeed.Normal)
            {
                psi.ArgumentList.Add("-r");
                psi.ArgumentList.Add(pace == ReplyVoiceSpeed.Faster ? "15" : "-25");
            }
        }
        else
        {
            psi.FileName = Espeak!;
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(((int)MathF.Round(175 * Speed().Factor())).ToString(System.Globalization.CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--stdin");
        }
        Process? p = null;
        try
        {
            p = Process.Start(psi);
            if (p is null) return;
            lock (_lock)
            {
                if (gen != _generation) { try { p.Kill(); } catch { } return; }
                _current = p;
            }
            await p.StandardInput.WriteAsync(text).ConfigureAwait(false);
            p.StandardInput.Close();
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(120)).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_current, p)) _current = null;
            }
            try { p?.Dispose(); } catch { }
        }
    }

    /// <summary>Without the played sound Benson cannot tell its own voice from the user's, and stays deaf until it is done.</summary>
    private async Task<bool> HearsItselfAsync()
    {
        if (Listener is null) return false;
        if (Stage is not null) return true;
        var opening = _played.UseAsync();
        await Task.WhenAny(opening, Task.Delay(1_000)).ConfigureAwait(false);
        return opening is { IsCompletedSuccessfully: true, Result: true };
    }

    public void Stop() => Stop(reopen: true);

    public void GiveWay()
    {
        lock (_lock) _reply.Silence();
        Stop(reopen: false);
        // Whatever happens, Benson does not stay deaf.
        int gen = Volatile.Read(ref _generation);
        _ = Task.Delay(LongestWaitAfterGivingWayMs).ContinueWith(_ => { if (Volatile.Read(ref _generation) == gen) ReopenMicrophone(); }, TaskScheduler.Default);
    }

    public void ReopenMicrophone()
    {
        lock (_lock)
        {
            _generation++;
            _microphone.Want(closed: false);
        }
        _microphone.Apply(_setMicMuted);
    }

    private void Stop(bool reopen)
    {
        Process? p;
        lock (_lock)
        {
            (p, _current) = (_current, null);
            _generation++;
            _stream?.Dispose();
            _stream = null;
            _toSay.Clear();
            _reply.End();
            reopen &= _isSaying;
            _isSaying = false;
            if (reopen) _microphone.Want(closed: false);
        }
        Voxtral?.Forget();
        if (p is not null)
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
            if (SpdSay is not null)
            {
                var psi = new ProcessStartInfo(SpdSay, "-C") { UseShellExecute = false };
                ProcessRunner.ScrubEnvironment(psi);
                try { using var cancel = Process.Start(psi); } catch { }
            }
        }
        if (reopen) _microphone.Apply(_setMicMuted);
    }

    public void Dispose()
    {
        _played.Dispose();
        Stop();
        _disposed = true;
        _paradee.Dispose();
    }
}

/// <summary>Linux has no built-in system speech recognizer; Earlybird (bundled) and Parakeet cover local voice.</summary>
internal sealed class NoSystemSpeechEngine : IWindowsSpeechEngine
{
    public event Action<string, bool>? TranscriptReceived { add { } remove { } }
    public bool IsActive => false;
    public void Start() { }
    public void Stop() { }
    public void FeedAudio16k(ReadOnlySpan<short> pcm16k) { }
    public void ResetBuffer() { }
    public void Flush() { }
    public void Dispose() { }
}
