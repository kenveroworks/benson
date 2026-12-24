using System.Text;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// A terminal command or script that only opens a web page, which is what Benson's own <c>open_url</c> does. It becomes
/// that action, so nothing the model wrote runs as a command, and the step is judged by the link rules. A question
/// about "a command" would tell the user nothing. Anything more in it leaves it a command, with the rules for commands.
/// </summary>
public static class BuiltInAction
{
    private static readonly HashSet<string> Openers = new(StringComparer.OrdinalIgnoreCase)
    {
        "start-process", "start", "saps", "explorer", "explorer.exe", "xdg-open", "sensible-browser", "gio"
    };

    /// <summary>The step as Benson's own action, or null to leave it as it is.</summary>
    public static ActionStep? StepFor(ActionStep step)
    {
        var raw = step.Op switch { "shell" => step.Command, "applescript" => step.Script, _ => null };
        return raw is not null && OpenedPage(raw) is { } url
            ? new ActionStep { Op = "open_url", Url = url, Expect = step.Expect, TimeoutMs = step.TimeoutMs }
            : null;
    }

    /// <summary>The address when the whole command only opens it, otherwise null.</summary>
    public static string? OpenedPage(string raw)
    {
        if (raw.Length > 4_000 || ShellWords(raw) is not { Count: >= 2 } words || !Openers.Contains(words[0])) return null;
        words.RemoveAt(0);
        if (raw.TrimStart().StartsWith("gio", StringComparison.OrdinalIgnoreCase))
        {
            if (words[0] != "open") return null;
            words.RemoveAt(0);
        }
        if (words.Count == 2 && words[0].Equals("-FilePath", StringComparison.OrdinalIgnoreCase)) words.RemoveAt(0);
        if (words.Count != 1) return null;
        var url = words[0];
        bool isWeb = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        return isWeb && SafetyGate.TryNormalizeHttpUrl(url, out var uri) && uri is not null ? url : null;
    }

    /// <summary>The words of one plain command, or null when the shell would do more than run it.</summary>
    private static List<string>? ShellWords(string raw)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool hasWord = false;
        char quote = '\0';
        foreach (var ch in raw.Trim())
        {
            if (quote != '\0')
            {
                if (ch == quote) { quote = '\0'; continue; }
                if (ch is '\\' or '\n' or '\r' || (quote == '"' && ch is '$' or '`')) return null;
                word.Append(ch);
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
                hasWord = true;
            }
            else if (ch is ' ' or '\t')
            {
                if (hasWord) words.Add(word.ToString());
                word.Clear();
                hasWord = false;
            }
            else if ("\\$`|;&<>()*[]{}~!#@^%\n\r".Contains(ch))
            {
                return null;
            }
            else
            {
                word.Append(ch);
                hasWord = true;
            }
        }
        if (quote != '\0') return null;
        if (hasWord) words.Add(word.ToString());
        return words;
    }
}
