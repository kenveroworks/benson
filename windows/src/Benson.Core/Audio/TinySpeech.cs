using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Benson.Core.Models;

namespace Benson.Core.Audio;

/// <summary>
/// Turns what was said into words in the language picked in Settings, on this computer. The recognizer is TinyASR
/// (<c>third_party/tinyasr</c>), a library next to Benson; without it the setting is not offered.
/// </summary>
public sealed unsafe class TinySpeech(string folder)
{
    public const string Name = "TinyASR";
    /// <summary>It is loaded in about a tenth of a second, so it need not stay in memory for long.</summary>
    private static readonly TimeSpan KeptLoaded = TimeSpan.FromMinutes(1);

    public static TinySpeech Shared { get; } = new(BensonPaths.LanguagesDirectory);

    private readonly object _line = new();
    private (string File, IntPtr Models)? _loaded;
    private int _uses;

    public static bool IsHere => Library.Found.Value is not null;

    private sealed class Library
    {
        public static readonly Lazy<Library?> Found = new(static () =>
        {
            if (!NativeLibrary.TryLoad("tinyasr", typeof(TinySpeech).Assembly, null, out IntPtr handle)) return null;
            string[] names = ["load_file", "set_threads", "free", "file_new", "file_push", "file_finish", "file_next", "file_free"];
            var found = new IntPtr[names.Length];
            for (int i = 0; i < names.Length; i++)
                if (!NativeLibrary.TryGetExport(handle, "tinyasr_" + names[i], out found[i])) return null;
            return new Library(found);
        });

        public readonly delegate* unmanaged[Cdecl]<byte*, byte*, byte*, nuint, IntPtr> Load;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, uint, void> SetThreads;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, void> Free;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, byte*, nuint, IntPtr> NewFile;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, float*, nuint, void> Push;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, void> Finish;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, byte*> Next;
        public readonly delegate* unmanaged[Cdecl]<IntPtr, void> FreeFile;

        private Library(IntPtr[] at)
        {
            Load = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, nuint, IntPtr>)at[0];
            SetThreads = (delegate* unmanaged[Cdecl]<IntPtr, uint, void>)at[1];
            Free = (delegate* unmanaged[Cdecl]<IntPtr, void>)at[2];
            NewFile = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, byte*, nuint, IntPtr>)at[3];
            Push = (delegate* unmanaged[Cdecl]<IntPtr, float*, nuint, void>)at[4];
            Finish = (delegate* unmanaged[Cdecl]<IntPtr, void>)at[5];
            Next = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)at[6];
            FreeFile = (delegate* unmanaged[Cdecl]<IntPtr, void>)at[7];
        }
    }

    /// <summary>16 kHz mono. Null when nothing was heard, or the language cannot be used.</summary>
    public Task<string?> HearAsync(short[] pcm16k, SpokenLanguage language, CancellationToken ct = default) => Task.Run(() =>
    {
        lock (_line)
        {
            ct.ThrowIfCancellationRequested();
            string? heard = Hear(pcm16k, language);
            LetGoLater();
            return string.IsNullOrWhiteSpace(heard) ? null : heard;
        }
    }, ct);

    /// <summary>Loads it, so that the first command does not wait for it.</summary>
    public void WarmUp(SpokenLanguage language) => _ = Task.Run(() =>
    {
        lock (_line)
        {
            ModelsFor(language);
            LetGoLater();
        }
    });

    public void LetGo()
    {
        lock (_line) Unload();
    }

    private string? Hear(short[] pcm, SpokenLanguage language)
    {
        if (Library.Found.Value is not { } library || ModelsFor(language) is var models && models == IntPtr.Zero) return null;
        IntPtr file;
        fixed (byte* code = Text(language.Code)) file = library.NewFile(models, code, 0, null, 0);
        if (file == IntPtr.Zero) return null;
        try
        {
            // Half a second of quiet on both sides: a command is often cut right at its first and last word.
            const int quiet = 8_000;
            var sound = new float[pcm.Length + 2 * quiet];
            for (int i = 0; i < pcm.Length; i++) sound[quiet + i] = pcm[i] / 32_768f;
            fixed (float* samples = sound) library.Push(file, samples, (nuint)sound.Length);
            library.Finish(file);
            var words = new StringBuilder();
            for (byte* found; (found = library.Next(file)) != null;) AddWords(words, Marshal.PtrToStringUTF8((IntPtr)found)!);
            return words.ToString().Trim();
        }
        finally
        {
            library.FreeFile(file);
        }
    }

    /// <summary>A word with <c>join</c> belongs to the one before it, without a space.</summary>
    internal static void AddWords(StringBuilder sentence, string json)
    {
        using var words = JsonDocument.Parse(json);
        foreach (var word in words.RootElement.EnumerateArray())
        {
            bool joins = word.TryGetProperty("join", out var join) && join.ValueKind == JsonValueKind.True;
            if (sentence.Length > 0 && !joins) sentence.Append(' ');
            sentence.Append(word.GetProperty("text").GetString());
        }
    }

    private IntPtr ModelsFor(SpokenLanguage language)
    {
        if (_loaded is { } loaded && loaded.File == language.File) return loaded.Models;
        Unload();
        if (Library.Found.Value is not { } library) return IntPtr.Zero;
        IntPtr models;
        fixed (byte* words = Text(Path.Combine(folder, language.File)), detector = Text(Path.Combine(folder, SpokenLanguages.All.Detector.Name)))
            models = library.Load(words, detector, null, 0);
        if (models == IntPtr.Zero) return models;
        library.SetThreads(models, (uint)Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
        _loaded = (language.File, models);
        return models;
    }

    private void LetGoLater()
    {
        int use = ++_uses;
        _ = Task.Delay(KeptLoaded).ContinueWith(_ => { lock (_line) if (use == _uses) Unload(); }, TaskScheduler.Default);
    }

    private void Unload()
    {
        if (_loaded is { } loaded) Library.Found.Value!.Free(loaded.Models);
        _loaded = null;
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text + '\0');
}
