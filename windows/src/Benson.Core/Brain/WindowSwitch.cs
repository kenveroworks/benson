using System.Text.RegularExpressions;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>What comes behind the name of a window.</summary>
internal enum AfterSwitch
{
    Nothing,
    /// <summary>Another step: "and ask it how far it is".</summary>
    Step,
    /// <summary>Anything else, and it may say that the window is wanted later: "after I have sent this".</summary>
    Unclear
}

/// <param name="Name">What the window goes by, as its title has it.</param>
/// <param name="IsApp">It was called by the name of its app.</param>
internal sealed record WindowMatch(OpenWindow Window, string Name, AfterSwitch Next, bool IsApp = false)
{
    /// <summary>The command asks for nothing else.</summary>
    public bool IsAll => Next == AfterSwitch.Nothing;

    private SpeculativeTarget TheWindow => new(SpeculativeTargetKind.Window, Name) { Window = Window.App.MainWindowHandle, App = Window.App.AppName };

    public SpeculativeTarget Target => IsApp ? new(SpeculativeTargetKind.App, Window.App.AppName) : TheWindow;

    public string Label => WindowSwitch.Label(TheWindow);
}

/// <summary>
/// "Switch back to Claude" while Claude runs in a terminal window: which open window is meant, by the names in its title.
/// "Open" and "go to" ask for the app or the site itself first. "Go to" is only looked at here when a program of that name
/// runs in a terminal at that moment: then it is there already, and the site would be something else. The same rules as on
/// the Mac.
/// </summary>
internal static partial class WindowSwitch
{
    // ---------------- the words ----------------

    /// <summary>Behind a name, these say that the page in the browser is meant.</summary>
    private static readonly HashSet<string> Pages = ["tab", "page", "site", "website", "webpage", "browser"];
    private static readonly HashSet<string> Articles = ["the", "my", "that", "our"];
    private const int LongestName = 6;
    /// <summary>Shorter names are in too many titles.</summary>
    private const int FewestLetters = 3;

    /// <summary>
    /// The words that follow "switch to", "go back to", "take me back to" at the start of <paramref name="words"/>. Null
    /// when it starts with anything else. Runs: it was "go to", and what follows runs in a terminal.
    /// </summary>
    private static (List<string> Words, bool Turns, bool Runs)? Following(List<string>? words)
    {
        for (int count = Math.Min(5, (words?.Count ?? 0) - 1); count >= 1; count--)
        {
            var way = words![..count];
            bool turns = SwitchBackCommand.Turning.Contains(way[0]);
            if (!DesktopCommand.Ways.Contains(string.Join(' ', way))) continue;
            var rest = words[count..];
            if (rest.Count > 1 && Articles.Contains(rest[0])) rest.RemoveAt(0);
            if (turns || way.Contains("back") || way[0] == "return") return (rest, turns, false);
            if (RunsInATerminal(rest)) return (rest, true, true);
        }
        return null;
    }

    private static bool RunsInATerminal(List<string> rest)
    {
        var said = Enumerable.Range(1, Math.Min(3, rest.Count)).Select(n => NameMatcher.Joined(string.Concat(rest.Take(n)))).Where(static s => s.Length >= FewestLetters).ToList();
        return said.Count > 0 && Programs().Overlaps(said);
    }

    /// <summary>
    /// The window as the model is told of it. A terminal rarely says which program runs in it, and the model then looks for
    /// the site of that name although the right window is in front.
    /// </summary>
    public static string Label(SpeculativeTarget window) =>
        window.Kind == SpeculativeTargetKind.Window && Security.SafetyGate.IsTerminalApp(window.App) && RunsInATerminal([.. window.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)])
            ? $"{window.DisplayLabel}, in which {NameCatalog.Short(window.Value)} is running (this is the one the user means, also when nothing on screen says its name)"
            : window.DisplayLabel;

    /// <summary>What runs in terminals now (<see cref="TerminalPrograms"/>). Tests replace it.</summary>
    internal static Func<IReadOnlySet<string>> Programs { get; set; } = TerminalPrograms.Names;

    public static bool Begins(string command) => Following(DesktopCommand.WithoutLeadIn(command)) is not null;

    /// <summary>"Go to Claude": the app or the site of that name first. An open window counts when there is none (<c>OpenedClosestNameAsync</c>).</summary>
    public static bool GoesThere(string command)
    {
        var words = DesktopCommand.WithoutLeadIn(command);
        return Enumerable.Range(1, 5).Any(count => count < words.Count && DesktopCommand.Ways.Contains(string.Join(' ', words.Take(count))));
    }

    /// <summary>The words behind "switch back to", for what is not an open window.</summary>
    public static string? Rest(string command) => Following(DesktopCommand.WithoutLeadIn(command)) is { } said ? string.Join(' ', said.Words) : null;

    /// <summary>
    /// Whether <paramref name="command"/> asks for nothing but the window that came forward as <paramref name="name"/> while
    /// it was being said. The last words may spell the name in another way.
    /// </summary>
    public static bool IsAll(string command, string name) =>
        Following(DesktopCommand.BareWords(command)) is { } said && Count(SpokenPlaces.WithoutKind(string.Join(' ', said.Words))) <= Math.Max(1, Count(name));

    private static int Count(string words) => words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    [GeneratedRegex(@"([^\p{L}\p{M}\p{N}']*)([\p{L}\p{M}\p{N}']+)")]
    private static partial Regex GapAndWord();

    /// <summary>What comes behind the first <paramref name="count"/> words of <paramref name="command"/>.</summary>
    private static AfterSwitch NextIn(string command, int count)
    {
        foreach (Match part in GapAndWord().Matches(command).Skip(count))
        {
            string word = part.Groups[2].Value.ToLowerInvariant();
            if (word is "and" or "then" || part.Groups[1].Value.AsSpan().ContainsAny('.', '!', '?')) return AfterSwitch.Step;
            if (!SpokenPlaces.Kinds.Contains(word)) return AfterSwitch.Unclear;
        }
        return AfterSwitch.Nothing;
    }

    /// <summary>For the model, when only it can tell whether the window is wanted now.</summary>
    public static string Note(WindowMatch match) =>
        $"\"{NameCatalog.Short(match.Name)}\" is what an open window of {match.Window.App.AppName} goes by. When the user wants it, now or later, bring it forward with focus_window. Do not open an app or a site of that name.";

    // ---------------- the window ----------------

    private static IEnumerable<string> Names(OpenWindow window) => NameCatalog.Windows([window]).Select(static n => n.Name);

    /// <summary>
    /// The windows that may be meant: not the one in front. "Go back to messages" on a website can be a part of that site,
    /// so then only the app that was used just before counts.
    /// </summary>
    private static List<OpenWindow> Behind(IReadOnlyList<OpenWindow> open, int front, bool turns)
    {
        var inFront = open.FirstOrDefault(w => w.App.Pid == front);
        var others = open.Where(w => !ReferenceEquals(w, inFront)).ToList();
        if (turns || inFront is null || !NameCatalog.IsBrowser(inFront) || others.FirstOrDefault(w => w.App.Pid != front) is not { } last) return others;
        return [.. others.Where(w => w.App.Pid == last.App.Pid)];
    }

    /// <summary>The window that <paramref name="command"/> switches to first.</summary>
    /// <param name="open">Front to back, so the one used last comes first.</param>
    /// <param name="isOver">
    /// The user is done speaking. Before that the last word may be half of one, and a name counts only once another word has
    /// begun that cannot belong to it.
    /// </param>
    public static WindowMatch? Window(string command, IReadOnlyList<OpenWindow> open, int front, bool isOver)
    {
        var asked = DesktopCommand.WithoutLeadIn(command);
        var words = (isOver ? DesktopCommand.BareWords(command) : null) ?? asked;
        if (Following(words) is not (var rest, var turns, var runs)) return null;
        int before = DesktopCommand.Split(command).Count - asked.Count + words.Count - rest.Count;
        // Who is asked to go to it and is there already stays.
        var windows = runs ? open.Where(static w => Security.SafetyGate.IsTerminalApp(w.App.AppName, w.App.ProcessName)).ToList() : Behind(open, front, turns);
        for (int length = Math.Min(LongestName, rest.Count); length >= 1; length--)
        {
            string name = string.Join(' ', rest.Take(length)), said = NameMatcher.Joined(name);
            if (said.Length < FewestLetters) continue;
            // Some terminals show only what the program is busy with: then it is the one that was used last.
            if ((windows.FirstOrDefault(w => GoesBy(name, said, w)) ?? (runs && RunsInATerminal([said]) ? windows.FirstOrDefault() : null)) is not { } window) continue;
            // The browser was used after any such window, and shows a page of that name: that one is meant. An app that is in
            // front already stays as it is.
            bool isApp = IsCalled(name, said, window);
            if (isApp ? window.App.Pid == front : NameCatalog.IsBrowser(window)) return null;
            var after = rest[length..];
            if (after.Count > 0 && (after[0] is "in" or "on" || Pages.Any(p => isOver ? p == after[0] : p.StartsWith(after[0], StringComparison.Ordinal)))) return null;
            if (!isOver)
            {
                if (after.Count == 0) return null;
                string soFar = NameMatcher.Joined(string.Concat(rest));
                if (windows.SelectMany(Names).Concat(NameCatalog.InstantSites).Concat(NameCatalog.MoreSites.Select(static s => s.Name))
                    .Any(n => NameMatcher.Joined(n).StartsWith(soFar, StringComparison.Ordinal))) return null;
            }
            return new(window, Names(window).FirstOrDefault(n => NameMatcher.Joined(n) == said) ?? name,
                after.All(SpokenPlaces.Kinds.Contains) ? AfterSwitch.Nothing : NextIn(command, before + length), isApp);
        }
        return null;
    }

    /// <summary>By the name of its app, or by what people call that: "terminal" for "Windows Terminal".</summary>
    private static bool IsCalled(string name, string said, OpenWindow window)
    {
        string app = NameMatcher.Joined(window.App.AppName);
        return app == said || VoiceCommandParsers.ResolveSiteOrAppTarget(name) is { Kind: SpeculativeTargetKind.App } known && NameMatcher.Joined(known.Value) == app;
    }

    // What page a browser shows only tells that the page is meant.
    private static bool GoesBy(string name, string said, OpenWindow window) =>
        IsCalled(name, said, window) || (NameCatalog.IsBrowser(window) ? NameCatalog.NamesInTitle(window.Title) : Names(window)).Any(n => NameMatcher.Joined(n) == said);

    // ---------------- a name that was heard wrong ----------------

    /// <summary>Only what is open is chosen from, and a wrong window is put right with one word, so less is needed than for a link.</summary>
    private const double Needed = 0.68, Lead = 0.10;

    /// <summary>"Switch back to clone": the open window whose name clearly sounds like it.</summary>
    /// <param name="known">The apps and sites there are. One that has exactly that name, or sounds much more like it, is meant instead.</param>
    public static WindowMatch? Closest(string command, IReadOnlyList<OpenWindow> open, int front, IReadOnlyList<NamedThing> known)
    {
        var steps = SpokenPlaces.Steps(command);
        if (steps.Count == 0 || Following(DesktopCommand.BareWords(steps[0])) is not (var rest, var turns, _) || rest.Count > 5 || rest.Any(Pages.Contains)) return null;
        string heard = SpokenPlaces.WithoutKind(string.Join(' ', rest)), said = NameMatcher.Joined(heard);
        if (said.Length < FewestLetters || SpokenPlaces.IsKnownName(heard) || known.Any(k => NameMatcher.Joined(k.Name) == said)) return null;
        var sounds = SoundMatch.Pronunciations(heard);
        double Likeness(string name) => NameMatcher.Likeness(said, sounds, name);

        var windows = Behind(open, front, turns)
            .Select(w => (Window: w, Names: Names(w).Select(NameMatcher.Joined).ToHashSet(), Best: Names(w).Select(n => (Name: n, Score: Likeness(n))).DefaultIfEmpty((string.Empty, 0)).MaxBy(static b => b.Item2)))
            .ToList();
        if (windows.Count == 0) return null;
        // The name was heard right, and the other words say which one is meant: "my first terminal".
        string[] parts = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool IsPart(string name) => name.Length >= FewestLetters && Enumerable.Range(0, parts.Length).Any(from =>
            Enumerable.Range(1, parts.Length - from).Any(count => count < parts.Length && NameMatcher.Joined(string.Concat(parts.Skip(from).Take(count))) == name));
        if (windows.Any(w => w.Names.Any(IsPart))) return null;
        var top = windows.Select(static w => w.Best).MaxBy(static b => b.Item2);
        string topName = NameMatcher.Joined(top.Item1);
        if (top.Item2 < Needed || windows.FirstOrDefault(w => w.Names.Contains(topName)).Window is not { } window) return null;
        double next = windows.Where(w => !w.Names.Contains(topName)).Select(static w => w.Best.Item2).DefaultIfEmpty().Max();
        if (top.Item2 - next < Lead || known.Any(k => NameMatcher.Joined(k.Name) != topName && Likeness(k.Name) >= top.Item2 + Lead)) return null;
        int before = DesktopCommand.Split(command).Count - DesktopCommand.WithoutLeadIn(command).Count;
        return new(window, top.Item1, steps.Count == 1 ? AfterSwitch.Nothing : NextIn(command, before + DesktopCommand.WithoutLeadIn(steps[0]).Count));
    }

    // ---------------- a tab of that name ----------------

    /// <summary>
    /// A tab in the back of the browser in front can go by the name as well as the window <paramref name="match"/> does. "Back"
    /// means the one that was in front later, and the tab when neither was: it is nearer. Its place among
    /// <paramref name="tabs"/>, null for the window.
    /// </summary>
    public static int? Tab(string command, WindowMatch match, IReadOnlyList<BrowserTab> tabs, SeenInFront seen)
    {
        var steps = SpokenPlaces.Steps(command);
        if (match.IsApp || tabs.Count == 0 || steps.Count == 0 || Following(DesktopCommand.BareWords(steps[0]) ?? DesktopCommand.WithoutLeadIn(steps[0])) is not (var rest, _, false)) return null;
        string heard = SpokenPlaces.WithoutKind(string.Join(' ', rest)), said = NameMatcher.Joined(heard), called = NameMatcher.Joined(match.Name);
        var sounds = SoundMatch.Pronunciations(heard);
        double enough = Math.Max(Needed, NameMatcher.Likeness(said, sounds, match.Name));
        bool IsPage(string title) => NameCatalog.NamesInTitle(title).Any(n => NameMatcher.Joined(n) == called || NameMatcher.Likeness(said, sounds, n) >= enough);
        bool IsWindow(string title) => NameCatalog.NamesInTitle(title).Any(n => NameMatcher.Joined(n) == called);
        // Somebody who looks at such a page already wants the window.
        if (tabs.Any(t => t.IsShown && IsPage(t.Title))) return null;
        int at = tabs.ToList().FindIndex(t => IsPage(t.Title));
        return at < 0 || seen.WasPageLater(IsPage, IsWindow) == false ? null : at;
    }
}

/// <summary>A tab of the browser in front.</summary>
internal readonly record struct BrowserTab(string Title, bool IsShown);

/// <summary>What is open, and the app in front.</summary>
internal sealed record WindowsNow(IReadOnlyList<OpenWindow> Open, RunningAppInfo Front)
{
    /// <summary>The tabs of the browser in front.</summary>
    public IReadOnlyList<BrowserTab> Tabs { get; init; } = [];
    public SeenInFront Seen { get; init; } = new();

    public bool IsBrowserInFront => Security.SafetyGate.IsBrowserApp(Front.AppName) || Security.SafetyGate.IsBrowserApp(Front.ProcessName);
}

/// <summary>
/// The open windows as they were a moment ago, for the words that are still being said: reading them takes too long to
/// wait for there.
/// </summary>
/// <param name="read">Front to back, without what is hidden from Benson.</param>
internal sealed class OpenWindowsNow(Func<WindowsNow> read)
{
    private const int MaxAgeMs = 4_000;

    private readonly object _lock = new();
    private WindowsNow? _last;
    private long _readAt;
    private bool _isReading;

    /// <summary>Null when they are not known yet: they are being read, and the next word asks again.</summary>
    public WindowsNow? Current()
    {
        lock (_lock)
        {
            if (_last is not null && Environment.TickCount64 - _readAt < MaxAgeMs) return _last;
            if (_isReading) return null;
            _isReading = true;
        }
        _ = Task.Run(() =>
        {
            WindowsNow? now = null;
            try { now = read(); }
            catch { /* The next word asks again. */ }
            lock (_lock) (_last, _readAt, _isReading) = (now, Environment.TickCount64, false);
        });
        return null;
    }
}
