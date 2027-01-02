using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// From the last word to the first step: the end of speech counted from the audio, the fallback timer, the page that is
/// still opening, and the early draft. The Mac has the same tests (TurnEndTests, FirstStepTests).
/// </summary>
[TestFixture]
public sealed class FirstStepTests
{
    private static ActionStep Step(string op) => new() { Op = op };

    private static ModelPlanResponse Plan(bool done, params string[] ops) =>
        new() { Say = "On it.", Done = done, Actions = [.. ops.Select(Step)] };

    // End of speech from the audio

    [Test]
    public void QuietAudioEndsSpeechBeforeSileroSaysSo()
    {
        static bool Quiet(float rms, double after, float probability = 0.85f, double blockEndedAfter = 0.05) =>
            RmsHysteresisVad.HasGoneQuiet(rms, 0.002f, 100, 100 + after, new VadSnapshot(true, true, probability, 100 + blockEndedAfter));
        Assert.That(Quiet(0.0005f, 0.16), Is.True, "Silero's block still holds the last word");
        Assert.That(Quiet(0.0005f, 0.10), Is.False, "a gap between two words");
        Assert.That(Quiet(0.0100f, 0.16), Is.False, "loud again");
        Assert.That(Quiet(0.0005f, 0.40, 0.85f, 0.38), Is.False, "a soft voice that Silero still hears");
        Assert.That(Quiet(0.0005f, 0.40, 0.05f, 0.38), Is.True);
        Assert.That(RmsHysteresisVad.HasGoneQuiet(0, 0.002f, 0, 100, new VadSnapshot(true, true, 1f, 100)), Is.False);
    }

    [Test]
    public void TheQuietIsCountedFromTheLastLoudFrame()
    {
        // Silero holds on to the last word for a while: 20 ms frames, loud until 1.0 s, Silero active until 1.12 s.
        double SilenceAt(double t, bool commandActive)
        {
            var vad = new RmsHysteresisVad();
            double silence = 0;
            for (double now = 0.02; now <= t + 0.001; now += 0.02)
            {
                bool heard = now <= 1.121;
                silence = vad.Update(now <= 1.001 ? 0.05f : 0.0005f,
                    new VadSnapshot(true, heard, heard ? 0.85f : 0.05f, now), now, commandActive).SilenceDurationMs;
            }
            return silence;
        }
        Assert.That(SilenceAt(1.20, commandActive: true), Is.EqualTo(200).Within(5));
        Assert.That(SilenceAt(1.20, commandActive: false), Is.EqualTo(80).Within(5), "outside a command Silero decides, as before");
    }

    [Test]
    public void ASoftVoiceKeepsTheTurnOpen()
    {
        var vad = new RmsHysteresisVad();
        double silence = 0;
        for (double now = 0.02; now < 1.6; now += 0.02)
            silence = vad.Update(now <= 1.001 ? 0.05f : 0.001f, new VadSnapshot(true, true, 0.85f, now), now, true).SilenceDurationMs;
        Assert.That(silence, Is.Zero);
    }

    // Fallback timer

    [Test]
    public void TheFallbackTimerStandsBackWhilePausesAreHeard()
    {
        static int? More(int pause = 0, int heard = 9_999, int target = 460, int? resumed = null, int text = 850, int fallback = 850) =>
            VoiceEndpointPolicy.FallbackExtensionMs(pause, heard, target, resumed, text, fallback);
        Assert.That(More(pause: 360, heard: 20), Is.EqualTo(200), "a pause that is still too short runs on");
        Assert.That(More(resumed: 100), Is.EqualTo(750), "the speaker went on and the words are not here yet");
        Assert.That(More(), Is.Null, "a loud room: no pause was ever heard");
        Assert.That(More(pause: 470, heard: 20), Is.Null, "the pause is long enough");
        Assert.That(More(resumed: 900, text: 1_700), Is.Null, "a noise, not words");
        Assert.That(More(pause: 200, heard: 20, text: 1_900), Is.Null, "sounds that come and go never hold a command for long");
        Assert.That(More(pause: 1_000, heard: 20, target: 2_200, text: 2_500), Is.EqualTo(1_300), "a longer wait is kept");
    }

    [Test]
    public void WhoeverIsStillTalkingIsNotCutByTheTimer()
    {
        static int? More(int? voice, int text = 850) => VoiceEndpointPolicy.FallbackExtensionMs(0, 9_999, 460, null, text, 850, msSinceVoice: voice);
        Assert.That(More(40), Is.EqualTo(200), "a word the live transcript does not get");
        Assert.That(More(40, 3_000), Is.EqualTo(200));
        Assert.That(More(40, 5_000), Is.Null, "a noise that never stops");
        Assert.That(More(400), Is.Null, "a loud room in which nobody goes on");
        Assert.That(More(null), Is.Null);
    }

    [TestCase(460, 1, 30, 460)]
    [TestCase(460, 2, 12, 700)]
    [TestCase(460, 3, 8, 460, Description = "short orders one after the other")]
    [TestCase(1_200, 3, 30, 1_200)]
    public void ARequestThatWentOnTwiceGetsMoreTimeAtItsNextPauses(int target, int pieces, int words, int expected) =>
        Assert.That(VoiceEndpointPolicy.TargetSilenceMs(target, pieces, words), Is.EqualTo(expected));

    /// <summary>
    /// "... to the office, [a third of a second] and ...": the command is handed over in the pause, and what follows is something new
    /// that Benson has to wait for. Without a command in between it is the same sentence.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void TheVoiceThatGoesOnAfterACommandIsNoticedAtOnce(bool isHandedOver)
    {
        var vad = new RmsHysteresisVad();
        int onsets = 0;
        void Hear(double from, double to, float rms)
        {
            for (double now = from; now < to - 0.001; now += 0.02)
                if (vad.Update(rms, null, now, commandActive: true).SpeechOnset) onsets++;
        }
        Hear(0.02, 1.0, 0.05f);
        Assert.That(onsets, Is.EqualTo(1));
        Hear(1.0, 1.34, 0.0002f);
        if (isHandedOver) vad.NoteHandOver();
        Hear(1.34, 1.40, 0.0002f);
        Assert.That(onsets, Is.EqualTo(1), "quiet is no beginning");
        Hear(1.40, 1.60, 0.05f);
        Assert.That(onsets, Is.EqualTo(isHandedOver ? 2 : 1));
    }

    // A page that is still opening

    [Test]
    public void OnlyStepsThatDoNotNeedThePageRunBeforeItIsThere()
    {
        var direct = OpeningPagePolicy.Runnable(Plan(true, "open_url"));
        Assert.That(direct.Actions.Select(a => a.Op), Is.EqualTo(new[] { "open_url" }));
        Assert.That(direct.Done, Is.True);
        Assert.That(direct.Say, Is.EqualTo("On it."));

        var blind = OpeningPagePolicy.Runnable(Plan(true, "click", "type_text"));
        Assert.That(blind.Actions, Is.Empty);
        Assert.That(blind.Done, Is.False);
        Assert.That(blind.NeedScreenshot, Is.True);
        Assert.That(blind.Say, Is.Null);

        var mixed = OpeningPagePolicy.Runnable(Plan(true, "wait_for", "open_url", "key", "open_app"));
        Assert.That(mixed.Actions.Select(a => a.Op), Is.EqualTo(new[] { "open_url" }), "nothing after a step that was cut");
        Assert.That(mixed.Done, Is.False);
        Assert.That(OpeningPagePolicy.Runnable(Plan(false)).NeedScreenshot, Is.True);
    }

    [Test]
    public void TheGateStopsAtTheFirstStepThatNeedsThePage()
    {
        var gate = new OpenMicActionGate(open: true, pageUnseen: true);
        Assert.That(gate.Offer(Step("wait_ms")), Is.Empty);
        Assert.That(gate.Offer(Step("open_url")), Has.Count.EqualTo(1));
        Assert.That(gate.Offer(Step("click")), Is.Empty);
        Assert.That(gate.Offer(Step("open_url")), Is.Empty);
        var held = new OpenMicActionGate(open: false, pageUnseen: true);
        held.Offer(Step("open_url"));
        held.Offer(Step("type_text"));
        Assert.That(held.Release().Select(s => s.Op), Is.EqualTo(new[] { "open_url" }));
        Assert.That(new OpenMicActionGate(open: true).Offer(Step("click")), Has.Count.EqualTo(1), "other turns are as before");
    }

    [Test]
    public void TheModelIsToldThatThePageIsOpening()
    {
        string Text(string? opening) => OrchestratorHelpers.ComposeTurnText(
            "go to the museum site and find the opening hours", null, 1, "Firefox", new AccessibilitySnapshot(0, "", "", "", null, [], []),
            new SizeD(1920, 1080), null, null, new PointD(0, 0), [], [], 0, null, false, false, true, openingNote: opening);
        Assert.That(Text(OpeningPagePolicy.Note("https://museum.example")), Does.Contain("OPENING NOW: https://museum.example."));
        Assert.That(Text(null), Does.Not.Contain("OPENING NOW"));
        Assert.That(OpeningPagePolicy.ArrivalNote("x", true), Does.StartWith("OK"));
        Assert.That(OpeningPagePolicy.ArrivalNote("x", false), Does.StartWith("ERR"));
    }

    /// <summary>What the last word is does not decide how long the command waits.</summary>
    [Test]
    public void ACommandEndingInASmallWordIsNotHeldOpen()
    {
        static int Wait(string text) => VoiceEndpointPolicy.TargetSilenceMs(text, new VoiceEndpointPolicy.Context(UsingEarlybird: true));
        foreach (var (ending, plain) in new[]
                 {
                     ("switch the subtitles on", "switch the subtitles over"), ("let everybody else in", "let everybody else go"),
                     ("which folder does this belong to", "which folder does this belong inside"),
                     ("tell me who this song is by", "tell me who this song is"), ("dim it and leave it on", "dim it and leave it"),
                     ("rename this folder and", "rename this folder now"), ("play the next", "play the song"), ("find the cheapest", "find the shop"),
                 })
        {
            Assert.That(Wait(ending), Is.EqualTo(Wait(plain)), ending);
            Assert.That(VoiceEndpointPolicy.FallbackSilenceMs(ending), Is.EqualTo(VoiceEndpointPolicy.FallbackSilenceMs(plain)), ending);
        }
    }

    /// <summary>While a name is still being said, its first word alone must not open another site.</summary>
    [Test]
    public void AHalfHeardNameOpensNothing()
    {
        static string? Opens(string text) => VoiceCommandParsers.ExtractSpeculativeTarget(text)?.Value;
        Assert.That(Opens("go to google"), Is.Null);
        Assert.That(Opens("go to google doc"), Is.Null);
        Assert.That(Opens("go to google docs"), Is.Null);
        Assert.That(Opens("go to google docs and"), Is.EqualTo("https://docs.google.com"));
        Assert.That(Opens("open amazon mus"), Is.Null);
        Assert.That(Opens("go to wikipedia and"), Is.EqualTo("https://en.wikipedia.org"));
        Assert.That(Opens("pull up youtube search whale"), Is.EqualTo("https://youtube.com"));
    }

    // Early draft

    [Test]
    public void ADraftIsUsedOnlyForExactlyItsWords()
    {
        static bool Same(string a, string b) => JarvisOrchestrator.DraftKey(a) == JarvisOrchestrator.DraftKey(b);
        Assert.That(Same("write see you at six", "Write see you at six."), Is.True);
        Assert.That(Same("open the notes, then close it", "Open the notes then close it"), Is.True);
        Assert.That(Same("write to Marie", "Write to Mary."), Is.False);
        Assert.That(Same("type hello Sam", "Type hello sam"), Is.False, "text to be typed keeps its capitals");
        Assert.That(Same("open the notes", "Open the notes app"), Is.False);
    }

    [Test]
    public void ADraftDoesNothingUntilItIsUsedAndNeverAfterItIsDropped()
    {
        var ran = new List<string>();
        var draft = new JarvisOrchestrator.SpeculativeStreamBridge();
        draft.OnAction(Step("click"));
        Assert.That(ran, Is.Empty);
        draft.Promote(s => ran.Add(s.Op));
        draft.OnAction(Step("key"));
        Assert.That(ran, Is.EqualTo(new[] { "click", "key" }));

        ran.Clear();
        var dropped = new JarvisOrchestrator.SpeculativeStreamBridge();
        dropped.OnAction(Step("click"));
        dropped.Cancel();
        dropped.Promote(s => ran.Add(s.Op));
        dropped.OnAction(Step("key"));
        Assert.That(ran, Is.Empty);
    }

    // Live words in another language

    [TestCase("en-GB", true)]
    [TestCase("de-DE", false)]
    [TestCase("pt_BR.UTF-8", false)]
    public void TheLiveWordsAreOnlyWordsInEnglish(string language, bool fit) =>
        Assert.That(new SpeechLanguagePlan([language], new HashSet<string>()).LiveWordsFitTheLanguage, Is.EqualTo(fit));

    [TestCase("Mullen, a gallon to a year", "Ouvre le calendrier.")]
    [TestCase("I'll put you down in the iron ore", "Apri il calendario.")]
    [TestCase("they are mixed from the earthquake", "Zamknij to okno.")]
    public void AGuessAtAnotherLanguageNeverReplacesTheTranscript(string guess, string heard) =>
        Assert.That(VoiceCommandParsers.SelectBestRefinedTranscript(guess, heard, primaryFits: false), Is.EqualTo(heard));

    [Test]
    public void EnglishLiveWordsStillStandInForATranscriptThatWasCutOff() =>
        Assert.That(VoiceCommandParsers.SelectBestRefinedTranscript("move the last two photos to the album", "to the album"),
            Is.EqualTo("move the last two photos to the album"));

    [Test]
    public void ALongCommandKeepsItsFirstSentence()
    {
        const string beginning = "Write a message to the group and say that I looked at the three houses today. The first one ";
        const string rest = "is too close to the road. You can hear the trucks in every room, and the second one has a garden.";
        string live = beginning + "is too close to the road you can hear the trucks in every room and the second one";
        Assert.That(VoiceCommandParsers.SelectBestRefinedTranscript(live, rest), Is.EqualTo(beginning + rest), "the first sentence was lost");
        Assert.That(VoiceCommandParsers.SelectBestRefinedTranscript(live, "Uh, " + rest), Is.EqualTo(beginning + rest));
        Assert.That(VoiceCommandParsers.SelectBestRefinedTranscript(live, beginning + rest), Is.EqualTo(beginning + rest));
        Assert.That(VoiceCommandParsers.WithBeginning("Open the door to the garden and wait there.", "open the door no open the door to the garden"),
            Is.EqualTo("Open the door to the garden and wait there."), "short speech is heard in one piece");
    }

    // Instant path

    [Test]
    public void TheInstantPathNeedsTheWholeRequest()
    {
        foreach (var text in new[] { "open YouTube", "go to Wikipedia", "switch to Firefox" })
            Assert.That(VoiceCommandParsers.IsSingleStepCommand(text), Is.True, text);
        foreach (var text in new[]
                 {
                     "open YouTube and play the newest cooking video", "go to Wikipedia, look up the Danube canal",
                     "open Spotify then start my running mix", "go to GitHub and star the first result"
                 })
            Assert.That(VoiceCommandParsers.IsSingleStepCommand(text), Is.False, text);
    }

    [Test]
    public void ADraftGoesAheadOfASiteThatIsOpening()
    {
        var reddit = new SpeculativeTarget(SpeculativeTargetKind.Url, "https://www.reddit.com");
        Assert.That(JarvisOrchestrator.DraftOpening(reddit, "go to Reddit and open my saved posts"), Is.EqualTo(reddit));
        Assert.That(JarvisOrchestrator.DraftOpening(reddit, "read me the second message"), Is.Null, "the site of another sentence");
        Assert.That(JarvisOrchestrator.DraftOpening(new(SpeculativeTargetKind.App, "Notepad"), "open Notepad and write a list"), Is.Null,
            "an app has to be there first");
        Assert.That(JarvisOrchestrator.DraftOpening(null, "go to Reddit"), Is.Null);
    }

    [TestCase(true, false, false)]
    [TestCase(false, false, true)]
    [TestCase(true, true, true)]
    public void LateLiveWordsDoNotDropADraftTheFinalPassWillJudge(bool finalPassOut, bool liveWordsOnly, bool drops) =>
        Assert.That(WakeAndSttController.LateWordsDropDraft(finalPassOut, liveWordsOnly), Is.EqualTo(drops));
}
