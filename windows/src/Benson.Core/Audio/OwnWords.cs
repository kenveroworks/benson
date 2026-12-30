using System.Text;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>Tells everyday English words from names. Null: this computer has no word list.</summary>
public interface IEverydayWords
{
    bool? Contains(string word);
}

/// <param name="Name">How the user writes it.</param>
/// <param name="Heard">What was heard instead of it.</param>
public sealed record OwnWord(string Name, IReadOnlyList<string> Heard);

/// <summary>
/// Names that Benson should get right: the ones the user has added in Settings, and the ones it has misheard before. It
/// learns one when the user types it right behind a spoken command, or spells it. Everything stays on this computer. The
/// same rules as on the Mac, except that without a word list it learns only what is no single word.
/// </summary>
public sealed class OwnWords(
    Func<IReadOnlyList<OwnWord>> load, Action<IReadOnlyList<OwnWord>> save, IEverydayWords? everyday = null, Action<string>? log = null, Func<double>? clock = null)
{
    public const int Most = 200;
    /// <summary>A correction comes soon after what was misheard.</summary>
    public const double CorrectionSeconds = 120;
    private const int LongestName = 60;

    private readonly Func<double> _clock = clock ?? (static () => Environment.TickCount64 / 1000.0);
    private readonly Lock _lock = new();
    private (string Text, double At)? _lastHeard;

    public void Add(string raw, string? heard = null)
    {
        string name = raw.Trim();
        if (name.Length > LongestName) name = name[..LongestName];
        if (!name.Any(char.IsLetter)) return;
        lock (_lock)
        {
            var list = load().ToList();
            List<string> known = [];
            if (list.FindIndex(word => word.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var at)
            {
                known = [.. list[at].Heard];
                list.RemoveAt(at);
            }
            if (heard is not null)
            {
                // One thing that is heard means one word: the newest.
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Heard.Contains(heard)) list[i] = list[i] with { Heard = [.. list[i].Heard.Where(form => form != heard)] };
                known = [.. known.Where(form => form != heard).Append(heard).TakeLast(8)];
            }
            list.Add(new OwnWord(name, known));
            save([.. list.TakeLast(Most)]);
        }
    }

    public static string SettingTitle => "Your names";
    public static string SettingDetail => $"Names {AssistantName.Current} should hear right, with commas between them. It also learns one when you type or spell what it misheard.";

    /// <summary>All of them, for one field in Settings: "Kanvero, Xylo".</summary>
    public string Text => string.Join(", ", load().Select(word => word.Name));

    /// <summary>What the user has left in that field. A name that is no longer in it is forgotten.</summary>
    public void Keep(string text)
    {
        List<string> names = [.. text.Split([',', ';', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        lock (_lock) save([.. load().Where(word => names.Contains(word.Name, StringComparer.OrdinalIgnoreCase))]);
        foreach (string name in names.Where(name => load().All(word => word.Name != name))) Add(name);
    }

    // MARK: Using them

    /// <summary>The words that were heard, with the user's names in them put right.</summary>
    /// <param name="exactly">Only what was corrected before.</param>
    public string Corrected(string text, bool exactly = false)
    {
        var words = load();
        if (words.Count == 0) return text;
        string known = Replacing(words, text);
        if (exactly || everyday is null) return known;
        for (int i = words.Count - 1; i >= 0; i--)
        {
            if (Misheard(words[i].Name, known, isSpelled: false) is not { } wrong) continue;
            // Everyday words stay what they are, and so does what nobody can tell.
            if (wrong.Split(' ').All(word => everyday.Contains(word) ?? true)) continue;
            known = Replacing([new OwnWord(words[i].Name, [wrong])], known);
        }
        return known;
    }

    internal static string Replacing(IReadOnlyList<OwnWord> words, string text)
    {
        List<(string[] Form, string Name)> forms = [.. words
            .SelectMany(word => word.Heard.Select(heard => (heard.Split(' ', StringSplitOptions.RemoveEmptyEntries), word.Name)))
            .Where(form => form.Item1.Length > 0).OrderByDescending(form => form.Item1.Length)];
        if (forms.Count == 0) return text;
        var tokens = Tokens(text);
        bool didChange = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            foreach (var (form, name) in forms)
            {
                if (i + form.Length > tokens.Count) continue;
                bool fits = true;
                for (int k = 0; fits && k < form.Length; k++)
                    fits = tokens[i + k].Low == form[k] && (k == form.Length - 1 || tokens[i + k].Trail.Length == 0);
                if (!fits) continue;
                tokens[i] = new Token(tokens[i].Lead, name, tokens[i + form.Length - 1].Trail);
                tokens.RemoveRange(i + 1, form.Length - 1);
                didChange = true;
                break;
            }
        }
        return didChange ? string.Join(' ', tokens.Select(token => token.Lead + token.Core + token.Trail)) : text;
    }

    // MARK: Learning them

    /// <summary>A spoken command. One in which a name is spelled puts the one before it right.</summary>
    public void Heard(string text)
    {
        string? last;
        lock (_lock)
        {
            last = Recent();
            _lastHeard = (text, _clock());
        }
        if (last is not null && Spelled(text) is { } name) Learn(name, last, isSpelled: true);
    }

    /// <summary>Typed into the bar. Names in it that sound like something in the spoken command before it are what was said there.</summary>
    public void Typed(string text)
    {
        string? last;
        lock (_lock) last = Recent();
        if (last is null) return;
        HashSet<string> said = [.. Tokens(last).Select(token => token.Low)];
        var tokens = Tokens(text);
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Low.Length < 4 || !token.Low.All(char.IsLetter) || said.Contains(token.Low)) continue;
            // Without a word list, a capital inside the sentence says that it is a name.
            bool isName = everyday?.Contains(token.Low) is { } isWord ? !isWord : i > 0 && char.IsUpper(token.Core[0]);
            if (isName) Learn(token.Core, last, isSpelled: false);
        }
    }

    private string? Recent() => _lastHeard is { } last && _clock() - last.At <= CorrectionSeconds ? last.Text : null;

    private void Learn(string name, string said, bool isSpelled)
    {
        if (Misheard(name, said, isSpelled) is not { } wrong) return;
        // A single everyday word that was heard for it stays that word everywhere else.
        bool isOrdinary = !wrong.Contains(' ') && (everyday?.Contains(wrong) ?? true);
        Add(name, isOrdinary ? null : wrong);
        log?.Invoke($"Learned a name: \"{name}\", heard as \"{wrong}\"");
    }

    /// <summary>"It's K E N V E R O", "K-E-N-V-E-R-O": what the single letters make, or null.</summary>
    internal static string? Spelled(string text)
    {
        string best = "", run = "";
        foreach (string part in text.Split([' ', '\t', '\n', '-', '.', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            string core = string.Concat(part.Where(char.IsLetter));
            run = core.Length == 1 ? run + core : "";
            if (run.Length > best.Length) best = run;
        }
        return best.Length >= 4 ? char.ToUpperInvariant(best[0]) + best[1..].ToLowerInvariant() : null;
    }

    /// <summary>The one to three words in <paramref name="said"/> that sound like <paramref name="name"/>, or null.</summary>
    internal static string? Misheard(string name, string said, bool isSpelled)
    {
        string low = Letters(name), sound = PhoneticKey(low);
        if (low.Length < 3 || sound.Length == 0) return null;
        var tokens = Tokens(said);
        (string Words, double Far)? best = null;
        for (int start = 0; start < tokens.Count; start++)
        {
            string joined = "";
            for (int end = start; end < Math.Min(start + 3, tokens.Count); end++)
            {
                // A comma or a full stop ends what can be one name, and so does something without a word in it.
                if (tokens[end].Low.Length == 0 || end > start && tokens[end - 1].Trail.Length > 0) break;
                joined += Letters(tokens[end].Core);
                if (joined == low || joined.Length < 3) continue;
                var span = tokens.GetRange(start, end - start + 1);
                // "Can vero" may be a name, "stop" and "send it" never are.
                if (span.All(token => CommandWords.Contains(token.Low))) continue;
                string heard = PhoneticKey(joined);
                if (heard.Length == 0 || heard[0] != sound[0]) continue;
                double far = (double)WakeWordMatcher.DamerauLevenshtein(joined, low) / Math.Max(joined.Length, low.Length);
                int sounds = WakeWordMatcher.DamerauLevenshtein(heard, sound);
                bool hasCommandWord = CommandWords.Contains(span[0].Low) || CommandWords.Contains(span[^1].Low);
                if (hasCommandWord && (sounds != 0 || far > 0.34)) continue;
                // Somebody who spells a name says that it was wrong, so it may be further away.
                if (!(isSpelled ? far <= 0.6 && sounds <= 2 : sounds == 0 && far <= 0.5 || sounds <= 1 && far <= 0.34)) continue;
                if (best is null || far < best.Value.Far) best = (string.Join(' ', span.Select(token => token.Low)), far);
            }
        }
        return best?.Words;
    }

    // MARK: Words and sounds

    private readonly record struct Token(string Lead, string Core, string Trail)
    {
        public string Low { get; } = Core.ToLowerInvariant();
    }

    private static List<Token> Tokens(string text)
    {
        List<Token> tokens = [];
        foreach (string raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int from = 0, to = raw.Length;
            while (from < to && !char.IsLetterOrDigit(raw[from])) from++;
            while (to > from && !char.IsLetterOrDigit(raw[to - 1])) to--;
            tokens.Add(from == to ? new Token(raw, "", "") : new Token(raw[..from], raw[from..to], raw[to..]));
        }
        return tokens;
    }

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetter)).ToLowerInvariant();

    /// <summary>What a word sounds like, roughly: its consonants, with those that sound the same made one.</summary>
    internal static string PhoneticKey(string raw)
    {
        string s = Letters(raw);
        var key = new StringBuilder(s.Length);
        static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';
        for (int i = 0; i < s.Length;)
        {
            char next = i + 1 < s.Length ? s[i + 1] : '\0', after = i + 2 < s.Length ? s[i + 2] : '\0';
            if (i == 0 && (s[i], next) is ('k', 'n') or ('w', 'r') or ('p', 's')) { i++; continue; }
            var (sound, length) = s[i] switch
            {
                'a' or 'e' or 'i' or 'o' or 'u' or 'y' => (i == 0 ? 'a' : '\0', 1),
                'p' => next == 'h' ? ('f', 2) : ('p', 1),
                'c' => next switch { 'h' => ('x', 2), 'k' => ('k', 2), 'e' or 'i' or 'y' => ('s', 1), _ => ('k', 1) },
                'q' => ('k', next == 'u' ? 2 : 1),
                's' => next == 'h' ? ('x', 2) : ('s', 1),
                't' => next == 'h' ? ('0', 2) : next == 'i' && after is ('o' or 'a') ? ('x', 1) : ('t', 1),
                'g' => next switch { 'h' => ('\0', 2), 'e' or 'i' or 'y' => ('j', 1), _ => ('g', 1) },
                'x' => ('s', 1),
                'z' => ('s', 1),
                'v' => ('f', 1),
                'w' => (IsVowel(next) ? 'w' : '\0', 1),
                'h' => (IsVowel(next) && !(i > 0 && IsVowel(s[i - 1])) ? 'h' : '\0', 1),
                var other => (other, 1)
            };
            if (s[i] == 'x' && (key.Length == 0 || key[^1] != 'k')) key.Append('k');
            if (sound != '\0' && (key.Length == 0 || key[^1] != sound)) key.Append(sound);
            i += length;
        }
        return key.ToString();
    }

    /// <summary>Words that tell Benson what to do, and the small ones between them. None of them is ever taken for a name.</summary>
    private static readonly HashSet<string> CommandWords = [.. """
        open close click press tap hit push check uncheck toggle select highlight focus switch show hide scroll swipe
        drag drop type write dictate say tell ask search find look go navigate play pause resume stop wait cancel
        abort undo redo back forward next previous prev first second third last top bottom left right up down new tab
        tabs window windows app page site link button save run start quit exit kill sleep wake mute unmute louder
        quieter copy paste cut delete remove erase clear change replace insert add put before after capitalize send
        reply email mail message call text read edit view help home file folder move make take give keep turn set get
        let use try see know want need like just only also even well good great nice fine sure okay yeah yes no not
        please thanks thank sorry hello hey hi bye the and then that this these those with from into onto over under
        about for to in on at of by as or if so but yet my your our his her its their me you him them us we they is
        are was were be been being have has had do does did will would can could should may might must what where when
        who why how which here there now all some any one two three four five six seven eight nine ten word words line
        lines sentence paragraph settings menu bar icon box field input note notes list item part name time work code
        test more less most very much many again still already numbers
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
}
