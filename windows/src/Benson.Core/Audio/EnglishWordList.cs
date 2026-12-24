using System.IO.Compression;
using System.Text;

namespace Benson.Core.Audio;

/// <summary>
/// How English words sound, from misaki's word list (Apache-2.0): one "word, tab, sounds" line per word, in the order of
/// its bytes. It stays one block of memory (about 5 MB) and is searched in place.
/// </summary>
public sealed class EnglishWordList
{
    private readonly byte[] _lines;
    /// <summary>Lowercase words come first, then an empty line, then those that need their own spelling ("NATO").</summary>
    private readonly int _exactStart;
    /// <summary>After another empty line: names and rare words from Paradee's own list, in lowercase.</summary>
    private readonly int _namesStart;

    private EnglishWordList(byte[] lines)
    {
        _lines = lines;
        _exactStart = After(0);
        _namesStart = After(_exactStart);

        int After(int from)
        {
            int gap = lines.AsSpan(from).IndexOf("\n\n"u8);
            return gap < 0 ? lines.Length : from + gap + 2;
        }
    }

    public static EnglishWordList Read(Stream compressed)
    {
        using var unzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var all = new MemoryStream();
        unzip.CopyTo(all);
        return new EnglishWordList(all.ToArray());
    }

    /// <summary>The sounds of a word spelled exactly like this.</summary>
    public string? Exact(string word) => Find(word, _exactStart, Math.Max(_exactStart, _namesStart - 1));

    public string? Lowercase(string word) => Find(word, 0, Math.Max(0, _exactStart - 1));

    /// <summary>A name or a rare word, asked for once the other rules had nothing to say.</summary>
    public string? Name(string word) => Find(word.ToLowerInvariant(), _namesStart, _lines.Length);

    private string? Find(string word, int low, int high)
    {
        if (word.Length == 0) return null;
        byte[] wanted = Encoding.UTF8.GetBytes(word + "\t");
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            int start = middle > low ? _lines.AsSpan(low, middle - low).LastIndexOf((byte)'\n') + 1 + low : low;
            int length = _lines.AsSpan(start, high - start).IndexOf((byte)'\n');
            int end = length < 0 ? high : start + length;
            var line = _lines.AsSpan(start, end - start);
            int order = line[..Math.Min(line.Length, wanted.Length)].SequenceCompareTo(wanted);
            if (order == 0) return Encoding.UTF8.GetString(line[wanted.Length..]);
            if (order < 0) low = Math.Min(high, end + 1);
            else high = start;
        }
        return null;
    }
}
