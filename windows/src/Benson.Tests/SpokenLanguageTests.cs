using System.IO.Compression;
using System.Net;
using System.Text;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The languages that can be picked in Settings, and their files. The Mac has the same tests.</summary>
[TestFixture]
public sealed class SpokenLanguageTests
{
    private string _folder = "";

    [SetUp]
    public void Folder() => _folder = Directory.CreateDirectory(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"languages-{Guid.NewGuid():N}")).FullName;

    [TearDown]
    public void Away() => Directory.Delete(_folder, recursive: true);

    private AppState State() => new(new InMemorySecretStore(), settingsPath: Path.Combine(_folder, "settings.json"), eventsLogPath: Path.Combine(_folder, "events.log"));

    [Test]
    public void EveryLanguageHasItsFile()
    {
        var all = SpokenLanguages.All;
        Assert.That(all.Languages, Has.Count.GreaterThan(70));
        Assert.That(all.Languages.Select(static l => l.Code), Is.Unique);
        Assert.That(all.Languages.Select(static l => l.Name), Is.Unique);
        Assert.That((all.Find("en"), all.Find(""), all.Find(null)), Is.EqualTo(((SpokenLanguage?)null, (SpokenLanguage?)null, (SpokenLanguage?)null)), "the voice pack is for English");
        foreach (var language in all.Languages) Assert.That(all.NeededFor(language), Has.Count.EqualTo(2), language.Name);
        foreach (var file in all.Files.Append(all.Detector))
        {
            Assert.That(file.Packed.Bytes, Is.LessThan(45_000_000), "Settings says about 35 MB");
            Assert.That(file.Size, Is.GreaterThan(file.Packed.Bytes));
        }
    }

    [Test]
    public void APickedLanguageTakesTheCommands()
    {
        var english = new SpeechLanguagePlan(["en-GB"], new HashSet<string>());
        Assert.That(english.UsesSystemEngineForCommands, Is.False);
        var hindi = english with { Picked = SpokenLanguages.All.Find("hi") };
        Assert.That(hindi.UsesSystemEngineForCommands, Is.True, "the voice pack does not get them");
        Assert.That(hindi.PrimaryLanguage, Is.EqualTo("hi"));
        Assert.That(hindi.LiveWordsFitTheLanguage, Is.False, "the live words are English");
        Assert.That(hindi.ComputerLanguageName, Is.EqualTo(english.ComputerLanguageName), "the computer's own stays what it is");
    }

    [TestCase("""[{"text":"Abre","start":0.1,"end":0.4},{"text":"el calendario","start":0.5,"end":1},{"text":".","join":true,"start":1,"end":1}]""", "Abre el calendario.")]
    [TestCase("""[{"text":"打","start":0,"end":1},{"text":"开","join":true,"start":1,"end":2}]""", "打开")]
    [TestCase("[]", "")]
    public void WordsBecomeASentence(string json, string expected)
    {
        var sentence = new StringBuilder();
        TinySpeech.AddWords(sentence, json);
        Assert.That(sentence.ToString(), Is.EqualTo(expected));
    }

    [Test]
    public async Task OnlyTheRightFileIsUnpacked()
    {
        string packed = Path.Combine(_folder, "a.gz"), target = Directory.CreateDirectory(Path.Combine(_folder, "there")).FullName;
        await using (var to = new GZipStream(File.Create(packed), CompressionMode.Compress)) await to.WriteAsync("hello hello hello hello"u8.ToArray());
        LanguageFile Of(string name, long size) => new(name, new(name + ".gz", new FileInfo(packed).Length, new string('0', 64), "https://example.org/" + name), size);

        Assert.ThrowsAsync<InvalidDataException>(() => SpokenLanguages.UnpackAsync(packed, Of("b.tzf", 22), target, CancellationToken.None));
        Assert.That(Directory.GetFiles(target), Is.Empty, "nothing of a wrong file is kept");
        await SpokenLanguages.UnpackAsync(packed, Of("a.tzf", 23), target, CancellationToken.None);
        Assert.That(SpokenLanguages.IsThere(Of("a.tzf", 23), target), Is.True);
        Assert.That(SpokenLanguages.IsThere(Of("b.tzf", 23), target), Is.False);

        await File.WriteAllTextAsync(Path.Combine(target, "old.tzf"), "old");
        SpokenLanguages.KeepOnly([Of("a.tzf", 23)], target);
        Assert.That(Directory.GetFiles(target).Select(Path.GetFileName), Is.EqualTo(new[] { "a.tzf" }));
    }

    private sealed class Away404 : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Asked);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>Until its file is here everything stays as it was, and a download that fails says so and can be tried again.</summary>
    [Test, CancelAfter(20_000)]
    public async Task WithoutItsFileNothingChanges()
    {
        var state = State();
        var away = new Away404();
        var setup = new SpokenLanguageSetup(state, Path.Combine(_folder, "files"), isHere: static () => true, client: () => new HttpClient(away, disposeHandler: false));
        setup.Pick("ja");
        await setup.Fetching;
        Assert.That((state.SpokenLanguage, state.SpokenLanguageInUse, state.SpokenLanguageFailed), Is.EqualTo(("ja", (SpokenLanguage?)null, true)));
        Assert.That(state.SpeechPlan.Picked, Is.Null);
        int before = away.Asked;
        setup.Pick("ja");
        await setup.Fetching;
        Assert.That(away.Asked, Is.GreaterThan(before), "picked once more, it is tried again");
        setup.Pick("");
        Assert.That((state.SpokenLanguage, state.SpokenLanguageFailed, state.SpokenLanguageNote), Is.EqualTo(("", false, (string?)null)));
    }

    [Test]
    public void AFileThatIsThereIsUsedAtOnce()
    {
        var state = State();
        string files = Directory.CreateDirectory(Path.Combine(_folder, "files")).FullName;
        var japanese = SpokenLanguages.All.Find("ja")!;
        foreach (var file in SpokenLanguages.All.NeededFor(japanese))
            using (var there = File.Create(Path.Combine(files, file.Name))) there.SetLength(file.Size);
        var setup = new SpokenLanguageSetup(state, files, isHere: static () => true, client: static () => throw new InvalidOperationException("nothing is to be downloaded"));
        setup.Pick("ja");
        Assert.That(state.SpokenLanguageInUse, Is.EqualTo(japanese));
        Assert.That(state.SpeechPlan.PrimaryLanguage, Is.EqualTo("ja"));
        setup.Pick("");
        Assert.That(state.SpokenLanguageInUse, Is.Null);
        Assert.That(Directory.GetFiles(files), Is.Empty, "its files go when it is no longer wanted");
    }

    private static SpeechLanguagePlan Set(string language, params string[] system) => new([language, "en-US"], new HashSet<string>(system));

    [TestCase("bn-IN", "bn"), TestCase("hi_IN.UTF-8", "hi"), TestCase("zh-TW", "zh-Hant"), TestCase("zh-Hans-CN", "zh-Hans"), TestCase("nb-NO", "no-Bokm\u00E5l"), TestCase("sr-Latn-RS", "sr-Latn")]
    public void OnlyALanguageNothingHereKnowsIsAskedAbout(string computer, string code) =>
        Assert.That(LanguageOffer.For(Set(computer))?.Code, Is.EqualTo(code));

    [Test]
    public void NobodyElseIsAsked()
    {
        foreach (string known in new[] { "en-ZA", "de-DE", "pt_BR.UTF-8", "uk", "C", "fil-PH", "xx-XX" }) Assert.That(LanguageOffer.For(Set(known)), Is.Null, known);
        Assert.That(LanguageOffer.For(Set("ja-JP", "ja")), Is.Null, "the system's own recognition knows it");
        Assert.That(LanguageOffer.For(Set("bn-IN") with { Picked = SpokenLanguages.All.Find("hi") }), Is.Null, "one was picked");
    }

    [Test]
    public async Task ItIsAskedOnce_AndAYesGetsIt()
    {
        var state = State();
        (state.HasCompletedOnboarding, state.PreferredSpeechLanguages) = (true, ["bn-IN"]);
        string files = Directory.CreateDirectory(Path.Combine(_folder, "files")).FullName;
        var bengali = SpokenLanguages.All.Find("bn")!;
        foreach (var file in SpokenLanguages.All.NeededFor(bengali))
            using (var there = File.Create(Path.Combine(files, file.Name))) there.SetLength(file.Size);
        var setup = new SpokenLanguageSetup(state, files, isHere: static () => true, client: static () => throw new InvalidOperationException("nothing is to be downloaded"));
        var shown = new List<SpokenLanguage?>();
        state.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.OfferedLanguage)) shown.Add(state.OfferedLanguage); };
        await setup.OfferOnceAsync(TimeSpan.Zero, TimeSpan.Zero);
        await setup.OfferOnceAsync(TimeSpan.Zero, TimeSpan.Zero);
        Assert.That(shown, Is.EqualTo(new[] { bengali, null }));
        await setup.AnswerOfferAsync(true);
        Assert.That(state.SpokenLanguage, Is.Empty, "the card is gone");

        state.OfferedLanguage = bengali;
        await setup.AnswerOfferAsync(false);
        Assert.That((state.OfferedLanguage, state.SpokenLanguage), Is.EqualTo(((SpokenLanguage?)null, "")));
        state.OfferedLanguage = bengali;
        await setup.AnswerOfferAsync(true);
        Assert.That(state.SpokenLanguageInUse, Is.EqualTo(bengali));
        Assert.That(state.ReplyText, Is.EqualTo(LanguageOffer.Added("Bengali")));
    }

    [Test]
    public void ABuildWithoutTheRecognizerDownloadsNothing()
    {
        var state = State();
        var setup = new SpokenLanguageSetup(state, _folder, isHere: static () => false, client: static () => throw new InvalidOperationException("nothing is to be downloaded"));
        setup.Pick("ja");
        Assert.That((setup.IsOffered, state.SpokenLanguageInUse, setup.Fetching.IsCompleted), Is.EqualTo((false, (SpokenLanguage?)null, true)));
    }

    [Test]
    public void AutomaticIsTheFirstChoice()
    {
        var choices = SpokenLanguageSetup.Choices(new SpeechLanguagePlan(["en-US"], new HashSet<string>())).ToList();
        Assert.That(choices[0].Code, Is.Empty);
        Assert.That(choices[0].Name, Does.StartWith("Automatic ("));
        Assert.That(choices, Has.Count.EqualTo(SpokenLanguages.All.Languages.Count + 1));
    }
}
