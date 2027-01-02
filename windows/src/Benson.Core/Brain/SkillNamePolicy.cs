using Benson.Core.Audio;
using Benson.Core.State;
using Benson.Core.Watching;

namespace Benson.Core.Brain;

public enum SkillNameProblem
{
    Empty,
    TooLong,
    /// <summary>It already does something ("save", "open mail", "stop").</summary>
    AlreadyACommand,
    VoiceShortcut
}

/// <summary>
/// Keeps a skill's name from taking over something the user already says to Benson. A skill runs when its name is said, so one
/// called "save" or "open mail" would replace that command. Such a name is refused when the skill is made or renamed, with a
/// friendly question for another one.
/// </summary>
public static class SkillNamePolicy
{
    public const int MaxWords = 6;
    public const int MaxCharacters = 48;

    /// <summary>What Benson says, ending in a question.</summary>
    public static string Message(this SkillNameProblem problem, string name)
    {
        string shown = $"\u201C{SkillText.Short(name, 30)}\u201D";
        return problem switch
        {
            SkillNameProblem.Empty => "What should I call it?",
            SkillNameProblem.TooLong => "That is a long name. What should I call it, in a few words?",
            SkillNameProblem.AlreadyACommand => $"{shown} already does something in {AssistantName.Current}. What else should I call it?",
            _ => $"{shown} is already one of your voice shortcuts. What else should I call it?"
        };
    }

    public static SkillNameProblem? Problem(string name, Func<string, bool> isInstalledApp, string wakeWord = "benson", IReadOnlyList<string>? shortcutTriggers = null)
    {
        var words = SkillText.Words(name);
        if (words.Count == 0 || !name.Any(char.IsLetter)) return SkillNameProblem.Empty;
        if (words.Count > MaxWords || name.Length > MaxCharacters) return SkillNameProblem.TooLong;
        if (IsOrdinaryCommand(name, isInstalledApp, wakeWord)) return SkillNameProblem.AlreadyACommand;
        return shortcutTriggers?.Any(t => SkillText.Words(t).SequenceEqual(words)) == true ? SkillNameProblem.VoiceShortcut : null;
    }

    /// <summary>Whether saying just this already means something to Benson.</summary>
    public static bool IsOrdinaryCommand(string name, Func<string, bool> isInstalledApp, string wakeWord = "benson")
    {
        string low = SkillStore.NormalizeName(name);
        var words = SkillText.Words(low);
        if (words.Count == 0) return true;
        string first = words[0], plain = string.Join(' ', words);

        // Yes, no, stop, continue, sleep, and Benson's own name.
        var voice = VoiceLexicon.Active;
        bool IsAnswer(string said) => voice.StopWords.Contains(said) || voice.ConfirmWords.Contains(said) || voice.DenyWords.Contains(said) ||
            voice.ShortAnswerWords.Contains(said) || voice.FillerWords.Contains(said);
        if (words.Count == 1 && (IsAnswer(first) || CommonVerbs.Contains(first))) return true;
        if (IsAnswer(low) || voice.InstantCommands.Contains(low) || voice.SleepExact.Contains(low)) return true;
        if (PausePolicy.IsResumeCommand(low, wakeWord) || VoiceCommandParsers.IsDirectSleepCommand(low, wakeWord) || VoiceShortcutStore.IsReserved(low, wakeWord)) return true;

        // Built-in instant commands.
        if (BuiltInPhrases.Contains(low) || BuiltInPhrases.Contains(plain) || VoiceCommandParsers.ShouldSkipCloudRefine(low)) return true;
        if (VoiceCommandParsers.ParsePageFindQuery(low) is not null || VoiceCommandParsers.ParseEffortVoiceCommand(low) is not null) return true;
        if (SystemViews.Asked(low) is not null || SystemViews.Target(low) is not null || SwitchBackCommand.Matches(low) || WatchOrder.IsStop(low)) return true;
        if (JarvisMemoryStore.ParseVoiceCommand(low) is not null || VoiceShortcutStore.ParseVoiceCommand(low) is not null) return true;
        if (VoiceCommandParsers.ParseScreenRecordingCommand(low) is not null || VoiceCommandParsers.ParseLiveScroll(low)?.IsPureScroll == true) return true;
        if (SkillLanguage.Parse(low, [], wakeWord) is not null) return true;

        // "Open mail", "quit Slack": only when that app or site is really there, so "start my day" stays free.
        string? target = OpenPhrases.Target(low) ?? (words.Count > 1 && first is "close" or "quit" or "exit" or "kill" ? string.Join(' ', words.Skip(1)) : null);
        if (!string.IsNullOrEmpty(target) && (VoiceCommandParsers.ResolveSiteOrAppTarget(target) is not null || isInstalledApp(target))) return true;
        // "Click send", "type hello", "search for shoes".
        return words.Count > 1 && first is "click" or "press" or "tap" or "type" or "dictate" or "scroll" or "google" or "search";
    }

    /// <summary>One word that is a request by itself.</summary>
    private static readonly HashSet<string> CommonVerbs =
    [
        "open", "close", "quit", "click", "press", "type", "search", "find", "send", "reply", "delete", "go", "back", "next", "previous", "down",
        "up", "left", "right", "help", "start", "run", "show", "hide", "print", "share", "submit", "select", "scroll", "zoom", "screenshot",
        "record", "dictate", "translate", "summarize", "summarise", "explain", "read", "write", "look", "wait", "skill", "skills"
    ];

    /// <summary>
    /// The phrases that the fast path answers by itself, here and on the Mac. A test reads the ones here from the source, so that a
    /// new instant command can't be forgotten.
    /// </summary>
    internal static readonly HashSet<string> BuiltInPhrases =
    [
        "what time is it", "what's the time", "whats the time", "current time", "tell me the time", "what's the date", "whats the date",
        "what date is it", "what is today's date", "what's today's date", "what is the date", "today's date", "show last reply", "repeat that",
        "background mode on", "enable background mode", "turn on background mode", "background mode off", "disable background mode",
        "turn off background mode", "voice off", "voice replies off", "turn off voice", "mute voice", "disable voice", "voice pico",
        "use pico voice", "set voice to pico", "switch voice to pico", "voice nano", "use nano voice", "set voice to nano", "switch voice to nano",
        "voice clear", "use clear voice", "set voice to clear", "switch voice to clear", "voice on", "enable voice", "turn on voice",
        "voice replies on", "voice system", "use system voice", "set voice to system", "switch voice to system", "new session", "fresh start",
        "reset session", "clear session", "forget everything", "clear memory", "clear screen", "clear drawings", "erase drawings", "hide drawings",
        "clear annotations", "copy", "copy that", "cut", "cut that", "paste", "paste that", "undo", "undo that", "redo", "redo that", "select all",
        "save", "save file", "find next", "find previous", "address bar", "focus address bar", "scroll to top", "scroll to bottom", "next window",
        "new tab", "open new tab", "open a new tab", "open another tab", "new terminal tab", "open new terminal tab", "open a new terminal tab",
        "open another terminal tab", "open a new tab in terminal", "open a new tab in the terminal", "open a new terminal tab in the terminal",
        "open a new terminal tab in this terminal", "new window", "open new window", "open a new window", "new terminal window",
        "open new terminal window", "open a new terminal window", "close tab", "close this tab", "close the tab", "close current tab", "next tab",
        "switch tab", "right tab", "previous tab", "prev tab", "last tab", "left tab", "reopen tab", "reopen closed tab", "reopen last tab",
        "reopen the tab", "undo close tab", "zoom in", "make it bigger", "zoom out", "make it smaller", "reset zoom", "normal zoom", "actual size",
        "refresh", "reload", "reload page", "refresh page", "hard refresh", "hard reload", "go back", "go forward", "copy link", "copy url",
        "copy the link", "copy the url", "copy page url", "new incognito window", "open incognito", "open incognito window", "new private window",
        "open private window", "press enter", "hit enter", "enter", "return", "press escape", "escape", "switch app", "previous app",
        "switch window", "minimize", "minimize window", "minimize this window", "minimize app", "hide app", "hide window", "hide this app",
        "hide this window", "tile left", "snap left", "move window left", "window left half", "tile right", "snap right", "move window right",
        "window right half", "maximize window", "maximize this window", "fill screen", "pause", "play", "resume", "unpause", "pause video",
        "resume video", "play video", "unpause video", "pause the video", "play the video", "pause music", "resume music", "play music",
        "pause playback", "resume playback", "next track", "next song", "skip track", "skip song", "previous track", "previous song", "last track",
        "last song", "skip forward", "skip ahead", "skip 10 seconds", "forward 10 seconds", "rewind", "rewind 10 seconds", "skip back",
        "go back 10 seconds", "back 10 seconds", "full screen", "fullscreen", "go full screen", "make it full screen", "enter full screen",
        "exit full screen", "leave full screen", "captions", "captions on", "captions off", "toggle captions", "subtitles on", "subtitles off",
        "toggle subtitles", "volume up", "turn it up", "louder", "increase volume", "volume down", "turn it down", "quieter", "decrease volume",
        "mute", "mute audio", "mute sound", "unmute", "unmute audio", "brightness up", "brighter", "increase brightness", "screen brighter",
        "brightness down", "dimmer", "decrease brightness", "dim screen", "screen dimmer", "toggle dark mode", "switch theme", "dark mode on",
        "switch to dark mode", "enable dark mode", "dark mode off", "light mode", "switch to light mode", "disable dark mode", "take a screenshot",
        "take screenshot", "screenshot screen",

        // Only here.
        "undo all of that", "rewind that", "undo what you just did", "undo everything", "rewind last task", "undo that task", "voice reply off",
        "back", "forward", "incognito", "incognito window", "private window", "alt tab", "screenshot", "tile window left", "snap window left",
        "tile window right", "snap window right", "maximize", "play pause", "mute volume", "dark mode", "enable light mode", "fast forward",
        "subtitles", "toggle full screen"
    ];
}
