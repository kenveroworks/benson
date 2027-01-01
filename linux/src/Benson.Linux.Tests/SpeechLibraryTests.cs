using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Benson.Core.Models;
using Benson.Linux.Platform.Input;
using Benson.Windows.Audio;
using Microsoft.ML.OnnxRuntime;
using NUnit.Framework;
using SherpaOnnx;

namespace Benson.Linux.Tests;

/// <summary>A computer that refuses to load the speech library. The code is the same on Windows, where Smart App Control does.</summary>
[NonParallelizable]
public sealed class SpeechLibraryTests
{
    [TearDown]
    public void UseTheRealOne() => SherpaLibrary.Pretended.Value = null;

    [Test]
    public void TheLibraryBensonShipsLoads()
    {
        Assert.That(SherpaLibrary.Problem, Is.Null);
        Assert.That(SherpaLibrary.Note, Is.Null);
    }

    /// <summary>Benson then runs the voice pack itself. Without its files that ends with an exception, as everything else
    /// does that Benson catches.</summary>
    [Test]
    public void NothingOfABlockedLibraryIsCreated()
    {
        SherpaLibrary.Pretended.Value = "blocked by a rule";
        var talk = new VadModelConfig();
        talk.SileroVad.Model = Path.Combine(Path.GetTempPath(), "not-there", "silero.onnx");
        var words = new OfflineRecognizerConfig();
        words.ModelConfig.Tokens = Path.Combine(Path.GetTempPath(), "not-there", "tokens.txt");
        Assert.That(() => SherpaLibrary.Talk(talk, 30), Throws.InstanceOf<OnnxRuntimeException>());
        Assert.That(() => SherpaLibrary.Words(words), Throws.InstanceOf<OnnxRuntimeException>());
        Assert.That(() => SherpaLibrary.Voices(new SpeakerEmbeddingExtractorConfig()), Throws.TypeOf<DllNotFoundException>().With.Message.EqualTo("blocked by a rule"));
        Assert.That(SherpaLibrary.Note, Does.StartWith("The voice pack cannot load"));
    }

    [Test]
    public void TheNextLibraryIsTakenWhenTheFirstIsRefused()
    {
        string ours = Directory.EnumerateFiles(AppContext.BaseDirectory, "libonnxruntime*", SearchOption.AllDirectories)
            .First(f => f.Contains(OperatingSystem.IsMacOS() ? "osx-arm64" : "linux-x64") || Path.GetDirectoryName(f) == AppContext.BaseDirectory.TrimEnd('/'));
        static IntPtr Refused() => throw new DllNotFoundException("An Application Control policy has blocked this file.");
        Assert.That(OnnxLibrary.Find(Refused, [ours]).Library, Is.Not.EqualTo(IntPtr.Zero));
        Assert.That(OnnxLibrary.Find(Refused, []), Is.EqualTo((IntPtr.Zero, "An Application Control policy has blocked this file.")));
        Assert.That(OnnxLibrary.Find(Refused, [Path.Combine(Path.GetTempPath(), "not-there.dll")]).Problem, Does.StartWith("An Application Control"));
        string other = OperatingSystem.IsMacOS() ? "/usr/lib/libSystem.B.dylib" : "libc.so.6";
        Assert.That(OnnxLibrary.Find(() => NativeLibrary.Load(other), []).Problem, Is.Not.Empty, "a library that is something else");
    }

    /// <summary>One that is created anywhere else ends the app on such a computer, when .NET cleans it up.</summary>
    [Test]
    public void OnlyOnePlaceCreatesThem()
    {
        string audio = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "..", "windows", "src", "Benson.Windows");
        if (!Directory.Exists(audio)) Assert.Ignore("The sources are not here.");
        var places = Directory.EnumerateFiles(audio, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f) is var code && (code.Contains("new VoiceActivityDetector(") || code.Contains("new OfflineRecognizer(") || code.Contains("new SpeakerEmbeddingExtractor(")))
            .Select(Path.GetFileName);
        Assert.That(places, Is.EqualTo(new[] { "SherpaLibrary.cs" }));
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}

public sealed class StoppedClickTests
{
    /// <summary>Stopping Benson in the middle of a click must not leave the button down.</summary>
    [Test]
    public async Task AButtonThatWentDownComesUp()
    {
        using var stop = new CancellationTokenSource();
        var backend = new StopsOnPress(stop);
        using var injector = new LinuxInputInjector(backend, new FakeMonitor());
        try { await injector.ClickAsync(new PointD(100, 100), doubleClick: true, ct: stop.Token); }
        catch (OperationCanceledException) { }
        Assert.That(backend.Buttons, Is.EqualTo(new[] { "down", "up" }));
    }

    private sealed class StopsOnPress(CancellationTokenSource stop) : IInputBackend
    {
        public readonly List<string> Buttons = [];
        private PointD _pointer = new(100, 100);
        public string Name => "stops";
        public bool IsAvailable => true;
        public PointD PointerPosition() => _pointer;
        public void MovePointer(PointD point) => _pointer = point;
        public void Button(int button, bool down)
        {
            Buttons.Add(down ? "down" : "up");
            if (down) stop.Cancel();
        }
        public void Scroll(int verticalClicks, int horizontalClicks) { }
        public void Key(uint keysym, bool down) { }
        public void TypeCodePoint(int codePoint) { }
        public void EndTyping() { }
        public void Flush() { }
        public bool IsCapsLockOn() => false;
        public bool HoldsModifier() => false;
        public void Dispose() { }
    }
}
