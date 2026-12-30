using Benson.Core.Audio;
using Benson.Core.Networking;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The user's words in the bar while they speak. The Mac has the same tests (OpenMicMediaTests).</summary>
[TestFixture]
[NonParallelizable]
public sealed class LivePreviewTests
{
    private static List<RecognizedWord> Words(string text, double step = 0.3) =>
        [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((w, i) => new RecognizedWord(w, i * step, (i + 1) * step))];

    private static LivePreviewText.Display Shown(string confirmed, string uncertain) => new(confirmed, uncertain);

    [Test]
    public void WordsTwoPassesAgreeOnAreShownPlainly()
    {
        var preview = new LivePreviewText();
        Assert.That(preview.Add(Words("Go to"), 1), Is.EqualTo(Shown("", "Go to")));
        Assert.That(preview.Add(Words("Go to YouTube."), 1.3), Is.EqualTo(Shown("Go to", "YouTube")));
        // A changed word is unconfirmed again, with everything after it.
        Assert.That(preview.Add(Words("Go to you too and"), 2), Is.EqualTo(Shown("Go to", "you too and")));
        Assert.That(preview.Add(Words("go to YouTube, and search"), 2), Is.EqualTo(Shown("go to", "YouTube, and search")));
    }

    /// <summary>What Benson may act on while the user is still talking: all of it, not only what fits in the bar.</summary>
    [Test]
    public void TheWordsHeardSoFarLeaveOutWhatIsNotSure()
    {
        var preview = new LivePreviewText();
        const string all = "Open my terminal and move it to the right and then";
        preview.Add(Words(all), 4);
        Assert.That(preview.Said, Is.Empty, "heard once");
        preview.Add(Words(all + " op"), 3.6);
        Assert.That(preview.Said, Is.EqualTo(all), "a word that is still being said");
        preview.Add(Words("Open my kernel"), 4);
        Assert.That(preview.Said, Is.EqualTo("Open my"), "the passes do not agree on the rest");
    }

    [Test]
    public void AWordStillBeingSaidIsNotShown()
    {
        var preview = new LivePreviewText();
        Assert.That(preview.Add(Words("Open Sport"), 0.62), Is.EqualTo(Shown("", "Open")), "Spotify, half said");
        Assert.That(preview.Add([], 2), Is.EqualTo(LivePreviewText.Display.Empty));
    }

    [Test]
    public void OnlyTheNewestWordsFit_AndALongCommandIsHeardFromASettledWord()
    {
        var preview = new LivePreviewText();
        var words = Words(string.Join(' ', Enumerable.Range(1, 40).Select(i => $"w{i}")));
        preview.Add(words, 12.2);
        Assert.That(preview.Advance(12.2), Is.Null, "nothing agreed yet");
        Assert.That(preview.Add(words, 12.2), Is.EqualTo(Shown("w34 w35 w36 w37 w38 w39 w40", "")));
        Assert.That(preview.Advance(12.2), Is.EqualTo(8.1).Within(0.001), "the last agreed word four seconds from the end");
        // The next pass starts there; the settled words still count.
        var rest = words.Skip(27).Select(w => w with { Start = w.Start - 8.1, End = w.End - 8.1 }).ToList();
        Assert.That(preview.Add(rest, 4.1).Confirmed, Is.EqualTo("w34 w35 w36 w37 w38 w39 w40"));
        Assert.That(preview.Advance(4.1), Is.Null);
    }

    [Test]
    public void WithoutTimesNothingIsCutOff()
    {
        var preview = new LivePreviewText();
        var words = Words("open my calendar", step: 0);
        preview.Add(words, 12);
        preview.Add(words, 12);
        Assert.That(preview.Advance(12), Is.Null);
    }

    [Test]
    public void APreviewPassIsNeverInTheWayOfTheFinalOne()
    {
        static bool Starts(double since = 1_000, bool shows = true, double silence = 20, double speech = 900, bool constrained = false, double lastTook = 0) =>
            LivePreviewPolicy.ShouldStart(since, shows, silence, speech, constrained, lastTook);
        Assert.That(Starts(), Is.True);
        Assert.That(Starts(200), Is.False, "one every 350 ms");
        Assert.That(Starts(200, shows: false), Is.True, "closer together until something shows");
        Assert.That(Starts(silence: 100), Is.False, "the speaker stopped: the final pass is next");
        Assert.That(Starts(speech: 200), Is.False);
        Assert.That(Starts(constrained: true), Is.False, "Energy Saver shows no live words");
        Assert.That(Starts(500, lastTook: 200), Is.False, "a slow computer gets time for other things");
        Assert.That(Starts(600, lastTook: 200), Is.True);
        var endpoint = VoiceLexicon.Active.Endpoint.Earlybird;
        Assert.That(LivePreviewPolicy.MaxSilenceMs + LivePreviewPolicy.LongestPassMs,
            Is.LessThanOrEqualTo(new[] { endpoint.FourPlusWordsMs, endpoint.ThreeWordsMs, endpoint.ShortMs }.Min()), "over before a sentence is taken");
    }

    [Test]
    public void WhatDoesNotFitGoesFromTheFront()
    {
        static bool Fits(string text) => text.Length <= 13;
        Assert.That(LiveCaption.Fitting(("open my", "mail"), Fits), Is.EqualTo(("open my", "mail")));
        Assert.That(LiveCaption.Fitting(("open my calendar", "and"), Fits), Is.EqualTo(("\u2026calendar", "and")));
        Assert.That(LiveCaption.Fitting(("", "Donaudampfschifffahrt"), Fits), Is.EqualTo(("", "Donaudampfschifffahrt")), "one word stays, however long");
    }

    [Test]
    public void SecretsAreNotShown_AndNothingIsRaisedWithoutAChange()
    {
        var caption = new LiveCaption();
        int changes = 0;
        caption.Changed += () => changes++;
        caption.Clear();
        caption.Update("open my", "calendar");
        caption.Update("open my", "calendar");
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(caption.Spoken, Is.EqualTo("Hearing: open my calendar"));
        caption.Update("my card is 4532 0151 1283 0366", "");
        Assert.That(caption.Words.Confirmed, Does.Not.Contain("0366"));
        caption.Clear();
        Assert.That(caption.HasText, Is.False);
    }

    // ---------------- while somebody speaks ----------------

    private static async Task Speak(NameCheckTests.Ears ears, Func<bool> until, int atMostMs = 5_000)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !until() && clock.ElapsedMilliseconds < atMostMs; await Task.Delay(30)) ears.Hum();
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task TheVoicePacksWordsShowWithoutTheName_AndGoWithTheCommand()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true);
        var caption = ears.State.LiveCaption;
        ears.Pack.Hears = "Benson, open my calendar and";
        ears.Hum();
        ears.Partial("benson open your");
        await Speak(ears, () => caption.Words.Confirmed.Length > 0);
        Assert.That(caption.Words, Is.EqualTo(("open my calendar and", "")), "not what the small model heard");

        ears.Say("benson open my calendar and mail");
        Assert.That(caption.HasText, Is.False, "the command is over");
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task WhatAVideoSaysIsNotShown()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Voice.IsOpenMicHeldForMedia = () => true;
        ears.Pack.Hears = "and then she said";
        ears.Hum();
        ears.Partial("and then she said");
        await Speak(ears, () => ears.State.LiveCaption.HasText, atMostMs: 1_200);
        Assert.That(ears.State.LiveCaption.HasText, Is.False);
        Assert.That(ears.Pack.Passes, Is.Zero);
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task AComputerThatTakesLongTriesOnlyOncePerCommand()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true);
        ears.Pack.Hears = "Benson, open my calendar and";
        ears.Pack.TakesMs = LivePreviewPolicy.LongestPassMs + 100;
        ears.Hum();
        ears.Partial("benson open my calendar and");
        // The next one would begin after 1,350 ms. New words keep coming, or the command would be taken and heard once more.
        for (int i = 1; i <= 6; i++)
        {
            await Speak(ears, () => ears.Pack.Passes > 1, atMostMs: 330);
            ears.Partial("benson open my calendar and " + string.Join(' ', Enumerable.Range(1, i).Select(n => $"page{n}")));
        }
        Assert.That(ears.Pack.Passes, Is.EqualTo(1));
    }

    /// <summary>The bar showed something and nothing came of it. The log says why, and copied diagnostics do not say what it was.</summary>
    [Test]
    public void WhatWasShownAndIgnoredIsInTheLog()
    {
        using var ears = new NameCheckTests.Ears { Awake = true };
        ears.Hum();
        ears.Partial("well open");
        ears.State.LiveCaption.Update("well okay", "so");
        ears.Say("well okay so");
        Assert.That(ears.Heard, Is.Empty);
        string line = ears.State.GetRecentLog().Last(l => l.Contains("Ignored"));
        Assert.That(line, Does.Contain("took it for noise. The bar showed: well okay so"));
        Assert.That(DiagnosticsReport.RedactLogLine(line), Does.EndWith("The bar showed: [3 words]"));
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task MutedTheWordsGo()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true);
        ears.Pack.Hears = "Benson, open my calendar and";
        ears.Hum();
        ears.Partial("benson open my");
        await Speak(ears, () => ears.State.LiveCaption.HasText);
        Assert.That(ears.State.LiveCaption.HasText, Is.True);
        ears.State.IsMuted = true;
        ears.Voice.StopAfterCommand();
        Assert.That(ears.State.LiveCaption.HasText, Is.False);
    }
}
