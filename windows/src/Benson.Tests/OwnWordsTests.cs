using Benson.Core.Audio;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A name that was misheard once is heard right after it was typed or spelled.</summary>
[TestFixture]
public sealed class OwnWordsTests
{
    private sealed class FewWords : IEverydayWords
    {
        private static readonly HashSet<string> Known = [.. ("write to can about the invoice ask please open text pepper add list tell late hen it is that for with calendar and we meet on tuesday at "
            + "three in small room next stairs bring report core vexer stop yes allow cancel send what a good name cat").Split(' ')];
        public bool? Contains(string word) => Known.Contains(word);
    }

    private IReadOnlyList<OwnWord> _kept = [];
    private double _now;

    private OwnWords Words(bool hasList = true)
    {
        _kept = [];
        return new OwnWords(() => _kept, words => _kept = words, hasList ? new FewWords() : null, clock: () => _now);
    }

    private void Said(OwnWords own, string text, double at) { _now = at; own.Heard(text); }
    private void Typed(OwnWords own, string text, double at) { _now = at; own.Typed(text); }
    private string Kept => string.Join("; ", _kept.Select(word => $"{word.Name}={string.Join('|', word.Heard)}"));

    [Test]
    public void TypingItRightTeachesIt()
    {
        var own = Words();
        Said(own, "Write to can vero about the invoice.", 10);
        Typed(own, "write to Kanvero about the invoice", 30);
        Assert.That(Kept, Is.EqualTo("Kanvero=can vero"));
        Assert.That(own.Corrected("Ask can vero, please."), Is.EqualTo("Ask Kanvero, please."));
        Assert.That(own.Corrected("Open can vero.", exactly: true), Is.EqualTo("Open Kanvero."));
        Assert.That(own.Corrected("ask kan varo"), Is.EqualTo("ask Kanvero"), "and what sounds like it");
    }

    [Test]
    public void SpellingItTeachesIt()
    {
        Assert.That(OwnWords.Spelled("No, it's K-A-N-V-E-R-O."), Is.EqualTo("Kanvero"));
        Assert.That(OwnWords.Spelled("it is k a n v e r o"), Is.EqualTo("Kanvero"));
        Assert.That(OwnWords.Spelled("Is a U S site open?"), Is.Null);
        Assert.That(OwnWords.Spelled("I need a plan"), Is.Null);
        var own = Words();
        Said(own, "Tell zy lo I'm late", 10);
        Said(own, "X Y L O", 20);
        Assert.That(Kept, Is.Empty, "a different first sound is no match");
        Said(own, "Tell hen vero I'm late", 30);
        Said(own, "H E N V E R I O", 40);
        Assert.That(Kept, Is.EqualTo("Henverio=hen vero"));
    }

    [Test]
    public void OtherWordsTeachNothing()
    {
        var own = Words();
        Said(own, "Open Brave", 10);
        Typed(own, "open Figma", 12);
        Typed(own, "what is a good name for a cat", 14);
        Assert.That(Kept, Is.Empty);
        Said(own, "Write to can vero", 20);
        Typed(own, "Kanvero", 20 + OwnWords.CorrectionSeconds + 1);
        Assert.That(Kept, Is.Empty, "much later it is about something else");
    }

    /// <summary>An everyday word stays what it is, and so does every word that tells Benson what to do.</summary>
    [Test]
    public void EverydayWordsAreNeverReplaced()
    {
        var own = Words();
        Said(own, "Text pepper", 10);
        Typed(own, "text Peppar", 12);
        Assert.That(Kept, Is.EqualTo("Peppar="));
        Assert.That(own.Corrected("Add pepper to the list"), Is.EqualTo("Add pepper to the list"));
        Assert.That(OwnWords.Misheard("Stopp", "stop", isSpelled: true), Is.Null);
        own.Add("Stopp"); own.Add("Yess"); own.Add("Alow");
        foreach (string said in new[] { "stop", "yes", "allow", "cancel", "send it" }) Assert.That(own.Corrected(said), Is.EqualTo(said));
    }

    [Test]
    public void OneThingHeardMeansOneName()
    {
        var own = Words();
        own.Add("Kanvero", heard: "can vero");
        own.Add("Canvaro", heard: "can vero");
        Assert.That(Kept, Is.EqualTo("Kanvero=; Canvaro=can vero"));
        own.Add("kanvero");
        Assert.That(own.Text, Is.EqualTo("Canvaro, kanvero"), "spelled the way it was written last");
        for (int i = 0; i < 250; i++) own.Add($"Name{i}x");
        Assert.That(_kept, Has.Count.EqualTo(OwnWords.Most));
    }

    [Test]
    public void TheFieldInSettingsKeepsWhatWasLearned()
    {
        var own = Words();
        own.Add("Kanvero", heard: "can vero");
        own.Add("Xylo");
        own.Keep("Kanvero, Athena,, athena ");
        Assert.That(Kept, Is.EqualTo("Kanvero=can vero; Athena="));
        own.Keep("");
        Assert.That(Kept, Is.Empty);
    }

    /// <summary>A computer without a word list: nothing is guessed, and a correction of several words still counts.</summary>
    [Test]
    public void WithoutAWordListItIsMoreCareful()
    {
        var own = Words(hasList: false);
        Said(own, "Text pepper", 10);
        Typed(own, "text Peppar", 12);
        Assert.That(own.Corrected("Add pepper to the list"), Is.EqualTo("Add pepper to the list"));
        Said(own, "Write to can vero", 20);
        Typed(own, "write to Kanvero", 22);
        Assert.That(own.Corrected("Ask can vero"), Is.EqualTo("Ask Kanvero"));
        Assert.That(own.Corrected("Ask kan varo"), Is.EqualTo("Ask kan varo"));
    }

    [Test]
    public void AFullListCostsNoTime()
    {
        var own = Words();
        for (int i = 0; i < OwnWords.Most; i++) own.Add($"Qor{i}vexa", heard: $"core {i} vexer");
        const string said = "Open the calendar and write to core 7 vexer that we meet on Tuesday at three in the small room next to the stairs and bring the report";
        List<double> times = [];
        for (int i = 0; i < 15; i++)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Assert.That(own.Corrected(said), Does.Contain("Qor7vexa"));
            times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        times.Sort();
        TestContext.Out.WriteLine($"OWN WORDS: {times[7]:0.00} ms");
        Assert.That(times[7], Is.LessThan(60));
    }
}
