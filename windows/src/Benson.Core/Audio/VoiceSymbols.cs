using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Benson.Core.Audio;

/// <summary>
/// The numbers behind the reply voice: what its two networks read and write, and everything between them that needs no
/// network. From Paradee's vocabulary (Apache-2.0).
/// </summary>
public sealed class VoiceSymbols
{
    /// <summary>The voice reads this many sounds at once, with a pause at each end.</summary>
    private const int LongestPiece = 510;
    private const int LongestWord = 60;

    private sealed class File
    {
        [JsonPropertyName("letters")] public List<string> Letters { get; set; } = [];
        [JsonPropertyName("spoken")] public List<string> Spoken { get; set; } = [];
        [JsonPropertyName("sounds")] public Dictionary<string, long> Sounds { get; set; } = [];
    }

    private readonly Dictionary<string, long> _letters = [];
    private readonly List<string> _spoken;
    private readonly Dictionary<Rune, long> _sounds = [];

    private VoiceSymbols(File file)
    {
        for (int i = 0; i < file.Letters.Count; i++) _letters[file.Letters[i]] = i;
        _spoken = file.Spoken;
        foreach (var (sound, id) in file.Sounds) _sounds[Rune.GetRuneAt(sound, 0)] = id;
    }

    public static VoiceSymbols Read(Stream json) =>
        new(JsonSerializer.Deserialize<File>(json) ?? throw new InvalidDataException("The voice's symbols are empty."));

    /// <summary>A word as the network that guesses its sounds reads it: the language, no neighbours, its letters.</summary>
    public long[] Word(string word, bool british)
    {
        long unknown = _letters["<unk>"];
        var row = new List<long> { _letters[british ? "<en-gb>" : "<en-us>"], _letters["#"], _letters["<s1>"] };
        row.AddRange(word.Normalize().ToLowerInvariant().EnumerateRunes().Take(LongestWord).Select(r => _letters.GetValueOrDefault(r.ToString(), unknown)));
        row.Add(_letters["<s2>"]);
        row.Add(_letters["#"]);
        return [.. row];
    }

    /// <summary>That network's answer: repeats count once, 0 is nothing.</summary>
    public string Sounds(IEnumerable<long> best)
    {
        var said = new StringBuilder();
        long before = 0;
        foreach (long k in best)
        {
            if (k != before && k > 0 && k < _spoken.Count) said.Append(_spoken[(int)k]);
            before = k;
        }
        return said.ToString();
    }

    /// <summary>Sounds as the voice reads them, in pieces of a length it can take, parted between words.</summary>
    public IEnumerable<long[]> Pieces(string sounds)
    {
        var ids = sounds.EnumerateRunes().Where(_sounds.ContainsKey).Select(r => _sounds[r]).ToList();
        long space = _sounds[new Rune(' ')];
        for (int at = 0; at < ids.Count;)
        {
            int count = Math.Min(LongestPiece, ids.Count - at);
            if (at + count < ids.Count && ids.LastIndexOf(space, at + count - 1, count) is int gap and > 0 && gap > at) count = gap - at + 1;
            var piece = ids.GetRange(at, count);
            at += count;
            if (piece.Any(id => id != space)) yield return [0, .. piece, 0];
        }
    }

    /// <summary>
    /// The voice begins every sentence with about 0.3 s of silence and ends it with up to 0.9 s. Most of it goes, so that
    /// Benson answers sooner and speaks on without a gap. <paramref name="gain"/> makes the voices equally loud.
    /// </summary>
    public static float[] ReadyToPlay(ReadOnlySpan<float> samples, float gain, int rate)
    {
        const float audible = 0.004f;
        int first = 0, last = samples.Length - 1;
        while (first < samples.Length && !(Math.Abs(samples[first]) > audible)) first++;
        if (first == samples.Length) return [];
        while (!(Math.Abs(samples[last]) > audible)) last--;
        int from = Math.Max(0, first - rate * 40 / 1_000), to = Math.Min(samples.Length, last + rate * 220 / 1_000 + 1);
        var ready = samples[from..to].ToArray();
        for (int i = 0; i < ready.Length; i++) ready[i] *= gain;
        return ready;
    }

    /// <summary>Samples between -1 and 1 as 16-bit ones.</summary>
    public static short[] SixteenBit(ReadOnlySpan<float> samples)
    {
        var pcm = new short[samples.Length];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = float.IsFinite(samples[i]) ? (short)MathF.Round(Math.Clamp(samples[i], -1, 1) * 32_767) : (short)0;
        return pcm;
    }
}
