using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>A phrase of the user's own, and what Benson does when they say it.</summary>
/// <param name="Action">One command, or several with ";" between them.</param>
public sealed record VoiceShortcut(string Trigger, string Action)
{
    public IReadOnlyList<string> Steps => Action.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>"when I say X, Y" (<see cref="Action"/> is Y), or "delete shortcut X" (it is null).</summary>
public sealed record ShortcutVoiceCommand(string Trigger, string? Action);

/// <summary>
/// The user's own phrases, one on a line in shortcuts.md: "- morning setup => open Slack; open Calendar; tile left". The file
/// is read again only when it changed, and secrets are masked before they get into it. Every step takes the same way as a
/// command that was spoken, so it asks whatever that would ask.
/// </summary>
public sealed class VoiceShortcutStore
{
    private const int MostShortcuts = 100;
    private const string Arrow = "=>";

    private readonly object _lock = new();
    private readonly string _path;
    private (DateTime Written, long Length)? _stamp;
    private List<VoiceShortcut> _shortcuts = [];

    public VoiceShortcutStore(string? path = null) => _path = path ?? BensonPaths.ShortcutsFilePath;

    internal int TimesRead { get; private set; }

    public const string Title = "Voice shortcuts";
    public const string Detail = "Phrases in shortcuts.md. Say \u201Cwhen I say <phrase>, <action>\u201D to add one.";
    public const string Cleared = "Shortcuts cleared.";

    // MARK: - What was said

    /// <summary>Words that stop, confirm or wake Benson can never mean anything else.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "stop", "abort", "halt", "cancel", "confirm", "sleep", "go to sleep", "stop listening",
        "undo", "undo that", "undo all of that", "jarvis", "benson"
    };

    public static bool IsReserved(string trigger, string wakeWord = "benson")
    {
        string name = Normalized(trigger);
        if (name.Length == 0 || Reserved.Contains(name)) return true;
        string wake = Normalized(wakeWord);
        if (wake.Length == 0) return false;
        return name == wake || (wake.StartsWith("hey ", StringComparison.Ordinal) ? name == wake[4..] : name == $"hey {wake}");
    }

    public static string Normalized(string? raw)
    {
        string text = raw ?? string.Empty;
        int start = 0, end = text.Length;
        while (start < end && IsSpaceOrMark(text[start])) start++;
        while (end > start && IsSpaceOrMark(text[end - 1])) end--;
        return string.Join(' ', text[start..end].ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool IsSpaceOrMark(char c) => char.IsWhiteSpace(c) || char.IsPunctuation(c);

    public static ShortcutVoiceCommand? ParseVoiceCommand(string? raw)
    {
        string said = Trimmed(raw ?? string.Empty, ".!?;:");
        foreach (string lead in new[] { "delete shortcut ", "remove shortcut " })
        {
            if (!said.StartsWith(lead, StringComparison.OrdinalIgnoreCase)) continue;
            string trigger = TrimmedTrigger(said[lead.Length..]);
            return trigger.Length == 0 ? null : new ShortcutVoiceCommand(trigger, null);
        }

        // Speech recognition adds a comma after "say", or drops every comma, so the lead counts with any mark after it.
        const string opening = "when i say";
        if (said.StartsWith(opening, StringComparison.OrdinalIgnoreCase)
            && (said.Length == opening.Length || char.IsWhiteSpace(said[opening.Length]) || said[opening.Length] is ',' or ':')
            && Split(Trimmed(said[opening.Length..], ",:")) is { } parts)
        {
            string trigger = TrimmedTrigger(parts.Trigger), action = WithStepMarks(parts.Action);
            if (trigger.Length > 0 && action.Length > 0) return new ShortcutVoiceCommand(trigger, action);
        }

        const string shortcut = "shortcut ", to = " to ";
        if (said.StartsWith(shortcut, StringComparison.OrdinalIgnoreCase))
        {
            string rest = said[shortcut.Length..].Trim();
            int at = rest.IndexOf(to, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;
            string trigger = TrimmedTrigger(rest[..at]), action = Trimmed(rest[(at + to.Length)..], ",");
            if (trigger.Length > 0 && action.Length > 0) return new ShortcutVoiceCommand(trigger, action);
        }
        return null;
    }

    /// <summary>
    /// "When I say good morning, open Mail" is an order about later orders, where "when I say stop, it stops" only talks about
    /// one: an order goes on with what to do. The text has no name in it any more. Said without the name, it is up to the model.
    /// </summary>
    public static bool IsOrder(string text, string wakeWord) =>
        ParseVoiceCommand(text) is { Action: { } action } asked && !IsReserved(asked.Trigger, wakeWord) &&
        string.Concat(action.SkipWhile(c => !char.IsLetter(c)).TakeWhile(char.IsLetter)).ToLowerInvariant() is { Length: > 0 } first &&
        VoiceLexicon.Active.CoreActionVerbs.Contains(first);

    /// <summary>
    /// "good morning, open Mail then open Calendar" is a trigger and an action. The trigger ends at its quotes, else at the
    /// first comma or "then", else, when no mark was heard, before the first word that starts a command.
    /// </summary>
    private static (string Trigger, string Action)? Split(string rest)
    {
        if (rest.Length == 0) return null;
        char closer = rest[0] switch { '"' => '"', '\u201C' => '\u201D', '\u2018' => '\u2019', _ => '\0' };
        if (closer != '\0' && rest.IndexOf(closer, 1) is > 1 and var close)
        {
            string action = Trimmed(rest[(close + 1)..], ",");
            if (action.StartsWith("then ", StringComparison.OrdinalIgnoreCase)) action = Trimmed(action["then ".Length..], ",");
            if (action.Length > 0) return (rest[1..close], action);
        }

        // The earliest one, so a later "then" inside the action takes nothing of it. The longest of those that start there.
        (int At, int Length)? best = null;
        foreach (string mark in new[] { ", then ", " then ", ", ", "," })
        {
            int at = rest.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && (best is not { } b || at < b.At || (at == b.At && mark.Length > b.Length))) best = (at, mark.Length);
        }
        if (best is { } found)
        {
            string trigger = rest[..found.At], action = Trimmed(rest[(found.At + found.Length)..], ",");
            if (trigger.Trim().Length > 0 && action.Length > 0) return (trigger, action);
        }

        string[] words = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var verbs = VoiceLexicon.Active.CoreActionVerbs;
        for (int i = 1; i < words.Length; i++)
        {
            if (verbs.Contains(Normalized(words[i]))) return (string.Join(' ', words[..i]), string.Join(' ', words[i..]));
        }
        return null;
    }

    /// <summary>People say "then" between steps; the file has ";".</summary>
    private static string WithStepMarks(string action)
    {
        string text = Trimmed(action, ",");
        foreach (string spoken in new[] { ", and then ", " and then ", ", then ", " then " })
            text = text.Replace(spoken, "; ", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static string TrimmedTrigger(string text) => Trimmed(text, ".,!?;:\"'");

    private static string Trimmed(string text, string marks)
    {
        int start = 0, end = text.Length;
        while (start < end && (char.IsWhiteSpace(text[start]) || marks.Contains(text[start]))) start++;
        while (end > start && (char.IsWhiteSpace(text[end - 1]) || marks.Contains(text[end - 1]))) end--;
        return text[start..end];
    }

    /// <summary>
    /// Saves or deletes the shortcut that <paramref name="said"/> asks for, and returns what to show. Null when it asks for
    /// neither. Only for words that the user said to Benson: never for what was overheard, or came from a page or a model.
    /// </summary>
    public string? Answer(string? said, string wakeWord)
    {
        if (ParseVoiceCommand(said) is not { } asked) return null;
        if (asked.Action is not { } action)
            return Delete(asked.Trigger) ? $"Deleted shortcut: \"{asked.Trigger}\"" : $"No shortcut named \"{asked.Trigger}\".";
        if (IsReserved(asked.Trigger, wakeWord)) return $"Can't use \"{asked.Trigger}\". {AssistantName.Current} needs those words itself.";
        return Save(asked.Trigger, action, wakeWord) is { } saved
            ? $"Saved shortcut: \"{saved.Trigger}\" runs {saved.Action}"
            : "Couldn't save the shortcut.";
    }

    // MARK: - Finding one

    public VoiceShortcut? Lookup(string? command)
    {
        string said = Normalized(command);
        if (said.Length == 0) return null;
        lock (_lock)
        {
            Load();
            return _shortcuts.Find(s => Normalized(s.Trigger) == said) ?? Heard(said);
        }
    }

    /// <summary>
    /// The shortcut that <paramref name="said"/> is a mishearing of: a word split or joined ("set up" for "setup"), or one word
    /// that sounds the same. Nothing looser, because a wrong match runs its steps, and null when two of them fit.
    /// </summary>
    private VoiceShortcut? Heard(string said)
    {
        string letters = Letters(said);
        if (letters.Length < 4) return null;
        var same = new List<VoiceShortcut>();
        var close = new List<VoiceShortcut>();
        foreach (var shortcut in _shortcuts)
        {
            string trigger = Normalized(shortcut.Trigger), triggerLetters = Letters(trigger);
            if (triggerLetters.Length < 4) continue;
            if (triggerLetters == letters) same.Add(shortcut);
            else if (triggerLetters.Length >= 6 && letters.Length >= 6
                     && (DiffersInOneWord(trigger, said)
                         || (Math.Min(triggerLetters.Length, letters.Length) >= 8 && WakeWordMatcher.DamerauLevenshtein(triggerLetters, letters) <= 1))) close.Add(shortcut);
        }
        return same.Count == 1 ? same[0] : same.Count == 0 && close.Count == 1 ? close[0] : null;
    }

    /// <summary>One word only, so two different commands never become one.</summary>
    private static bool DiffersInOneWord(string trigger, string said)
    {
        string[] a = Words(trigger), b = Words(said);
        if (a.Length != b.Length) return false;
        int different = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == b[i]) continue;
            different++;
            int shorter = Math.Min(a[i].Length, b[i].Length);
            if (shorter < 4) return false;
            int distance = WakeWordMatcher.DamerauLevenshtein(a[i], b[i]);
            bool soundsTheSame = WakeWordMatcher.PhoneticCode(a[i]) == WakeWordMatcher.PhoneticCode(b[i]);
            if (!((soundsTheSame && distance <= 2) || (distance <= 1 && shorter >= 5))) return false;
        }
        return different == 1;
    }

    private static string[] Words(string normalized) => [.. normalized.Split(' ').Select(Letters).Where(w => w.Length > 0)];

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    // MARK: - The file

    public IReadOnlyList<VoiceShortcut> All()
    {
        lock (_lock)
        {
            Load();
            return [.. _shortcuts];
        }
    }

    /// <summary>Null when the words cannot be a shortcut, or the file cannot be written.</summary>
    public VoiceShortcut? Save(string trigger, string action, string wakeWord = "benson")
    {
        string name = TrimmedTrigger(OnOneLine(trigger).Replace(Arrow, string.Empty, StringComparison.Ordinal));
        var shortcut = new VoiceShortcut(name, OnOneLine(action));
        if (IsReserved(name, wakeWord) || shortcut.Steps.Count == 0) return null;
        lock (_lock)
        {
            if (!Load()) return null;
            var next = new List<VoiceShortcut>(_shortcuts);
            int at = next.FindIndex(s => Normalized(s.Trigger) == Normalized(name));
            if (at >= 0) next[at] = shortcut;
            else next.Add(shortcut);
            if (next.Count > MostShortcuts) next.RemoveRange(0, next.Count - MostShortcuts);
            return Write(next) ? shortcut : null;
        }
    }

    public bool Delete(string trigger)
    {
        string name = Normalized(trigger);
        lock (_lock)
        {
            if (!Load()) return false;
            var next = _shortcuts.Where(s => Normalized(s.Trigger) != name).ToList();
            return name.Length > 0 && next.Count != _shortcuts.Count && Write(next);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            try { File.Delete(_path); } catch { }
            Load();
        }
    }

    public void OpenInDefaultEditor(ISystemToolsEngine tools)
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) Write([]);
        }
        tools.OpenFileInDefaultEditor(_path);
    }

    private bool Write(List<VoiceShortcut> shortcuts)
    {
        try
        {
            JarvisMemoryStore.WriteAtomic(string.Concat(shortcuts.Select(s => $"- {s.Trigger} {Arrow} {s.Action}\n")), _path);
        }
        catch
        {
            return false;
        }
        _shortcuts = shortcuts;
        _stamp = Stamp();
        return true;
    }

    private (DateTime Written, long Length)? Stamp()
    {
        try
        {
            var file = new FileInfo(_path);
            return file.Exists && !JarvisMemoryStore.IsReparsePoint(_path) ? (file.LastWriteTimeUtc, file.Length) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>False when there is a file that cannot be read now. It must not be written over then.</summary>
    private bool Load()
    {
        var stamp = Stamp();
        if (stamp == _stamp && (stamp is not null || !File.Exists(_path))) return true;
        _stamp = stamp;
        _shortcuts = [];
        if (stamp is null) return !File.Exists(_path);
        string text;
        try { text = JarvisMemoryStore.ReadCappedUtf8(_path); }
        catch
        {
            _stamp = null;
            return false;
        }
        TimesRead++;
        foreach (string raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('#')) continue;
            string line = raw.StartsWith("- ", StringComparison.Ordinal) || raw.StartsWith("* ", StringComparison.Ordinal) ? raw[2..].Trim() : raw;
            int at = line.IndexOf(Arrow, StringComparison.Ordinal);
            if (at < 0) continue;
            var shortcut = new VoiceShortcut(OnOneLine(line[..at]), OnOneLine(line[(at + Arrow.Length)..]));
            string name = Normalized(shortcut.Trigger);
            if (name.Length == 0 || shortcut.Steps.Count == 0) continue;
            int known = _shortcuts.FindIndex(s => Normalized(s.Trigger) == name);
            if (known >= 0) _shortcuts[known] = shortcut;
            else _shortcuts.Add(shortcut);
        }
        return true;
    }

    private static string OnOneLine(string text) => PrivacyRedactor.RedactText(text).Replace('\r', ' ').Replace('\n', ' ').Trim();
}
