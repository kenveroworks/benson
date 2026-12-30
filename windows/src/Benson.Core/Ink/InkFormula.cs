using System.Collections.Frozen;
using System.Globalization;

namespace Benson.Core.Ink;

/// <summary>
/// Reads the formulas of an animation, such as "210 + 220*sin(a)". They are only ever numbers: nothing in them can be run.
/// The Mac reads them the same way (InkMotion.swift).
/// </summary>
internal sealed class InkFormula
{
    // What a formula can use: the time, the way along a curve, which one of several it is, and then the animation's values.
    public const int Time = 0, Along = 1, Index = 2, Values = 3;

    private const int Longest = 600, Deepest = 60;

    private sealed class UnreadableException : Exception;

    private enum TokenKind { Number, Name, Sign }

    private readonly record struct Token(TokenKind Kind, string Text, double Number = 0);

    private readonly List<Token> _tokens;
    private readonly IReadOnlyDictionary<string, int> _known;
    /// <summary>Values that could not be read yet: they must not be taken for something else of that name.</summary>
    private readonly IReadOnlySet<string> _missing;
    private int _at, _depth;

    public static Func<double[], double>? Read(string text, IReadOnlyDictionary<string, int>? known = null, IReadOnlySet<string>? missing = null)
    {
        if (text.Length > Longest || TokensOf(text) is not { Count: > 0 } tokens) return null;
        var reader = new InkFormula(tokens, known ?? FrozenDictionary<string, int>.Empty, missing ?? FrozenSet<string>.Empty);
        try
        {
            var number = reader.Choice();
            return reader._at == tokens.Count ? number : null;
        }
        catch (UnreadableException)
        {
            return null;
        }
    }

    private InkFormula(List<Token> tokens, IReadOnlyDictionary<string, int> known, IReadOnlySet<string> missing) =>
        (_tokens, _known, _missing) = (tokens, known, missing);

    private static List<Token>? TokensOf(string c)
    {
        var tokens = new List<Token>();
        int i = 0;
        bool IsDigit(int k) => k < c.Length && char.IsAsciiDigit(c[k]);
        bool IsLetter(int k) => k < c.Length && (char.IsAsciiLetter(c[k]) || c[k] == '_');
        void Add(string sign) => tokens.Add(new Token(TokenKind.Sign, sign));
        while (i < c.Length)
        {
            int from = i;
            if (char.IsWhiteSpace(c[i]))
            {
                i++;
            }
            else if (IsDigit(i) || (c[i] == '.' && IsDigit(i + 1)))
            {
                while (IsDigit(i)) i++;
                if (i < c.Length && c[i] == '.')
                {
                    i++;
                    while (IsDigit(i)) i++;
                }
                if (i < c.Length && c[i] is 'e' or 'E')
                {
                    int digits = i + 1 < c.Length && c[i + 1] is '+' or '-' ? i + 2 : i + 1;
                    if (IsDigit(digits))
                    {
                        i = digits;
                        while (IsDigit(i)) i++;
                    }
                }
                if (!double.TryParse(c.AsSpan(from, i - from), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) return null;
                tokens.Add(new Token(TokenKind.Number, string.Empty, number));
            }
            else if (IsLetter(i))
            {
                while (IsLetter(i) || IsDigit(i)) i++;
                string name = c[from..i];
                switch (name.ToLowerInvariant())
                {
                    case "math" when i < c.Length && c[i] == '.': i++; break;
                    case "and": Add("&&"); break;
                    case "or": Add("||"); break;
                    case "not": Add("!"); break;
                    default: tokens.Add(new Token(TokenKind.Name, name)); break;
                }
            }
            else
            {
                string two = i + 1 < c.Length ? c.Substring(i, 2) : string.Empty;
                if (two is "**" or "<=" or ">=" or "==" or "!=" or "&&" or "||")
                {
                    Add(two == "**" ? "^" : two);
                    i += 2;
                    continue;
                }
                switch (c[i])
                {
                    case '×' or '·': Add("*"); break;
                    case '−': Add("-"); break;
                    case '=': Add("=="); break;
                    case 'π': tokens.Add(new Token(TokenKind.Name, "pi")); break;
                    case var sign when "+-*/%^(),<>?:!".Contains(sign): Add(sign.ToString()); break;
                    default: return null;
                }
                i++;
            }
        }
        return tokens;
    }

    // ---------------- from the loosest binding to the closest ----------------

    private bool IsNext(string sign) => _at < _tokens.Count && _tokens[_at].Kind == TokenKind.Sign && _tokens[_at].Text == sign;

    private bool Take(string sign)
    {
        if (!IsNext(sign)) return false;
        _at++;
        return true;
    }

    private void Need(string sign)
    {
        if (!Take(sign)) throw new UnreadableException();
    }

    private Func<double[], double> Deeper(Func<Func<double[], double>> read)
    {
        if (_depth >= Deepest) throw new UnreadableException();
        _depth++;
        var number = read();
        _depth--;
        return number;
    }

    private Func<double[], double> Choice() => Deeper(() =>
    {
        var test = Either();
        if (!Take("?")) return test;
        var yes = Choice();
        Need(":");
        return Choose(test, yes, Choice());
    });

    private static Func<double[], double> Choose(Func<double[], double> test, Func<double[], double> yes, Func<double[], double> no) => given =>
    {
        double is_ = test(given);
        return double.IsNaN(is_) ? double.NaN : is_ != 0 ? yes(given) : no(given);
    };

    private static Func<double[], double> Both(Func<double[], double> a, Func<double[], double> b, Func<double, double, double> work) => given =>
    {
        double x = a(given), y = b(given);
        return double.IsNaN(x) || double.IsNaN(y) ? double.NaN : work(x, y);
    };

    private Func<double[], double> Either()
    {
        var a = All();
        while (Take("||")) a = Both(a, All(), static (x, y) => x != 0 || y != 0 ? 1 : 0);
        return a;
    }

    private Func<double[], double> All()
    {
        var a = Compared();
        while (Take("&&")) a = Both(a, Compared(), static (x, y) => x != 0 && y != 0 ? 1 : 0);
        return a;
    }

    private Func<double[], double> Compared()
    {
        var a = Sum();
        while (true)
        {
            if (Take("<")) a = Both(a, Sum(), static (x, y) => x < y ? 1 : 0);
            else if (Take(">")) a = Both(a, Sum(), static (x, y) => x > y ? 1 : 0);
            else if (Take("<=")) a = Both(a, Sum(), static (x, y) => x <= y ? 1 : 0);
            else if (Take(">=")) a = Both(a, Sum(), static (x, y) => x >= y ? 1 : 0);
            else if (Take("==")) a = Both(a, Sum(), static (x, y) => x == y ? 1 : 0);
            else if (Take("!=")) a = Both(a, Sum(), static (x, y) => x != y ? 1 : 0);
            else return a;
        }
    }

    private Func<double[], double> Sum()
    {
        var a = Product();
        while (true)
        {
            if (Take("+")) a = Both(a, Product(), static (x, y) => x + y);
            else if (Take("-")) a = Both(a, Product(), static (x, y) => x - y);
            else return a;
        }
    }

    private Func<double[], double> Product()
    {
        var a = Signed();
        while (true)
        {
            if (Take("*")) a = Both(a, Signed(), static (x, y) => x * y);
            else if (Take("/")) a = Both(a, Signed(), static (x, y) => x / y);
            else if (Take("%")) a = Both(a, Signed(), Rest);
            // "2pi" and "3(t + 1)" leave the sign out.
            else if (_at < _tokens.Count && (_tokens[_at].Kind != TokenKind.Sign || IsNext("("))) a = Both(a, Power(), static (x, y) => x * y);
            else return a;
        }
    }

    private Func<double[], double> Signed() => Deeper(() =>
    {
        if (Take("-"))
        {
            var a = Signed();
            return given => -a(given);
        }
        if (Take("+")) return Signed();
        return Take("!") ? Choose(Signed(), static _ => 0, static _ => 1) : Power();
    });

    private Func<double[], double> Power()
    {
        var a = Atom();
        return Take("^") ? Both(a, Signed(), Math.Pow) : a;
    }

    private Func<double[], double> Atom()
    {
        if (Take("("))
        {
            var inside = Choice();
            Need(")");
            return inside;
        }
        if (_at >= _tokens.Count) throw new UnreadableException();
        var token = _tokens[_at++];
        if (token.Kind == TokenKind.Sign) throw new UnreadableException();
        if (token.Kind == TokenKind.Number) return _ => token.Number;
        if (!IsNext("("))
        {
            if (_known.TryGetValue(token.Text, out int place)) return given => place < given.Length ? given[place] : double.NaN;
            if (_missing.Contains(token.Text)) throw new UnreadableException();
        }
        string name = token.Text.ToLowerInvariant();
        return name switch
        {
            "t" => static given => given[Time],
            "u" => static given => given[Along],
            "i" => static given => given[Index],
            "pi" => static _ => Math.PI,
            "tau" => static _ => 2 * Math.PI,
            "e" => static _ => Math.E,
            "true" => static _ => 1,
            "false" => static _ => 0,
            _ => Call(name)
        };
    }

    private Func<double[], double> Call(string name)
    {
        Need("(");
        var a = new List<Func<double[], double>> { Choice() };
        while (Take(",")) a.Add(Choice());
        Need(")");
        if (a.Count == 1 && Simple.TryGetValue(name, out var work))
        {
            var x = a[0];
            return given => work(x(given));
        }
        switch (name, a.Count)
        {
            case ("min", _): return given => Outermost(a, given, static (x, y) => x < y);
            case ("max", _): return given => Outermost(a, given, static (x, y) => x > y);
            case ("mod", 2): return Both(a[0], a[1], Rest);
            case ("pow", 2): return Both(a[0], a[1], Math.Pow);
            case ("atan2", 2): return Both(a[0], a[1], Math.Atan2);
            case ("clamp", 3): return Both(Both(a[0], a[2], Math.Min), a[1], Math.Max);
            case ("if", 3): return Choose(a[0], a[1], a[2]);
            case ("pick", >= 2):
                return given =>
                {
                    double n = a[0](given);
                    return double.IsNaN(n) ? double.NaN : a[1 + (int)Math.Min(Math.Max(Math.Floor(n + 1e-9), 0), a.Count - 2)](given);
                };
            case ("ease" or "smoothstep", 2 or 3):
                return given =>
                {
                    double from = a[0](given), to = a[1](given), now = a.Count > 2 ? a[2](given) : given[Time];
                    if (double.IsNaN(from) || double.IsNaN(to) || double.IsNaN(now)) return double.NaN;
                    if (from == to) return now >= to ? 1 : 0;
                    double k = Math.Min(Math.Max((now - from) / (to - from), 0), 1);
                    return k * k * (3 - 2 * k);
                };
            default: throw new UnreadableException();
        }
    }

    private static double Rest(double x, double y) => x - y * Math.Floor(x / y);

    private static double Outermost(List<Func<double[], double>> all, double[] given, Func<double, double, bool> isFurther)
    {
        double best = all[0](given);
        for (int k = 1; k < all.Count; k++)
        {
            double x = all[k](given);
            if (double.IsNaN(x) || double.IsNaN(best)) return double.NaN;
            if (isFurther(x, best)) best = x;
        }
        return best;
    }

    private static readonly FrozenDictionary<string, Func<double, double>> Simple = new Dictionary<string, Func<double, double>>
    {
        ["sin"] = Math.Sin, ["cos"] = Math.Cos, ["tan"] = Math.Tan, ["asin"] = Math.Asin, ["acos"] = Math.Acos, ["atan"] = Math.Atan,
        ["sqrt"] = Math.Sqrt, ["abs"] = Math.Abs, ["floor"] = Math.Floor, ["ceil"] = Math.Ceiling, ["round"] = static x => Math.Floor(x + 0.5),
        ["exp"] = Math.Exp, ["log"] = Math.Log, ["ln"] = Math.Log, ["sign"] = static x => double.IsNaN(x) ? double.NaN : x > 0 ? 1 : x < 0 ? -1 : 0
    }.ToFrozenDictionary();
}
