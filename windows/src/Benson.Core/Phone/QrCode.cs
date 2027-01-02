using System.Text;

namespace Benson.Core.Phone;

/// <summary>
/// The code on the screen that the phone's camera reads (ISO/IEC 18004): bytes, error correction M, as small as the text
/// allows. For an address with a key in it, so versions 1 to 15 are enough.
/// </summary>
public sealed class QrCode
{
    private static readonly int[] CheckBytes = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24];
    private static readonly int[] Blocks = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10];

    private readonly bool[,] _dark, _fixed;
    public int Size { get; }

    /// <summary>Whether the square in this column and row is dark.</summary>
    public bool this[int x, int y] => _dark[y, x];

    /// <summary>Null when the text is too long.</summary>
    public static QrCode? Of(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        for (int version = 1; version < Blocks.Length; version++)
        {
            int room = Squares(version) / 8 - CheckBytes[version] * Blocks[version], lengthBits = version < 10 ? 8 : 16;
            if (4 + lengthBits + bytes.Length * 8 <= room * 8) return new QrCode(version, Packed(bytes, room, lengthBits));
        }
        return null;
    }

    /// <summary>How many squares are left for data and check bytes.</summary>
    private static int Squares(int version)
    {
        int squares = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            int marks = version / 7 + 2;
            squares -= (25 * marks - 10) * marks - 55;
            if (version >= 7) squares -= 36;
        }
        return squares;
    }

    private static byte[] Packed(byte[] bytes, int room, int lengthBits)
    {
        var bits = new List<bool>(room * 8);
        void Add(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) != 0); }
        Add(4, 4);
        Add(bytes.Length, lengthBits);
        foreach (byte b in bytes) Add(b, 8);
        Add(0, Math.Min(4, room * 8 - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (int pad = 0xEC; bits.Count < room * 8; pad ^= 0xEC ^ 0x11) Add(pad, 8);
        var packed = new byte[room];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) packed[i >> 3] |= (byte)(0x80 >> (i & 7));
        return packed;
    }

    private QrCode(int version, byte[] data)
    {
        Size = version * 4 + 17;
        (_dark, _fixed) = (new bool[Size, Size], new bool[Size, Size]);
        DrawMarks(version);
        DrawData(WithChecks(version, data));
        int best = 0, least = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            Mask(mask);
            DrawFormat(mask);
            int penalty = Penalty();
            if (penalty < least) (best, least) = (mask, penalty);
            Mask(mask);
        }
        Mask(best);
        DrawFormat(best);
    }

    private void Set(int x, int y, bool isDark) => (_dark[y, x], _fixed[y, x]) = (isDark, true);

    private void DrawMarks(int version)
    {
        for (int i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        foreach (var (cx, cy) in new[] { (3, 3), (Size - 4, 3), (3, Size - 4) })
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                    if (cx + dx >= 0 && cx + dx < Size && cy + dy >= 0 && cy + dy < Size) Set(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) is not (2 or 4));
        int[] at = Places(version);
        for (int i = 0; i < at.Length; i++)
            for (int j = 0; j < at.Length; j++)
            {
                if ((i, j) == (0, 0) || (i == 0 && j == at.Length - 1) || (i == at.Length - 1 && j == 0)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++) Set(at[i] + dx, at[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        DrawFormat(0);
        if (version < 7) return;
        int rest = version;
        for (int i = 0; i < 12; i++) rest = rest << 1 ^ (rest >> 11) * 0x1F25;
        int bits = version << 12 | rest;
        for (int i = 0; i < 18; i++)
        {
            bool isDark = (bits >> i & 1) != 0;
            Set(Size - 11 + i % 3, i / 3, isDark);
            Set(i / 3, Size - 11 + i % 3, isDark);
        }
    }

    private int[] Places(int version)
    {
        if (version == 1) return [];
        int count = version / 7 + 2, step = (version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var at = new int[count];
        at[0] = 6;
        for (int i = count - 1, place = Size - 7; i >= 1; i--, place -= step) at[i] = place;
        return at;
    }

    private void DrawFormat(int mask)
    {
        // M is 0 in the two bits before the mask.
        int rest = mask;
        for (int i = 0; i < 10; i++) rest = rest << 1 ^ (rest >> 9) * 0x537;
        int bits = (mask << 10 | rest) ^ 0x5412;
        bool Bit(int i) => (bits >> i & 1) != 0;
        for (int i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));
        for (int i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    private static byte[] WithChecks(int version, byte[] data)
    {
        int blocks = Blocks[version], checks = CheckBytes[version], all = Squares(version) / 8, shorter = blocks - all % blocks, length = all / blocks;
        byte[] by = Divisor(checks);
        var parts = new List<byte[]>();
        for (int i = 0, at = 0; i < blocks; i++)
        {
            int count = length - checks + (i < shorter ? 0 : 1);
            byte[] part = data[at..(at + count)];
            at += count;
            // A shorter block gets a gap, which is left out below.
            parts.Add([.. part, .. i < shorter ? new byte[1] : [], .. Rest(part, by)]);
        }
        var result = new List<byte>(all);
        for (int i = 0; i < parts[0].Length; i++)
            for (int j = 0; j < parts.Count; j++)
                if (i != length - checks || j >= shorter) result.Add(parts[j][i]);
        return [.. result];
    }

    private void DrawData(byte[] data)
    {
        int i = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int down = 0; down < Size; down++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j, y = (right + 1 & 2) == 0 ? Size - 1 - down : down;
                    if (_fixed[y, x] || i >= data.Length * 8) continue;
                    _dark[y, x] = (data[i >> 3] >> (7 - (i & 7)) & 1) != 0;
                    i++;
                }
        }
    }

    private void Mask(int mask)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (!_fixed[y, x] && mask switch
                {
                    0 => (x + y) % 2,
                    1 => y % 2,
                    2 => x % 3,
                    3 => (x + y) % 3,
                    4 => (x / 3 + y / 2) % 2,
                    5 => x * y % 2 + x * y % 3,
                    6 => (x * y % 2 + x * y % 3) % 2,
                    _ => ((x + y) % 2 + x * y % 3) % 2
                } == 0) _dark[y, x] ^= true;
    }

    /// <summary>How hard it is to read: long runs, blocks, what looks like a corner mark, and too much of one shade.</summary>
    private int Penalty()
    {
        int penalty = 0, dark = 0;
        for (int turn = 0; turn < 2; turn++)
            for (int a = 0; a < Size; a++)
            {
                bool At(int b) => turn == 0 ? _dark[a, b] : _dark[b, a];
                for (int b = 0, run = 0; b < Size; b++)
                {
                    run = b > 0 && At(b) == At(b - 1) ? run + 1 : 1;
                    if (run == 5) penalty += 3;
                    else if (run > 5) penalty++;
                    if (b + 7 > Size || !(At(b) && !At(b + 1) && At(b + 2) && At(b + 3) && At(b + 4) && !At(b + 5) && At(b + 6))) continue;
                    bool IsLight(int from) { for (int i = from; i < from + 4; i++) if (i >= 0 && i < Size && At(i)) return false; return true; }
                    if (IsLight(b - 4) || IsLight(b + 7)) penalty += 40;
                }
            }
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                if (_dark[y, x]) dark++;
                if (x > 0 && y > 0 && _dark[y, x] == _dark[y - 1, x] && _dark[y, x] == _dark[y, x - 1] && _dark[y, x] == _dark[y - 1, x - 1]) penalty += 3;
            }
        return penalty + Math.Abs(dark * 20 - Size * Size * 10) / (Size * Size) * 10;
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++, root = Times(root, 2))
            for (int j = 0; j < degree; j++) result[j] = (byte)(Times(result[j], root) ^ (j + 1 < degree ? result[j + 1] : 0));
        return result;
    }

    private static byte[] Rest(byte[] data, byte[] by)
    {
        var rest = new byte[by.Length];
        foreach (byte b in data)
        {
            int factor = b ^ rest[0];
            rest.AsSpan(1).CopyTo(rest);
            rest[^1] = 0;
            for (int i = 0; i < by.Length; i++) rest[i] ^= (byte)Times(by[i], factor);
        }
        return rest;
    }

    private static int Times(int a, int b)
    {
        int product = 0;
        for (int i = 7; i >= 0; i--) product = product << 1 ^ (product >> 7) * 0x11D ^ (b >> i & 1) * a;
        return product;
    }
}
