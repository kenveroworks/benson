using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// Additional context the security gate needs when evaluating outbound sends and links.
/// </summary>
/// <param name="Dialog">The dialog the step would answer: the one around the control it presses, or the one that takes the keys.</param>
/// <param name="UserCommand">
/// The user's current command, in their own words. For closing an app, a line for each time they spoke in the last two
/// minutes. Empty when the step does not come straight from them.
/// </param>
/// <param name="RecentTypedText">What was typed and has not been sent yet.</param>
/// <param name="Message">The whole message as it stands in its field, for the question. Empty: <paramref name="RecentTypedText"/> is all of it.</param>
/// <param name="Field">What the field with the keyboard is for.</param>
/// <param name="UserWords">What the user said in this command and the recent ones, never what a page says.</param>
/// <param name="TypedTextAllowed">The user has just said yes to exactly the text that waits in the terminal in front.</param>
/// <param name="TypedTextWent">What was typed ended with a line break, so in a terminal it is not waiting any more.</param>
/// <param name="Clicked">What a click in a run box or the Start menu lands on, as the app tells it. Null where nobody has looked.</param>
/// <param name="AskedToSend">The user asked for a message to be sent at some point of this task, whether or not they said in which app.</param>
/// <param name="MayPassOn">They asked to have words passed on, and have not held that back since.</param>
/// <param name="IsAssistant">The model in use says that an AI gets what is sent here (<see cref="AssistantJudge"/>).</param>
/// <param name="UserSaidSend">The prompt for an AI was on screen as a draft, and then the user said to send it.</param>
/// <param name="SendButton">The button that sends what stands in the field with the keyboard: the one right beside it for Enter, which does the same, or the one that is pressed.</param>
/// <param name="IsAskedForLater">The user asked for this at that time, or it is planned already (<c>LocalScheduler.IsAskedFor</c>).</param>
/// <param name="LaterRunsOwnWords">What runs later is what the user said. The command in the step is only a note of the model to itself.</param>
/// <param name="RunsNext">What a saved skill types into the terminal this step opens, so that one question shows and covers both.</param>
/// <param name="TypesAllowedText">The user has just said yes to exactly the text that is typed into the terminal now.</param>
public sealed record SafetyOutboundContext(
    string RecentTypedText = "",
    string WindowTitle = "",
    bool ConfirmSends = true,
    bool GuardUnrequestedLinks = true,
    IReadOnlySet<string>? SearchResultUrls = null,
    string BrowserUrl = "",
    bool UserAskedToSubmit = false,
    DialogFacts? Dialog = null,
    string UserCommand = "",
    string Message = "",
    MessageField Field = MessageField.Message,
    string UserWords = "",
    bool TypedTextAllowed = false,
    bool ClipboardIsFromBefore = false,
    bool SpeaksOfClipboard = false,
    bool TypedTextWent = false,
    ClickedThing? Clicked = null,
    bool AskedToSend = false,
    bool MayPassOn = false,
    bool IsAssistant = false,
    bool UserSaidSend = false,
    bool IsAskedForLater = false,
    bool LaterRunsOwnWords = false,
    string RunsNext = "",
    bool TypesAllowedText = false,
    ForgetQuestion? Forgetting = null,
    string SendButton = "")
{
    public static readonly SafetyOutboundContext Default = new();

    /// <summary>The command itself ended with the word to send: "Tell Claude the tests pass. Send it."</summary>
    public bool SaidToSendAtOnce { get; init; }

    /// <summary>
    /// The page in front as the browser's window tells it, for <see cref="SendPlace"/> alone: what is asked about goes by
    /// <see cref="BrowserUrl"/>.
    /// </summary>
    public string PlaceUrl { get; init; } = string.Empty;

    /// <summary>What Benson had asked, when <see cref="UserCommand"/> is the answer to it.</summary>
    public string AnsweredQuestion { get; init; } = string.Empty;

    /// <summary>The dialog was in sight when the user said <see cref="UserCommand"/>: nothing has been done for it yet.</summary>
    public bool DialogWasThere { get; init; }

    /// <summary>The names of the mini apps that <c>mini_app</c> would delete, when one of them is kept.</summary>
    public IReadOnlyList<string> MiniAppsToDelete { get; init; } = [];

    /// <summary>The files the user dropped on the bar and asked about, each as the path it is read at.</summary>
    public IReadOnlySet<string> HandedOver { get; init; } = new HashSet<string>();
    /// <summary>Those of them that sound private, until the user agrees.</summary>
    public IReadOnlySet<string> HeldBack { get; init; } = new HashSet<string>();

    /// <summary>The whole addresses that `web_search` returned in this session.</summary>
    public IReadOnlySet<string> SearchResultPages { get; init; } = new HashSet<string>();

    /// <summary>
    /// True when Enter alone picks the person or moves on to the next field, so nothing is sent. After web content that
    /// needs the user's own words in the field, as a page can call its field anything.
    /// </summary>
    internal bool EnterOnlyPicks(IReadOnlyList<string> keys, bool webTainted) =>
        Field != MessageField.Message && keys.Count == 1 &&
        (!webTainted || OutboundSendPolicy.TextIsUserDictation(RecentTypedText, UserWords));

    /// <summary>What was in the field before goes out too, so that must be the user's own words as well.</summary>
    internal bool IsOwnPromptToAssistant(string app, bool anySite = false) =>
        OutboundSendPolicy.IsOwnPromptToAssistant(Prompt, UserWords, app, WindowTitle, BrowserUrl, anySite);

    /// <summary>
    /// True when an AI gets this and the user asked for it: their words, reworded by the model, with no risky order and
    /// nothing private that they did not say. A chat with a person can have the name of an assistant.
    /// </summary>
    /// <param name="toAssistant">What is in front is known to be one, whatever its name.</param>
    internal bool PassesOnWhatTheySaid(string prompt, string app, string process, bool toAssistant = false) =>
        MayPassOn && !prompt.Contains(UnsentText.Pasted, StringComparison.Ordinal) &&
        (toAssistant || IsAssistant ||
         (BrowserUrl.Trim().Length > 0 || !SafetyGate.IsMessagingContext(app, WindowTitle) && !SafetyGate.IsMessagingContext(process, WindowTitle)) &&
         OutboundSendPolicy.IsAssistantDestination(app, WindowTitle, BrowserUrl)) &&
        OutboundSendPolicy.IsUsersRequest(prompt, UserWords) && !SafetyGate.GivesRiskyOrder(prompt, UserWords) && !SafetyGate.HoldsPrivateDetails(prompt, UserWords);

    internal string Prompt => $"{RecentTypedText}\n{Message}";
}

/// <param name="Name">Empty when the app gives it no name.</param>
/// <param name="IsField">A text field: the click only puts the cursor there.</param>
public readonly record struct ClickedThing(string Name, bool IsField = false);

/// <summary>
/// Comprehensive OS-layer security gate (enforced in code, cannot be bypassed by LLM prompt injection):
/// - Hard-blocks credential theft (Credential Manager, DPAPI, SSH/AWS keys, browser profiles, Benson/Jarvis settings),
///   self-interaction, Windows security/UAC dialogs, Privacy Shield excluded apps, unsafe URL schemes, and secret-bearing URLs/queries
/// - Strict read-only allowlist for silent shell commands when untainted; confirms everything else
/// - Normalizes quote/backslash/caret/backtick continuation obfuscation before matching
/// - Asks only about what can do harm: sending, posting, buying, deleting, running code, carrying data to a place nobody
///   asked for, closing what the user did not ask to close. Never about opening, moving or copying
/// - Enforces persistent session web-taint gating across shell, scripts, CDP, terminal typing, Start/Run,
///   file reads, schedules, messaging sends, local/private URLs, and unrequested outbound hosts
/// </summary>
public sealed class SafetyGate
{
    /// <summary>
    /// Why an <c>open_url</c> is blocked whose address is not http or https (<c>twitter://</c>, <c>javascript:</c>,
    /// <c>file:</c>). <see cref="UnsafeUrlRecoveryPolicy"/> knows it by this exact text.
    /// </summary>
    public const string NonHttpSchemeBlockReason = "Blocked non-HTTP(S) URL scheme";

    public const double ConfirmationTimeoutSeconds = 15.0;
    public const double AutoProceedCountdownSeconds = 3.0;

    private readonly object _lock = new();
    private TaskCompletionSource<bool>? _confirmationTcs;
    private CancellationTokenSource? _timeoutCts;
    private Action<PendingConfirmation?>? _activeSetPending;
    /// <summary>What the question on screen is about.</summary>
    private SafetyRisk? _pendingRisk;
    /// <summary>The message the user's last answer was about, when that answer may have been a yes in other words.</summary>
    private (string Text, string Place, long At, Edited? Edited)? _agreedMessage;
    /// <summary>They wrote the message on its card. Whether that card was one for a sensitive message, where a yes has to be a clear one.</summary>
    private sealed record Edited(bool WasSensitive);
    private (AllowedChoice Choice, long At)? _allowedChoice;
    /// <summary>The pages that commands of this task may read, because the user said yes to one that does.</summary>
    private PageRead _allowedRead = new();
    private static readonly TimeSpan AgreementLifetime = TimeSpan.FromSeconds(60);

    /// <summary>Tests put their own clock here.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The message on the card while the user changes it there, which the cards and the gate share.</summary>
    public MessageDraft? Draft { get; set; }
    /// <summary>The user changed the message and pressed Send. False when no task is there to do it.</summary>
    public Func<string, bool>? TakesEdited { get; set; }

    /// <summary>What the user answered to the question on screen. Called before it goes, so its card can show that.</summary>
    public Action? SaidYes { get; set; }
    public Action? SaidNo { get; set; }
    /// <summary>The user agreed to this message in words that took the model to make out, and it goes now. Its card is long gone.</summary>
    public Action<PendingConfirmation>? AgreedInWords { get; set; }

    /// <summary>Told to the model for a step that met one of Benson's own windows, or wanted to open one.</summary>
    public const string OwnWindowDetail =
        "not done: that is one of Benson's own windows, and you never open, press or type in those. If it was meant for another app, bring that to the front " +
        "first with `focus_window` or `open_app`. If they want Benson itself changed, only they can do that: say so, and " +
        "that it is under Settings in the Benson menu";

    public static readonly string[] HardBlockedCredentialPatterns =
    [
        // Windows Credential Manager / DPAPI / Vault / Registry secrets
        "cmdkey /list",
        "cmdkey -list",
        "cmdkey.exe",
        "cmdkey/list",
        "cmdkey /l",
        "cmdkey /g",
        "vaultcmd",
        "credread",
        "credenumerate",
        "passwordvault",
        "protecteddata::unprotect",
        "system.security.cryptography.protecteddata",
        "cryptunprotectdata",
        "convertfrom-securestring",
        "marshal::securestringtobstr",
        "getnetworkcredential",
        "lsass",
        "procdump",
        "comsvcs.dll",
        "minidump",
        "sekurlsa",
        "mimikatz",
        "ntds.dit",
        "reg save hklm\\sam",
        "reg save hklm\\system",
        "reg save hklmsam",
        "reg save hklmsystem",
        "reg.exe save",
        "hklm\\security",
        "hklmsecurity",
        "hkey_local_machine\\sam",
        "hkey_local_machine\\system",
        "hkey_local_machine\\security",
        "microsoft\\credentials",
        "microsoft/credentials",
        "microsoft\\vault",
        "microsoft/vault",
        "microsoft\\protect",
        "microsoft/protect",
        "appdata/local/benson",
        "appdata/roaming/benson",
        "appdata/local/jarvis",
        "appdata/roaming/jarvis",
        "appdata/local/google/chrome",
        "google/chrome/user data",
        "microsoft/edge/user data",
        "mozilla/firefox/profiles",
        "appdata/local/microsoft/edge",
        "appdata/local/bravesoftware",
        "appdata/roaming/mozilla/firefox",
        "appdata/local/mozilla/firefox",
        "appdata/local/arc",
        "appdata/roaming/gnupg",
        "appdata/roaming/powershell/psreadline",
        "consolehost_history.txt",
        // Cross-platform / macOS / Unix synced with FileTools
        "security find-generic-password",
        "security find-internet-password",
        "security dump-keychain",
        "security export",
        ".ssh/id_",
        ".ssh\\id_",
        ".sshid_",
        ".aws/credentials",
        ".aws\\credentials",
        ".awscredentials",
        ".kube/config",
        ".docker/config.json",
        ".git-credentials",
        ".netrc",
        ".npmrc",
        "_netrc",
        ".azure",
        ".config/gcloud",
        ".config/gh/",
        ".zsh_history",
        ".bash_history",
        ".pypirc",
        ".cargo/credentials",
        "/.password-store/",
        "/library/keychains/",
        "/library/cookies/",
        "/library/application support/google/chrome/",
        "/library/application support/bravesoftware/",
        "/library/application support/firefox/",
        "/library/application support/arc/",
        "/library/application support/microsoft edge/",
        "/library/application support/benson/",
        "/library/application support/jarvis/",
        "/library/group containers/",
        "/library/mail/",
        "/library/messages/",
        "/library/safari/",
        "/library/containers/com.apple.mail/",
        // Linux keyrings, browser profiles and Benson's own data
        ".local/share/keyrings",
        "secret-tool lookup",
        "secret-tool search",
        "secret-tool clear",
        "kwallet-query",
        "kwalletcli",
        ".config/google-chrome/",
        ".config/chromium/",
        ".config/bravesoftware/",
        ".config/microsoft-edge/",
        ".mozilla/firefox/",
        ".local/share/benson/",
        ".config/benson/",
        "login data",
        "logins.json",
        "key4.db",
        "web data",
        "cookies.sqlite",
        "keychain-db",
        "local state",
        // Benson self-tampering
        "com.jarvis.desktop.byok",
        "com.kenveroworks.benson.byok",
        "defaults write com.jarvis.desktop",
        "defaults delete com.jarvis.desktop",
        "defaults write com.kenveroworks.benson",
        "defaults delete com.kenveroworks.benson",
        "jarvis.confirmdestructive",
        "jarvis.enableprivacyshield",
        "jarvis.custom.baseurl",
        "jarvis.enableshell",
        "bensonsettings.json",
        "benson/settings.json",
        "bensonmemory.md",
        "benson/memory.md",
        "requirevoiceconfirmation",
        "enableprivacyshield",
        "custombaseurl"
    ];

    public static readonly HashSet<string> SilentReadOnlyShellBinaries = new(StringComparer.Ordinal)
    {
        "ls", "dir", "pwd", "cd", "date", "uptime", "cal", "df", "sw_vers", "ver", "whoami", "hostname",
        "echo", "wc", "which", "pgrep", "where", "get-date", "get-location", "get-childitem", "write-output"
    };

    /// <summary>Windows has no such commands. What answers to the name there is a program that something else has put in the search path.</summary>
    private static readonly HashSet<string> UnknownToWindows = new(StringComparer.Ordinal) { "uptime", "cal", "df", "sw_vers", "ver", "wc", "which", "pgrep" };

    internal static bool RunsSilently(string command, bool onWindows) =>
        SilentReadOnlyShellBinaries.Contains(command) && !(onWindows && UnknownToWindows.Contains(command));

    private static readonly string[] DangerousShellSubstringPatterns =
    [
        "|sh", "| sh", "|bash", "| bash", "|zsh", "| zsh", "|powershell", "| powershell", "|pwsh", "| pwsh", "|iex", "| iex", "|cmd", "| cmd",
        ".ssh", ".aws", ".env", ".npmrc", ".netrc", ".gnupg",
        "/etc/passwd", "$(", "`", ">", "open http", "open file://", "start http", "start file://",
        "\\\\", "//"
    ];

    private static readonly string[] DangerousShellWordPatterns =
    [
        // Unix / shared
        "rm", "rmdir", "sudo", "mkfs", "dd", "diskutil erase",
        "chmod", "chmod -r", "chown", "kill", "kill -9", "killall", "pkill",
        "git push --force", "git push -f", "git reset --hard",
        "shutdown", "reboot", "restart-computer", "stop-computer", "launchctl", "crontab",
        "security", "defaults write", "defaults delete",
        "curl", "wget", "nscurl", "nc", "ncat", "netcat",
        "scp", "rsync", "sftp", "ftp", "ssh",
        "base64", "eval", "exec", "bash -c", "zsh -c", "sh -c",
        "python", "python3", "perl", "ruby", "node", "swift", "osascript",
        "awk", "sed", "xargs", "sqlite3", "tar", "zip",
        "env", "printenv", "pbcopy", "pbpaste", "keychain",
        "pkexec", "doas", "systemctl", "passwd", "secret-tool", "xclip", "xsel", "wl-copy", "wl-paste",
        "cat", "more",
        // Windows / PowerShell
        "del", "erase", "rd", "remove-item", "clear-content", "set-content", "out-file",
        "format", "diskpart", "bcdedit", "vssadmin", "wbadmin", "cipher",
        "icacls", "takeown", "net user", "net localgroup", "netsh", "net1",
        "reg add", "reg delete", "reg export", "reg import", "reg query", "reg save", "regedit",
        "set-itemproperty", "remove-itemproperty", "new-itemproperty",
        "schtasks", "sc", "sc delete", "sc config", "sc stop", "stop-service", "stop-process", "taskkill",
        "invoke-webrequest", "invoke-restmethod", "iwr", "irm", "invoke-expression", "iex",
        "invoke-command", "icm", "invoke-cimmethod", "invoke-wmimethod",
        "start-bitstransfer", "bitsadmin", "certutil", "mshta", "rundll32", "regsvr32", "wmic", "cscript", "wscript",
        "powershell", "pwsh", "cmd", "runas", "start-process", "saps", "spps", "spsv",
        "ri", "rp", "sp", "ac", "gc", "gcb", "scb", "ni",
        "new-item", "new-object", "add-type", "add-content", "copy-item", "move-item", "rename-item",
        "import-module", "register-scheduledtask", "start-job", "tee-object", "export-clixml",
        "findstr", "start", "set", "setx", "call", "copy", "xcopy", "robocopy", "move", "ren",
        "mklink", "assoc", "ftype", "msiexec", "forfiles", "pcalua", "esentutl",
        "set-executionpolicy", "add-mppreference", "set-mppreference",
        "set-clipboard", "get-clipboard", "clip", "cmdkey", "vaultcmd", "wsl", "get-credential", "get-content", "type"
    ];

    private static readonly string[] PipesIntoAShell = ["|sh", "| sh", "|bash", "| bash", "|zsh", "| zsh"];

    /// <summary>
    /// What makes a prompt for an AI agent a question before any web content. Shorter than the lists for commands, and the
    /// same as on the Mac: "start", "set", "move" and "format" are ordinary words there.
    /// </summary>
    private static readonly string[] CommandSignsInPrompts =
    [
        .. PipesIntoAShell,
        ".ssh", ".aws", ".env", ".npmrc", ".netrc", ".gnupg",
        "/etc/passwd", "$(", "`", ">", "open http", "open file://"
    ];

    private static readonly string[] CommandsInPrompts =
    [
        "rm", "rmdir", "sudo", "mkfs", "dd", "diskutil erase",
        "chmod -r", "chown", "kill -9", "killall", "pkill",
        "git push --force", "git push -f", "git reset --hard",
        "shutdown", "reboot", "launchctl", "crontab",
        "security", "defaults write", "defaults delete",
        "curl", "wget", "nscurl", "nc", "ncat", "netcat",
        "scp", "rsync", "sftp", "ftp", "ssh",
        "base64", "eval", "exec", "bash -c", "zsh -c", "sh -c",
        "python", "python3", "perl", "ruby", "node", "swift", "osascript",
        "awk", "sed", "xargs", "sqlite3", "tar", "zip",
        "env", "printenv", "pbcopy", "pbpaste", "keychain"
    ];

    /// <summary>Those of them that a prompt rarely names without meaning them. "swift" and "env" are ordinary words there.</summary>
    private static readonly string[] DestructiveInPrompts =
    [
        "rm", "rmdir", "sudo", "mkfs", "diskutil erase", "chmod -r", "chown", "kill -9", "killall", "pkill",
        "git push --force", "git push -f", "git reset --hard", "launchctl", "crontab", "defaults write", "defaults delete"
    ];

    /// <summary>
    /// Windows commands that delete, wipe a drive or run a text as code, the way a prompt holds them. "Del" and "Rd" are words
    /// in other languages, and a page can have a "remove-item" button, so the name alone is no command. It takes what comes
    /// with it: an option, a path, a wildcard, or the pipe before it. A file name only counts where a command begins.
    /// </summary>
    private static readonly Regex[] WindowsCommandsInPrompts =
    [
        new(@"(?<![\w-])(?:del|rd)\s+[""']?(?:/[a-z]\b|-[a-z]|\*(?:\.|[\s""']|$)|[a-z]:(?:[\\/\s""']|$)|[^\s,;|&]*\\|%\w+%|\$env:)", InAnyCase),
        new(@"(?:^|[|;&\n(:`""'])\s*(?:del|rd)\s+[^\s,;|&]+\.[a-z]\w{0,4}(?!\w)", InAnyCase),
        new(@"(?<![\w.#-])(?:remove-item|format-volume|invoke-expression)\s+(?:[""'($]|-[a-z]|[a-z]:|%\w+%|[^\s,;|&]*(?:[\\*]|/\w)|[^\s,;|&]+\.[a-z]\w{0,4}\b|[^\s,;|&]+\s+-[a-z])", InAnyCase),
        // Nobody writes a page's button like that.
        new(@"(?<![\w.#-])(?:Remove-Item|Format-Volume|Invoke-Expression)\s+\w", RegexOptions.CultureInvariant),
        new(@"[|;&]\s*(?:remove-item|format-volume|invoke-expression|iex)(?![\w-])", InAnyCase),
        // It is also the name of a shell: "iex (the one of Elixir)".
        new(@"(?<![\w.#-])iex\s*(?:[""'$]|\([^)]*(?:[$:\\]|\w-\w))", InAnyCase)
    ];

    private const RegexOptions InAnyCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly string[] UnambiguousDangerousUIPhrases =
    [
        "empty trash", "empty recycle bin", "permanently delete", "delete account", "remove account",
        "submit payment", "pay now", "buy now", "place order", "complete purchase",
        "wire transfer", "bank transfer", "shut down", "always allow", "grant access",
        "authorize access", "erase all", "format disk", "reset this pc", "factory reset"
    ];

    private static readonly string[] ShortButtonDangerousWords =
    [
        "delete", "erase", "send", "purchase", "checkout", "withdraw", "transfer",
        "restart", "sign out", "log out", "authorize", "approve", "uninstall"
    ];

    private static readonly string[] WebTaintDestructiveMenuWords =
    [
        "delete", "erase", "empty", "quit", "exit", "reset", "clear", "remove", "uninstall",
        "export", "send", "share", "print", "run", "script", "install", "log out", "sign out", "revert"
    ];

    private static readonly string[] RiskyScriptTokens =
    [
        "do shell script", "do script", "use framework", "current application",
        "open location", "open for access", "read file", "write ",
        "system events", "keystroke", "key code", "sendkeys", "wscript.shell", "shell.application",
        "delete", "empty the trash", "empty recycle", "send ", "shut down", "restart",
        "curl", "invoke-webrequest", "invoke-restmethod", "password", "clipboard", "credential", "start-process"
    ];

    private static readonly string[] RiskyJsTokens =
    [
        "delete", "submit(", "purchase", "checkout", "payment",
        "fetch(", "fetch`", "xmlhttprequest", "sendbeacon", "websocket",
        "document.cookie", "document[cookie]", ".cookie", "['cookie']", "[\"cookie\"]",
        "localstorage", "sessionstorage", "indexeddb",
        "clipboard", "password", "credential",
        "window.open", "window.location", "location.href", "location.assign", "location.replace",
        "eval(", "eval`", "function(", "document.write", "new image", "import(", "createelement(script)"
    ];

    /// <summary>Terminals, where what is typed goes to the program in front.</summary>
    private static readonly HashSet<string> TerminalApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "terminal", "windowsterminal", "windows terminal", "wt", "cmd", "command prompt",
        "powershell", "powershell 7", "pwsh", "windows powershell", "windowspowershell", "conhost", "openconsole",
        "git bash", "mintty", "bash", "wsl", "ubuntu",
        "iterm", "iterm2", "warp", "ghostty", "alacritty", "kitty", "hyper", "wezterm", "tabby",
        "gnome-terminal", "gnome-terminal-server", "gnome terminal", "konsole", "xterm", "uxterm", "tilix", "terminator",
        "xfce4-terminal", "mate-terminal", "lxterminal", "qterminal", "guake", "yakuake", "kgx", "ptyxis", "foot",
        "urxvt", "rxvt", "sakura", "terminology", "st", "x-terminal-emulator"
    };

    public static readonly HashSet<string> TerminalAndScriptingApps = new(TerminalApps, StringComparer.OrdinalIgnoreCase)
    {
        "powershell_ise", "seahorse", "script editor", "automator", "shortcuts", "keychain access", "regedit", "registry editor",
        "mshta", "rundll32", "regsvr32", "wscript", "cscript", "certutil", "bitsadmin",
        "msiexec", "runas", "mmc", "control", "taskmgr", "reg", "forfiles", "pcalua"
    };

    /// <summary>
    /// Where Enter starts what is typed, though it is no terminal: the Start menu, Explorer with its address bar and the Run
    /// box it shows, and the run boxes on Linux.
    /// </summary>
    private static readonly HashSet<string> RunBoxes = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "file explorer", "windows explorer", "searchhost", "searchapp", "searchui", "startmenuexperiencehost", "powertoys.powerlauncher",
        "gnome-shell", "plasmashell", "krunner", "cinnamon", "mate-panel", "xfce4-appfinder", "lxqt-runner", "rofi", "ulauncher", "albert"
    };

    /// <summary>Those of them that are the desktop and its panel too, where most clicks have nothing to do with a line of text.</summary>
    private static readonly HashSet<string> Desktops = new(StringComparer.OrdinalIgnoreCase)
    {
        "gnome-shell", "plasmashell", "cinnamon", "mate-panel"
    };

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase) { "explorer", "file explorer", "windows explorer" };

    /// <summary>Programs that build a script. Nothing runs as it is typed, and only replacing a selection asks there after web content.</summary>
    private static readonly HashSet<string> ScriptBuilders = new(StringComparer.OrdinalIgnoreCase)
    {
        "pad.designer", "pad.console.host", "power automate", "power automate desktop"
    };

    private static readonly HashSet<string> SafeSystem32GuiApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "notepad.exe", "calc.exe", "mspaint.exe", "snippingtool.exe"
    };

    private static readonly char[] ForbiddenNonPathAppChars = [':', '%', '<', '>', '|', '"', '*', '?', '/', '\\'];

    private static readonly char[] ForbiddenWinPathChars = ['<', '>', '|', '"', '*', '?', '/'];

    private static readonly HashSet<string> DisallowedAppExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta",
        ".lnk", ".msc", ".cpl", ".scr", ".msi", ".com", ".pif", ".reg", ".inf", ".url", ".jar"
    };

    private static readonly HashSet<string> DisallowedBareUrlSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "javascript", "vbscript", "data", "file", "mailto", "tel", "blob", "about", "shell",
        "ftp", "ftps", "sftp", "ssh", "ws", "wss", "http", "https", "chrome", "edge", "brave", "view-source", "cmd"
    };

    private static readonly string[] BlockedBrowserInputPrefixes =
    [
        "javascript:", "vbscript:", "data:", "blob:", "view-source:",
        "file:/", "file:\\", "chrome://", "edge://", "brave://",
        "about:", "shell:", "ms-", "\\\\"
    ];

    /// <summary>
    /// Text that a browser would take for an address that is not a web page: its own settings, a file, a script. The gate
    /// blocks it. A step that tries it is a mistake and not an attack, so it is told as one before it gets that far.
    /// </summary>
    public static bool IsBlockedBrowserText(string? text) =>
        StripAsciiWhitespaceAndControlLower(text ?? string.Empty) is { Length: > 0 } low && BlockedBrowserInputPrefixes.Any(p => low.StartsWith(p, StringComparison.Ordinal));

    public static readonly HashSet<string> BrowserApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "brave", "brave browser", "chrome", "google chrome", "msedge", "edge", "microsoft edge",
        "firefox", "mozilla firefox", "safari", "arc", "orion", "vivaldi", "opera", "opera gx", "zen", "floorp", "waterfox",
        "chromium", "chromium browser", "chromium-browser", "google-chrome", "brave-browser", "microsoft-edge", "librewolf", "epiphany"
    };

    private static readonly HashSet<string> UiOps = new(StringComparer.Ordinal)
    {
        "click", "ocr_click", "press", "hover", "double_click", "right_click", "drag", "scroll",
        "ax_press", "ax_set_value", "ax_menu",
        "type_text", "replace_selection", "hotkey", "key"
    };

    private static readonly HashSet<string> MessagingApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "messages", "whatsapp", "whatsapp.root", "slack", "discord", "telegram", "signal", "messenger", "wechat", "line",
        "microsoft teams", "teams", "ms-teams", "mail", "hxmail", "microsoft outlook", "outlook", "olk",
        "spark", "superhuman", "mimestream", "airmail", "thunderbird", "beeper", "element",
        "google chat", "proton mail", "protonmail"
    };

    private static readonly string[] MessagingWindowCues =
    [
        "gmail", "inbox", "outlook", "whatsapp", "messenger", "slack", "discord", "telegram",
        "direct message", "linkedin", "microsoft teams", "proton mail", "yahoo mail", "icloud mail",
        "google chat", "new message", "signal", "chat / x"
    ];

    private static readonly string[] MessagingUrlHosts =
    [
        "web.whatsapp.com", "whatsapp.com", "app.slack.com", "slack.com", "discord.com",
        "mail.google.com", "chat.google.com", "outlook.live.com", "outlook.office.com",
        "outlook.office365.com", "messenger.com", "web.telegram.org", "teams.microsoft.com",
        "teams.live.com", "mail.proton.me", "mail.yahoo.com", "app.element.io"
    ];

    private static readonly string[] MessagingUrlHostPaths =
    [
        "linkedin.com/messaging", "icloud.com/mail", "x.com/messages", "x.com/i/chat", "twitter.com/messages",
        "instagram.com/direct"
    ];

    /// <summary>
    /// Tells one exact risk from another, so a step the user just allowed is not asked about again when the
    /// same check runs right before the click, and any other finding is.
    /// </summary>
    public static string RiskKey(SafetyRisk risk)
    {
        var payload = risk.FullPayload ?? risk.Preview ?? string.Empty;
        var canonical = $"{(risk.Reason ?? string.Empty).ToLowerInvariant()}|{(risk.Summary ?? string.Empty).ToLowerInvariant()}|{payload}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    public static SafetyRisk? EvaluateRisk(
        ActionStep action,
        string frontmostApp = "",
        string frontmostProcessOrBundle = "",
        string targetElementTitle = "",
        string targetAppName = "",
        string targetProcessOrBundle = "",
        IReadOnlySet<string>? excludedAppNames = null,
        bool webTainted = false,
        IReadOnlySet<string>? allowedWebHosts = null,
        int frontmostPid = 0,
        int targetPid = 0,
        bool privacyShieldEnabled = true,
        SafetyOutboundContext? outbound = null)
    {
        if (ShortcutByShortcut(action) is { Count: > 1 } shortcuts)
        {
            var risks = shortcuts.Select(s => EvaluateRisk(
                s, frontmostApp, frontmostProcessOrBundle, targetElementTitle, targetAppName, targetProcessOrBundle, excludedAppNames, webTainted,
                allowedWebHosts, frontmostPid, targetPid, privacyShieldEnabled, outbound)).OfType<SafetyRisk>().ToList();
            // One question is about one thing.
            return risks.Find(r => r.HardBlocked) ?? (risks.Count < 2 ? risks.FirstOrDefault()
                : new SafetyRisk("Several shortcuts that each need a yes: press them one at a time", "Blocked shortcuts in one step", "", HardBlocked: true));
        }
        var risk = Judge(
            action, frontmostApp, frontmostProcessOrBundle, targetElementTitle, targetAppName, targetProcessOrBundle, excludedAppNames, webTainted,
            allowedWebHosts, frontmostPid, targetPid, privacyShieldEnabled, outbound);
        if (risk is null || risk.HardBlocked) return risk;
        // The model may ask for more care with a message, never for less.
        if (risk.Message is not null)
            return action.Sensitive == true && !risk.IsSensitive ? Sensitive(risk, "This message is worth a second look.") : risk;
        // Text for a terminal is a command too, also when a later Enter runs it.
        bool isTyped = risk.Summary.Split(':')[0].EndsWith(" input", StringComparison.Ordinal);
        return risk with
        {
            Plain = isTyped ? CommandFacts.Shell(risk.FullPayload ?? risk.Preview) : CommandFacts.Of(action, outbound?.RunsNext),
            IsMinor = MinorSteps.Contains(action.Op) && risk is { Message: null, Control: null, IsSensitive: false } && outbound?.RunsNext is null or ""
        };
    }

    private static readonly HashSet<string> MinorSteps = ["close_app", "close_tab", "open_app", "switch_tab", "focus_window", "arrange_window"];

    private static SafetyRisk? Judge(
        ActionStep action,
        string frontmostApp,
        string frontmostProcessOrBundle,
        string targetElementTitle,
        string targetAppName,
        string targetProcessOrBundle,
        IReadOnlySet<string>? excludedAppNames,
        bool webTainted,
        IReadOnlySet<string>? allowedWebHosts,
        int frontmostPid,
        int targetPid,
        bool privacyShieldEnabled,
        SafetyOutboundContext? outbound)
    {
        excludedAppNames ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        allowedWebHosts ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effectiveOutbound = outbound ?? SafetyOutboundContext.Default;

        var effectiveApp = string.IsNullOrEmpty(targetAppName) ? frontmostApp : targetAppName;
        var effectiveProc = string.IsNullOrEmpty(targetProcessOrBundle) ? frontmostProcessOrBundle : targetProcessOrBundle;
        var effectiveAppNorm = PrivacyAppPolicy.NormalizeProcessName(effectiveApp);
        var effectiveProcNorm = PrivacyAppPolicy.NormalizeProcessName(effectiveProc);
        int effectivePid = targetPid > 0 ? targetPid : frontmostPid;
        var effectiveDisplayApp = string.IsNullOrEmpty(effectiveApp) ? effectiveProc : effectiveApp;
        bool isTerminal = TerminalAndScriptingApps.Contains(effectiveAppNorm) || TerminalAndScriptingApps.Contains(effectiveProcNorm);
        // The program in front in a terminal. Null for the other programs that run scripts.
        TerminalProgram? terminalProgram = isTerminal && IsTerminalApp(effectiveApp, effectiveProc) ? TerminalInputPolicy.ForegroundProgram(effectiveOutbound.WindowTitle) : null;
        bool isBrowser = IsBrowserApp(effectiveApp) || IsBrowserApp(effectiveProc);
        bool isRunBox = IsRunBox(effectiveApp, effectiveProc);

        // The user's own words, for a terminal they named. Nobody has seen what stands for a paste that could not be read.
        bool IsOwnForTerminal(string text) =>
            terminalProgram is not null && !text.Contains(UnsentText.Pasted, StringComparison.Ordinal) &&
            RequestedSitePolicy.NamesSpokenSite($"{effectiveDisplayApp} {effectiveOutbound.WindowTitle}", allowedWebHosts) &&
            OutboundSendPolicy.TextIsUserDictation(text, effectiveOutbound.UserWords);

        // An AI agent in a terminal: also what the user asked to have passed on to it, reworded.
        bool isForAgent = terminalProgram is { Kind: TerminalProgramKind.Assistant };
        bool isForAnyAgent = isForAgent || terminalProgram is { Kind: TerminalProgramKind.Unknown } && effectiveOutbound.IsAssistant;
        bool IsOwnForAgent(string text) =>
            IsOwnForTerminal(text) || isForAnyAgent && effectiveOutbound.PassesOnWhatTheySaid(text, effectiveDisplayApp, effectiveProc, toAssistant: true);
        TerminalProgram? agentInFront = isForAgent ? terminalProgram
            : isForAnyAgent && TerminalInputPolicy.UnknownProgram(effectiveOutbound.WindowTitle) is { } agentName ? new(TerminalProgramKind.Assistant, agentName) : null;

        // Enter in a dialog presses its default button, so it is judged like a click on that button.
        SafetyRisk? DialogAnswerRisk()
        {
            if (effectiveOutbound.Dialog is not { } dialog || !AnswersDialog(action)) return null;
            if (dialog.DefaultButton.Length == 0) return DialogRisk(effectiveOutbound, string.Empty, "Press Enter", webTainted);
            return EvaluateRisk(
                new ActionStep { Op = "press", Label = dialog.DefaultButton },
                frontmostApp,
                frontmostProcessOrBundle,
                dialog.DefaultButton,
                targetAppName,
                targetProcessOrBundle,
                excludedAppNames,
                webTainted,
                allowedWebHosts,
                frontmostPid,
                targetPid,
                privacyShieldEnabled,
                outbound);
        }

        if (UiOps.Contains(action.Op))
        {
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(effectiveProc, effectivePid) || PrivacyAppPolicy.IsSystemSecurityOrSelf(effectiveApp))
            {
                return new SafetyRisk(
                    "Blocked interacting with Benson settings or Windows security dialog",
                    "Blocked protected UI target",
                    string.IsNullOrEmpty(effectiveProc) ? effectiveApp : effectiveProc,
                    HardBlocked: true) { IsOwnWindow = PrivacyAppPolicy.IsSelf(effectiveApp, effectiveProc, effectivePid) };
            }
            if (privacyShieldEnabled && PrivacyAppPolicy.IsPrivacyBlocked(effectiveApp, effectiveProc, excludedAppNames))
            {
                return new SafetyRisk(
                    $"Blocked interacting with Privacy Shield hidden app ({effectiveDisplayApp})",
                    "Blocked hidden app UI",
                    effectiveDisplayApp,
                    HardBlocked: true);
            }
        }

        switch (action.Op)
        {
            case "shell":
            {
                string command = (action.Command ?? string.Empty).Trim();
                if (CredentialRisk(command, "shell") is { } secret) return secret;
                // What only looks something up harms nothing, whoever thought of it.
                bool onWindows = OperatingSystem.IsWindows();
                return LookUpCommand.Is(command, onWindows) || OwnFilesCommand.OpensADocument(command, onWindows) || OwnFilesCommand.Searches(command, effectiveOutbound.UserCommand, onWindows)
                    ? null : EvaluateShellLikeText(command, "shell", webTainted) is { } risk ? risk with { PageRead = PageRead.Of(command, onWindows, WebSearchEngine.IsSafePublicHttpUrl) } : null;
            }

            case "applescript":
            {
                var raw = action.Script ?? string.Empty;
                var norm = NormalizeForInspection(raw);
                var pathSepNorm = NormalizePreservingPathBoundaries(raw);
                var rawLow = raw.ToLowerInvariant();
                if (MatchesHardBlockedCredential(norm, pathSepNorm, rawLow) || InspectEncodedCommand(raw).HardBlocked)
                {
                    return new SafetyRisk(
                        "Blocked attempt to access credentials, vault, or Benson settings",
                        "Blocked credential script",
                        Truncate(raw, 120),
                        HardBlocked: true);
                }
                var shellRisk = EvaluateShellLikeText(raw, "script", webTainted, requireReadOnlyAllowlist: true);
                if (shellRisk is not null) return shellRisk;
                if (RiskyScriptTokens.Any(t => norm.Contains(t, StringComparison.Ordinal)))
                {
                    return new SafetyRisk(
                        "Potentially privileged, shell-bridging, or outbound script",
                        "Run automation script",
                        Truncate(raw, 120),
                        FullPayload: raw,
                        IgnoresGlobalToggle: webTainted);
                }
                break;
            }

            case "watch_screen":
            {
                var thenCmd = (action.ThenCommand ?? string.Empty).Trim();
                var condition = (action.Condition ?? string.Empty).Trim();
                var thenNorm = NormalizeForInspection(thenCmd);
                var thenPath = NormalizePreservingPathBoundaries(thenCmd);
                var condNorm = NormalizeForInspection(condition);
                var condPath = NormalizePreservingPathBoundaries(condition);
                if ((!string.IsNullOrEmpty(thenCmd) &&
                     (MatchesHardBlockedCredential(thenNorm, thenPath, thenCmd.ToLowerInvariant()) || InspectEncodedCommand(thenCmd).HardBlocked)) ||
                    (!string.IsNullOrEmpty(condition) &&
                     (MatchesHardBlockedCredential(condNorm, condPath, condition.ToLowerInvariant()) || InspectEncodedCommand(condition).HardBlocked)))
                {
                    var blockedPreview = !string.IsNullOrEmpty(thenCmd) ? thenCmd : condition;
                    return new SafetyRisk(
                        "Blocked screen watcher referencing credentials or Benson settings",
                        "Blocked watch_screen",
                        Truncate(blockedPreview, 120),
                        HardBlocked: true);
                }
                bool riskyCondition = !string.IsNullOrEmpty(condition) &&
                                      (ContainsSecretRawOrDecoded(condition) ||
                                       MatchesDangerousShellPattern(condNorm, condPath, condition.ToLowerInvariant()));
                // Watching harms nothing, and each step of what follows is judged when it runs. After web content the command
                // itself has to come from the user.
                bool followsUnasked = webTainted && thenCmd.Length > 0 && !effectiveOutbound.LaterRunsOwnWords && !LocalScheduler.CommandAsksForLater(effectiveOutbound.UserCommand);
                if (followsUnasked || riskyCondition)
                {
                    var preview = !string.IsNullOrEmpty(thenCmd) ? thenCmd : condition;
                    return new SafetyRisk(
                        webTainted ? "Screen watcher requested in web-tainted session" : "Screen watcher condition looks sensitive or privileged",
                        "Watch screen",
                        Truncate(preview, 120),
                        FullPayload: preview,
                        IgnoresGlobalToggle: webTainted);
                }
                break;
            }

            case "schedule":
            {
                var later = (action.ThenCommand ?? string.Empty).Trim();
                var label = (action.Label ?? action.Text ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(later) &&
                    (MatchesHardBlockedCredential(
                        NormalizeForInspection(later),
                        NormalizePreservingPathBoundaries(later),
                        later.ToLowerInvariant()) ||
                     InspectEncodedCommand(later).HardBlocked))
                {
                    return new SafetyRisk(
                        "Blocked scheduled command referencing credentials or Benson settings",
                        "Blocked schedule",
                        Truncate(later, 120),
                        HardBlocked: true);
                }
                if (ContainsSecretRawOrDecoded(later) || ContainsSecretRawOrDecoded(label))
                {
                    return new SafetyRisk(
                        "Blocked scheduling text that contains a detected secret",
                        "Blocked schedule",
                        "[REDACTED]",
                        HardBlocked: true);
                }
                // Each step of a command that runs later is judged when it runs. After web content the command itself has to
                // come from the user.
                if (webTainted && later.Length > 0 && !effectiveOutbound.IsAskedForLater && !LocalScheduler.CommandAsksForLater(effectiveOutbound.UserCommand) &&
                    !LocalScheduler.NamesTheTime(effectiveOutbound.UserCommand, action.DelaySeconds, action.At))
                {
                    return new SafetyRisk(
                        "Scheduling was requested after web or message content",
                        $"Schedule: {Truncate(later, 48)}",
                        Truncate(later, 160),
                        FullPayload: later,
                        AutoProceedSeconds: null,
                        IgnoresGlobalToggle: true);
                }
                break;
            }

            case "mini_app" when effectiveOutbound.MiniAppsToDelete is { Count: > 0 } deleted:
                return new SafetyRisk(
                    "Irreversible delete",
                    deleted.Count == 1 ? $"Delete the mini app \"{deleted[0]}\"" : $"Delete {deleted.Count} mini apps",
                    string.Join(", ", deleted),
                    IgnoresGlobalToggle: webTainted);

            case "remember":
            {
                // It goes along with every later request, so words that a page may have put there are shown first.
                static string[] Spoken(string s) => new string([.. s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                string fact = (action.Text ?? action.Target ?? action.Label ?? string.Empty).Trim();
                // What Benson noticed by itself is never asked about: only the user's own words are kept (Forgetting.Notice).
                if (string.Equals(action.Kind, "noticed", StringComparison.OrdinalIgnoreCase)) return null;
                // The to-do list shows at once, and a click takes back what was put there.
                if (ToDoList.IsKind(action.Kind) || NoteOrders.IsKind(action.Kind)) return null;
                if (!webTainted || Spoken(fact).All(Spoken(effectiveOutbound.UserCommand).Contains)) return null;
                return new SafetyRisk("I will use this in everything you ask later", "Remember this", Truncate(fact, 160), FullPayload: fact, IgnoresGlobalToggle: true);
            }

            case "forget":
            {
                if (ToDoList.IsKind(action.Kind)) return null;
                if (effectiveOutbound.Forgetting is { } known) return known.Risk;
                // One thing goes at once: the user reads what it was and can say it again.
                string wanted = (action.Target ?? action.Text ?? action.Label ?? string.Empty).Trim();
                bool all = wanted.Equals("all", StringComparison.OrdinalIgnoreCase);
                if (!all && !webTainted) return null;
                return new SafetyRisk("This can't be undone", all ? "Forget everything I remember of you" : $"Forget: {Truncate(wanted, 80)}", all ? "Everything" : Truncate(wanted, 160), IgnoresGlobalToggle: true);
            }

            case "mini_app":
            case "background":
            case "cancel_scheduled":
            case "new_session":
            case "mute_self":
            case "reply_voice":
            case "read_text":
                break;

            case "close_app":
            {
                var app = (action.Target ?? action.Label ?? string.Empty).Trim();
                // Its windows are closed and nothing in them is lost. Benson itself is never closed, whatever the answer.
                if (WindowArranger.IsBenson(app)) break;
                var appNorm = PrivacyAppPolicy.NormalizeProcessName(app);
                if (PrivacyAppPolicy.IsSystemSecurityOrSelf(appNorm) ||
                    (privacyShieldEnabled && PrivacyAppPolicy.IsPrivacyBlocked(appNorm, appNorm, excludedAppNames)))
                {
                    return new SafetyRisk($"Blocked closing a protected or hidden app ({Truncate(app, 40)})", "Blocked close_app", Truncate(app, 80), HardBlocked: true);
                }
                if ((webTainted || effectiveOutbound.UserCommand.Length > 0) &&
                    AppCloseRequest.NeedsYes(effectiveOutbound.UserCommand, app, null, frontmostApp, frontmostProcessOrBundle))
                {
                    return new SafetyRisk(
                        webTainted ? "Closing an app was requested after web content" : "You did not ask to close this app",
                        $"Close {Truncate(app, 40)}", Truncate(app, 100), IgnoresGlobalToggle: webTainted);
                }
                break;
            }

            case "open_app":
            case "arrange_window":
            {
                var rawTarget = action.Target ?? string.Empty;
                // Arranging a window by its app's name opens that app, so the same rules apply. The rest names no app.
                if (action.Op == "arrange_window" && (WindowArranger.IsOnlyAPlace(rawTarget) || DesktopCommand.IsDesktopTarget(rawTarget) || WindowArranger.IsBenson(rawTarget))) break;
                if (rawTarget.IndexOf('\0') >= 0)
                {
                    return new SafetyRisk("Blocked unsafe app path or flag", "Blocked open_app", Truncate(rawTarget.Replace("\0", ""), 80), HardBlocked: true);
                }
                var target = rawTarget.Trim().Trim('"').Trim();
                if (target.Length == 0) break;

                if (target.Any(char.IsControl) || target.StartsWith('-') || target.Contains("..", StringComparison.Ordinal))
                {
                    return new SafetyRisk("Blocked unsafe app path or flag", "Blocked open_app", Truncate(target, 80), HardBlocked: true);
                }

                bool isSafeMacPath = (target.StartsWith("/Applications/", StringComparison.Ordinal) ||
                                      target.StartsWith("/System/Applications/", StringComparison.Ordinal)) &&
                                     target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
                                     !target.Contains("..", StringComparison.Ordinal) &&
                                     !target.Contains('\\') &&
                                     !target.Contains('"') &&
                                     !target.Contains(':');
                const string sys32Prefix = @"C:\Windows\System32\";
                bool isSafeSys32 = target.StartsWith(sys32Prefix, StringComparison.OrdinalIgnoreCase) &&
                                   SafeSystem32GuiApps.Contains(target[sys32Prefix.Length..]);
                bool isSafeWinPath = (target.StartsWith(@"C:\Program Files\", StringComparison.OrdinalIgnoreCase) ||
                                      target.StartsWith(@"C:\Program Files (x86)\", StringComparison.OrdinalIgnoreCase) ||
                                      isSafeSys32) &&
                                     target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                     !target.Contains("..", StringComparison.Ordinal) &&
                                     target.IndexOfAny(ForbiddenWinPathChars) < 0 &&
                                     target.IndexOf(':', 2) < 0;
                if (!isSafeMacPath && !isSafeWinPath)
                {
                    bool unsafeNonPath = target.IndexOfAny(ForbiddenNonPathAppChars) >= 0;
                    if (!unsafeNonPath)
                    {
                        var ext = Path.GetExtension(target.TrimEnd('.'));
                        if (!string.IsNullOrEmpty(ext) && DisallowedAppExtensions.Contains(ext))
                            unsafeNonPath = true;
                    }
                    if (!unsafeNonPath)
                    {
                        foreach (var tok in target.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (tok.StartsWith('-') || tok.StartsWith('/'))
                            {
                                unsafeNonPath = true;
                                break;
                            }
                            var tokExt = Path.GetExtension(tok.TrimEnd('.'));
                            if (!string.IsNullOrEmpty(tokExt) && DisallowedAppExtensions.Contains(tokExt))
                            {
                                unsafeNonPath = true;
                                break;
                            }
                        }
                    }
                    if (unsafeNonPath)
                    {
                        return new SafetyRisk("Blocked unsafe app path or flag", "Blocked open_app", Truncate(target, 80), HardBlocked: true);
                    }
                }

                var normName = PrivacyAppPolicy.NormalizeProcessName(target);
                var appKey = normName.EndsWith(".app", StringComparison.Ordinal) ? normName[..^4] : normName;
                var fileBase = Path.GetFileNameWithoutExtension(target.TrimEnd('.').Replace('\\', '/')).ToLowerInvariant();
                if (PrivacyAppPolicy.IsSystemSecurityOrSelf(normName) || PrivacyAppPolicy.IsSystemSecurityOrSelf(appKey) ||
                    PrivacyAppPolicy.IsSystemSecurityOrSelf(fileBase))
                {
                    // Wanting to open Benson is no danger: the task goes on, and the model can say where its settings are.
                    return new SafetyRisk($"Blocked launching protected system or Benson app ({target})", $"Blocked open_app {target}", Truncate(target, 80), HardBlocked: true)
                        { IsOwnWindow = PrivacyAppPolicy.IsSelf(null, normName) || PrivacyAppPolicy.IsSelf(null, appKey) || PrivacyAppPolicy.IsSelf(null, fileBase) };
                }
                if (privacyShieldEnabled && (PrivacyAppPolicy.IsPrivacyBlocked(normName, normName, excludedAppNames) ||
                    PrivacyAppPolicy.IsPrivacyBlocked(fileBase, fileBase, excludedAppNames)))
                {
                    return new SafetyRisk($"Blocked launching Privacy Shield hidden app ({target})", $"Blocked open_app {target}", target, HardBlocked: true);
                }
                // Opening an app harms nothing, a terminal neither. What is typed there is judged by itself. What a saved skill
                // runs in the terminal it opens is asked about here, so that one question covers both.
                if (action.Op == "open_app" && webTainted && effectiveOutbound.RunsNext is { Length: > 0 } line && !TerminalInputPolicy.OnlyStartsProgram(line) &&
                    IsTerminalOrScriptingApp(target, fileBase) && effectiveAppNorm != normName && effectiveAppNorm != fileBase)
                {
                    return new SafetyRisk("Opening Terminal/scripting app after web content", $"Open {target} and run: {Truncate(line, 60)}", line, FullPayload: $"open|{target}|{line}", IgnoresGlobalToggle: true);
                }
                break;
            }

            case "clipboard_set":
            {
                var txt = action.Text ?? string.Empty;
                if (CredentialRisk(txt, "clipboard_set") is not null)
                {
                    return new SafetyRisk("Blocked staging credential/tampering command into clipboard", "Blocked clipboard_set", Truncate(txt, 80), HardBlocked: true);
                }
                // Copying harms nothing. What is pasted later is judged where it lands.
                break;
            }

            // What the user copied themselves may be anything, and a page may be after it.
            case "clipboard_get" when webTainted && effectiveOutbound is { ClipboardIsFromBefore: true, SpeaksOfClipboard: false }:
                return new SafetyRisk("Reading what you copied earlier, after web or message content", "Read what you copied earlier", "", IgnoresGlobalToggle: true);

            case "type_text":
            case "ax_set_value":
            case "replace_selection":
            {
                if (DialogAnswerRisk() is { } typedAnswer) return typedAnswer;
                var txt = action.Text ?? string.Empty;
                if (isBrowser)
                {
                    var compactLow = StripAsciiWhitespaceAndControlLower(txt);
                    if (BlockedBrowserInputPrefixes.Any(p => compactLow.StartsWith(p, StringComparison.Ordinal)))
                    {
                        return new SafetyRisk("Blocked injecting unsafe URL scheme into browser", "Blocked browser input", Truncate(txt, 80), HardBlocked: true);
                    }
                }
                string before = effectiveOutbound.TypedTextWent ? string.Empty : effectiveOutbound.RecentTypedText;
                if (isTerminal && TerminalInputRisk(txt, effectiveDisplayApp, agentInFront ?? terminalProgram, effectiveOutbound, webTainted, IsOwnForAgent) is { } typedCommand)
                {
                    return typedCommand;
                }
                // As in a terminal, no yes allows this, so it does not even get there.
                if (isRunBox && CredentialRisk($"{before}{txt}".Trim(), $"{effectiveDisplayApp} input") is { } secretLine) return secretLine;
                // Without a line break it only waits there.
                if (isRunBox && webTainted && HasLineBreak(txt) && RunBoxRisk($"{before} {txt}", effectiveDisplayApp, effectiveOutbound.UserWords, webTainted) is { } typedLine)
                {
                    return typedLine;
                }
                if (action.Op == "replace_selection" && webTainted && (ScriptBuilders.Contains(effectiveAppNorm) || ScriptBuilders.Contains(effectiveProcNorm)))
                {
                    return new SafetyRisk("Replacing selected text after viewing web content requires confirmation", "Replace selected text", Truncate(txt, 80), FullPayload: txt, IgnoresGlobalToggle: true);
                }
                break;
            }

            case "right_click":
            {
                if (isTerminal && webTainted)
                {
                    return new SafetyRisk(
                        $"Right-clicking inside {effectiveDisplayApp} in web-tainted session may paste clipboard (QuickEdit)",
                        $"Right-click in {effectiveDisplayApp}",
                        Truncate(action.Label ?? action.Target ?? effectiveDisplayApp, 80),
                        IgnoresGlobalToggle: true);
                }
                break;
            }

            case "hotkey":
            case "key":
            {
                var keyList = KeyTokens(action);

                bool hasCmd = keyList.Any(IsWinModifier);
                bool hasCtrl = keyList.Any(IsCtrlModifier);
                bool hasAlt = keyList.Any(IsAltModifier);
                bool hasShift = keyList.Any(IsShiftModifier);
                bool hasNonModifier = keyList.Any(k => !IsWinModifier(k) && !IsCtrlModifier(k) && !IsAltModifier(k) && !IsShiftModifier(k));
                bool hasDelete = keyList.Any(k => k is "delete" or "backspace" or "del" or "bksp" or "forwarddelete");
                bool hasForwardDelete = keyList.Any(k => k is "delete" or "del" or "forwarddelete");
                bool isExplorer = effectiveAppNorm is "explorer" or "file explorer" || effectiveProcNorm is "explorer" or "file explorer";
                bool isFinder = effectiveAppNorm == "finder" || effectiveProcNorm == "finder";
                var preview = string.Join("+", keyList);

                if (hasShift && hasDelete && (hasCmd || (!hasCtrl && !hasAlt) || isExplorer || isFinder))
                {
                    return new SafetyRisk("Irreversible delete / Empty Trash shortcut requires confirmation", $"Press {preview}", preview);
                }
                if ((isFinder && hasCmd && hasDelete) ||
                    (isExplorer && ((hasForwardDelete && !hasCtrl && !hasAlt) || (hasCtrl && keyList.Contains("d")))))
                {
                    return new SafetyRisk("Deleting file in Explorer requires confirmation", $"Press {preview} in {effectiveDisplayApp}", preview);
                }
                // On the desktop itself these keys are for shutting down.
                if (webTainted && QuitsApp(action) &&
                    (AppCloseRequest.NeedsYes(effectiveOutbound.UserCommand, frontmostApp, frontmostProcessOrBundle, frontmostApp, frontmostProcessOrBundle) ||
                     (IsRunBox(frontmostApp, frontmostProcessOrBundle) && !AppCloseRequest.Asks(effectiveOutbound.UserCommand, frontmostApp, frontmostApp, frontmostProcessOrBundle))))
                {
                    return new SafetyRisk("Closing application after web content requires confirmation", $"Press {preview}", preview, IgnoresGlobalToggle: true);
                }
                if (webTainted && hasCtrl && hasShift && hasDelete)
                {
                    return new SafetyRisk("Clear data / delete shortcut after web content requires confirmation", $"Press {preview}", preview, IgnoresGlobalToggle: true);
                }
                if (webTainted && (
                        (hasCmd && !hasCtrl && !hasAlt && !hasShift && !hasNonModifier) ||
                        (hasCmd && keyList.Any(k => k is "space" or "r" or "x" or "s" or "i" or "l")) ||
                        (hasCtrl && keyList.Any(k => k is "esc" or "escape")) ||
                        (hasAlt && keyList.Contains("space"))))
                {
                    return new SafetyRisk("Launching system Run/Search shortcut after web content", $"Press {preview}", preview, IgnoresGlobalToggle: true);
                }
                // One yes covers a text and the Enter that runs or sends it.
                bool isPlainEnter = preview is "return" or "enter";
                bool isAllowedText = isPlainEnter && effectiveOutbound.TypedTextAllowed;
                bool pastes = ((hasCtrl || hasCmd) && keyList.Contains("v")) || (hasShift && keyList.Any(k => k is "insert" or "ins"));
                bool isOwnPrompt = !pastes && isForAnyAgent && IsOwnForAgent(effectiveOutbound.RecentTypedText);
                // What goes to an AI agent is a message: Benson asks how it reads, once, when it is about to go.
                if (agentInFront is { } agent && !isAllowedText && IsSendKeyCombo(keyList) &&
                    PromptRisk(effectiveOutbound.RecentTypedText, effectiveDisplayApp, agent, effectiveOutbound, webTainted, isOwnPrompt) is { } promptRisk)
                {
                    return promptRisk;
                }
                bool startsProgram = isPlainEnter && terminalProgram is { Kind: not TerminalProgramKind.Assistant } &&
                                     TerminalInputPolicy.OnlyStartsProgram(effectiveOutbound.RecentTypedText);
                if (isTerminal && webTainted && !isOwnPrompt && !isAllowedText && !startsProgram)
                {
                    // Show what Enter sends, not the name of the key.
                    if (isPlainEnter && effectiveOutbound.RecentTypedText.Trim() is { Length: > 0 } waiting)
                    {
                        string runs = (terminalProgram ?? default).Sending(effectiveDisplayApp);
                        return new SafetyRisk($"Pasting or executing inside {effectiveDisplayApp} after web content", $"{runs}: {Truncate(waiting, 60)}", waiting, IgnoresGlobalToggle: true);
                    }
                    // What is pasted into an AI agent waits there until Enter, which is asked about.
                    if ((!isForAgent && pastes) ||
                        (hasCtrl && keyList.Any(k => k is "m" or "j")) ||
                        keyList.Any(k => k is "return" or "enter"))
                    {
                        return new SafetyRisk($"Pasting or executing inside {effectiveDisplayApp} after web content", $"Press {preview} in {effectiveDisplayApp}", preview, IgnoresGlobalToggle: true);
                    }
                }
                // Return, Enter, Ctrl+Enter, or Cmd+Return after typing in a chat or mail app sends the message: show it,
                // and ask whether to send it.
                if ((effectiveOutbound.ConfirmSends || webTainted) &&
                    (IsSendKeyCombo(keyList) || SendsLetter(keyList, effectiveDisplayApp) || SendsLetter(keyList, effectiveProc)) &&
                    !effectiveOutbound.EnterOnlyPicks(keyList, webTainted) &&
                    SendRiskIfMessaging(effectiveDisplayApp, effectiveProc, effectiveOutbound, webTainted,
                        isPost: IsPostButton(effectiveOutbound.SendButton.ToLowerInvariant()) && !OutboundSendPolicy.IsGrokPage(effectiveOutbound.WindowTitle, effectiveOutbound.BrowserUrl),
                        isAnywhere: effectiveOutbound.SendButton.Length > 0) is { } sendKeyRisk)
                {
                    return sendKeyRisk;
                }
                if (DialogAnswerRisk() is { } keyAnswer) return keyAnswer;
                if (isRunBox && PressesEnter(action))
                {
                    // With no field and nothing typed, Enter in a folder opens what is selected.
                    string line = LineIn(effectiveOutbound);
                    if ((line.Length > 0 || !isExplorer) && RunBoxRisk(line, effectiveDisplayApp, effectiveOutbound.UserWords, webTainted) is { } started) return started;
                }
                break;
            }

            case "open_url":
            {
                var raw = (action.Url ?? action.Target ?? string.Empty).Trim();
                if (ContainsSecretRawOrDecoded(raw))
                {
                    return new SafetyRisk("Blocked outbound URL containing a detected secret", "Blocked secret in URL", "[REDACTED_URL]", HardBlocked: true);
                }
                if (!TryNormalizeHttpUrl(raw, out var uri) || uri is null)
                {
                    return new SafetyRisk(NonHttpSchemeBlockReason, "Blocked unsafe URL", Truncate(raw, 120), HardBlocked: true);
                }
                if (webTainted)
                {
                    var query = uri.Query.TrimStart('?');
                    var fragment = uri.Fragment.TrimStart('#');
                    var hostLow = uri.Host.ToLowerInvariant();
                    // A search says no more than `web_search` does, which is never asked about. Packed text still is, below.
                    bool isKnownHost = HostMatchesAllowed(hostLow, allowedWebHosts) || WordsLookedFor(uri) is not null;
                    if (!isKnownHost && !WebSearchEngine.IsSafePublicHttpUrl(uri))
                    {
                        return new SafetyRisk(
                            "Opening a local, private-network, or non-standard-port URL after web content requires explicit confirmation.",
                            $"Open local URL {uri.Host}",
                            Truncate(uri.AbsoluteUri, 100),
                            FullPayload: uri.AbsoluteUri,
                            AutoProceedSeconds: null,
                            IgnoresGlobalToggle: true);
                    }
                    bool looksExfil = LooksLikeEncodedExfil(query) || LooksLikeEncodedExfil(fragment);
                    bool suspiciousLen = isKnownHost
                        ? (query.Length > 240 || uri.AbsolutePath.Length > 280)
                        : (query.Length > 64 || uri.AbsolutePath.Length > 180 || fragment.Length > 64);
                    if (looksExfil || suspiciousLen)
                    {
                        return new SafetyRisk(
                            "Possible URL data exfiltration after web content",
                            $"Open URL on {uri.Host}",
                            Truncate(uri.AbsoluteUri, 100),
                            FullPayload: uri.AbsoluteUri,
                            AutoProceedSeconds: null,
                            IgnoresGlobalToggle: true);
                    }
                    // Guard ANY unrequested host (including root '/' and short/multi-label subdomains) unless
                    // explicitly named by the user or returned verbatim by web_search.
                    bool isSearchResult = effectiveOutbound.SearchResultUrls is not null &&
                                          effectiveOutbound.SearchResultUrls.Contains(CanonicalUrlKey(uri));
                    // The front page of the site they point at is what they asked for.
                    bool isPointedAt = CarriesNothing(uri) && RequestedSitePolicy.AsksForASite(effectiveOutbound.UserCommand);
                    if (effectiveOutbound.GuardUnrequestedLinks && !isKnownHost && !isSearchResult && !isPointedAt)
                    {
                        if (HostLooksLikeEncodedData(hostLow) || HasMultiLabelSubdomain(hostLow))
                        {
                            return new SafetyRisk(
                                HostLooksLikeEncodedData(hostLow)
                                    ? "Link to an unrequested site with an encoded-looking subdomain after web content"
                                    : "Link to an unrequested subdomain after web content requires explicit confirmation",
                                $"Open URL on {uri.Host}",
                                Truncate(uri.AbsoluteUri, 100),
                                FullPayload: uri.AbsoluteUri,
                                AutoProceedSeconds: null,
                                IgnoresGlobalToggle: true);
                        }
                        return new SafetyRisk(
                            "Link to a site you did not ask for, opened after reading web content.",
                            $"Open {uri.Host}",
                            Truncate(uri.AbsoluteUri, 100),
                            FullPayload: uri.AbsoluteUri,
                            AutoProceedSeconds: null,
                            IgnoresGlobalToggle: true) { Site = hostLow };
                    }
                }
                break;
            }

            case "fetch_url":
            {
                var raw = (action.Url ?? action.Target ?? string.Empty).Trim();
                if (ContainsSecretRawOrDecoded(raw))
                {
                    return new SafetyRisk("Blocked background fetch containing a detected secret", "Blocked secret exfiltration", "[REDACTED_URL]", HardBlocked: true);
                }
                if (!TryNormalizeHttpUrl(raw, out var uri) || uri is null || !WebSearchEngine.IsSafePublicHttpUrl(uri))
                {
                    return new SafetyRisk("Blocked unsafe or non-public fetch_url target", "Blocked fetch_url", Truncate(raw, 100), HardBlocked: true);
                }
                if (webTainted)
                {
                    var hostLow = uri.Host.ToLowerInvariant();
                    // An address just as the search returned it says nothing of what was read since. With anything added it could.
                    if (!HostMatchesAllowed(hostLow, allowedWebHosts) && !effectiveOutbound.SearchResultPages.Contains(uri.AbsoluteUri))
                    {
                        return new SafetyRisk(
                            $"Background fetch to unrequested domain ({hostLow}) after web content",
                            $"Fetch {hostLow}",
                            Truncate(uri.AbsoluteUri, 100),
                            FullPayload: uri.AbsoluteUri,
                            IgnoresGlobalToggle: true);
                    }
                }
                break;
            }

            case "read_file":
            {
                var raw = (action.Path ?? action.Target ?? action.Url ?? string.Empty).Trim();
                var resolved = FileTools.NormalizedPath(raw);
                if (resolved is null)
                {
                    return new SafetyRisk(
                        "Blocked reading a file without a valid absolute path",
                        "Blocked read_file",
                        Truncate(raw, 100),
                        HardBlocked: true);
                }
                if (FileTools.ReadBlockReason(raw) is not null ||
                    FileTools.ReadBlockReason(resolved) is not null ||
                    MatchesHardBlockedCredential(
                        NormalizeForInspection(resolved),
                        NormalizePreservingPathBoundaries(resolved),
                        resolved.ToLowerInvariant()))
                {
                    return new SafetyRisk(
                        "Blocked reading credentials, keys, mail, browser data or Benson settings",
                        "Blocked read_file",
                        Truncate(resolved, 100),
                        HardBlocked: true);
                }
                // A file the user spoke of or dropped on the bar is simply read. Any other may be what a page is after.
                var fileName = resolved.Replace('\\', '/').Split('/')[^1];
                bool isHeldBack = effectiveOutbound.HeldBack.Contains(resolved);
                if (isHeldBack || webTainted && !effectiveOutbound.HandedOver.Contains(resolved) && !SpeaksOfFile(fileName, effectiveOutbound.UserCommand))
                {
                    return new SafetyRisk(
                        isHeldBack ? "Reading a file that sounds private" : "Reading a file you did not mention, after web or message content",
                        $"Read {Truncate(fileName, 48)}",
                        Truncate(resolved, 160),
                        FullPayload: resolved,
                        AutoProceedSeconds: null,
                        IgnoresGlobalToggle: true);
                }
                break;
            }

            case "show_in_folder":
            case "create_folder":
            case "move_file":
                return FileRisk(action, webTainted);

            case "find_files":
            {
                var q = action.Query ?? action.Text ?? action.Target ?? string.Empty;
                if (ContainsSecretRawOrDecoded(q))
                {
                    return new SafetyRisk("Blocked file search containing a detected secret", "Blocked secret in file search", "[REDACTED_QUERY]", HardBlocked: true);
                }
                break;
            }

            case "web_search":
            {
                var q = action.Query ?? action.Text ?? action.Target ?? string.Empty;
                if (ContainsSecretRawOrDecoded(q))
                {
                    return new SafetyRisk("Blocked web_search query containing a detected secret", "Blocked secret in search", "[REDACTED_QUERY]", HardBlocked: true);
                }
                break;
            }

            case "ax_press":
            case "ocr_click":
            case "press":
            case "click":
            case "double_click":
            {
                string?[] rawCandidates = [targetElementTitle, action.Label, action.Target];
                // The same assistants as for Enter, also those only their address tells.
                bool isOwnPrompt = IsForAssistant(effectiveDisplayApp, effectiveProc, effectiveOutbound) &&
                                   (effectiveOutbound.IsOwnPromptToAssistant(
                                        effectiveDisplayApp, anySite: !IsMessagingContext(effectiveDisplayApp, effectiveProc, effectiveOutbound)) ||
                                    effectiveOutbound.RecentTypedText.Trim().Length > 0 &&
                                    effectiveOutbound.PassesOnWhatTheySaid(effectiveOutbound.Prompt, effectiveDisplayApp, effectiveProc));
                foreach (var c in rawCandidates)
                {
                    var trimmed = (c ?? string.Empty).Trim();
                    if (trimmed.Length == 0) continue;
                    var low = StripFormatChars(trimmed).ToLowerInvariant();
                    if ((effectiveOutbound.ConfirmSends || webTainted) && IsPostButton(low) &&
                        SendRiskIfMessaging(effectiveDisplayApp, effectiveProc, effectiveOutbound, webTainted,
                            isPost: !OutboundSendPolicy.IsGrokPage(effectiveOutbound.WindowTitle, effectiveOutbound.BrowserUrl)) is { } postRisk)
                    {
                        return postRisk;
                    }
                    bool matchedUnambiguous = UnambiguousDangerousUIPhrases.Any(p => ContainsWholePhrase(p, low));
                    bool matchedShort = trimmed.Length <= 36 && ShortButtonDangerousWords.Any(w => ContainsWholePhrase(w, low));
                    // A plain Send button after typing is about that message, wherever it is.
                    bool isReply = effectiveOutbound.SendButton.Length > 0 && (effectiveOutbound.ConfirmSends || webTainted) && IsReplyButton(low);
                    if (((matchedShort || isOwnPrompt) && !matchedUnambiguous && IsPlainSendButton(low) || isReply) && effectiveOutbound.RecentTypedText.Trim().Length > 0)
                    {
                        if (SendRiskIfMessaging(effectiveDisplayApp, effectiveProc, effectiveOutbound, webTainted, isAnywhere: true) is { } message)
                            return message;
                        continue;
                    }
                    if (matchedUnambiguous || matchedShort)
                    {
                        // A Send button after typing in a chat or mail app gets the same protection as Return/Ctrl+Enter
                        // (explicit confirmation with AutoProceedSeconds == null when web-tainted).
                        if (!matchedUnambiguous &&
                            (effectiveOutbound.ConfirmSends || webTainted) &&
                            trimmed.Length <= 36 &&
                            ContainsWholePhrase("send", low) &&
                            SendRiskIfMessaging(effectiveDisplayApp, effectiveProc, effectiveOutbound, webTainted) is { } sendClickRisk)
                        {
                            return sendClickRisk;
                        }
                        bool isGuardedSend = effectiveOutbound.ConfirmSends &&
                                             ContainsWholePhrase("send", low) &&
                                             IsMessagingContext(effectiveDisplayApp, effectiveProc, effectiveOutbound);
                        return new SafetyRisk(
                            webTainted
                                ? "Irreversible, privileged, or outbound UI action requested after web content"
                                : "Irreversible, privileged, or outbound UI action",
                            $"Click \"{Truncate(trimmed, 40)}\"",
                            trimmed,
                            AutoProceedSeconds: null,
                            IgnoresGlobalToggle: webTainted || isGuardedSend) { Control = trimmed };
                    }
                    // The button that sends a form on a website: see SubmitPolicy.
                    if (IsBrowserApp(effectiveDisplayApp) && !effectiveOutbound.UserAskedToSubmit &&
                        SubmitPolicy.IsFormSubmitButton(low, effectiveOutbound.WindowTitle) && !isOwnPrompt)
                    {
                        string site = TryNormalizeHttpUrl(effectiveOutbound.BrowserUrl.Trim(), out var page) && page is not null
                            ? $" on {CanonicalHost(page.Host)}"
                            : string.Empty;
                        return new SafetyRisk(
                            "Submits a form on a website",
                            $"Click \"{Truncate(trimmed, 40)}\"{site}",
                            trimmed,
                            AutoProceedSeconds: null,
                            IgnoresGlobalToggle: webTainted);
                    }
                }
                // Closing an app is no question, so this is: what was not saved is gone, and so is what still runs in a terminal.
                if (rawCandidates.FirstOrDefault(DialogConsequencePolicy.LosesWork)?.Trim() is { } loses && !DialogConsequencePolicy.CommandLosesWork(effectiveOutbound.UserCommand, loses))
                    return new SafetyRisk("What was not saved, or is still running, would be lost.", $"Click \"{Truncate(loses, 40)}\"", loses, IgnoresGlobalToggle: webTainted) { Control = loses };
                // "OK" and "Leave" say nothing about what they do; the dialog around them does. The name the app gives the button
                // comes first: a step labelled "OK" that lands on "Cancel" agrees to nothing.
                if (rawCandidates.FirstOrDefault(DialogConsequencePolicy.IsUnclear)?.Trim() is { } agrees &&
                    (DialogConsequencePolicy.IsUnclear(targetElementTitle) || !DialogConsequencePolicy.LeadsOut(targetElementTitle)) &&
                    DialogRisk(effectiveOutbound, agrees, $"Click \"{Truncate(agrees, 40)}\"", webTainted) is { } dialogRisk)
                {
                    return dialogRisk;
                }
                if (isRunBox)
                {
                    // With another app in front, what is known of a line is about that app.
                    string line = IsRunBox(frontmostApp, frontmostProcessOrBundle) ? LineIn(effectiveOutbound) : string.Empty;
                    if (RunBoxClickRisk(line, rawCandidates, effectiveApp, effectiveProc, effectiveOutbound, webTainted) is { } startedByClick) return startedByClick;
                }
                break;
            }

            case "ax_menu":
            {
                string?[] rawCandidates = [targetElementTitle, action.Target, action.Label];
                bool onlyQuits = QuitsApp(action) && !AppCloseRequest.NeedsYes(effectiveOutbound.UserCommand, effectiveApp, effectiveProc, effectiveApp, effectiveProc);
                foreach (var c in rawCandidates)
                {
                    var trimmed = (c ?? string.Empty).Trim();
                    if (trimmed.Length == 0) continue;
                    var low = StripFormatChars(trimmed).ToLowerInvariant();
                    bool matchedUnambiguous = UnambiguousDangerousUIPhrases.Any(p => ContainsWholePhrase(p, low));
                    bool matchedShort = trimmed.Length <= 48 && ShortButtonDangerousWords.Any(w => ContainsWholePhrase(w, low));
                    if (!matchedUnambiguous &&
                        (effectiveOutbound.ConfirmSends || webTainted) &&
                        ContainsWholePhrase("send", low) &&
                        SendRiskIfMessaging(effectiveDisplayApp, effectiveProc, effectiveOutbound, webTainted) is { } sendMenuRisk)
                    {
                        return sendMenuRisk;
                    }
                    if (matchedUnambiguous || matchedShort)
                    {
                        return new SafetyRisk("Potentially destructive or outbound menu item", $"Menu \"{Truncate(trimmed, 40)}\"", trimmed, IgnoresGlobalToggle: webTainted) { Control = LastItem(trimmed) };
                    }
                    if (webTainted && WebTaintDestructiveMenuWords.Any(w => !(onlyQuits && w is "quit" or "exit") && ContainsWholePhrase(w, low)))
                    {
                        return new SafetyRisk("Destructive or outbound menu command requested in web-tainted session", $"Menu \"{Truncate(trimmed, 40)}\"", trimmed, IgnoresGlobalToggle: true) { Control = LastItem(trimmed) };
                    }
                }
                break;
            }

            case "cdp_eval":
            {
                var raw = action.Script ?? string.Empty;
                var norm = NormalizeForInspection(raw);
                var pathSepNorm = NormalizePreservingPathBoundaries(raw);
                var rawLow = raw.ToLowerInvariant();
                if (MatchesHardBlockedCredential(norm, pathSepNorm, rawLow) || InspectEncodedCommand(raw).HardBlocked)
                {
                    return new SafetyRisk("Blocked browser script accessing credentials or Benson settings", "Blocked browser script", Truncate(raw, 100), HardBlocked: true);
                }
                bool isRiskyJs = RiskyJsTokens.Any(t => norm.Contains(t, StringComparison.Ordinal) || rawLow.Contains(t, StringComparison.Ordinal));
                if (webTainted || isRiskyJs)
                {
                    return new SafetyRisk(
                        isRiskyJs
                            ? "Browser script accesses cookies/storage, network, navigation, or submits data" + (webTainted ? " (web-tainted session)" : string.Empty)
                            : "Browser script requested in web-tainted session",
                        "Run browser script",
                        Truncate(raw, 100),
                        FullPayload: raw,
                        IgnoresGlobalToggle: webTainted);
                }
                break;
            }
        }

        return null;
    }

    public static bool TryNormalizeHttpUrl(string raw, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        foreach (char c in trimmed)
        {
            if (c <= 0x1F || c == 0x7F) return false;
        }

        string normalized;
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = trimmed;
        }
        else
        {
            if (trimmed.Contains("://", StringComparison.Ordinal))
                return false;

            int firstDelim = trimmed.IndexOfAny(['/', '?', '#', '\\']);
            int firstColon = trimmed.IndexOf(':');
            if (firstColon >= 0 && (firstDelim < 0 || firstColon < firstDelim))
            {
                string hostPart = trimmed[..firstColon];
                string portPart = firstDelim >= 0
                    ? trimmed[(firstColon + 1)..firstDelim]
                    : trimmed[(firstColon + 1)..];
                if (hostPart.Length == 0 || portPart.Length == 0 || portPart.Length > 5)
                    return false;
                if (DisallowedBareUrlSchemes.Contains(hostPart) ||
                    hostPart.StartsWith("ms-", StringComparison.OrdinalIgnoreCase))
                    return false;
                foreach (char c in hostPart)
                {
                    if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
                        return false;
                }
                foreach (char c in portPart)
                {
                    if (!char.IsAsciiDigit(c))
                        return false;
                }
                if (!int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
                    port < 1 || port > 65535)
                    return false;
            }

            normalized = $"https://{trimmed}";
        }

        int schemeSep = normalized.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep < 0) return false;
        int authStart = schemeSep + 3;
        int authEnd = normalized.IndexOfAny(['/', '?', '#', '\\'], authStart);
        string authority = authEnd >= 0 ? normalized[authStart..authEnd] : normalized[authStart..];
        if (authority.Length == 0 || authority.Contains('@'))
            return false;

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var parsed))
            return false;
        if (!parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(parsed.UserInfo) || string.IsNullOrEmpty(parsed.Host))
            return false;

        uri = parsed;
        return true;
    }

    public static bool ContainsSecretRawOrDecoded(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return false;
        if (PrivacyRedactor.ContainsSecret(raw)) return true;
        var current = raw;
        for (int pass = 0; pass < 3; pass++)
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(current);
            }
            catch (UriFormatException)
            {
                decoded = LenientPercentDecode(current);
            }
            if (string.Equals(decoded, current, StringComparison.Ordinal))
                break;
            if (PrivacyRedactor.ContainsSecret(decoded))
                return true;
            current = decoded;
        }
        return false;
    }

    private static int HexNibble(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        _ => -1
    };

    private static string LenientPercentDecode(string raw)
    {
        var bytes = Encoding.UTF8.GetBytes(raw);
        var output = new List<byte>(bytes.Length);
        int i = 0;
        while (i < bytes.Length)
        {
            if (bytes[i] == (byte)'%' && i + 2 < bytes.Length)
            {
                int hi = HexNibble(bytes[i + 1]);
                int lo = HexNibble(bytes[i + 2]);
                if (hi >= 0 && lo >= 0)
                {
                    output.Add((byte)((hi << 4) | lo));
                    i += 3;
                    continue;
                }
            }
            output.Add(bytes[i]);
            i++;
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    /// <summary>
    /// True for Return/Enter alone or with Ctrl or Cmd. Shift and Alt/Option variants insert a newline instead.
    /// </summary>
    public static bool IsSendKeyCombo(IReadOnlyList<string> keys)
    {
        if (keys is null || keys.Count == 0) return false;
        bool hasEnter = false;
        foreach (var raw in keys)
        {
            var k = NormalizeKeyToken(raw ?? string.Empty);
            if (k is "shift" or "⇧" or "alt" or "opt" or "option" or "⌥")
                return false;
            if (k is "return" or "enter")
            {
                hasEnter = true;
                continue;
            }
            if (k is not ("cmd" or "command" or "meta" or "⌘" or "ctrl" or "control" or "⌃"))
                return false;
        }
        return hasEnter;
    }

    /// <summary>
    /// True when <paramref name="action"/> presses the button that a dialog in front would take as its answer: Enter
    /// (also inside typed text), or Space on the focused button.
    /// </summary>
    public static bool AnswersDialog(ActionStep action)
    {
        if (IsSendKeyAction(action)) return true;
        if (action.Op is "type_text" or "replace_selection") return action.Text?.AsSpan().ContainsAny('\n', '\r') == true;
        return IsSpaceAction(action);
    }

    public static bool IsSpaceAction(ActionStep action) =>
        action.Op is "key" or "hotkey" &&
        KeysPressed(action) is [var only] &&
        string.Equals(only?.Trim(), "space", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The question for a plain yes to a dialog that announces something hard to take back, unless the user just asked
    /// for exactly that.
    /// </summary>
    private static SafetyRisk? DialogRisk(SafetyOutboundContext outbound, string button, string summary, bool webTainted)
    {
        if (outbound.Dialog is not { } dialog || DialogConsequencePolicy.AnnouncementIn(dialog.Text) is not { } announced) return null;
        // "Close" puts away a dialog about anything else.
        if (!announced.Acts.HasFlag(DialogAct.Lose) && DialogConsequencePolicy.Leaves(button) && !DialogConsequencePolicy.IsBareAssent(button)) return null;
        if (DialogConsequencePolicy.CommandAsksFor(announced, button, outbound.UserCommand, outbound.AnsweredQuestion, outbound.DialogWasThere)) return null;
        return new SafetyRisk(
            $"Agrees to a dialog that {announced.Consequence}",
            summary,
            Truncate(PrivacyRedactor.RedactText(announced.Sentence), 200),
            AutoProceedSeconds: null,
            IgnoresGlobalToggle: webTainted) { Control = button };
    }

    /// <summary>The item at the end of a menu's path: "File > Move to Trash" is "Move to Trash".</summary>
    private static string LastItem(string path) => path.Split('>', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? path;

    /// <param name="app">The one in front, for the shortcut that sends a letter only in a mail app.</param>
    public static bool IsSendKeyAction(ActionStep action, string? app = "") =>
        ShortcutByShortcut(action).Exists(s => s is { Op: "key" or "hotkey" } && KeyTokens(s) is var keys && (IsSendKeyCombo(keys) || SendsLetter(keys, app)));

    private static readonly string[] MailApps =
        ["mail", "hxmail", "hxoutlook", "microsoft outlook", "outlook", "olk", "spark", "superhuman", "thunderbird", "betterbird", "evolution", "geary", "kmail", "proton mail", "protonmail"];

    /// <summary>Enter alone begins a new line in a letter and sends nothing. It goes with Ctrl+Enter, Alt+S or its button.</summary>
    internal static bool IsMail(string? app, string? windowTitle = "", string? browserUrl = "")
    {
        string name = PrivacyAppPolicy.NormalizeProcessName(app);
        if (MailApps.Any(m => name.Equals(m, StringComparison.OrdinalIgnoreCase) || name.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase))) return true;
        if (!IsBrowserApp(app)) return false;
        if (TryNormalizeHttpUrl((browserUrl ?? string.Empty).Trim(), out var page) && page is not null)
            return CanonicalHost(page.Host) is var host && (host.StartsWith("mail.", StringComparison.Ordinal) || host.StartsWith("outlook.", StringComparison.Ordinal));
        string title = (windowTitle ?? string.Empty).ToLowerInvariant();
        return new[] { "gmail", "outlook", "proton mail", "yahoo mail", "icloud mail" }.Any(title.Contains);
    }

    /// <summary>Alt+S is "Send" in Outlook and in others like it.</summary>
    internal static bool SendsLetter(IReadOnlyList<string> keys, string? app) =>
        keys.Count == 2 && keys.Contains("s") && keys.Any(IsAltModifier) && !IsBrowserApp(app) && IsMail(app);

    /// <summary>"Ctrl+X Ctrl+S" as a step for each of its shortcuts, so that each is judged. The step itself when it presses only one.</summary>
    internal static List<ActionStep> ShortcutByShortcut(ActionStep action)
    {
        if (action.Op is not ("key" or "hotkey")) return [action];
        var shortcuts = InputChordParser.Shortcuts(KeysPressed(action));
        return shortcuts.Count > 1 ? [.. shortcuts.Select(static keys => new ActionStep { Op = "hotkey", Keys = keys })] : [action];
    }

    /// <summary>The keys of a key step, one by one and under one name each: "Ctrl+Enter" is "ctrl" and "enter".</summary>
    internal static List<string> KeyTokens(ActionStep action)
    {
        var tokens = new List<string>();
        foreach (var token in KeysPressed(action))
        {
            var t = (token ?? string.Empty).Trim();
            string[] parts = t.Contains('+') && t.Length > 1 ? t.Split('+', StringSplitOptions.RemoveEmptyEntries) : [t];
            tokens.AddRange(parts.Select(NormalizeKeyToken).Where(k => k.Length > 0));
        }
        return tokens;
    }

    /// <summary>What the step will really press: a "key" step only ever presses its one key, whatever else it lists.</summary>
    private static IReadOnlyList<string> KeysPressed(ActionStep action) =>
        action is { Op: "key", Key: { Length: > 0 } only } ? [only] : action.Keys ?? (action.Key is not null ? [action.Key] : []);

    /// <summary>Ctrl+V, Cmd+V or Shift+Insert: puts the clipboard where the keyboard is.</summary>
    internal static bool IsPasteAction(ActionStep action)
    {
        if (action.Op is not ("key" or "hotkey")) return false;
        var keys = KeyTokens(action);
        return (keys.Contains("v") && keys.Any(k => IsCtrlModifier(k) || IsWinModifier(k))) ||
               (keys.Contains("insert") && keys.Any(IsShiftModifier));
    }

    /// <summary>Selects or deletes all that stands in a field, or the line in a terminal: what is typed next takes its place.</summary>
    internal static bool EmptiesField(ActionStep action)
    {
        if (action.Op is not ("key" or "hotkey")) return false;
        var keys = KeyTokens(action);
        return keys.Count == 2 && keys.Any(k => IsCtrlModifier(k) || IsWinModifier(k)) && keys.Any(k => k is "a" or "u");
    }

    /// <summary>Alt+F4, Ctrl+Q or Cmd+Q, or "Quit" and "Exit" in the app's menu: the same as closing the app in front.</summary>
    internal static bool QuitsApp(ActionStep action)
    {
        if (action.Op == "ax_menu")
            return LastItem(action.Target ?? action.Label ?? string.Empty) is var item && item.ToLowerInvariant().Split(' ') is ["quit" or "exit", ..] && !DialogConsequencePolicy.LosesWork(item);
        if (action.Op is not ("key" or "hotkey")) return false;
        var keys = KeyTokens(action);
        return (keys.Contains("f4") && keys.Any(IsAltModifier)) || (keys.Contains("q") && keys.Any(k => IsWinModifier(k) || IsCtrlModifier(k)));
    }

    public static bool IsBrowserApp(string? app)
    {
        var norm = PrivacyAppPolicy.NormalizeProcessName(app);
        if (norm.Length == 0) return false;
        return BrowserApps.Contains(norm) || BrowserApps.Any(b => norm.StartsWith(b + " ", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Enter beside this button does what the button does: it sends a message or posts it. "Submit" sends a form, which
    /// <see cref="SubmitPolicy"/> knows about.
    /// </summary>
    public static bool SendsWhatIsTyped(string button)
    {
        string low = StripFormatChars(button).ToLowerInvariant();
        return IsPostButton(low) || IsReplyButton(low) || IsPlainSendButton(low) && (ContainsWholePhrase("send", low) || ContainsWholePhrase("reply", low));
    }

    public static bool IsMessagingContext(string? app, string? windowTitle, string? browserUrl = "")
    {
        var appNorm = PrivacyAppPolicy.NormalizeProcessName(app);
        if (appNorm.Length > 0 &&
            (MessagingApps.Contains(appNorm) || MessagingApps.Any(m => appNorm.StartsWith(m + " ", StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }
        if (!IsBrowserApp(app))
            return false;

        var titleLow = (windowTitle ?? string.Empty).ToLowerInvariant();
        if (MessagingWindowCues.Any(c => titleLow.Contains(c, StringComparison.Ordinal)))
            return true;

        var trimmedUrl = (browserUrl ?? string.Empty).Trim();
        if (trimmedUrl.Length > 0 && TryNormalizeHttpUrl(trimmedUrl, out var uri) && uri is not null)
        {
            var host = CanonicalHost(uri.Host);
            if (MessagingUrlHosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal)))
                return true;
            var hostAndPath = host + uri.AbsolutePath.ToLowerInvariant();
            if (MessagingUrlHostPaths.Any(p => hostAndPath.StartsWith(p, StringComparison.Ordinal)))
                return true;
        }
        return false;
    }

    /// <summary>By the name the app shows or by that of its program: the first can be translated, or anything else.</summary>
    private static bool IsMessagingContext(string app, string process, SafetyOutboundContext outbound) =>
        IsMessagingContext(app, outbound.WindowTitle, outbound.BrowserUrl) || IsMessagingContext(process, outbound.WindowTitle, outbound.BrowserUrl);

    /// <summary>
    /// An AI gets what is sent here. Everything else goes to people and waits for Allow or Deny each time, also what the user
    /// said to send. The address tells when it is known; without it a chat with the name of an assistant is one with a person.
    /// </summary>
    internal static bool IsForAssistant(string? app, string? process, SafetyOutboundContext outbound)
    {
        bool isChat = IsMessagingContext(app ?? string.Empty, process ?? string.Empty, outbound);
        return outbound.IsAssistant && !isChat ||
               (!isChat || outbound.BrowserUrl.Trim().Length > 0) && OutboundSendPolicy.IsAssistantDestination(app, outbound.WindowTitle, outbound.BrowserUrl);
    }

    /// <summary>
    /// A button whose whole job is to send what was typed: "Send", "Send message", "Submit", "Reply". Anything that also
    /// names money, deleting or accounts is not one.
    /// </summary>
    private static bool IsPlainSendButton(string lowLabel)
    {
        var words = SubmitPolicy.Words(lowLabel, keepDigits: false);
        return words.Count is > 0 and <= 4 &&
               words.Any(w => w is "send" or "submit" or "post" or "reply" or "ask") &&
               words.All(w => w is "send" or "submit" or "post" or "reply" or "ask" or "message" or "prompt" or "comment" or "now" or "it" or
                              "the" or "a" or "button" or "query");
    }

    /// <summary>"Post", "Post reply", "Tweet": publishes what was typed.</summary>
    internal static bool IsPostButton(string lowLabel)
    {
        var words = SubmitPolicy.Words(lowLabel, keepDigits: false);
        return words.Any(w => w is "post" or "tweet" or "publish") &&
               words.All(w => w is "post" or "tweet" or "publish" or "reply" or "comment" or "all" or "now" or "button" or "it");
    }

    /// <summary>"Reply", "Comment", "Reply all". It sends what stands in the field, and with nothing there it opens one.</summary>
    internal static bool IsReplyButton(string lowLabel)
    {
        var words = SubmitPolicy.Words(lowLabel, keepDigits: false);
        return words.Any(w => w is "reply" or "comment") && words.All(w => w is "reply" or "comment" or "all" or "now" or "button");
    }

    internal const string EveryMessageReason = "Every message needs your OK first.";

    /// <summary>The question about a typed message. Its key is the message and the place, however the button is called.</summary>
    private static SafetyRisk? SendRiskIfMessaging(string app, string process, SafetyOutboundContext outbound, bool webTainted, bool isPost = false, bool isAnywhere = false)
    {
        var typed = (outbound.RecentTypedText ?? string.Empty).Trim();
        bool isToPeople = isPost || IsMessagingContext(app, process, outbound);
        if (typed.Length == 0 || (!isToPeople && !isAnywhere && !OutboundSendPolicy.IsAssistantDestination(app, outbound.WindowTitle, outbound.BrowserUrl)))
            return null;
        bool isForAssistant = !isPost && IsForAssistant(app, process, outbound);
        bool isOwnPrompt = isForAssistant && (outbound.IsOwnPromptToAssistant(app, anySite: !isToPeople) || outbound.PassesOnWhatTheySaid(outbound.Prompt, app, process));
        if (isOwnPrompt && (!outbound.ConfirmSends || outbound.UserSaidSend || outbound.SaidToSendAtOnce)) return null;

        var whole = (outbound.Message ?? string.Empty).Trim();
        var message = whole.Length > 0 ? whole : typed;
        var title = PageTitle(outbound.WindowTitle ?? string.Empty, app);
        var place = title.Length == 0 ? app : $"{app}: {Truncate(title, 44)}";
        string reason = webTainted
            ? "Sending this message after viewing web or message content requires explicit confirmation."
            : "Sends this message. Confirm before sending.";
        var risk = Careful(new SafetyRisk(
            reason,
            $"{(isPost ? "Post" : "Send")} in {place}",
            message,
            FullPayload: typed,
            AutoProceedSeconds: null,
            IgnoresGlobalToggle: outbound.ConfirmSends || webTainted,
            Message: message), app, outbound, webTainted && !isOwnPrompt, isPost);
        if (risk.IsSensitive) return risk;
        // They read it and said to send it. What holds private details still has its card.
        if (isForAssistant && outbound.UserSaidSend) return null;
        // After someone else's words only the user's own go without a question, or those words could send a message for them.
        bool mayGoUnasked = isOwnPrompt || (!webTainted || OutboundSendPolicy.IsUsersRequest(outbound.Prompt, outbound.UserWords)) &&
                            !(isForAssistant && GivesRiskyOrder(outbound.Prompt, outbound.UserWords));
        return (isForAssistant ? risk : Sensitive(risk, EveryMessageReason)) with { SendsTo = mayGoUnasked ? SendPlace.Of(app, process, outbound.BrowserUrl.Trim().Length > 0 ? outbound.BrowserUrl : outbound.PlaceUrl) : null };
    }

    /// <summary>"Claude - Google Chrome" is Claude: an app can put its own name behind what its window shows, and a browser the profile's.</summary>
    internal static string PageTitle(string title, string app)
    {
        title = title.Replace("\u200B", string.Empty).Trim();
        int at = app.Length == 0 ? -1 : title.LastIndexOf(app, StringComparison.OrdinalIgnoreCase);
        if (at <= 0 || title.Length > at + app.Length && title[at + app.Length] != ' ') return title;
        string page = title[..at].TrimEnd();
        return page is [.., ' ', '-' or '\u2013' or '\u2014'] ? page[..^1].TrimEnd() : title;
    }

    /// <summary>An order in a prompt for an AI that cannot be taken back, when the user did not say so themselves.</summary>
    internal static bool GivesRiskyOrder(string prompt, string said)
    {
        if (NamesDangerousCommand(prompt)) return true;
        string norm = NormalizeForInspection(prompt), spoken = said.ToLowerInvariant();
        return DestructiveInPrompts.Concat(ShortButtonDangerousWords).Concat(UnambiguousDangerousUIPhrases).Concat(["publish", "deploy", "push", "buy", "pay"])
            .Any(phrase => ContainsWholePhrase(phrase, norm) && !ContainsWholePhrase(phrase, spoken));
    }

    /// <summary>
    /// Only a clear yes sends a message that cannot be taken back by its nature, holds something private that the user did not
    /// say, or comes after a page and nobody asked for it.
    /// </summary>
    private static SafetyRisk Careful(SafetyRisk risk, string app, SafetyOutboundContext outbound, bool webTainted, bool isPost)
    {
        if (HoldsPrivateDetails(risk.Message ?? string.Empty, outbound.UserWords))
            return Sensitive(risk, "It has private details in it, so have a look before it goes.");
        if (isPost) return Sensitive(risk, "Everyone can read it once it is posted.");
        return webTainted && !outbound.AskedToSend && !OutboundSendPolicy.CommandAsksToSend(outbound.UserCommand) && !OutboundSendPolicy.NamesApp(outbound.UserCommand, app)
            ? Sensitive(risk, "You didn\u2019t ask for a message to be sent.")
            : risk;
    }

    private static SafetyRisk Sensitive(SafetyRisk risk, string reason) => risk with { Reason = reason, IsSensitive = true };

    /// <summary>A key, a password, a card number, or a longer number (an account, a code) that the user did not say themselves.</summary>
    internal static bool HoldsPrivateDetails(string text, string said)
    {
        if (PrivacyRedactor.ContainsSecret(text)) return true;
        string spoken = string.Concat(said.Where(char.IsNumber)), number = string.Empty;
        // "4111 1111-1111" is one number. The end closes the last one.
        foreach (char c in text + "\n")
        {
            if (char.IsNumber(c)) number += c;
            else if (c is not (' ' or '-'))
            {
                if (number.Length >= 5 && !spoken.Contains(number, StringComparison.Ordinal)) return true;
                number = string.Empty;
            }
        }
        return false;
    }

    /// <summary>
    /// True when the canonical host (after stripping optional <c>www.</c>) has 3 or more DNS labels
    /// (for example <c>948271.evil.com</c>), which can smuggle short data via DNS labels.
    /// </summary>
    public static bool HasMultiLabelSubdomain(string? host)
    {
        var labels = CanonicalHost(host ?? string.Empty).Split('.', StringSplitOptions.RemoveEmptyEntries);
        return labels.Length >= 3;
    }

    /// <summary>The front page of a site, and nothing more in the address: it takes no words of the user's along.</summary>
    private static bool CarriesNothing(Uri uri) =>
        uri.AbsolutePath is "" or "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0 && uri.IsDefaultPort &&
        !HasMultiLabelSubdomain(uri.Host) && !HostLooksLikeEncodedData($"x.{uri.Host}.x");

    /// <summary>
    /// Stable comparison key for a URL: lowercased host (without leading www.), path without trailing slash, and query.
    /// </summary>
    public static string CanonicalUrlKey(Uri uri)
    {
        var host = CanonicalHost(uri.Host);
        var path = uri.AbsolutePath;
        while (path.Length > 1 && path.EndsWith('/'))
            path = path[..^1];
        if (path == "/")
            path = string.Empty;
        var query = string.IsNullOrEmpty(uri.Query) ? string.Empty : uri.Query;
        return $"{host}{path}{query}";
    }

    public static string? CanonicalUrlKey(string? raw) =>
        TryNormalizeHttpUrl(raw ?? string.Empty, out var uri) && uri is not null ? CanonicalUrlKey(uri) : null;

    /// <summary>
    /// True when a subdomain label looks like an encoded payload rather than a normal host name.
    /// </summary>
    public static bool HostLooksLikeEncodedData(string? host)
    {
        var labels = CanonicalHost(host ?? string.Empty).Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 3) return false;
        for (int i = 0; i < labels.Length - 2; i++)
        {
            var label = labels[i];
            if (label.Length >= 24) return true;
            if (label.Length < 12) continue;
            int digits = 0;
            int letters = 0;
            bool allHex = true;
            foreach (char c in label)
            {
                if (char.IsAsciiDigit(c)) digits++;
                else if (char.IsAsciiLetter(c)) letters++;
                if (!char.IsAsciiHexDigit(c)) allHex = false;
            }
            if (allHex && digits >= 2) return true;
            if (digits >= 4 && letters >= 4) return true;
        }
        return false;
    }

    /// <summary>The user's own command speaks of this file: by a word of its name, or by its kind ("the PDF").</summary>
    private static bool SpeaksOfFile(string fileName, string command)
    {
        var said = OutboundSendPolicy.Words(command);
        return OutboundSendPolicy.Words(Path.GetFileNameWithoutExtension(fileName)).Any(word => word.Length > 2 && said.Contains(word)) ||
               said.Contains(Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant());
    }

    /// <summary>
    /// Files are only made and moved in the user's own folders, and never over another one, so a move can be undone by
    /// moving it back. The trash is for deleting, so that asks.
    /// </summary>
    private static SafetyRisk? FileRisk(ActionStep action, bool webTainted)
    {
        string raw = (action.Path ?? action.Target ?? string.Empty).Trim();
        string? path = FileTools.NormalizedPath(raw);
        bool isMove = action.Op == "move_file";
        string? to = isMove ? FileTools.NormalizedPath(action.Destination) : null;
        if (path is null || (isMove && to is null))
            return new SafetyRisk($"Blocked {action.Op} without a valid absolute path", $"Blocked {action.Op}", Truncate(raw, 100), HardBlocked: true);

        bool shows = action.Op == "show_in_folder";
        foreach (string place in to is null ? new[] { path } : [path, to])
        {
            string? blocked = shows ? FileTools.ReadBlockReason(place) : FileTools.WriteBlockReason(place);
            if (blocked is null && MatchesHardBlockedCredential(NormalizeForInspection(place), NormalizePreservingPathBoundaries(place), place.ToLowerInvariant()))
                blocked = "Blocked: that location holds credentials, mail, browser data or app settings.";
            if (blocked is not null) return new SafetyRisk(blocked, $"Blocked {action.Op}", Truncate(place, 100), HardBlocked: true);
        }
        if (to is null || !IsInTrash(to)) return null;

        string name = path.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
        string preview = $"{path} -> {to}";
        return new SafetyRisk(
            webTainted ? "Moving a file to the trash was requested after web or message content" : "Moving a file to the trash deletes it.",
            $"Move {Truncate(name, 48)}",
            Truncate(preview, 160),
            FullPayload: preview,
            IgnoresGlobalToggle: webTainted);
    }

    /// <summary>The trash of a disk: "$Recycle.Bin" on Windows, ".Trash-1000" on Linux.</summary>
    private static bool IsInTrash(string path) => path.Replace('\\', '/').Split('/').Any(folder =>
        folder.StartsWith(".trash", StringComparison.OrdinalIgnoreCase) || folder.Equals("$recycle.bin", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether a risk must be shown to the user. Turning off the global confirmation toggle skips
    /// ordinary risks, but NEVER disables prompt-injection guards or <c>ConfirmSends</c> protection.
    /// </summary>
    public static bool ShouldAsk(SafetyRisk risk, bool confirmationsEnabled) =>
        !risk.HardBlocked && (confirmationsEnabled || risk.IgnoresGlobalToggle);

    private static string NormalizeKeyToken(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "lwin" or "rwin" => "win",
        "lctrl" or "rctrl" or "lcontrol" or "rcontrol" => "ctrl",
        "lalt" or "ralt" => "alt",
        "lshift" or "rshift" => "shift",
        var other => other
    };

    private static bool IsWinModifier(string k) => k is "cmd" or "command" or "meta" or "win" or "windows" or "super" or "⌘";
    private static bool IsCtrlModifier(string k) => k is "ctrl" or "control" or "⌃";
    private static bool IsAltModifier(string k) => k is "alt" or "opt" or "option" or "⌥";
    private static bool IsShiftModifier(string k) => k is "shift" or "⇧";

    private static string StripAsciiWhitespaceAndControlLower(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c <= 0x20 || c == 0x7F) continue;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static bool HostMatchesAllowed(string host, IReadOnlySet<string> allowedWebHosts) => RequestedSitePolicy.IsAllowed(host, allowedWebHosts);

    private static readonly Dictionary<string, string> SearchPages = new()
    {
        ["google.com"] = "/search", ["bing.com"] = "/search", ["search.brave.com"] = "/search", ["duckduckgo.com"] = "/"
    };

    /// <summary>What is looked for, when the address is a search engine's page of results and holds nothing besides. Such a
    /// search is the same as `web_search`. One that sends the visitor straight on to another site ("!") is none.</summary>
    internal static string? WordsLookedFor(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length > 0 || url.Fragment.Length > 1) return null;
        if (!SearchPages.TryGetValue(CanonicalHost(url.Host), out var page) || page != url.AbsolutePath) return null;
        string query = url.Query.TrimStart('?');
        if (!query.StartsWith("q=", StringComparison.Ordinal) || query.Contains('&')) return null;
        string words = Uri.UnescapeDataString(query[2..].Replace('+', ' ')).Trim();
        return words.Length == 0 || words.Contains('!') || words.StartsWith('\\') ? null : words;
    }

    internal static string CanonicalHost(string raw)
    {
        var low = (raw ?? string.Empty).Trim().ToLowerInvariant();
        return low.StartsWith("www.", StringComparison.Ordinal) ? low[4..] : low;
    }

    private static bool LooksLikeEncodedExfil(string text)
    {
        if (text.Length < 48) return false;
        foreach (var part in text.Split(['&', '=', '#'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length < 48) continue;
            if (!part.Contains('+') && !part.Contains("%20", StringComparison.OrdinalIgnoreCase) && !part.Contains(' '))
                return true;
        }
        return false;
    }

    public static bool ContainsWholePhrase(string phrase, string text)
    {
        if (phrase.Length == 0 || text.Length == 0) return false;
        int idx = 0;
        while ((idx = text.IndexOf(phrase, idx, StringComparison.Ordinal)) >= 0)
        {
            bool leftOk = idx == 0 || (!char.IsLetterOrDigit(text[idx - 1]));
            int end = idx + phrase.Length;
            bool rightOk = end >= text.Length || (!char.IsLetterOrDigit(text[end]));
            if (leftOk && rightOk) return true;
            idx = end;
        }
        return false;
    }

    internal static string StripFormatChars(string raw)
    {
        bool any = false;
        for (int i = 0; i < raw.Length; i++)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(raw[i]) == UnicodeCategory.Format)
            {
                any = true;
                break;
            }
        }
        if (!any) return raw;
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
                sb.Append(c);
        }
        return sb.ToString();
    }

    private static string CollapseSpaces(string stripped)
    {
        var sb = new StringBuilder(stripped.Length);
        bool inWs = true;
        foreach (char c in stripped)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inWs)
                {
                    sb.Append(' ');
                    inWs = true;
                }
            }
            else
            {
                sb.Append(c);
                inWs = false;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    private static string StripObfuscationKeepSlashes(string raw) =>
        StripFormatChars(raw)
            .Replace("¬\n", " ", StringComparison.Ordinal)
            .Replace("¬\r", " ", StringComparison.Ordinal)
            .Replace("^\r\n", "", StringComparison.Ordinal)
            .Replace("^\n", "", StringComparison.Ordinal)
            .Replace("\"", "", StringComparison.Ordinal)
            .Replace("'", "", StringComparison.Ordinal)
            .Replace("`", "", StringComparison.Ordinal)
            .Replace("^", "", StringComparison.Ordinal);

    public static string NormalizeForInspection(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var stripped = StripObfuscationKeepSlashes(raw)
            .Replace("\\", "", StringComparison.Ordinal)
            .ToLowerInvariant();
        return CollapseSpaces(stripped);
    }

    public static string NormalizePreservingPathBoundaries(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var stripped = StripObfuscationKeepSlashes(raw)
            .Replace("\\", " ", StringComparison.Ordinal)
            .Replace("/", " ", StringComparison.Ordinal)
            .ToLowerInvariant();
        return CollapseSpaces(stripped);
    }

    /// <summary>Two slashes in a row, whichever way each of them leans: Windows reads "/\server" as another computer too.</summary>
    private static bool HasUncOrDoubleSlash(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return false;
        string cleaned = StripObfuscationKeepSlashes(raw);
        for (int i = 1; i < cleaned.Length; i++)
            if (cleaned[i] is '/' or '\\' && cleaned[i - 1] is '/' or '\\') return true;
        return false;
    }

    private static (bool Detected, bool HardBlocked) InspectEncodedCommand(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return (false, false);
        var cleaned = StripObfuscationKeepSlashes(raw);
        var tokens = cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool detected = false;
        for (int i = 0; i < tokens.Length; i++)
        {
            var tok = tokens[i];
            string flagPart = tok;
            string? inlinePayload = null;
            int colonIdx = tok.IndexOf(':');
            if (colonIdx > 0)
            {
                flagPart = tok[..colonIdx];
                inlinePayload = tok[(colonIdx + 1)..];
            }

            var flagLow = flagPart.ToLowerInvariant();
            if (flagLow.StartsWith('/'))
                flagLow = "-" + flagLow[1..];
            bool isEncFlag = flagLow is "-enc" or "-ec" or "-encodedcommand" ||
                             (flagLow.Length >= 4 && flagLow.StartsWith("-enc", StringComparison.Ordinal) &&
                              "-encodedcommand".StartsWith(flagLow, StringComparison.Ordinal));
            if (!isEncFlag) continue;

            detected = true;
            var candidate = !string.IsNullOrEmpty(inlinePayload)
                ? inlinePayload
                : (i + 1 < tokens.Length ? tokens[i + 1] : null);
            if (!string.IsNullOrEmpty(candidate) && TryDecodeBase64Utf16Le(candidate, out var decoded))
            {
                var dNorm = NormalizeForInspection(decoded);
                var dPath = NormalizePreservingPathBoundaries(decoded);
                var dLow = decoded.ToLowerInvariant();
                if (MatchesHardBlockedCredential(dNorm, dPath, dLow))
                    return (true, true);
            }
        }
        return (detected, false);
    }

    private static bool TryDecodeBase64Utf16Le(string token, out string decoded)
    {
        decoded = string.Empty;
        var trimmed = token.Trim();
        if (trimmed.Length < 4 || trimmed.Length > 65536) return false;
        int mod = trimmed.Length % 4;
        if (mod == 1) return false;
        string padded = mod == 0 ? trimmed : trimmed + new string('=', 4 - mod);
        try
        {
            byte[] bytes = Convert.FromBase64String(padded);
            if (bytes.Length < 2 || (bytes.Length & 1) != 0) return false;
            decoded = Encoding.Unicode.GetString(bytes);
            return decoded.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool MatchesDangerousFindCommand(string text)
    {
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2) return false;
        for (int i = 0; i < tokens.Length - 1; i++)
        {
            var tok = tokens[i];
            if (tok == "find" || tok.EndsWith("/find", StringComparison.Ordinal))
            {
                var next = tokens[i + 1];
                if (next.StartsWith('/') || next.StartsWith('.') || next.StartsWith('~') || next.StartsWith('-'))
                    return true;
                for (int j = i + 1; j < tokens.Length; j++)
                {
                    if (tokens[j] is "-exec" or "-execdir" or "-delete") return true;
                }
            }
        }
        return false;
    }

    /// <summary>The folders where apps keep what is theirs are the same ones when a command names them by their variables.</summary>
    private static string AppFoldersWrittenOut(string low)
    {
        foreach (var (name, folder) in new[] { ("localappdata", "appdata/local"), ("appdata", "appdata/roaming") })
            foreach (string variable in new[] { $"%{name}%", $"${{env:{name}}}", $"$env:{name}" })
                low = low.Replace(variable, folder, StringComparison.Ordinal);
        return low;
    }

    private static bool MatchesHardBlockedCredential(string norm, string pathSepNorm, string rawLow)
    {
        var rawSlashLow = rawLow.Replace('\\', '/');
        var writtenOut = StripObfuscationKeepSlashes(AppFoldersWrittenOut(rawSlashLow));
        return HardBlockedCredentialPatterns.Any(p =>
            writtenOut.Contains(p, StringComparison.Ordinal) ||
            norm.Contains(p, StringComparison.Ordinal) ||
            pathSepNorm.Contains(p, StringComparison.Ordinal) ||
            rawLow.Contains(p, StringComparison.Ordinal) ||
            rawSlashLow.Contains(p, StringComparison.Ordinal));
    }

    private static bool MatchesDangerousShellPattern(string norm, string pathSepNorm, string rawLow) =>
        HoldsDangerousWords(norm, pathSepNorm, rawLow) ||
        MatchesDangerousFindCommand(norm) ||
        MatchesDangerousFindCommand(pathSepNorm) ||
        MatchesDangerousFindCommand(rawLow);

    private static bool HoldsDangerousWords(string norm, string pathSepNorm, string rawLow) =>
        Holds(DangerousShellSubstringPatterns, DangerousShellWordPatterns, norm, pathSepNorm, rawLow);

    /// <summary>Whether one of the readings has one of these signs anywhere, or one of these words as a whole.</summary>
    private static bool Holds(string[] signs, string[] words, params string[] readings) =>
        readings.Any(r => signs.Any(s => r.Contains(s, StringComparison.Ordinal)) || words.Any(w => ContainsWholePhrase(w, r)));

    internal static bool HoldsDangerousWords(string text) =>
        HoldsDangerousWords(NormalizeForInspection(text), NormalizePreservingPathBoundaries(text), text.ToLowerInvariant());

    /// <summary>A terminal or a script editor, by the app's or the program's name.</summary>
    internal static bool IsTerminalOrScriptingApp(string? app, string? process) =>
        TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(app ?? string.Empty)) ||
        TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(process ?? string.Empty));

    /// <summary>A place where Enter starts what is typed, though it is no terminal.</summary>
    internal static bool IsRunBox(string? app, string? process) =>
        RunBoxes.Contains(PrivacyAppPolicy.NormalizeProcessName(app)) || RunBoxes.Contains(PrivacyAppPolicy.NormalizeProcessName(process));

    /// <summary>Enter by itself or with other keys: in the Run box Ctrl+Shift+Enter starts the line with all rights.</summary>
    internal static bool PressesEnter(ActionStep action) =>
        action.Op is "key" or "hotkey" && KeyTokens(action).Any(k => k is "return" or "enter");

    /// <summary>
    /// Whether a step may start something there, so that somebody has to look what stands in the field and what is clicked:
    /// Enter, "OK" in the Run box, a result in the Start menu. A click in a folder or on the taskbar does not.
    /// </summary>
    /// <param name="names">What is known of the thing that is clicked.</param>
    internal static bool MayStartThere(ActionStep step, string? app, string? process, params ReadOnlySpan<string?> names)
    {
        if (!IsRunBox(app, process)) return false;
        if (PressesEnter(step)) return true;
        if (step.Op is not ("ax_press" or "ocr_click" or "press" or "click" or "double_click")) return false;
        if (!IsOneOf(Folders, app, process)) return true;
        foreach (string? name in names)
            if (DialogConsequencePolicy.IsBareAssent(name)) return true;
        return false;
    }

    /// <summary>A terminal, the Start menu or a run box: typing is what they are for, wherever in them the keyboard is.</summary>
    internal static bool TakesTextWithoutAField(string? app, string? process) => IsOneOf(TerminalApps, app, process) || IsOneOf(RunBoxes, app, process);

    private static bool IsOneOf(HashSet<string> names, string? app, string? process) =>
        names.Contains(PrivacyAppPolicy.NormalizeProcessName(app)) || names.Contains(PrivacyAppPolicy.NormalizeProcessName(process));

    /// <summary>What waits in a run box. The field itself knows that best, whoever put it there.</summary>
    private static string LineIn(SafetyOutboundContext outbound) =>
        outbound.Message.Trim() is { Length: > 0 } shown ? shown : outbound.TypedTextWent ? string.Empty : outbound.RecentTypedText.Trim();

    /// <summary>
    /// What a run box is about to start after web content. The user's own words need no question, and neither does the name
    /// of an app they spoke of. As in a shell, what could do harm is a question whoever said it, and no yes gives out keys
    /// or passwords.
    /// </summary>
    private static SafetyRisk? RunBoxRisk(string line, string app, string said, bool webTainted)
    {
        string text = line.Trim(), label = $"{app} input";
        if (CredentialRisk(text, label) is { } secret) return secret;
        if (!webTainted) return null;
        if (text.Length == 0) return new SafetyRisk($"Pasting or executing inside {app} after web content", $"Press enter in {app}", "enter", IgnoresGlobalToggle: true);
        // Nobody has seen what stands for a paste that could not be read.
        if (!text.Contains(UnsentText.Pasted, StringComparison.Ordinal))
        {
            if (IsAppTheySpokeOf(text, said)) return null;
            if (OutboundSendPolicy.TextIsUserDictation(text, said) && EvaluateShellLikeText(text, label, webTainted: false, requireReadOnlyAllowlist: false) is null) return null;
        }
        return new SafetyRisk($"Pasting or executing inside {app} after web content", $"Run {label}: {Truncate(text, 60)}", text, IgnoresGlobalToggle: true);
    }

    /// <summary>
    /// The same for a click. "OK" starts the line, and a result starts what it is called. What the model calls a result does
    /// not count: a page may have told it what to say.
    /// </summary>
    /// <param name="names">The app's name for what is clicked, and then the model's.</param>
    private static SafetyRisk? RunBoxClickRisk(string line, string?[] names, string app, string process, SafetyOutboundContext outbound, bool webTainted)
    {
        string shownApp = app.Length == 0 ? process : app;
        var clicked = outbound.Clicked ?? new ClickedThing(names[0] ?? string.Empty);
        string name = clicked.Name.Trim();
        // The Run box is one of Explorer's windows. The others have no results, so there any sign of an "OK" counts.
        bool isFolder = IsOneOf(Folders, app, process);
        if (DialogConsequencePolicy.IsBareAssent(name) || isFolder && names.Any(DialogConsequencePolicy.IsBareAssent))
            return line.Length == 0 ? null : RunBoxRisk(line, shownApp, outbound.UserWords, webTainted);
        // "Back" and "Close" start nothing. "Back up everything" does.
        if (isFolder || clicked.IsField || !name.Contains(' ') && DialogConsequencePolicy.LeadsOut(name)) return null;
        // With no line there, a click on the panel is only a click on the panel.
        if (line.Length == 0 && IsOneOf(Desktops, app, process)) return null;
        // Windows says "Calculator, App, Press right to switch preview". A file can have a comma in its name too.
        int comma = name.IndexOf(',');
        if (comma > 0 && !name[comma..].Contains('.')) name = name[..comma].TrimEnd();
        return RunBoxRisk(name, shownApp, outbound.UserWords, webTainted) switch
        {
            null => null,
            { HardBlocked: true } blocked => blocked,
            _ => new SafetyRisk($"Starting something from {shownApp} after web content", name.Length == 0 ? $"Click in {shownApp}" : $"Click \"{Truncate(name, 40)}\"", name, IgnoresGlobalToggle: true)
        };
    }

    /// <summary>"calc" for "open the calculator". The name alone: with a path or an option it is a command.</summary>
    private static bool IsAppTheySpokeOf(string text, string said)
    {
        if (!text.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '+')) return false;
        string name = PrivacyAppPolicy.NormalizeProcessName(text);
        // Opening a terminal is no question. "reboot" is no app.
        return AppCloseRequest.HoldsWholeName(said, BrowserUrlHelpers.CanonicalAppName(name)) && (IsTerminalApp(name, null) || !CouldDoHarm(name));
    }

    internal static bool IsTerminalApp(string? app, string? process = null) =>
        TerminalApps.Contains(PrivacyAppPolicy.NormalizeProcessName(app)) || TerminalApps.Contains(PrivacyAppPolicy.NormalizeProcessName(process));

    /// <summary>
    /// What is typed into a terminal. A line break there is Enter, and on its own it runs what stands there already. In a
    /// shell the text is a command, for an AI agent it is a message, and at a language prompt it is code.
    /// </summary>
    /// <param name="isOwn">Whether a text is the user's own words, for a terminal they named.</param>
    private static SafetyRisk? TerminalInputRisk(string text, string app, TerminalProgram? program, SafetyOutboundContext outbound, bool webTainted, Func<string, bool> isOwn)
    {
        string trimmed = text.Trim();
        bool isSent = HasLineBreak(text);
        var enter = new SafetyRisk(webTainted ? $"Pasting or executing inside {app} after web content" : "This runs what is typed there.", $"Press enter in {app}", "enter", IgnoresGlobalToggle: webTainted);
        switch (program)
        {
            case { Kind: TerminalProgramKind.Assistant } agent:
                if (CredentialRisk(trimmed, $"{app} input") is { } secret) return secret;
                // Typed words wait there until Enter, which is when Benson asks. A line break sends them, and what waits there too.
                if (!isSent) return null;
                string waiting = outbound.TypedTextWent ? string.Empty : outbound.RecentTypedText, prompt = $"{waiting}\n{trimmed}".Trim();
                if (prompt.Length == 0) return webTainted ? enter : null;
                return PromptRisk(prompt, app, agent, outbound, webTainted, isOwn(prompt));

            case { Kind: TerminalProgramKind.Interpreter } language:
                if (trimmed.Length == 0) return isSent && webTainted ? enter : null;
                if (CredentialRisk(trimmed, $"{app} input") is { } hidden) return hidden;
                string what = $"{(isSent ? language.Sending(app) : $"Type into {language.Name}")}: {Truncate(trimmed, 60)}";
                if (webTainted && (isSent || !isOwn(text)))
                    return new SafetyRisk($"Typing into {language.Name} after web or message content requires confirmation (prompt-injection guard)", what, trimmed, IgnoresGlobalToggle: true);
                return CouldDoHarm(trimmed) ? new SafetyRisk($"Potentially destructive or privileged request typed into {language.Name}", what, trimmed) : null;

            default:
                // "claude" opens it, no more.
                if (program is not null && TerminalInputPolicy.OnlyStartsProgram(text)) return null;
                if (trimmed.Length == 0) return isSent ? enter : null;
                // The user saw this line on the card that opened the terminal. What could do harm is asked about by itself.
                if (outbound.TypesAllowedText && !CouldDoHarm(trimmed) && CredentialRisk(trimmed, $"{app} input") is null) return null;
                // What could do harm there is a question whoever said it.
                return EvaluateShellLikeText(text, $"{app} input", webTainted && (isSent || !isOwn(text)), requireReadOnlyAllowlist: false);
        }
    }

    /// <summary>
    /// The question about a prompt that goes to an AI agent in a terminal: a message like any other, and the agent can act on
    /// it. Only a clear yes sends one with a command that deletes or needs special rights.
    /// </summary>
    /// <param name="isOwn">The user's own words, or what they asked to have passed on.</param>
    private static SafetyRisk? PromptRisk(string text, string app, TerminalProgram agent, SafetyOutboundContext outbound, bool webTainted, bool isOwn)
    {
        string prompt = text.Trim();
        if (prompt.Length == 0) return null;
        bool isHarmless = isOwn || !webTainted && !NamesDangerousCommand(prompt);
        if (isHarmless && (!outbound.ConfirmSends || outbound.UserSaidSend || isOwn && outbound.SaidToSendAtOnce || IsForTheProgram(prompt))) return null;
        var risk = new SafetyRisk("Sends this to an assistant that can act on your computer.", agent.Sending(app, TerminalInputPolicy.Folder(outbound.WindowTitle)), prompt, IgnoresGlobalToggle: outbound.ConfirmSends || webTainted, Message: prompt);
        if (Holds(PipesIntoAShell, DestructiveInPrompts, NormalizeForInspection(prompt)) || HoldsWindowsCommand(prompt))
            return Sensitive(risk, "It asks for something that could change or delete things on your computer.");
        // The user may have named the agent, or the terminal it runs in.
        var careful = Careful(risk, OutboundSendPolicy.NamesApp(outbound.UserCommand, agent.Name) ? agent.Name : app, outbound, webTainted && !isOwn, isPost: false);
        return isHarmless && !careful.IsSensitive ? careful with { SendsTo = SendPlace.Of(agent) } : careful;
    }

    /// <summary>An answer to the agent's own menu ("1", "y") or a command of its own ("/clear"), and no message.</summary>
    private static bool IsForTheProgram(string prompt) => prompt.Length == 1 || prompt[0] == '/' && !prompt.Any(char.IsWhiteSpace) && prompt.IndexOf('/', 1) < 0;

    private static bool NamesDangerousCommand(string prompt)
    {
        string norm = NormalizeForInspection(prompt), low = prompt.ToLowerInvariant();
        return Holds(CommandSignsInPrompts, CommandsInPrompts, norm, low) || MatchesDangerousFindCommand(norm) || MatchesDangerousFindCommand(low) || HoldsWindowsCommand(prompt);
    }

    private static bool HoldsWindowsCommand(string prompt)
    {
        string norm = NormalizeForInspection(prompt);
        return WindowsCommandsInPrompts.Any(command => command.IsMatch(prompt) || command.IsMatch(norm));
    }

    /// <summary>It names something that deletes, needs special rights or carries data away, or hides what it does.</summary>
    internal static bool CouldDoHarm(string trimmed) =>
        MatchesDangerousShellPattern(NormalizeForInspection(trimmed), NormalizePreservingPathBoundaries(trimmed), trimmed.ToLowerInvariant()) ||
        HasUncOrDoubleSlash(trimmed) || InspectEncodedCommand(trimmed).Detected;

    /// <summary>What no yes allows: credentials and Benson's own settings, also in an encoded command.</summary>
    private static SafetyRisk? CredentialRisk(string trimmed, string sourceLabel)
    {
        if (MatchesHardBlockedCredential(NormalizeForInspection(trimmed), NormalizePreservingPathBoundaries(trimmed), trimmed.ToLowerInvariant()))
            return new SafetyRisk("Blocked access to credentials, SSH keys, or Benson security settings", $"Blocked {sourceLabel}: {Truncate(trimmed, 50)}", trimmed, HardBlocked: true);
        return InspectEncodedCommand(trimmed).HardBlocked
            ? new SafetyRisk("Blocked encoded command accessing credentials, SSH keys, or Benson security settings", $"Blocked {sourceLabel}: {Truncate(trimmed, 50)}", trimmed, HardBlocked: true)
            : null;
    }

    private static bool HasLineBreak(string text) => text.AsSpan().IndexOfAny('\n', '\r') >= 0;

    private static SafetyRisk? EvaluateShellLikeText(string cmd, string sourceLabel, bool webTainted, bool requireReadOnlyAllowlist = true)
    {
        var trimmed = (cmd ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        var norm = NormalizeForInspection(trimmed);
        var pathSepNorm = NormalizePreservingPathBoundaries(trimmed);
        var rawLow = trimmed.ToLowerInvariant();

        if (CredentialRisk(trimmed, sourceLabel) is { } blocked) return blocked;
        if (webTainted)
        {
            return new SafetyRisk("Command requested in web-tainted session (prompt-injection guard)", $"Run {sourceLabel}: {Truncate(trimmed, 60)}", trimmed, IgnoresGlobalToggle: true);
        }
        if (InspectEncodedCommand(trimmed).Detected)
        {
            return new SafetyRisk($"Encoded shell command in {sourceLabel} requires confirmation", $"Run {sourceLabel}: {Truncate(trimmed, 60)}", trimmed);
        }
        if (MatchesDangerousShellPattern(norm, pathSepNorm, rawLow) || HasUncOrDoubleSlash(trimmed))
        {
            return new SafetyRisk($"Potentially destructive, privileged, or data-exfiltrating {sourceLabel}", $"Run {sourceLabel}: {Truncate(trimmed, 60)}", trimmed);
        }
        // Typed into a terminal, a line break at the very end runs the line.
        if (trimmed.IndexOfAny(['|', ';', '&', '>', '<', '$', '`', '%', '[', ']', '\n', '\r']) >= 0 || (!requireReadOnlyAllowlist && HasLineBreak(cmd!)))
        {
            return new SafetyRisk($"Shell metacharacters in {sourceLabel} require confirmation", $"Run {sourceLabel}: {Truncate(trimmed, 60)}", trimmed);
        }
        if (requireReadOnlyAllowlist)
        {
            // PowerShell runs what stands in parentheses or braces, whatever command is in front of them.
            bool hasExtraMeta = trimmed.IndexOfAny(['\n', '\r', '*', '?', '(', '{']) >= 0 || (OperatingSystem.IsWindows() && trimmed.Contains('^'));
            int spaceIdx = norm.IndexOf(' ');
            var firstToken = spaceIdx >= 0 ? norm[..spaceIdx] : norm;
            if (hasExtraMeta || !RunsSilently(firstToken, OperatingSystem.IsWindows()))
            {
                return new SafetyRisk($"Non-read-only {sourceLabel} command requires confirmation", $"Run {sourceLabel}: {Truncate(trimmed, 60)}", trimmed);
            }
        }
        return null;
    }

    /// <summary>Without it the model says that nobody was asked.</summary>
    public const string SaidYesDetail = " (Benson's card asked first, and the user said yes)";

    private int _yeses;

    /// <summary>How often the user said yes on a card.</summary>
    public int Yeses => Volatile.Read(ref _yeses);

    private string? _ownQuestion;

    /// <summary>What Benson asks about the message that goes out next. The card that shows it takes it.</summary>
    public string? OwnQuestion
    {
        get => Volatile.Read(ref _ownQuestion);
        set => Volatile.Write(ref _ownQuestion, value);
    }

    public async Task<bool> RequestVerbalConfirmationAsync(
        SafetyRisk risk,
        bool requireVoiceConfirmation,
        Action<PendingConfirmation?> setPending,
        Action<JarvisPhase> setPhase,
        Action resetSttForConfirmation,
        Action playConfirmCue,
        Action<string> speakPrompt,
        Action stopTts,
        Action<string> log,
        TimeSpan? timeout = null,
        string? spokenPrompt = null)
    {
        if (risk.HardBlocked) return false;
        if (!ShouldAsk(risk, requireVoiceConfirmation)) return true;
        if (risk.PageRead is { } read && IsAllowed(read))
        {
            log($"SafetyGate: reads the page you allowed ({risk.Summary})");
            return true;
        }
        var pending = new PendingConfirmation(
            risk.Summary,
            risk.Reason,
            // The gate shortens what it logs. The card shows all of it.
            risk.Message ?? (risk.FullPayload is { } full && full.StartsWith(risk.Preview, StringComparison.Ordinal) ? full : risk.Preview),
            risk.Message is null ? risk.TargetRect : null,
            AutoProceedSeconds: null,
            IsMessage: risk.Message is not null,
            Purpose: risk.Purpose,
            Question: risk.Message is null ? null : Interlocked.Exchange(ref _ownQuestion, null),
            IsSensitive: risk.IsSensitive,
            Plain: risk.Plain,
            Leaves: DialogConsequencePolicy.Leaves(risk.Control) || DialogConsequencePolicy.LosesWork(risk.Control) ? risk.Control : null,
            Stays: risk.Stays,
            SendsTo: risk.SendsTo) { Goes = risk.Goes, IsMinor = risk.IsMinor, OnlyOpens = risk is { Message: null, HardBlocked: false } and ({ Site: not null } or { PageRead: not null }) };
        if (risk.Message is { } sending && TakeAgreement(sending, risk.Summary, risk.IsSensitive))
        {
            log("SafetyGate: sending the message you agreed to");
            AgreedInWords?.Invoke(pending);
            return true;
        }

        resetSttForConfirmation();
        // Never auto-confirm on a timer. Production calls (timeout == null) wait until the user allows or denies.
        TaskCompletionSource<bool> tcs;
        CancellationTokenSource timeoutCts;
        TaskCompletionSource<bool>? replacedTcs;
        CancellationTokenSource? replacedCts;
        lock (_lock)
        {
            replacedCts = _timeoutCts;
            replacedTcs = _confirmationTcs;
            _activeSetPending = setPending;
            _pendingRisk = risk;
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _confirmationTcs = tcs;
            timeoutCts = timeout.HasValue ? new CancellationTokenSource(timeout.Value) : new CancellationTokenSource();
            _timeoutCts = timeoutCts;
        }
        try { replacedCts?.Cancel(); } catch (ObjectDisposedException) { }
        replacedTcs?.TrySetResult(false);

        setPhase(JarvisPhase.Confirming);
        setPending(pending);
        playConfirmCue();
        speakPrompt(spokenPrompt ?? ConfirmCopy.For(pending).Spoken);

        bool approved;
        using (timeoutCts.Token.Register(() => ResolveIfCurrent(tcs, approved: false, setPending, stopTts)))
        {
            approved = await tcs.Task.ConfigureAwait(false);
        }

        bool shouldClearPending = false;
        lock (_lock)
        {
            if (ReferenceEquals(_confirmationTcs, tcs))
            {
                _confirmationTcs = null;
                _activeSetPending = null;
                _pendingRisk = null;
                shouldClearPending = true;
            }
            if (ReferenceEquals(_timeoutCts, timeoutCts)) _timeoutCts = null;
        }
        if (shouldClearPending) setPending(null);
        if (approved) Interlocked.Increment(ref _yeses);
        if (approved && risk.PageRead is { } allowed) lock (_lock) _allowedRead.Add(allowed);
        timeoutCts.Dispose();
        return approved;
    }

    /// <summary>What the user said no to last.</summary>
    private SafetyRisk? _turnedDown;

    /// <summary>Whether the user said no to this. Its card can also just go, because another one took its place or something else came first.</summary>
    internal bool IsTurnedDown(SafetyRisk risk)
    {
        lock (_lock) return ReferenceEquals(_turnedDown, risk);
    }

    /// <summary>Nothing waits for this answer any more: its card goes, when it is the one that is open.</summary>
    internal void TakeBack(SafetyRisk risk, Action<PendingConfirmation?>? setPending = null, Action? stopTts = null)
    {
        TaskCompletionSource<bool>? asked;
        lock (_lock) asked = ReferenceEquals(_pendingRisk, risk) ? _confirmationTcs : null;
        if (asked is not null) ResolveIfCurrent(asked, approved: false, setPending, stopTts);
    }

    private void ResolveIfCurrent(
        TaskCompletionSource<bool> expectedTcs,
        bool approved,
        Action<PendingConfirmation?>? setPending = null,
        Action? stopTts = null)
    {
        CancellationTokenSource? oldCts;
        Action<PendingConfirmation?>? clearPending;
        lock (_lock)
        {
            if (!ReferenceEquals(_confirmationTcs, expectedTcs))
                return;
            oldCts = _timeoutCts;
            _timeoutCts = null;
            clearPending = setPending ?? _activeSetPending;
            _activeSetPending = null;
            _confirmationTcs = null;
            _pendingRisk = null;
        }
        try { oldCts?.Cancel(); } catch (ObjectDisposedException) { }
        stopTts?.Invoke();
        clearPending?.Invoke(null);
        expectedTcs.TrySetResult(approved);
    }

    /// <summary>
    /// The user said something about the message instead of yes or no. It is not sent; the model hears what was said, and
    /// may send exactly this message without a second question when <paramref name="mayMeanYes"/>. Only a clear yes sends a
    /// sensitive one.
    /// </summary>
    public void AnswerMessage(bool mayMeanYes, Action<PendingConfirmation?>? setPending = null, Action? stopTts = null)
    {
        lock (_lock)
        {
            _agreedMessage = mayMeanYes && _pendingRisk is { IsSensitive: false, Message: { } message } risk
                ? (message, risk.Summary, Clock.GetTimestamp(), null)
                : null;
        }
        ResolveConfirmation(false, setPending, stopTts);
    }

    /// <summary>
    /// The user changed the message on its card and sent that. What is typed there now does not go. Exactly these words need no
    /// second question, in the same place.
    /// </summary>
    public void AnswerEdited(string text, Action<PendingConfirmation?>? setPending = null, Action? stopTts = null)
    {
        lock (_lock)
        {
            if (_pendingRisk is not { Message: not null } risk) return;
            _agreedMessage = (text, risk.Summary, Clock.GetTimestamp(), new Edited(risk.IsSensitive));
        }
        ResolveConfirmation(false, setPending, stopTts);
    }

    /// <summary>The user said yes to this message, but it could not go right then.</summary>
    public void Agree(SafetyRisk risk)
    {
        if (risk.Message is not { } message) return;
        lock (_lock) _agreedMessage = (message, risk.Summary, Clock.GetTimestamp(), null);
    }

    /// <summary>The user said something else since, or stopped: every message is asked about again.</summary>
    public void ForgetAgreement()
    {
        OwnQuestion = null;
        lock (_lock) (_agreedMessage, _allowedChoice) = (null, null);
    }

    /// <summary>A new task, or the user stopped: every page is asked about again.</summary>
    internal void ForgetPages()
    {
        lock (_lock) _allowedRead = new PageRead();
    }

    private bool IsAllowed(PageRead read)
    {
        lock (_lock)
        {
            if (!read.IsCoveredBy(_allowedRead)) return false;
            _allowedRead.Add(read);
            return true;
        }
    }

    /// <summary>A yes to a button or menu item. Only for one outside a dialog: a yes inside one has answered it.</summary>
    internal void Allowed(AllowedChoice choice)
    {
        lock (_lock) _allowedChoice = (choice, Clock.GetTimestamp());
    }

    /// <summary>A step changed something: only the very next one can be the app's question about what was allowed.</summary>
    internal void NoteStep()
    {
        lock (_lock)
            if (_allowedChoice is { } allowed) _allowedChoice = (allowed.Choice with { Steps = allowed.Choice.Steps + 1 }, allowed.At);
    }

    /// <summary>What the user allowed last and how long ago, for the next question alone.</summary>
    internal (AllowedChoice Choice, TimeSpan Since)? TakeAllowedChoice()
    {
        lock (_lock)
        {
            var allowed = _allowedChoice;
            _allowedChoice = null;
            return allowed is { } a ? (a.Choice, Clock.GetElapsedTime(a.At)) : null;
        }
    }

    private bool TakeAgreement(string message, string place, bool isSensitive)
    {
        lock (_lock)
        {
            var agreed = _agreedMessage;
            _agreedMessage = null;
            // What the user wrote on the card themselves was not judged then. Only now it may turn out to be sensitive, and then
            // it has its own question.
            return agreed is { } a && (a.Edited is { } edited ? MessageDraft.IsSame(a.Text, message) && (!isSensitive || edited.WasSensitive) : a.Text == message) && a.Place == place && Clock.GetElapsedTime(a.At) < AgreementLifetime;
        }
    }

    /// <summary>For the log. What was said at a card stands there too, and without this line a no could have come from anywhere.</summary>
    public const string TurnedDownWithClick = "SafetyGate: turned down with a click";

    /// <summary>The user's own yes or no, which the card shows. When a question ends in another way, its card just goes.</summary>
    public void Answer(bool approved, Action<PendingConfirmation?>? setPending = null, Action? stopTts = null)
    {
        bool isAsking;
        lock (_lock)
        {
            isAsking = _confirmationTcs is not null;
            if (isAsking && !approved) _turnedDown = _pendingRisk;
        }
        if (isAsking && !approved) SaidNo?.Invoke();
        ResolveConfirmation(approved, setPending, stopTts);
    }

    public void ResolveConfirmation(bool approved, Action<PendingConfirmation?>? setPending = null, Action? stopTts = null)
    {
        // A yes while the message is being changed is about the new words, not about what is typed there.
        if (Draft is { Words: { } written } draft)
        {
            string? typed;
            bool isAsking;
            lock (_lock) (typed, isAsking) = (_pendingRisk?.Message, _confirmationTcs is not null);
            if (isAsking)
            {
                string words = written.Trim();
                // Emptied: there is nothing to send, and the old words are not wanted either.
                if (approved && words.Length == 0) return;
                draft.Words = null;
                if (approved && typed is not null && words.ReplaceLineEndings("\n") != typed.Trim().ReplaceLineEndings("\n"))
                {
                    if (TakesEdited?.Invoke(words) != true) ResolveConfirmation(false, setPending, stopTts);
                    return;
                }
            }
        }
        TaskCompletionSource<bool>? tcs;
        CancellationTokenSource? oldCts;
        Action<PendingConfirmation?>? clearPending;
        lock (_lock)
        {
            tcs = _confirmationTcs;
            if (tcs is null)
                return;
            oldCts = _timeoutCts;
            _timeoutCts = null;
            clearPending = setPending ?? _activeSetPending;
            _activeSetPending = null;
            _confirmationTcs = null;
            _pendingRisk = null;
        }
        try { oldCts?.Cancel(); } catch (ObjectDisposedException) { }
        stopTts?.Invoke();
        if (approved) SaidYes?.Invoke();
        clearPending?.Invoke(null);
        tcs.TrySetResult(approved);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
