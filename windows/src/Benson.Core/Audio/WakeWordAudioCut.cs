using System.Text.Json;

namespace Benson.Core.Audio;

/// <summary>One word the voice pack wrote, and when it was said (seconds from the start of the clip).</summary>
public readonly record struct RecognizedWord(string Text, double Start, double End)
{
    /// <summary>
    /// Groups SentencePiece tokens into words the way the model's text splits them: a token that starts with the word
    /// marker (or a space) begins a word, and the rest (parts of words, punctuation) belongs to the current one.
    /// Empty when a token has no start or no believable length: a wrong time would cut into a word.
    /// </summary>
    public static IReadOnlyList<RecognizedWord> FromTokens(
        IReadOnlyList<string>? tokens, IReadOnlyList<float>? starts, IReadOnlyList<float>? lengths)
    {
        if (tokens is null || starts is null || lengths is null || tokens.Count != starts.Count || tokens.Count != lengths.Count) return [];
        if (lengths.Any(l => !(l >= 0 && l <= LongestToken))) return [];
        var words = new List<RecognizedWord>();
        string text = string.Empty;
        double start = 0, end = 0;
        void Flush()
        {
            string word = text.Trim();
            if (word.Length > 0) words.Add(new RecognizedWord(word, start, end));
        }
        for (int i = 0; i < tokens.Count; i++)
        {
            string piece = tokens[i];
            if (piece is null or "" or "<blank>" or "<blk>" or "<pad>") continue;
            if (piece[0] is '▁' or ' ' || text.Length == 0)
            {
                Flush();
                text = piece.TrimStart('▁', ' ');
                start = starts[i];
            }
            else
            {
                text += piece;
            }
            end = starts[i] + lengths[i];
        }
        Flush();
        return words;
    }

    private const float LongestToken = 10;

    /// <summary>The length of every token, from the JSON sherpa-onnx gives for a result. Empty when it has none.</summary>
    public static float[] LengthsFromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var result = JsonDocument.Parse(json);
            return result.RootElement.TryGetProperty("durations", out var lengths) && lengths.ValueKind == JsonValueKind.Array
                ? [.. lengths.EnumerateArray().Select(l => l.GetSingle())]
                : [];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }
}

/// <summary>What the voice pack heard. No words: it cannot tell when each was said.</summary>
public sealed record HeardSpeech(string Text, IReadOnlyList<RecognizedWord> Words)
{
    public static readonly HeardSpeech Nothing = new(string.Empty, []);
}

/// <summary>
/// Where the spoken wake phrase ends, from the voice pack's own word times, so the command can be heard again without it.
/// Parakeet hears "Benson, switch to Slack" as a name followed by a verb and writes "Benson switched to Slack"; heard
/// without the name, the same audio gives "Switch to Slack". The Mac does the same.
/// </summary>
public static class WakeWordAudioCut
{
    /// <summary>Less than this after the cut is not worth hearing again (0.3 s).</summary>
    private const int ShortestRest = 4_800;

    /// <param name="leadingOnly">Only a wake phrase at the very start counts (speech not captured through the wake word).</param>
    /// <returns>Seconds into the clip, or null when nobody addresses Benson or nothing follows the name.</returns>
    public static double? WakeEndSeconds(
        IReadOnlyList<RecognizedWord> words, string wakeWord, bool leadingOnly = false, VoiceLexicon.Resolved? lexicon = null)
    {
        if (words.Count < 2) return null;
        string text = string.Join(' ', words.Select(w => w.Text));
        if (VoiceTurnPolicy.AddressingWakeRange(text, wakeWord, leadingOnly, lexicon) is not { } range) return null;
        int at = 0, last = -1;
        for (int i = 0; i < words.Count; i++)
        {
            if (at < range.End) last = i;
            at += words[i].Text.Length + 1;
        }
        return last >= 0 && last + 1 < words.Count ? words[last].End : null;
    }

    /// <summary>The same cut in 16 kHz samples, or null when it would leave next to nothing.</summary>
    public static int? CutSamples(
        IReadOnlyList<RecognizedWord> words, string wakeWord, int clipSamples, bool leadingOnly = false, VoiceLexicon.Resolved? lexicon = null)
    {
        if (WakeEndSeconds(words, wakeWord, leadingOnly, lexicon) is not { } seconds) return null;
        int cut = (int)Math.Round(seconds * 16_000);
        return cut > 0 && clipSamples - cut >= ShortestRest ? cut : null;
    }

    /// <summary>
    /// True when the pass without the wake word has under six tenths of the words the pass with it had, or starts at a
    /// later word of it. Starting right on a word, the voice pack now and then hears nothing, only a stray word at the
    /// end, or everything but that first word ("Is this?" for "what is this").
    /// </summary>
    public static bool LosesWords(string text, string comparedWith)
    {
        string[] heard = Words(text), expected = Words(comparedWith);
        if (expected.Length == 0) return false;
        if (heard.Length < expected.Length * 0.6) return true;
        if (heard.Length == 0 || Same(heard[0], expected[0])) return false;
        for (int missing = 1; missing <= 2 && missing < expected.Length; missing++)
        {
            if (Same(heard[0], expected[missing])
                && (heard.Length == 1 || missing + 1 == expected.Length || Same(heard[1], expected[missing + 1]))) return true;
        }
        return false;

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        static string[] Words(string s) => [.. s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', '!', '?', ':', ';', '"')).Where(w => w.Length > 0)];
    }
}
