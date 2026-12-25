using System.Runtime.InteropServices;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Windows.Audio;
using Microsoft.ML.OnnxRuntime;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>Benson's own voices with their real files, as they ship. The code is the same on Windows.</summary>
[NonParallelizable]
public class ParadeeVoiceTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Resources", "voice");

    [OneTimeSetUp]
    public void FindTheLibrary()
    {
        // On Linux and Windows the library has the name .NET looks for. On a Mac, where only tests run, it does not.
        if (!OperatingSystem.IsMacOS()) return;
        string native = Path.Combine(AppContext.BaseDirectory, "runtimes", $"osx-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}", "native");
        NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (name, _, _) =>
            name == "onnxruntime" ? NativeLibrary.Load(Path.Combine(native, "libonnxruntime.1.17.1.dylib")) : IntPtr.Zero);
    }

    [TestCase(DarianVoiceChoice.Heart)]
    [TestCase(DarianVoiceChoice.Puck)]
    [TestCase(DarianVoiceChoice.Isabella)]
    [TestCase(DarianVoiceChoice.Fable)]
    public async Task EveryVoiceSpeaks(DarianVoiceChoice choice)
    {
        var log = new List<string>();
        using var voice = new ParadeeVoice(Folder, log.Add);
        Assert.That(voice.IsInstalled, Is.True);
        short[]? said = await voice.SayAsync("I moved the PDF to your Desktop, and Wilfred's chat is open.", choice);
        Assert.That(said, Is.Not.Null, string.Join("; ", log));
        Assert.That(said!.Length / (double)ParadeeVoice.Rate, Is.InRange(2.0, 7.0), "seconds");
        Assert.That(said.Max(s => Math.Abs((int)s)), Is.InRange(6_000, 32_767), "loudness");
        Assert.That(said.Take(ParadeeVoice.Rate / 10).Any(s => Math.Abs((int)s) > 150), Is.True, "starts at once");
        if (Environment.GetEnvironmentVariable("BENSON_VOICE_OUT") is { Length: > 0 } folder) await WriteSentences(voice, choice, folder);
    }

    [Test]
    public async Task ASentenceIsShorterWhenSpokenFaster()
    {
        using var voice = new ParadeeVoice(Folder);
        async Task<int> Length(ReplyVoiceSpeed speed) => (await voice.SayAsync("Three messages are waiting, and the build has passed.", DarianVoiceChoice.Heart, speed: speed))!.Length;
        int slower = await Length(ReplyVoiceSpeed.Slower), normal = await Length(ReplyVoiceSpeed.Normal), faster = await Length(ReplyVoiceSpeed.Faster);
        Assert.That(slower, Is.GreaterThan(normal * 1.05));
        Assert.That(faster, Is.LessThan(normal * 0.95));
    }

    /// <summary>The voices of the Mac app and these are the same, and so is what they are given to read. A word that is not in
    /// the word list is guessed by a small model, and that guess can differ by a sound from one processor to another
    /// ("researchers" with an s or a z): <paramref name="guessed"/> is how many such words a sentence has.</summary>
    [TestCase("Open the window and go to the app.", "ˈOpᵊn ðə wˈɪndO ænd ɡˌO tə ði ˈæp.", "ˈQpᵊn ðə wˈɪndQ and ɡˌQ tə ði ˈap.")]
    [TestCase("I sent a message to Anna about an email to answer.", "ˈI sˈɛnt ɐ mˈɛsɪʤ tʊ ˈɑnə əbˈWt ɐn ˈimˌAl tʊ ˈænsəɹ.", "ˈI sˈɛnt ɐ mˈɛsɪʤ tʊ ˈanə əbˈWt ɐn ˈiːmAl tʊ ˈɑːnsə.")]
    [TestCase("The flight costs $249 and leaves at 13:49.",
        "ðə flˈIt kˈɔsts tˈu hˈʌndɹəd fˈɔɹTi nˈIn dˈɑləɹz ænd lˈivz æt θˌɜɹtˈin fˈɔɹTi nˈIn.",
        "ðə flˈIt kˈɒsts tˈuː hˈʌndɹəd fˈɔːti nˈIn dˈɒləz and lˈiːvz at θˌɜːtˈiːn fˈɔːti nˈIn.")]
    [TestCase("Wilfred's chat is open, and Kenvero has three new stars.",
        "wˈɪlfɹɪdz ʧˈæt ɪz ˈOpᵊn, ænd kɛnvˈɛɹO hæz θɹˈi nˈu stˈɑɹz.",
        "wˈɪlfɹɪdz ʧˈat ɪz ˈQpᵊn, and kɛnvˈAəɹQ haz θɹˈiː njˈuː stˈɑːz.", 2)]
    [TestCase("The FBI and the US team met AI researchers.",
        "ði ˈɛf bˈi ˈI ænd ðə jˈu ˈɛs tˈim mˈɛt ˈA ˈI ɹᵻzˈɜɹʧəɹz.",
        "ði ˈɛf bˈiː ˈI and ðə jˈuː ˈɛs tˈiːm mˈɛt ˈA ˈI ɹɪsˈɜːʧəz.", 1)]
    public void ASentenceSoundsAsOnTheMac(string sentence, string american, string british, int guessed = 0)
    {
        using var voice = new ParadeeVoice(Folder);
        Assert.Multiple(() =>
        {
            foreach (var (expected, isBritish) in new[] { (american, false), (british, true) })
            {
                string said = voice.SoundsOf(sentence, british: isBritish);
                int different = said.Length == expected.Length ? said.Zip(expected).Count(pair => pair.First != pair.Second) : int.MaxValue;
                Assert.That(different, Is.LessThanOrEqualTo(guessed), $"said {said}, expected {expected}");
            }
        });
    }

    [Test]
    public async Task NothingToSayAndNoFilesAreNoError()
    {
        using var voice = new ParadeeVoice(Folder);
        Assert.That(await voice.SayAsync("…", DarianVoiceChoice.Heart), Is.Null);
        Assert.That(await voice.SayAsync("Done.", DarianVoiceChoice.Pico), Is.Null, "the system's voice is not one of these");
        using var none = new ParadeeVoice(Path.Combine(Folder, "nowhere"));
        Assert.That(none.IsInstalled, Is.False);
        Assert.That(await none.SayAsync("Done.", DarianVoiceChoice.Heart), Is.Null);
    }

    /// <summary>For listening to them and for comparing with the Mac: BENSON_VOICE_OUT is a folder with sentences.txt.</summary>
    private static async Task WriteSentences(ParadeeVoice voice, DarianVoiceChoice choice, string folder)
    {
        int i = 0;
        var sounds = new List<string>();
        foreach (string line in await File.ReadAllLinesAsync(Path.Combine(folder, "sentences.txt")))
        {
            sounds.Add($"{line}\t{voice.SoundsOf(line, choice.IsBritish())}");
            if (await voice.SayAsync(line, choice) is { } pcm)
                await File.WriteAllBytesAsync(Path.Combine(folder, $"{choice}-{i:00}.wav"), DarianTextSanitizer.WrapPcm24kMonoInWav(MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray()));
            i++;
        }
        await File.WriteAllLinesAsync(Path.Combine(folder, $"{choice}.tsv"), sounds);
    }
}
