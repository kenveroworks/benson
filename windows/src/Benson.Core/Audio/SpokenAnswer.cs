using System.Text.RegularExpressions;

namespace Benson.Core.Audio;

/// <summary>
/// A word said on its own at a question: "allow", "deny". Without a sentence around it both recognizers often write
/// something that sounds like it ("hello", "the night"), so the small one listens once more, knowing which words are
/// expected. Only a clip that is nothing but an answer counts here; sentences are read from the accurate transcript.
/// </summary>
internal static class SpokenAnswer
{
    /// <summary>
    /// How much likelier than anywhere else an answer is as the first word (as a logarithm). In 20 computer voices this
    /// takes a lone "deny" from 12 heard to 20 and "allow" from 10 to 13 (from 9 to 13 over noise), and no "hello",
    /// "alone", "below" or "oh wow" becomes one.
    /// </summary>
    private const float Expected = 4f;

    /// <summary>How sure an approval must be. A wrong "deny" costs nothing, a wrong "allow" does something.</summary>
    internal const float LeastCertainApproval = 0.01f;

    /// <summary>Longer speech is a sentence.</summary>
    public const double LongestSeconds = 1.6;

    /// <summary>"No" and "yes" are left out: they are heard well as they are, and "now" and "I know" are close to them.</summary>
    internal static HashSet<string> Words(VoiceLexicon.Resolved lexicon) =>
        lexicon.ConfirmWords.Concat(lexicon.DenyWords).Where(w => w.Length >= 4 && w.All(char.IsLetter)).ToHashSet();

    /// <summary>What the clip says when it is only an answer, or null.</summary>
    public static string? Hear(short[] pcm16k, EarlybirdModel model, VoiceLexicon.Resolved lexicon)
    {
        var openings = new Dictionary<int, float>();
        foreach (string word in Words(lexicon))
            foreach (int id in model.Tokenizer.OpeningTokenIds(word)) openings[id] = Expected;
        var stream = model.MakeStream(guessWords: 0);
        stream.SetDormantWakeBiasEnabled(false);
        stream.SetOpeningBias(openings);
        stream.FeedBatch(Array.ConvertAll(pcm16k, s => s / 32_768f), includeGuess: false);
        var heard = stream.Finish();
        return IsAnswer(heard, lexicon) ? heard.Text : null;
    }

    internal static bool IsAnswer(EarlybirdUpdate heard, VoiceLexicon.Resolved lexicon) =>
        IsOnlyAnAnswer(heard.Text, lexicon) && heard.Words.Count > 0 &&
        (heard.Words[0].Confidence >= LeastCertainApproval || VoiceTurnPolicy.ConfirmationAnswer(heard.Text, lexicon) == false);

    /// <summary>"Allow", "Allow it.", "Deny that, please".</summary>
    internal static bool IsOnlyAnAnswer(string text, VoiceLexicon.Resolved lexicon)
    {
        var said = Regex.Matches(text.ToLowerInvariant(), @"\p{L}+").Select(m => m.Value).ToList();
        return said.Count > 0 && Words(lexicon).Contains(said[0]) &&
               said.Skip(1).All(w => w is "it" or "that" or "this" or "please" or "now" || w == said[0]);
    }
}

/// <summary>
/// When what is said at a question is heard, and when it counts. A short pause is enough to hear it, so that a yes shows at
/// once; it counts after a longer one, when nothing has followed it. Times are in seconds.
/// </summary>
internal sealed class AnswerPause(double after)
{
    public enum Step { Wait, Hear, WentOn, Count, CountYes }

    public const int HearMs = 100;
    public const int CountMs = 350;
    /// <summary>A click or a breath is shorter than any word.</summary>
    public const double ShortestWordSeconds = 0.15;

    /// <summary>The last loud moment that is answered, or came before the question.</summary>
    private double _done = after;
    private double? _wentOnAt;
    private (double UpTo, string Live, bool IsYes)? _heard;

    /// <summary>When the speech began that is not answered yet.</summary>
    public double? Began { get; private set; }
    public bool IsQuiet { get; private set; }

    /// <param name="loudAt">When something was last loud enough for speech.</param>
    /// <param name="live">The live words so far.</param>
    public Step Next(double now, double loudAt, string live)
    {
        // A new session of the recognizer sets that clock back.
        loudAt = Math.Max(loudAt, _heard?.UpTo ?? _done);
        int silenceMs = (int)Math.Round((now - loudAt) * 1000);
        IsQuiet = silenceMs > 1_000;
        if (loudAt <= _done) return Step.Wait;
        Began ??= now;
        if (_heard is { } last)
        {
            if (last.UpTo != loudAt || last.Live != live)
            {
                _heard = null;
                if (last.UpTo != loudAt) _wentOnAt = now;
            }
            else
            {
                if (silenceMs < CountMs) return Step.Wait;
                Skip(loudAt);
                return last.IsYes ? Step.CountYes : Step.Count;
            }
        }
        if (silenceMs >= HearMs)
        {
            _heard = (loudAt, live, false);
            _wentOnAt = null;
            return Step.Hear;
        }
        if (_wentOnAt is { } since && loudAt - since > ShortestWordSeconds)
        {
            _wentOnAt = null;
            return Step.WentOn;
        }
        return Step.Wait;
    }

    /// <summary>What was heard at the pause is a clear yes.</summary>
    public void IsYes()
    {
        if (_heard is { } heard) _heard = heard with { IsYes = true };
    }

    public void Skip(double loudAt)
    {
        _done = Math.Max(loudAt, _done);
        (_wentOnAt, _heard, Began, IsQuiet) = (null, null, null, false);
    }
}
