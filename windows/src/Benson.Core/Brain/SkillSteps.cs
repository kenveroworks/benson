using System.Globalization;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>Turns what Benson just did into a step that a skill can repeat: by name, address or shortcut, never by position.</summary>
public static class SkillStepBuilder
{
    /// <summary>What is known about a step once it has run.</summary>
    public sealed record Context
    {
        /// <summary>The name of the control that was acted on, and of its row or section when the name alone is not enough.</summary>
        public string? Label { get; init; }
        public string? Role { get; init; }
        public string? Near { get; init; }
        /// <summary>Several controls have that name and nothing tells them apart.</summary>
        public bool IsAmbiguous { get; init; }
        public string? App { get; init; }
        /// <summary><c>open_url</c>: the user asked for the site.</summary>
        public bool SiteWasAsked { get; init; }
        public string Command { get; init; } = string.Empty;
        public bool? HadTextFocus { get; init; }
        /// <summary>The step's result ("Pressed switch 'Wi-Fi', it is on now").</summary>
        public string Detail { get; init; } = string.Empty;
        /// <summary>Something was looked up earlier in the task, so text typed afterwards may be out of date next time.</summary>
        public bool AfterLookup { get; init; }
    }

    public abstract record Built
    {
        private Built() { }
        public sealed record Step(SemanticStep Value) : Built;
        /// <summary>It can't be repeated by itself: Benson looks at the screen for it. The text says why, in plain words.</summary>
        public sealed record Look(string Why) : Built;
        /// <summary>It changed nothing (a look at the screen, a pause).</summary>
        public sealed record Nothing : Built;
    }

    /// <summary>Steps that only read. Text typed after one of these may come from what was read.</summary>
    public static readonly IReadOnlySet<string> LookupOps = new HashSet<string>
    {
        "web_search", "fetch_url", "read_text", "read_file", "find_files", "clipboard_get"
    };

    private static readonly HashSet<string> IgnoredOps =
    [
        .. LookupOps, "zoom", "screen_history", "annotate", "draw", "animate", "image", "clear_drawings", "move_drawings", "list_windows",
        "cancel_scheduled", "guide_steps", "save_skill", "new_session", "mute_self", "reply_voice", "remember", "forget"
    ];

    public static bool IsField(string? role) =>
        TargetResolver.IsTextField(role) || TargetResolver.NormalizedRole(role) is "combobox" or "field" or "input" || IsPassword(role);

    internal static bool IsPassword(string? role) => TargetResolver.NormalizedRole(role) is "securetextfield" or "passwordtext" or "password";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool IsSafe(string? s) => s is null || PrivacyRedactor.RedactText(s) == s;

    /// <summary>What says where a window goes, in the words of <see cref="WindowArranger.Key"/>.</summary>
    private static string? Side(string? raw) => WindowArranger.LayoutOf(raw) is { } layout ? WindowArranger.Key(layout) : null;

    /// <summary>"open the file ~/Orders/form.html": what to do for an address that is no page of the web. Null when it is one.</summary>
    internal static string? Opening(string address)
    {
        int colon = address.IndexOf(":/", StringComparison.Ordinal);
        if (colon <= 0 || address.AsSpan(0, colon).IndexOfAny('.', '/') >= 0) return null;
        string kind = address[..colon].ToLowerInvariant();
        if (kind is "http" or "https") return null;
        if (kind != "file" || !Uri.TryCreate(address, UriKind.Absolute, out var file) || file.LocalPath.Length == 0) return $"open {SkillText.Short(address, 300)}";
        string path = file.LocalPath, home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 1 && path.StartsWith(home, StringComparison.OrdinalIgnoreCase) && path.Length > home.Length && path[home.Length] is '/' or '\\') path = "~" + path[home.Length..];
        return $"open the file {SkillText.Short(path, 300)}";
    }

    public static Built Build(ActionStep action, Context? about = null)
    {
        var context = about ?? new();
        string? expect = Clean(action.Expect) is { } expected && IsSafe(expected) ? expected : null, app = Clean(context.App);
        static Built Step(SemanticStep step) => new Built.Step(step);
        static Built Look(string why) => new Built.Look(why);
        var nothing = new Built.Nothing();

        if (IgnoredOps.Contains(action.Op) || WaitPolicy.OnlyWaits(action.Op)) return nothing;
        switch (action.Op)
        {
            case "open_url":
            {
                if (Clean(action.Url ?? action.Target) is not { } url) return nothing;
                // `open_url` only opens pages of the web. How to get to anything else is found out each time.
                if (SkillSecrets.WithoutSecrets(url) is { } other && Opening(other) is { } words) return Step(new("look") { App = app, Command = words });
                return SkillSecrets.WithoutSecrets(url) is { } safe
                    ? Step(new("open_url") { Url = safe, Expect = expect, Layout = Side(action.Layout), Asked = context.SiteWasAsked ? true : null })
                    : Look("the address it opened holds a private code");
            }
            case "open_app" or "close_app" or "focus_window" or "open_system_settings" or "ax_menu" or "show_in_folder":
            {
                if (Clean(action.Target ?? action.Path ?? action.Label ?? action.Query ?? action.Url) is not { } target) return nothing;
                return IsSafe(target) ? Step(new(action.Op) { Target = target, Expect = expect, App = action.Op == "ax_menu" ? app : null }) : Look("it holds something private");
            }
            case "arrange_window":
            {
                // The side may come as the target; a target that names an app is the app already, by its real name.
                string layout = (Clean(action.Layout) is { } side ? Side(side) ?? side : null)
                    ?? (WindowArranger.IsOnlyAPlace(action.Target) ? Side(action.Target) : null) ?? "maximize";
                bool isDesktop = app is not null && DesktopCommand.IsDesktopTarget(app);
                return Step(new("arrange_window") { Target = isDesktop ? app : null, Layout = layout, App = isDesktop ? null : app });
            }
            case "press" or "ocr_click" or "ax_press" or "click" or "double_click" or "right_click" or "hover":
            {
                string op = action.Op is "double_click" or "right_click" or "hover" ? action.Op : "press";
                // "text": found by reading the screen, so a replay may do the same.
                string? role = Clean(context.Role ?? action.Role) ?? (action.Op == "ocr_click" || (action.Op == "press" && context.Label is null) ? "text" : null);
                string? label = Clean(context.Label) ?? Clean(action.Label) ?? (action.Op is "press" or "ocr_click" ? Clean(action.Target) : null);
                if (label is null or "(unlabeled)" || !IsSafe(label))
                {
                    // The only text box in a window needs no name.
                    return op == "press" && IsField(role) ? Step(new("press") { Role = "field", App = app })
                        : Look(op == "hover" ? "it pointed at something that has no name" : "it clicked something that has no name");
                }
                if (context.IsAmbiguous) return Look($"there were several things called \u201C{SkillText.Short(label, 30)}\u201D");
                string? near = Clean(context.Near ?? action.Near);
                return Step(new(op) { Label = label, Role = role, Near = IsSafe(near) ? near : null, Expect = expect, App = app, State = SwitchState(context.Detail) });
            }
            case "type_text" or "ax_set_value":
            {
                if (string.IsNullOrEmpty(action.Text)) return nothing;
                string? label = Clean(context.Label ?? action.Label);
                if (SkillSecrets.IsSecret(action.Text, label, context.Role, context.Command)) return Step(new("secret") { App = app });
                if (action.Op == "ax_set_value" && label is not null && TargetResolver.OnOrOff(action.Text) is { } on && SwitchState(context.Detail) is not null)
                    return context.IsAmbiguous ? Look($"there were several things called \u201C{SkillText.Short(label, 30)}\u201D")
                        : Step(new("press") { Label = label, Role = Clean(context.Role), Near = Clean(context.Near), Expect = expect, App = app, State = on ? "on" : "off" });
                if (context.AfterLookup && !IsMostlyFrom(context.Command, action.Text)) return Look("what it typed came from something it had looked up");
                if (action.Op == "type_text") return Step(new("type_text") { Text = action.Text, Expect = expect, App = app, NeedsFocus = context.HadTextFocus });
                // A drop-down takes one of its options the same way.
                string kind = context.Role is { } known && !IsField(known) ? known : "field";
                return Step(new("fill") { Label = label, Role = kind, Near = Clean(context.Near), Text = action.Text, Expect = expect, App = app });
            }
            case "save_screenshot": return Step(new("save_screenshot") { Target = Clean(action.Target) });
            case "copy_text": return Look("what is there to copy can be something else next time");
            case "clipboard_set":
            {
                if (Clean(action.Text) is not { } text) return nothing;
                return SkillSecrets.IsSecret(text, null, null, context.Command) ? Look("it copied something private") : Step(new("clipboard_set") { Text = text });
            }
            case "key": return Clean(action.Key) is { } key ? Step(new("key") { Key = key, Expect = expect, App = app }) : nothing;
            case "hotkey": return action.Keys is { Count: > 0 } keys ? Step(new("hotkey") { Keys = keys, Expect = expect, App = app }) : nothing;
            case "scroll": return Step(new("scroll") { App = app, Dx = action.Dx, Dy = action.Dy ?? -6 });
            case "wait_for": return Clean(action.Text ?? action.Label ?? action.Target) is { } awaited && IsSafe(awaited) ? Step(new("wait_for") { Text = awaited }) : nothing;
            case "shell" or "applescript":
            {
                if (Clean(action.Op == "shell" ? action.Command : action.Script) is not { } body) return nothing;
                if (!IsSafe(body)) return Look("the command holds something private");
                return Step(action.Op == "shell" ? new("shell") { Command = body } : new("applescript") { Script = body });
            }
            case "cdp_eval":
            {
                // Most page scripts only read; one that changes the page is not something to repeat blindly.
                string script = (action.Script ?? string.Empty).ToLowerInvariant();
                string[] changes = [".click(", ".submit(", ".value =", ".value=", "dispatchevent", "location", ".focus("];
                return changes.Any(c => script.Contains(c, StringComparison.Ordinal)) ? Look("it changed the page with a script") : nothing;
            }
            case "drag": return Look("it dragged something");
            case "replace_selection": return Look("it changed the text you had selected");
            case "schedule" or "watch_screen": return Look("it set something to happen later");
            case "create_folder" or "move_file": return Look("it moved or made a file");
            default: return Look("it did something Benson can't repeat by itself");
        }
    }

    /// <summary>"…, it is on now", or "it is already on": how a switch or checkbox was left.</summary>
    internal static string? SwitchState(string detail)
    {
        foreach (string state in (ReadOnlySpan<string>)["on", "off"])
            if (detail.Contains($", it is {state} now", StringComparison.Ordinal) || detail.Contains($"it should be {state} now", StringComparison.Ordinal) ||
                detail.Contains($"already {state}", StringComparison.Ordinal)) return state;
        return null;
    }

    /// <summary>Whether typed text is the user's own words rather than something Benson looked up.</summary>
    internal static bool IsMostlyFrom(string command, string text)
    {
        HashSet<string> said = [.. SkillText.Words(command)];
        List<string> typed = [.. SkillText.Words(text).Where(static w => w.Length >= 3)];
        return typed.Count == 0 || typed.Count(said.Contains) >= 0.6 * typed.Count;
    }
}

/// <summary>Passwords, codes and keys never go into a skill.</summary>
public static class SkillSecrets
{
    private static readonly HashSet<string> SecretWords =
    [
        "password", "passwords", "passcode", "passphrase", "passwort", "pin", "otp", "cvv", "cvc", "ssn", "secret", "token",
        "2fa", "iban", "contrasena", "contraseña"
    ];
    private static readonly string[] SecretPhrases =
    [
        "api key", "security code", "verification code", "access code", "login code", "card number", "account number",
        "social security", "recovery key", "recovery code", "private key", "one time code", "sort code", "routing number",
        "mot de passe"
    ];

    /// <summary>Whether a field's name or a command is about something secret.</summary>
    public static bool MentionsSecret(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var words = SkillText.Words(text);
        if (words.Exists(SecretWords.Contains)) return true;
        string flat = $" {string.Join(' ', words)} ";
        return SecretPhrases.Any(p => flat.Contains($" {p} ", StringComparison.Ordinal));
    }

    public static bool IsSecret(string text, string? label, string? role, string command)
    {
        if (PrivacyRedactor.RedactText(text) != text || SkillStepBuilder.IsPassword(role) || MentionsSecret(label)) return true;
        // "My password is …", or the command was about one and this is a single token.
        bool isOneToken = !text.Trim().Any(char.IsWhiteSpace);
        if (MentionsSecret(text) && text.Any(char.IsDigit)) return true;
        if (MentionsSecret(command) && isOneToken && !SkillText.Words(label ?? string.Empty).Exists(OpenFields.Contains)) return true;
        if (HoldsCardNumber(text)) return true;
        // "Type the code 482913."
        if (isOneToken && text.Length is >= 4 and <= 8 && text.All(char.IsDigit) && SkillText.Words($"{command} {label}").Contains("code")) return true;
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(LooksLikePassword);
    }

    /// <summary>Fields next to a password that are not secret themselves.</summary>
    private static readonly HashSet<string> OpenFields = ["email", "mail", "username", "user", "name", "search", "website", "company", "address", "subject"];

    /// <summary>13 to 19 digits in a row, spaced or not, that pass the check digit test cards have.</summary>
    internal static bool HoldsCardNumber(string text)
    {
        var run = new List<int>();
        foreach (char c in text + "\n")
        {
            if (char.IsAsciiDigit(c)) run.Add(c - '0');
            else if (c is not (' ' or '-'))
            {
                if (run.Count is >= 13 and <= 19 && PassesCheckDigit(run)) return true;
                run.Clear();
            }
        }
        return false;
    }

    private static bool PassesCheckDigit(List<int> digits)
    {
        int sum = 0;
        for (int i = 0; i < digits.Count; i++)
        {
            int digit = digits[^(i + 1)];
            if (i % 2 == 1) digit = digit * 2 > 9 ? digit * 2 - 9 : digit * 2;
            sum += digit;
        }
        return sum % 10 == 0;
    }

    /// <summary>One run of letters, digits and symbols that reads like a password or key rather than a word, address or name.</summary>
    internal static bool LooksLikePassword(string raw)
    {
        string token = raw.Trim('.', ',', ';', ':', '(', ')', '"', '\'', '\u201C', '\u201D');
        if (token.Length is < 8 or > 200) return false;
        string low = token.ToLowerInvariant();
        if (low.Contains("://", StringComparison.Ordinal) || low.StartsWith("www.", StringComparison.Ordinal) || low[0] is '/' or '~') return false;
        // An email address or handle, or a path.
        if (token.Contains('@') && token[^1] != '@' && token.Contains('.')) return false;
        if (token.Length > 2 && char.IsAsciiLetter(token[0]) && token[1] == ':' && token[2] is '\\' or '/') return false;
        if (!token.Any(char.IsLetter) || !token.Any(char.IsDigit)) return false;
        if (token.IndexOfAny(['!', '@', '#', '$', '%', '^', '&', '*', '?', '+', '=', '~', '|', '<', '>']) >= 0) return true;
        // A long mix of letters and digits with no words in it.
        return token.Length >= 20 && token.All(static c => char.IsLetterOrDigit(c) || c is '-' or '_') && token.Count(char.IsDigit) >= 4;
    }

    private static readonly string[] SecretQueryKeys =
        ["token", "key", "sig", "signature", "password", "pass", "pwd", "code", "auth", "session", "sid", "secret", "ticket", "jwt"];

    /// <summary>The address without sign-in codes. Null when the private part can't be taken out.</summary>
    public static string? WithoutSecrets(string url)
    {
        string kept = url;
        int host = kept.IndexOf("://", StringComparison.Ordinal);
        if (host >= 0)
        {
            host += 3;
            int end = kept.IndexOfAny(['/', '?', '#'], host);
            int user = kept.LastIndexOf('@', (end < 0 ? kept.Length : end) - 1);
            if (user >= host) kept = kept.Remove(host, user + 1 - host);
        }
        int fragment = kept.IndexOf('#'), query = kept.IndexOf('?');
        if (query >= 0 && (fragment < 0 || query < fragment))
        {
            int end = fragment < 0 ? kept.Length : fragment;
            string[] items = kept[(query + 1)..end].Split('&'), open = [.. items.Where(static i => !IsSecretItem(i))];
            if (open.Length != items.Length) kept = kept[..query] + (open.Length == 0 ? string.Empty : "?" + string.Join('&', open)) + kept[end..];
        }
        return PrivacyRedactor.RedactText(kept) == kept ? kept : null;
    }

    private static bool IsSecretItem(string item)
    {
        int equals = item.IndexOf('=');
        string name = Uri.UnescapeDataString(equals < 0 ? item : item[..equals]).ToLowerInvariant(), value = equals < 0 ? string.Empty : Uri.UnescapeDataString(item[(equals + 1)..]);
        return SkillText.Words(name).Exists(SecretQueryKeys.Contains) || SecretQueryKeys.Any(k => name.EndsWith($"_{k}", StringComparison.Ordinal)) ||
            PrivacyRedactor.RedactText(value) != value || LooksLikePassword(value);
    }
}

/// <summary>Skills and their steps in plain words.</summary>
public static class SkillText
{
    /// <summary>The most a step in the user's own words holds.</summary>
    public const int LongestWords = 400;

    /// <summary>A letter, a digit, or a mark that belongs to the letter before it.</summary>
    internal static bool IsInWord(char c) => char.IsLetterOrDigit(c) || char.IsSurrogate(c) ||
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    public static List<string> Words(string text)
    {
        var words = new List<string>();
        int start = -1;
        string low = text.ToLowerInvariant();
        for (int i = 0; i <= low.Length; i++)
        {
            bool isIn = i < low.Length && IsInWord(low[i]);
            if (isIn && start < 0) start = i;
            if (isIn || start < 0) continue;
            words.Add(low[start..i]);
            start = -1;
        }
        return words;
    }

    public static string Short(string text, int max)
    {
        string flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= max) return flat;
        int cut = char.IsHighSurrogate(flat[max - 2]) ? max - 2 : max - 1;
        return flat[..cut].Trim() + "\u2026";
    }

    private static string Quoted(string? text, int max = 40) => $"\u201C{Short(text ?? string.Empty, max)}\u201D";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public static string Describe(SemanticStep step)
    {
        switch (step.Op)
        {
            case "open_url":
                string place = WindowArranger.LayoutOf(step.Layout) switch
                {
                    null => string.Empty,
                    WindowTileLayout.Maximize => " in its own window",
                    { } layout => $" in its own window {Side(layout)}"
                };
                return $"Open {Site(step.Url ?? string.Empty)}{place}";
            case "open_app": return DesktopCommand.IsDesktopTarget(step.Target) ? "Go to the desktop" : $"Open {step.Target ?? "the app"}";
            case "focus_window": return $"Go to the window {Quoted(step.Target)}";
            case "close_app": return $"Close {step.Target ?? "the app"}";
            case "open_system_settings": return $"Open Settings, {step.Target}";
            case "show_in_folder": return $"Show {Quoted(step.Target)} in the file manager";
            case "ax_menu": return $"Choose {step.Target ?? "a menu item"}";
            case "arrange_window":
                return step.Target is not null ? $"Show the desktop {Side(WindowArranger.LayoutOf(step.Layout) ?? WindowTileLayout.RightHalf)}" : Arrangement(step.Layout ?? "maximize");
            case "press":
                if (step.Label is null) return "Click in the text box";
                if (step.State is not null) return $"Turn {step.State} {Quoted(step.Label)}";
                return SkillStepBuilder.IsField(step.Role) ? $"Click in {Quoted(step.Label)}" : $"Click {Quoted(step.Label)}";
            case "double_click": return $"Double-click {Quoted(step.Label)}";
            case "right_click": return $"Right-click {Quoted(step.Label)}";
            case "hover": return $"Point at {Quoted(step.Label)}";
            case "fill": return $"Fill in {(step.Label is null ? "the text box" : Quoted(step.Label))} with {Quoted(step.Text)}";
            case "type_text": return $"Type {Quoted(step.Text, 60)}";
            case "secret": return "You type something private, such as a password";
            case "save_screenshot": return "Take a screenshot";
            case "clipboard_set": return $"Copy {Quoted(step.Text)}";
            case "key": return $"Press {KeyNames([step.Key ?? string.Empty])}";
            case "hotkey": return $"Press {KeyNames(step.Keys ?? [])}";
            case "scroll": return step.Dy > 0 ? "Scroll up" : "Scroll down";
            case "wait_for": return $"Wait for {Quoted(step.Text)}";
            case "shell": return $"Run the command {Quoted(step.Command)}";
            case "applescript": return "Run a script";
            case "instant": return Capital(Short(step.Command ?? string.Empty, 50));
            // A step the user described in words, or one that says why it needs a look.
            case "look": return step.Note is null && step.Command is not null ? Short(Capital(step.Command), LongestWords) : $"Look at the screen: {step.Note ?? "this step has no fixed target"}";
            default: return step.Op.Replace('_', ' ');
        }
    }

    /// <summary>All steps, one a line.</summary>
    public static string List(IReadOnlyList<SemanticStep> steps) =>
        string.Join('\n', steps.Where(static s => s.Op is not ("wait_for" or "scroll")).Select(static (s, i) => $"{i + 1}. {Short(Describe(s), LongestWords)}"));

    /// <summary>The first few steps in one line, for the reply after saving.</summary>
    public static string Summary(IReadOnlyList<SemanticStep> steps, int max = 4)
    {
        List<SemanticStep> shown = [.. steps.Where(static s => s.Op is not ("wait_for" or "scroll"))];
        List<string> parts = [.. shown.Take(max).Select(static s => Short(Describe(s), 90)).Select(static t => t.Length == 0 ? t : char.ToLowerInvariant(t[0]) + t[1..])];
        return string.Join(", ", parts) + (shown.Count > parts.Count ? $", and {shown.Count - parts.Count} more" : string.Empty);
    }

    /// <summary>A skill's name as the bar can show it: letters and digits, at most 24 of them, cut at a word.</summary>
    public static string BarName(string name)
    {
        string shown = string.Empty;
        foreach (string word in Words(name.Replace("'", string.Empty, StringComparison.Ordinal).Replace("\u2019", string.Empty, StringComparison.Ordinal), keepsCase: true))
        {
            string next = shown.Length == 0 ? word : $"{shown} {word}";
            if (next.Length > 24) break;
            shown = next;
        }
        return shown.Length > 0 ? shown : string.Concat(name.Where(char.IsLetterOrDigit).Take(24));
    }

    private static IEnumerable<string> Words(string text, bool keepsCase)
    {
        int at = 0;
        foreach (string word in Words(text))
        {
            at = text.IndexOf(word, at, StringComparison.OrdinalIgnoreCase);
            if (at < 0) yield break;
            yield return keepsCase ? text.Substring(at, word.Length) : word;
            at += word.Length;
        }
    }

    private static string Site(string url)
    {
        if (!Uri.TryCreate(url.Contains("://", StringComparison.Ordinal) ? url : $"https://{url}", UriKind.Absolute, out var parts) || parts.Host.Length == 0) return Short(url, 50);
        string host = parts.Host.StartsWith("www.", StringComparison.Ordinal) ? parts.Host[4..] : parts.Host;
        return Short(host + (parts.AbsolutePath == "/" ? string.Empty : Uri.UnescapeDataString(parts.AbsolutePath)), 50);
    }

    private static string Arrangement(string layout)
    {
        string low = layout.ToLowerInvariant();
        if (low.Contains("center", StringComparison.Ordinal) || low.Contains("centre", StringComparison.Ordinal)) return "Center the window";
        return WindowArranger.LayoutOf(layout) switch
        {
            null => $"Arrange the window ({layout})",
            WindowTileLayout.Maximize => "Make the window fill the screen",
            WindowTileLayout.FullScreen => "Make the window full screen",
            { } side => $"Put the window {Side(side)}"
        };
    }

    /// <summary>"on the left", "at the top", "in the top left corner".</summary>
    internal static string Side(WindowTileLayout layout) => layout switch
    {
        WindowTileLayout.LeftHalf or WindowTileLayout.RightHalf => $"on the {WindowArranger.Key(layout)}",
        WindowTileLayout.TopHalf or WindowTileLayout.BottomHalf => $"at the {WindowArranger.Key(layout)}",
        _ => WindowArranger.Place(layout)
    };

    /// <summary>"Ctrl + T", as the keys of Benson's own shortcuts are shown.</summary>
    internal static string KeyNames(IEnumerable<string> keys)
    {
        var parts = keys.SelectMany(static k => k.Trim() is "+" or "" ? [k.Trim()] : k.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return string.Join(" + ", parts.Select(static k => k.ToLowerInvariant() switch
        {
            "ctrl" or "control" => "Ctrl",
            "alt" or "opt" or "option" => "Alt",
            "win" or "windows" or "super" or "meta" or "cmd" or "command" => HostPlatform.IsLinux ? "Super" : "Win",
            "return" or "enter" => "Enter",
            "escape" or "esc" => "Esc",
            "pageup" => "Page Up",
            "pagedown" => "Page Down",
            _ => k.Length <= 1 ? k.ToUpperInvariant() : Capital(k.ToLowerInvariant())
        }));
    }
}
