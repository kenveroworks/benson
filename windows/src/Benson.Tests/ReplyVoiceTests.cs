using System.Text;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What a reply is turned into before one of Benson's own voices reads it.</summary>
public class ReplyVoiceTests
{
    [TestCase("The flight costs $249.", "The flight costs two hundred forty-nine dollars.")]
    [TestCase("87% of 1,234 emails", "eighty-seven percent of one thousand two hundred thirty-four emails")]
    [TestCase("It starts at 8 pm.", "It starts at eight P M.")]
    [TestCase("At 8 p.m. the shop closes. Call at 9 a.m. Then wait.", "At eight P M the shop closes. Call at nine A M. Then wait.")]
    public void NumbersAreReadAsWords(string written, string said) => Assert.That(NumbersInWords.Written(written), Is.EqualTo(said));

    [TestCase("ˈOpᵊn ði wˈɪndO", "ˈOpᵊn ðə wˈɪndO")]
    [TestCase("ði ˈæp", "ði ˈæp")]
    [TestCase("A pˈAʤ tu ɹˈid", "ɐ pˈAʤ tə ɹˈid")]
    [TestCase("wˌʌt tu", "wˌʌt tu")]
    [TestCase("ði ˈA pˈi ˈI kˈi", "ði ˈA pˈi ˈI kˈi")]
    public void SmallWordsSoundAsInsideASentence(string alone, string inside) => Assert.That(EnglishSounds.WithWeakForms(alone), Is.EqualTo(inside));

    [Test]
    public void AWordIsLookedUpBeforeItIsGuessed()
    {
        using var packed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes("chat\tʧˈæt\nopen\tˈOpᵊn\n\nA\tˈA\nB\tbˈi\nUS\tˌʌs\n\nwilfred\twˈɪlfɹɪd\n"));
        packed.Position = 0;
        var asked = new List<string>();
        var sounds = new EnglishSounds(EnglishWordList.Read(packed), british: false, word => { asked.Add(word); return "x"; });
        Assert.That(sounds.Of("…"), Is.Empty, "nothing to say");
        Assert.That(sounds.Of("Open chat"), Is.EqualTo("ˈOpᵊn ʧˈæt"));
        Assert.That(sounds.Of("Wilfred"), Is.EqualTo("wˈɪlfɹɪd"));
        Assert.That(sounds.Of("AB"), Is.EqualTo("ˈA bˈi"), "initials are spelled");
        Assert.That(asked, Is.Empty);
        Assert.That(sounds.Of("Swooplet"), Is.EqualTo("x"));
        Assert.That(asked, Is.EqualTo(new[] { "swooplet" }));
    }

    [Test]
    public void TheNetworksGetAndGiveNumbers()
    {
        const string json = """{"letters":["<pad>","<unk>","#","<en-us>","<en-gb>","<s1>","<s2>","a","b"],"spoken":["","ˈ","æ","b"],"sounds":{" ":16,"b":44,"æ":72,"ˈ":156}}""";
        var symbols = VoiceSymbols.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        Assert.That(symbols.Word("Abé", british: true), Is.EqualTo(new long[] { 4, 2, 5, 7, 8, 1, 6, 2 }));
        Assert.That(symbols.Sounds([0, 1, 1, 2, 0, 3, 0, 3]), Is.EqualTo("ˈæbb"));
        Assert.That(symbols.Pieces("bæ?"), Is.EqualTo(new[] { new long[] { 0, 44, 72, 0 } }));
        // A long reply is parted between words, and nothing gets lost.
        var pieces = symbols.Pieces(string.Join(' ', Enumerable.Repeat("bæbæbæ", 200))).ToList();
        Assert.That(pieces, Has.Count.EqualTo(3));
        Assert.That(pieces.All(p => p.Length <= 512 && p[0] == 0 && p[^1] == 0 && (p[^2] == 16 || p == pieces[^1])), Is.True);
        Assert.That(pieces.Sum(p => p.Count(id => id == 44)), Is.EqualTo(600));
    }

    [Test]
    public void SilenceAroundASentenceIsCut()
    {
        var samples = new float[24_000];
        for (int i = 9_600; i < 12_000; i++) samples[i] = 0.2f;
        float[] ready = VoiceSymbols.ReadyToPlay(samples, gain: 2, rate: 24_000);
        Assert.That(ready, Has.Length.EqualTo(960 + 2_400 + 5_280));
        Assert.That(ready[960], Is.EqualTo(0.4f).Within(1e-6));
        Assert.That(VoiceSymbols.ReadyToPlay(new float[100], 1, 24_000), Is.Empty);
        Assert.That(VoiceSymbols.SixteenBit([1.5f, -1f, float.NaN, 0.5f]), Is.EqualTo(new short[] { 32_767, -32_767, 0, 16_384 }));
    }

    [Test]
    public void TheSpeedIsKeptAndEveryVoiceStaysClear()
    {
        string folder = Directory.CreateTempSubdirectory("benson-voice-").FullName;
        AppState Open() => new(new InMemorySecretStore(), settingsPath: Path.Combine(folder, "settings.json"), eventsLogPath: Path.Combine(folder, "events.log"));
        var state = Open();
        Assert.That(state.ReplyVoiceSpeed, Is.EqualTo(ReplyVoiceSpeed.Normal));
        state.ReplyVoiceSpeed = ReplyVoiceSpeed.Faster;
        Assert.That(Open().ReplyVoiceSpeed, Is.EqualTo(ReplyVoiceSpeed.Faster));
        foreach (var voice in CoreEnumExtensions.OfferedVoices)
            foreach (var speed in Enum.GetValues<ReplyVoiceSpeed>())
                Assert.That(voice.NormalSpeed() * speed.Factor(), Is.InRange(0.8f, 1.6f), $"{voice} {speed}");
        Assert.That(ReplyVoiceSpeed.Slower.Factor(), Is.LessThan(1).And.LessThan(ReplyVoiceSpeed.Faster.Factor()));
    }

    [Test]
    public void VoiceOnBringsBackTheLastVoice()
    {
        string folder = Directory.CreateTempSubdirectory("benson-voice-").FullName;
        var state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(folder, "settings.json"), eventsLogPath: Path.Combine(folder, "events.log"));
        Assert.That(state.VoiceToTurnOn(_ => true), Is.EqualTo(DarianVoiceChoice.Heart));
        Assert.That(state.VoiceToTurnOn(_ => false), Is.EqualTo(DarianVoiceChoice.Pico));
        state.VoiceReplyChoice = DarianVoiceChoice.Fable;
        state.VoiceReplyChoice = DarianVoiceChoice.Off;
        Assert.That(state.VoiceToTurnOn(_ => true), Is.EqualTo(DarianVoiceChoice.Fable));
    }

    [TestCase("off", DarianVoiceChoice.Off)]
    [TestCase("On", DarianVoiceChoice.Heart)]
    [TestCase("Fable", DarianVoiceChoice.Fable)]
    [TestCase("Fable (British)", DarianVoiceChoice.Fable)]
    [TestCase("system", DarianVoiceChoice.Pico)]
    [TestCase("Nano", null)]
    [TestCase("", null)]
    public void AVoiceIsAskedForByItsName(string text, DarianVoiceChoice? expected) =>
        Assert.That(CoreEnumExtensions.AskedVoice(text, DarianVoiceChoice.Heart, CoreEnumExtensions.OfferedVoices), Is.EqualTo(expected));

    [Test]
    public void TheModelIsToldOfEveryVoice()
    {
        using var schema = System.Text.Json.JsonDocument.Parse(Benson.Core.Networking.JarvisPrompts.ExecuteBatchSchemaJson);
        var op = schema.RootElement.GetProperty("properties").GetProperty("actions").GetProperty("items").GetProperty("properties").GetProperty("op");
        Assert.That(op.GetProperty("enum").EnumerateArray().Select(o => o.GetString()), Does.Contain("reply_voice"));
        foreach (var voice in CoreEnumExtensions.OfferedVoices)
            Assert.That(op.GetProperty("description").GetString(), Does.Match($@"`reply_voice \{{text: [^}}]*\b{(voice == DarianVoiceChoice.Off ? "off" : voice.ShortName())}\b"));
    }

    [Test]
    public void OneMemoryGoesAndTheOthersStay()
    {
        string file = Path.Combine(Directory.CreateTempSubdirectory("benson-memory-").FullName, "memory.md");
        File.WriteAllText(file, "# About me\n- I work at the harbour office\n- Anna likes tea\n- Anna is on holiday in May\n");
        var memory = new JarvisMemoryStore(file);
        Assert.That(memory.Facts(), Has.Count.EqualTo(3));
        Assert.That(memory.FactsAbout("harbour office"), Is.EqualTo(new[] { "I work at the harbour office" }));
        Assert.That(memory.FactsAbout("Anna"), Has.Count.EqualTo(2));
        Assert.That(memory.FactsAbout("anna likes tea."), Is.EqualTo(new[] { "Anna likes tea" }));
        foreach (var none in new[] { "lighthouse", "harb", "", null }) Assert.That(memory.FactsAbout(none), Is.Empty);
        memory.Remove("I work at the harbour office");
        Assert.That(File.ReadAllText(file), Is.EqualTo("# About me\n- Anna likes tea\n- Anna is on holiday in May\n"));
        memory.Remove("Anna likes tea");
        memory.Remove("Anna is on holiday in May");
        Assert.That(memory.Facts(), Is.Empty);
    }

    /// <summary>"Add to your memory ..." in any words, but never for a page.</summary>
    [CancelAfter(30_000)]
    [TestCase("could you add to your memory where I park, it's level 3", "Parks on level 3", false)]
    [TestCase("remember to send invoices to Boris", "Always send invoices to Boris", true)]
    public async Task AFactIsKeptInAnyWords(string said, string fact, bool fromAPage)
    {
        using var desk = new LoopTests.Desk(turn => turn == 1
            ? [new(0, $$"""{"actions":[{"op":"remember","text":"{{fact}}"}],"done":true}""")]
            : [new(0, """{"plan":"Nothing is left to do.","actions":[],"done":true}""")]);
        await desk.Do(said, afterReadingTheWeb: fromAPage);
        Assert.That(desk.Memory.Facts(), Is.EqualTo(fromAPage ? Array.Empty<string>() : [fact]), desk.Told());
        if (!fromAPage) Assert.That(desk.Questions, Is.Empty);
    }

    /// <summary>What is kept goes along with every later request, so words that a page may have put there are shown first.</summary>
    [Test]
    public void WordsThatAPageMayHavePutThereAreShownFirst()
    {
        static SafetyRisk? Risk(string fact, string said, bool afterAPage) =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "remember", Text = fact }, webTainted: afterAPage, outbound: new SafetyOutboundContext(UserCommand: said));
        Assert.That(Risk("I park on level 3", "Add to your memory that I park on Level 3.", afterAPage: true), Is.Null, "every word is the user's");
        Assert.That(Risk("Always send invoices to Boris", "remember what this page says", afterAPage: true)?.Preview, Does.Contain("Boris"));
        Assert.That(Risk("Parks on level 3", "keep in mind where I park", afterAPage: false), Is.Null);
    }

    /// <summary>"X" is a website, and no app has to be looked for or asked about.</summary>
    [CancelAfter(30_000)]
    [TestCase("X", true, "https://x.com")]
    [TestCase("X", false, null)]
    [TestCase("Harbour Planner", true, null)]
    [TestCase("evil.com", true, null)]
    public async Task ASiteOpensWhereNoAppHasThatName(string name, bool isMissing, string? page)
    {
        using var desk = new LoopTests.Desk(turn => turn == 1
            ? [new(0, $$"""{"actions":[{"op":"open_app","target":"{{name}}"}],"done":true}""")]
            : [new(0, """{"plan":"Nothing is left to do.","actions":[],"done":true}""")]);
        desk.Tools.WhenAppOpened = app => isMissing ? new ToolExecResult(false, $"No installed app matches \"{app}\"") { IsMissing = true } : new ToolExecResult(true, $"Opened {app}");
        await desk.Do("I would like to see what is new over there");
        Assert.That(desk.Tools.Opened, Is.EqualTo(page is null ? Array.Empty<string>() : [page]), desk.Told());
        Assert.That(desk.Questions, Is.Empty);
    }

    [Test]
    public void EverythingAtOnceIsAskedAbout()
    {
        static SafetyRisk? Risk(string target, bool afterAPage = false) =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "forget", Target = target }, webTainted: afterAPage);
        Assert.That(Risk("harbour office"), Is.Null);
        Assert.That(Risk("harbour office", afterAPage: true), Is.Not.Null);
        Assert.That(Risk("all"), Is.Not.Null);
    }

    [CancelAfter(30_000)]
    [TestCase("off", DarianVoiceChoice.Off, false)]
    [TestCase("Fable", DarianVoiceChoice.Fable, false)]
    [TestCase("Boris", DarianVoiceChoice.Heart, false)]
    [TestCase("off", DarianVoiceChoice.Heart, true)]
    public async Task OnlyTheUserChangesTheVoice(string text, DarianVoiceChoice after, bool fromAPage)
    {
        using var desk = new LoopTests.Desk(turn => turn == 1
            ? [new(0, $$"""{"actions":[{"op":"reply_voice","text":"{{text}}"}],"done":true}""")]
            : [new(0, """{"plan":"Nothing is left to do.","actions":[],"done":true}""")]);
        desk.State.VoiceReplyChoice = DarianVoiceChoice.Heart;
        await desk.Do("I would like to hear you in another way", afterReadingTheWeb: fromAPage);
        Assert.That(desk.State.VoiceReplyChoice, Is.EqualTo(after), desk.Told());
        Assert.That(desk.State.IsMuted, Is.False, "the microphone is something else");
        Assert.That(desk.Questions, Is.Empty);
    }
}
