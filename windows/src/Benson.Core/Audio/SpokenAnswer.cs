using System.Text.Json;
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

    /// <summary>What the clip says, and whether that is only an answer.</summary>
    public static (string Text, bool IsAnswer) Hear(short[] pcm16k, EarlybirdModel model, VoiceLexicon.Resolved lexicon)
    {
        var openings = new Dictionary<int, float>();
        foreach (string word in Words(lexicon))
            foreach (int id in model.Tokenizer.OpeningTokenIds(word)) openings[id] = Expected;
        var stream = model.MakeStream(guessWords: 0);
        stream.SetDormantWakeBiasEnabled(false);
        stream.SetOpeningBias(openings);
        stream.FeedBatch(Array.ConvertAll(pcm16k, s => s / 32_768f), includeGuess: false);
        var heard = stream.Finish();
        return (heard.Text, IsAnswer(heard, lexicon));
    }

    internal static bool IsAnswer(EarlybirdUpdate heard, VoiceLexicon.Resolved lexicon) =>
        IsOnlyAnAnswer(heard.Text, lexicon) && heard.Words.Count > 0 &&
        (heard.Words[0].Confidence >= LeastCertainApproval || VoiceTurnPolicy.ConfirmationAnswer(heard.Text, lexicon) == false);

    /// <summary>"Allow", "Allow it.", "Deny that, please".</summary>
    internal static bool IsOnlyAnAnswer(string text, VoiceLexicon.Resolved lexicon)
    {
        var said = Regex.Matches(text.ToLowerInvariant(), @"\p{L}+").Select(m => m.Value).ToList();
        return said.Count > 0 && Words(lexicon).Contains(said[0]) &&
               said.Skip(1).All(w => MayFollow(w) || w == said[0]);
    }

    internal static bool MayFollow(string word) => word is "it" or "that" or "this" or "please" or "now";
}

/// <summary>
/// "Allow" is the word that both recognizers mishear most when it is said on its own ("hello", "along"): nothing around it
/// says what it may be. Behind a spoken "deny or" the accurate one knows it. So a word that neither took for an answer is
/// put behind one and heard again, behind two ways of saying it, and counts only when it is "allow" both times.
/// </summary>
internal static class SpokenLeadIn
{
    private const string FileName = "lead-ins.json";
    /// <summary>The one approval that needs it. The others are heard well as they are.</summary>
    private const string Word = "allow";

    private static readonly Lazy<short[][]> Embedded = new(() =>
    {
        using var stream = typeof(SpokenLeadIn).Assembly.GetManifestResourceStream("Benson.Shared." + FileName);
        if (stream is null) return [];
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Read(bytes.ToArray());
    });

    /// <summary>"Deny or", in two ways. Empty when the file is missing: then it is as if nothing had been understood.</summary>
    internal static short[][] Bundled => Embedded.Value;

    internal static short[][] Read(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return [.. doc.RootElement.GetProperty("leadIns").EnumerateArray().Select(l => l.GetBytesFromBase64()).Select(b =>
                Enumerable.Range(0, b.Length / 2).Select(i => (short)(b[2 * i] | b[2 * i + 1] << 8)).ToArray())];
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return []; }
    }

    /// <summary>Whether the clip says "allow" and nothing else. <paramref name="hear"/>: the accurate recognizer.</summary>
    public static async Task<bool> IsAllowAsync(short[] pcm16k, VoiceLexicon.Resolved lexicon, Func<short[], Task<string?>> hear, short[][]? leadIns = null)
    {
        leadIns ??= Bundled;
        if (leadIns.Length < 2 || !lexicon.ConfirmWords.Contains(Word)) return false;
        foreach (short[] leadIn in leadIns)
            if (await hear(Clip(pcm16k, leadIn)).ConfigureAwait(false) is not { } heard || !SaysAllow(heard)) return false;
        return true;
    }

    /// <summary>At a message only a word or two by itself is heard again. Whatever is longer belongs to the message.</summary>
    internal static bool MayBeAtAMessage(string heard, double seconds) =>
        seconds <= SpokenAnswer.LongestSeconds + 1 && heard.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 2;

    /// <summary>Both recognizers, each on its own, made the same words of it: then that is what was said.</summary>
    internal static bool Agree(string one, string other) => Words(one) is { Count: > 0 } words && words.SequenceEqual(Words(other));

    private static List<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"\p{L}+").Select(m => m.Value).ToList();

    /// <summary>"Deny or allow." Anything else in it, and it was no answer.</summary>
    internal static bool SaysAllow(string heard)
    {
        var said = Words(heard);
        if (said is ["deny", ..]) said.RemoveAt(0);
        if (said is ["or", ..]) said.RemoveAt(0);
        return said is [Word, ..] && said.Skip(1).All(w => SpokenAnswer.MayFollow(w) || w == Word);
    }

    /// <summary>The clip as loud as the words in front of it, without the quiet around it.</summary>
    internal static short[] Clip(short[] pcm16k, short[] leadIn)
    {
        float loudest = Peak(pcm16k);
        if (loudest == 0) return [];
        int first = Array.FindIndex(pcm16k, s => Math.Abs((float)s) > loudest * 0.02f), last = Array.FindLastIndex(pcm16k, s => Math.Abs((float)s) > loudest * 0.02f);
        float louder = Math.Min(20, Peak(leadIn) / loudest);
        var said = pcm16k[Math.Max(0, first - 1_600)..Math.Min(pcm16k.Length, last + 1_601)].Select(s => (short)Math.Clamp(s * louder, short.MinValue, short.MaxValue));
        // A short pause in front of the word, and quiet at both ends of the whole.
        return [.. new short[8_000], .. leadIn, .. new short[1_600], .. said, .. new short[8_000]];
    }

    private static float Peak(short[] pcm16k) => pcm16k.Length == 0 ? 0 : pcm16k.Max(s => Math.Abs((float)s));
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
    /// <summary>
    /// For an "allow" at a message that only the second hearing took for one: whoever still has words for the message goes on by
    /// then. Shorter than the pause after which what was said is handed on as words.
    /// </summary>
    public const int MessageMs = 700;
    /// <summary>A click or a breath is shorter than any word.</summary>
    public const double ShortestWordSeconds = 0.15;

    /// <summary>The last loud moment that is answered, or came before the question.</summary>
    private double _done = after;
    private double? _wentOnAt;
    private (double UpTo, string Live, bool IsYes, int CountsAfterMs)? _heard;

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
                if (silenceMs < last.CountsAfterMs) return Step.Wait;
                Skip(loudAt);
                return last.IsYes ? Step.CountYes : Step.Count;
            }
        }
        if (silenceMs >= HearMs)
        {
            _heard = (loudAt, live, false, CountMs);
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
    public void IsYes(int afterMs = CountMs)
    {
        if (_heard is { } heard) _heard = heard with { IsYes = true, CountsAfterMs = afterMs };
    }

    public void Skip(double loudAt)
    {
        _done = Math.Max(loudAt, _done);
        (_wentOnAt, _heard, Began, IsQuiet) = (null, null, null, false);
    }
}
