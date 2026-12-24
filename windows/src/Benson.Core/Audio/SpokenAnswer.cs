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
