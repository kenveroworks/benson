using System.Diagnostics;
using System.IO;
using Benson.Core.Audio;
using Benson.Core.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Benson.Windows.Audio;

/// <summary>
/// The Paradee voice (Kokoro distilled to 8 million parameters, by Sahil Mahendrakar, Apache-2.0), run on this computer.
/// It comes with the app, is loaded when it is needed and let go when Benson has not spoken for a while. On Windows and
/// Linux alike, over the ONNX Runtime library that the speech recognizer brings along, or the one that Windows has.
/// </summary>
public sealed class ParadeeVoice : IDisposable
{
    public const int Rate = 24_000;
    /// <summary>How long the voice stays loaded after it was last needed.</summary>
    private static readonly TimeSpan KeptLoaded = TimeSpan.FromSeconds(30);
    /// <summary>A sentence that takes longer than this is said by the system voice.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(6);

    private sealed class Loaded : IDisposable
    {
        public required InferenceSession Voice, Guess;
        public required VoiceSymbols Symbols;
        public readonly Dictionary<bool, EnglishSounds> Sounds = [];

        public void Dispose()
        {
            Voice.Dispose();
            Guess.Dispose();
        }
    }

    private readonly string _folder;
    private readonly Action<string>? _log;
    /// <summary>One sentence at a time: the networks use every core they are given.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly System.Threading.Timer _letGo;
    private Loaded? _loaded;
    private bool _disposed;

    public ParadeeVoice(string? folder = null, Action<string>? log = null)
    {
        _folder = folder ?? Path.Combine(AppContext.BaseDirectory, "Resources", "voice");
        _log = log;
        _letGo = new System.Threading.Timer(_ => LetGo());
    }

    /// <summary>The files are there. They are part of the app, so this is only false in a damaged copy.</summary>
    public bool IsInstalled => File.Exists(At("paradee_int8.onnx")) && File.Exists(At("g2p.onnx")) && File.Exists(At("symbols.json"));

    /// <summary>Loads the voice ahead of the first sentence, while the model still thinks.</summary>
    public void WarmUp(DarianVoiceChoice voice)
    {
        if (voice.IsParadee() && IsInstalled) _ = SayAsync("Ready.", voice);
    }

    /// <summary>One sentence as 24 kHz samples. Null when the voice cannot say it, and the system voice then does.</summary>
    public async Task<short[]?> SayAsync(string sentence, DarianVoiceChoice voice, CancellationToken ct = default, ReplyVoiceSpeed speed = ReplyVoiceSpeed.Normal)
    {
        if (_disposed || !voice.IsParadee() || !IsInstalled) return null;
        var work = Task.Run(async () =>
        {
            await _turn.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                return _disposed ? null : Say(sentence, voice, voice.NormalSpeed() * speed.Factor());
            }
            finally
            {
                _turn.Release();
                if (_disposed) LetGo();
                else _letGo.Change(KeptLoaded, Timeout.InfiniteTimeSpan);
            }
        }, ct);
        try
        {
            return await work.WaitAsync(LongestWait, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            _log?.Invoke($"{voice.DisplayName()} could not speak: {e.GetBaseException().Message}");
            return null;
        }
    }

    private short[]? Say(string sentence, DarianVoiceChoice voice, float speed)
    {
        var watch = Stopwatch.StartNew();
        var loaded = _loaded ??= Load();
        long loadMs = watch.ElapsedMilliseconds;
        string sounds = SoundsFor(loaded, voice.IsBritish()).Of(sentence);
        var all = new List<float>();
        foreach (long[] piece in loaded.Symbols.Pieces(sounds))
        {
            using var said = loaded.Voice.Run(
            [
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(piece, [1, piece.Length])),
                NamedOnnxValue.CreateFromTensor("speed", new DenseTensor<float>(new[] { speed }, [1])),
                NamedOnnxValue.CreateFromTensor("voice", new DenseTensor<long>(new[] { Index(voice) }, [1]))
            ]);
            all.AddRange(VoiceSymbols.ReadyToPlay(said.First(v => v.Name == "waveform").AsTensor<float>().ToArray(), Gain(voice), Rate));
        }
        if (all.Count == 0) return null;
        _log?.Invoke(FormattableString.Invariant(
            $"{voice.DisplayName()}: {loadMs} ms to load, {watch.ElapsedMilliseconds - loadMs} ms for {all.Count / (double)Rate:0.0} s of speech"));
        return VoiceSymbols.SixteenBit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(all));
    }

    /// <summary>What a sentence sounds like, for tests.</summary>
    internal string SoundsOf(string sentence, bool british) => SoundsFor(_loaded ??= Load(), british).Of(sentence);

    private Loaded Load()
    {
        OnnxLibrary.ThrowIfMissing();
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        using var symbols = File.OpenRead(At("symbols.json"));
        return new Loaded
        {
            Voice = new InferenceSession(At("paradee_int8.onnx"), options),
            Guess = new InferenceSession(At("g2p.onnx"), options),
            Symbols = VoiceSymbols.Read(symbols)
        };
    }

    private EnglishSounds SoundsFor(Loaded loaded, bool british)
    {
        if (loaded.Sounds.TryGetValue(british, out var sounds)) return sounds;
        using var file = File.OpenRead(At(british ? "english-british.gz" : "english-american.gz"));
        return loaded.Sounds[british] = new EnglishSounds(EnglishWordList.Read(file), british, word => Guess(loaded, word, british));
    }

    private static string? Guess(Loaded loaded, string word, bool british)
    {
        long[] row = loaded.Symbols.Word(word, british);
        using var guessed = loaded.Guess.Run(
        [
            NamedOnnxValue.CreateFromTensor("chars", new DenseTensor<long>(row, [1, row.Length])),
            NamedOnnxValue.CreateFromTensor("pad", new DenseTensor<bool>(new bool[row.Length], [1, row.Length]))
        ]);
        string sounds = loaded.Symbols.Sounds(guessed.First(v => v.Name == "best").AsTensor<long>().ToArray());
        return sounds.Length == 0 ? null : sounds;
    }

    /// <summary>The voice's place in the network.</summary>
    private static long Index(DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Isabella => 1,
        DarianVoiceChoice.Puck => 2,
        DarianVoiceChoice.Fable => 3,
        _ => 0
    };

    /// <summary>Brings the voices to one loudness, as on the Mac.</summary>
    private static float Gain(DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Heart => 1.8f,
        DarianVoiceChoice.Fable => 1.7f,
        DarianVoiceChoice.Puck => 1.15f,
        _ => 1.1f
    };

    /// <summary>
    /// "Benson --voice-check": every voice says a sentence without playing it, and the speech library is loaded. Proves in
    /// a finished app that the files are there and that the libraries are the right ones.
    /// </summary>
    public static int Check(TextWriter output)
    {
        using var voice = new ParadeeVoice(log: output.WriteLine);
        bool all = voice.IsInstalled;
        if (!all) output.WriteLine($"The voices are missing from {voice._folder}.");
        else
        {
            foreach (var choice in new[] { DarianVoiceChoice.Heart, DarianVoiceChoice.Puck, DarianVoiceChoice.Isabella, DarianVoiceChoice.Fable })
            {
                short[]? said = voice.SayAsync("I moved the file to your Desktop, and three messages are waiting.", choice).GetAwaiter().GetResult();
                double seconds = (said?.Length ?? 0) / (double)Rate;
                if (seconds is < 2 or > 8 || said!.Max(s => Math.Abs((int)s)) < 3_000) all = false;
            }
        }
        output.WriteLine($"speech library: {SherpaLibrary.Problem ?? "ok"}");
        if (SherpaLibrary.Problem is not null) all = false;
        output.WriteLine(all ? "voices: ok" : "voices: failed");
        return all ? 0 : 1;
    }

    private string At(string file) => Path.Combine(_folder, file);

    private void LetGo()
    {
        // Busy: the sentence that is being made sets the timer again.
        if (!_turn.Wait(0)) return;
        try
        {
            _loaded?.Dispose();
            _loaded = null;
        }
        finally
        {
            _turn.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _letGo.Dispose();
        LetGo();
    }
}
