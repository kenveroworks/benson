using System.Text;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>Something that was said, by whom and when, counted from the start of the notes.</summary>
/// <param name="Voice">Whose voice it was, until the others in a call are told apart by it at the end.</param>
public sealed record NoteLine(TimeSpan From, TimeSpan To, string Who, string Text, CallerVoice.Heard? Voice = null);

/// <summary>What was said while Benson takes notes, as text. The sound itself is never kept.</summary>
public sealed class NoteBook
{
    public const string You = "You";
    public const string Others = "Others";
    /// <summary>Two sayings of one person this close together are one.</summary>
    public static readonly TimeSpan SameBreath = TimeSpan.FromSeconds(4);

    /// <summary>The two sources are not heard at quite the same moment, and cut at other places.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly List<NoteLine> _lines = [];

    /// <summary>The microphone and the computer's sound are written down one after the other, so a line may come late.</summary>
    public void Add(string who, string text, TimeSpan from, TimeSpan to, CallerVoice.Heard? voice = null)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        lock (_lock)
        {
            int at = _lines.Count;
            while (at > 0 && _lines[at - 1].From > from) at--;
            _lines.Insert(at, new(from, to, who, text, voice));
        }
    }

    /// <summary>
    /// Once everything is written down: the others in a call become "Person 1", "Person 2" and so on where their voices show
    /// whose line it is. The rest stays "Others". What the voices were told by is gone afterwards.
    /// </summary>
    public void TellOthersApart()
    {
        lock (_lock)
        {
            int[] others = [.. Enumerable.Range(0, _lines.Count).Where(i => _lines[i].Who == Others)];
            foreach (var (i, person) in others.Zip(NoteVoices.People([.. others.Select(i => _lines[i].Voice)])))
            {
                _lines[i] = _lines[i] with { Who = person < 0 ? Others : $"Person {person + 1}", Voice = null };
                AreToldApart |= person >= 0;
            }
        }
    }

    /// <summary>Some lines have a "Person 1" or "Person 2".</summary>
    public bool AreToldApart { get; private set; }

    /// <summary>How many words there are.</summary>
    public int Words { get { lock (_lock) return Heard().Sum(static l => DesktopCommand.Split(l.Text).Count); } }

    /// <summary>How many lines were left out because the microphone had heard the others.</summary>
    public int Doubles { get { lock (_lock) return _lines.Count - Heard().Count(); } }

    /// <summary>
    /// Without headphones the microphone hears the others too, and they would stand there twice, once as the user. Such a line
    /// was said while they talked, and in their words.
    /// </summary>
    private IEnumerable<NoteLine> Heard()
    {
        foreach (var line in _lines)
        {
            if (line.Who == You)
            {
                var others = _lines.FindAll(l => l.Who != You && l.From < line.To + Late && l.To > line.From - Late);
                double during = others.Sum(l => Math.Max(0, (Min(l.To + Late, line.To) - Max(l.From - Late, line.From)).TotalSeconds));
                if (others.Count > 0 && during >= 0.6 * (line.To - line.From).TotalSeconds)
                {
                    var own = DesktopCommand.Split(line.Text);
                    var theirs = others.SelectMany(static l => DesktopCommand.Split(l.Text)).ToHashSet();
                    if (own.Count(theirs.Contains) >= (own.Count < 3 ? own.Count : 0.6 * own.Count)) continue;
                }
            }
            yield return line;
        }
        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
        static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    }

    /// <summary>
    /// Whether most of these words, whatever their endings, were said by the user. A task that only others spoke of is their
    /// text, not the user's.
    /// </summary>
    public bool IsInOwnWords(string text)
    {
        var words = DesktopCommand.Split(text);
        if (words.Exists(static w => w.Length > 3)) words.RemoveAll(static w => w.Length <= 3);
        List<string> own;
        lock (_lock) own = [.. Heard().Where(static l => l.Who == You).SelectMany(static l => DesktopCommand.Split(l.Text))];
        return 2 * words.Count(w => own.Exists(o => o.StartsWith(w[..Math.Min(4, w.Length)], StringComparison.Ordinal))) >= words.Count;
    }

    public bool IsEmpty { get { lock (_lock) return _lines.Count == 0; } }

    /// <summary>The lines in order, with what one person said in one go put together.</summary>
    public IReadOnlyList<NoteLine> Lines()
    {
        List<NoteLine> all = [];
        lock (_lock)
        {
            foreach (var line in Heard())
            {
                if (all is [.., var last] && last.Who == line.Who && line.From - last.To <= SameBreath)
                    all[^1] = last with { To = line.To > last.To ? line.To : last.To, Text = $"{last.Text} {line.Text}" };
                else all.Add(line);
            }
        }
        return all;
    }

    /// <summary>"[1:05] You: …". Without names where only one person talks.</summary>
    public string InWords()
    {
        var lines = Lines();
        bool hasNames = lines.Any(static l => l.Who != You);
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            if (text.Length > 0) text.Append('\n');
            text.Append('[').Append(Clock(line.From)).Append("] ");
            if (hasNames) text.Append(line.Who).Append(": ");
            text.Append(line.Text);
        }
        return text.ToString();
    }

    internal static string Clock(TimeSpan at) => at.TotalHours >= 1 ? $"{(int)at.TotalHours}:{at.Minutes:00}:{at.Seconds:00}" : $"{at.Minutes}:{at.Seconds:00}";
}
