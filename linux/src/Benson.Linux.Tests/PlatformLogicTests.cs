using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.App;
using Benson.Linux.Platform;
using Benson.Linux.Platform.Apps;
using Benson.Linux.Platform.AtSpi;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.Input;
using Benson.Linux.Platform.Portal;
using Benson.Linux.Platform.Security;
using Benson.Linux.Platform.Tools;
using Benson.Linux.Platform.Vision;
using NUnit.Framework;

namespace Benson.Linux.Tests;

[TestFixture]
public sealed class LinuxEverydayWordsTests
{
    /// <summary>A spelling dictionary holds one form of a word and its names with a capital.</summary>
    [Test]
    public void EverydayWordsAreToldFromNames()
    {
        string file = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"words-{Guid.NewGuid():N}.dic");
        string filler = string.Concat(Enumerable.Range(0, 1_200).Select(i => $"q{(char)('a' + i % 26)}{(char)('a' + i / 26 % 26)}{(char)('a' + i / 676)}zz\n"));
        File.WriteAllText(file, "1300\n" + filler + "meet/SGDJ\nmake/GS\nrun/S\ncarry/DS\nPeter/M\n");
        try
        {
            var words = new LinuxEverydayWords(["/nowhere/en.dic", file]);
            foreach (string word in new[] { "meet", "Meetings", "making", "running", "carried", "runs" }) Assert.That(words.Contains(word), Is.True, word);
            foreach (string word in new[] { "Peter", "Kanvero", "peppar" }) Assert.That(words.Contains(word), Is.False, word);
            Assert.That(new LinuxEverydayWords(["/nowhere/en.dic"]).Contains("meet"), Is.Null, "no list, no answer");
        }
        finally { File.Delete(file); }
    }
}

[TestFixture]
public sealed class DesktopEntryTests
{
    private const string Firefox = """
        [Desktop Entry]
        Version=1.0
        Name=Firefox Web Browser
        Name[de]=Firefox-Webbrowser
        GenericName=Web Browser
        Exec=firefox %u
        Icon=firefox
        Terminal=false
        Type=Application
        Categories=GNOME;GTK;Network;WebBrowser;
        Keywords=Internet;WWW;Browser;Web;
        StartupWMClass=firefox

        [Desktop Action new-window]
        Name=Open a New Window
        Exec=firefox --new-window
        """;

    [Test]
    public void ParsesTheMainGroupOnly_AndIgnoresLocalizedKeys()
    {
        var e = DesktopEntries.Parse("firefox.desktop", "/usr/share/applications/firefox.desktop", Firefox)!;
        Assert.That(e.Name, Is.EqualTo("Firefox Web Browser"));
        Assert.That(e.Exec, Is.EqualTo("firefox %u"));
        Assert.That(e.StartupWmClass, Is.EqualTo("firefox"));
        Assert.That(e.Categories, Does.Contain("WebBrowser"));
        Assert.That(e.ExecutableName, Is.EqualTo("firefox"));
    }

    [Test]
    public void SkipsHiddenEntriesAndNonApplications()
    {
        Assert.That(DesktopEntries.Parse("a.desktop", "/a", "[Desktop Entry]\nType=Link\nName=X\nURL=http://x"), Is.Null);
        Assert.That(DesktopEntries.Parse("b.desktop", "/b", "[Desktop Entry]\nType=Application\nName=X\nExec=x\nHidden=true"), Is.Null);
    }

    [TestCase("firefox %u", new[] { "firefox" })]
    [TestCase("/usr/bin/code --unity-launch %F", new[] { "/usr/bin/code", "--unity-launch" })]
    [TestCase("sh -c \"echo \\\"hi there\\\" && sleep 1\"", new[] { "sh", "-c", "echo \"hi there\" && sleep 1" })]
    [TestCase("app --percent=50%%", new[] { "app", "--percent=50%" })]
    [TestCase("env GDK_BACKEND=x11 slack %U", new[] { "env", "GDK_BACKEND=x11", "slack" })]
    public void ParsesExecLines(string exec, string[] expected) =>
        Assert.That(DesktopEntries.ParseExec(exec), Is.EqualTo(expected));

    [Test]
    public void ExecutableName_SeesThroughEnvAndFlatpak()
    {
        var slack = new DesktopEntry("slack.desktop", "/x", "Slack", null, "env GDK_BACKEND=x11 /usr/bin/slack %U", null, null, [], [], false, false);
        Assert.That(slack.ExecutableName, Is.EqualTo("slack"));
        var flatpak = new DesktopEntry("org.gimp.GIMP.desktop", "/x", "GIMP", null, "/usr/bin/flatpak run --branch=stable --arch=x86_64 org.gimp.GIMP @@ %F @@", null, null, [], [], false, false);
        Assert.That(flatpak.ExecutableName, Is.EqualTo("gimp"));
    }

    private static List<DesktopEntry> Catalog() =>
    [
        DesktopEntries.Parse("firefox.desktop", "/x", Firefox)!,
        new("org.gnome.Terminal.desktop", "/x", "Terminal", null, "gnome-terminal", null, null, ["GNOME", "System", "TerminalEmulator"], [], false, false),
        new("org.gnome.Nautilus.desktop", "/x", "Files", null, "nautilus --new-window %U", null, "org.gnome.Nautilus", ["GNOME", "Utility", "FileManager"], ["folder", "manager"], false, false),
        new("code.desktop", "/x", "Visual Studio Code", "Text Editor", "/usr/share/code/code --unity-launch %F", null, "Code", ["Development"], ["vscode"], false, false),
        new("org.gnome.Calculator.desktop", "/x", "Calculator", null, "gnome-calculator", null, null, ["Utility"], [], false, false)
    ];

    [TestCase("firefox", "firefox.desktop")]
    [TestCase("Firefox Web Browser", "firefox.desktop")]
    [TestCase("vscode", "code.desktop")]
    [TestCase("visual studio", "code.desktop")]
    [TestCase("files", "org.gnome.Nautilus.desktop")]
    [TestCase("calculator", "org.gnome.Calculator.desktop")]
    public void FindsAppsBySpokenName(string query, string expectedId) =>
        Assert.That(DesktopEntries.FindBest(Catalog(), query)?.Id, Is.EqualTo(expectedId));

    [Test]
    public void DoesNotGuessForUnknownNames() =>
        Assert.That(DesktopEntries.FindBest(Catalog(), "photoshop"), Is.Null);

    [Test]
    public void TerminalAliasPicksTheDesktopsTerminal()
    {
        Assert.That(DesktopEntries.AliasCategory("Windows Terminal"), Is.EqualTo("terminal"));
        Assert.That(DesktopEntries.AliasCategory("command line"), Is.EqualTo("terminal"));
        Assert.That(DesktopEntries.AliasCategory("file explorer"), Is.EqualTo("files"));
        Assert.That(DesktopEntries.FindTerminal(Catalog(), "ubuntu:GNOME")?.Id, Is.EqualTo("org.gnome.Terminal.desktop"));
        var kde = Catalog().Append(new DesktopEntry("org.kde.konsole.desktop", "/x", "Konsole", null, "konsole", null, null, ["TerminalEmulator"], [], false, false)).ToList();
        Assert.That(DesktopEntries.FindTerminal(kde, "KDE")?.Id, Is.EqualTo("org.kde.konsole.desktop"));
    }

    [TestCase("gnome-terminal-server", "gnome-terminal-server", "Gnome-terminal-server", "Terminal")]
    [TestCase("chrome", "google-chrome", "Google-chrome", "Google Chrome")]
    [TestCase("firefox", "Navigator", "firefox", "Firefox")]
    [TestCase("keepassxc", "keepassxc", "KeePassXC", "KeePassXC")]
    public void FriendlyNamesMatchWhatThePoliciesExpect(string process, string instance, string cls, string expected) =>
        Assert.That(AppIdentity.FriendlyName(instance, cls, process, Catalog()), Is.EqualTo(expected));

    private static readonly DesktopEntry[] Office =
    [
        new("libreoffice-startcenter.desktop", "/x", "LibreOffice", null, "libreoffice %U", null, "libreoffice-startcenter", ["Office"], [], false, false),
        new("libreoffice-impress.desktop", "/x", "LibreOffice Impress", null, "libreoffice --impress %U", null, "libreoffice-impress", ["Office"], [], false, false),
        new("libreoffice-calc.desktop", "/x", "LibreOffice Calc", null, "libreoffice --calc %U", null, "libreoffice-calc", ["Office"], [], false, false)
    ];

    // All parts of the office suite run in the one process "soffice.bin", so only the window's class tells them apart.
    [TestCase("LibreOffice Impress", "libreoffice-impress", true)]
    [TestCase("LibreOffice Impress", "libreoffice-calc", false)]
    [TestCase("LibreOffice Calc", "libreoffice-calc", true)]
    [TestCase("LibreOffice", "libreoffice-calc", true)]
    public void AnOpenDocumentIsAWindowOfTheAppThatShowsIt(string app, string windowClass, bool expected) =>
        Assert.That(AppIdentity.IsWindowOf(Office.Single(e => e.Name == app), "libreoffice", windowClass, "soffice.bin", Office), Is.EqualTo(expected));

    [TestCase("org.gnome.Nautilus.desktop", "org.gnome.Nautilus", "org.gnome.Nautilus", "nautilus", true)]
    [TestCase("org.gnome.Terminal.desktop", "gnome-terminal-server", "Gnome-terminal", "gnome-terminal-server", true)]
    [TestCase("code.desktop", "code", "Code", "code", true)]
    [TestCase("code.desktop", "org.gnome.Nautilus", "org.gnome.Nautilus", "nautilus", false)]
    public void AWindowBelongsToTheAppItsClassNames(string id, string instance, string windowClass, string process, bool expected) =>
        Assert.That(AppIdentity.IsWindowOf(Catalog().Single(e => e.Id == id), instance, windowClass, process, Catalog()), Is.EqualTo(expected));

    [Test]
    public void FriendlyNameFallsBackToTheDesktopEntryThenTheWindowClass()
    {
        Assert.That(AppIdentity.FriendlyName("code", "Code", "code-insiders", Catalog()), Is.EqualTo("Visual Studio Code"));
        Assert.That(AppIdentity.FriendlyName("org.gnome.Maps", "org.gnome.Maps", "gnome-maps", []), Is.EqualTo("Maps"));
    }
}

[TestFixture]
public sealed class AtspiTests
{
    [TestCase("push button", false, "Button", AtspiRoleKind.Interactive)]
    [TestCase("toggle button", false, "Button", AtspiRoleKind.Interactive)]
    [TestCase("check box", false, "CheckBox", AtspiRoleKind.Interactive)]
    [TestCase("entry", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("password text", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("link", false, "Hyperlink", AtspiRoleKind.Interactive)]
    [TestCase("page tab", false, "TabItem", AtspiRoleKind.Interactive)]
    [TestCase("menu item", false, "MenuItem", AtspiRoleKind.Interactive)]
    [TestCase("combo box", false, "ComboBox", AtspiRoleKind.Interactive)]
    [TestCase("label", false, "Text", AtspiRoleKind.ContentLeaf)]
    [TestCase("text", false, "Text", AtspiRoleKind.ContentLeaf)]
    [TestCase("text", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("section", true, "Edit", AtspiRoleKind.Interactive)]
    [TestCase("panel", false, "", AtspiRoleKind.Container)]
    [TestCase("filler", false, "", AtspiRoleKind.Container)]
    [TestCase("scroll bar", false, "", AtspiRoleKind.Ignored)]
    public void ClassifiesRolesLikeUiAutomation(string role, bool editable, string expectedRole, AtspiRoleKind expectedKind)
    {
        var info = AtspiRoles.Classify(role, editable);
        Assert.That(info.Role, Is.EqualTo(expectedRole));
        Assert.That(info.Kind, Is.EqualTo(expectedKind));
    }

    /// <summary>Konsole counts its cursor and its text from different lines, so nothing is read there.</summary>
    [TestCase("gtk", true)]
    [TestCase("GTK", true)]
    [TestCase("Qt", false)]
    [TestCase("", false)]
    public void OnlyTheTerminalsOfGtkTellWhatStandsBeforeTheirCursor(string toolkit, bool tells) =>
        Assert.That(LinuxAccessibilityEngine.TellsItsCursor(toolkit), Is.EqualTo(tells));

    [Test]
    public void SharedTargetResolverTreatsTheseRolesAsInteractive()
    {
        foreach (var role in new[] { "push button", "check box", "entry", "link", "page tab", "menu item", "combo box", "list item", "slider" })
            Assert.That(Benson.Core.Brain.TargetResolver.IsInteractive(AtspiRoles.Classify(role, false).Role), Is.True, role);
    }

    [TestCase("panel", "What it cost", 0, true, true)]       // a slide in the side bar
    [TestCase("canvas", "june.pdf", 0, true, true)]          // a file among icons
    [TestCase("panel", "", 0, true, false)]                  // a picture being edited
    [TestCase("panel", "Toolbar", 0, false, false)]
    [TestCase("panel", "Slides", 3, true, false)]            // it has the entries in it
    [TestCase("document frame", "Slides", 0, true, false)]
    [TestCase("scroll pane", "Files", 0, true, false)]
    public void WhatAProgramDrawsItselfIsAnEntryWhenItCanBeChosen(string role, string name, int parts, bool canBeChosen, bool isEntry) =>
        Assert.That(AtspiRoles.IsDrawnEntry(role, name, parts, canBeChosen), Is.EqualTo(isEntry));

    [TestCase("org.freedesktop.DBus.Error.UnknownObject", true)]
    [TestCase("org.freedesktop.DBus.Error.UnknownMethod", true)]
    [TestCase("org.freedesktop.DBus.Error.ServiceUnknown", true)]
    [TestCase("org.freedesktop.DBus.Error.NoReply", false)]
    [TestCase("org.freedesktop.DBus.Error.Failed", false)]
    [TestCase("org.example.Editor.Error.UnknownObject", false)]
    [TestCase(null, false)]
    public void OnlyAnActionThatNeverArrived_CountsAsNotPressed(string? error, bool certain) =>
        Assert.That(AtspiClient.ProvesNothingHappened(error), Is.EqualTo(certain));

    [TestCase("dialog", DialogPart.Dialog)]
    [TestCase("alert", DialogPart.Dialog)]
    [TestCase("frame", DialogPart.Group)]
    [TestCase("panel", DialogPart.Group)]
    [TestCase("paragraph", DialogPart.Group)]
    [TestCase("label", DialogPart.Text)]
    [TestCase("static", DialogPart.Text)]
    [TestCase("heading", DialogPart.Heading)]
    [TestCase("push button", DialogPart.Button)]
    [TestCase("link", DialogPart.Link)]
    [TestCase("check box", DialogPart.Other)]
    [TestCase("table", DialogPart.Other)]
    [TestCase("list item", DialogPart.Other)]
    public void SaysWhatAControlIsInADialog(string role, DialogPart part) =>
        Assert.That(AtspiRoles.DialogPartOf(role, editable: false, multiLine: false), Is.EqualTo(part));

    [Test]
    public void EnterInAnEditorStartsANewLine()
    {
        Assert.That(AtspiRoles.DialogPartOf("text", editable: true, multiLine: true), Is.EqualTo(DialogPart.LongText));
        Assert.That(AtspiRoles.DialogPartOf("entry", editable: true, multiLine: false), Is.EqualTo(DialogPart.Other));
    }

    [TestCase("12", "0.55\"", 12)]
    [TestCase("0.00\"", "0.55\"", 0)]
    [TestCase("-1.5 cm", "2.00 cm", -1.5)]
    [TestCase("80%", "100 %", 80)]
    [TestCase("1.5 CM", "2.00 cm", 1.5)]
    [TestCase("1 cm", "0.55\"", null, Description = "the app reckons it over, once it is typed")]
    [TestCase("1/2\"", "0.55\"", null)]
    [TestCase("1,5 cm", "2,00 cm", null)]
    [TestCase("1,000", "500", null)]
    [TestCase("80%", null, null)]
    [TestCase("", "5", null)]
    [TestCase("Automatic", "5", null)]
    public void TheNumberOfASpinField(string value, string? shown, double? number) => Assert.That(LinuxAccessibilityEngine.NumberFor(value, shown), Is.EqualTo(number));

    /// <summary>As Chrome, Firefox and GTK tell it.</summary>
    [TestCase("", "Arrival", "placeholder=dd/mm/yyyy", null, "dd/mm/yyyy")]
    [TestCase("", "Price", "placeholder-text=0.00", null, "0.00")]
    [TestCase("", "City", "", null, null)]
    [TestCase("Search", "Search", "name-from=placeholder", null, null, Description = "Chrome gives the hint for the text of an empty field that is called by it")]
    [TestCase("Total", "Total", "name-from=attribute", "Total", null, Description = "what is in it happens to be its name")]
    [TestCase("", "Week", "valuetext=0;placeholder=--", null, null, Description = "one box of a week")]
    [TestCase("", "Year", "valuetext=0;placeholder=yyyy", null, "yyyy")]
    [TestCase("", "Week", "valuetext=27;placeholder=--", "27", null)]
    [TestCase("", "Children", "valuetext=0", "0", null, Description = "a counter that a page has made itself")]
    public void WhatAFieldHoldsAndWhatItShowsInGrey(string text, string name, string attributes, string? holds, string? hint)
    {
        var told = attributes.Split(';', StringSplitOptions.RemoveEmptyEntries).ToDictionary(a => a[..a.IndexOf('=')], a => a[(a.IndexOf('=') + 1)..]);
        Assert.That(LinuxAccessibilityEngine.Holds(text, name, told), Is.EqualTo((holds, hint)));
    }

    [Test]
    public void PicksThePressAction()
    {
        Assert.That(AtspiRoles.PickPressAction(["activate", "click"]), Is.EqualTo(1));
        Assert.That(AtspiRoles.PickPressAction(["jump"]), Is.EqualTo(0));
        Assert.That(AtspiRoles.PickPressAction(["customize"]), Is.EqualTo(0));
        Assert.That(AtspiRoles.PickPressAction([]), Is.EqualTo(-1));
    }

    [Test]
    public void ToPressAnEntryOfAListIsOneClickAndNotTwo()
    {
        Assert.That(AtspiRoles.PickPressAction(["expand or contract", "edit", "activate"], isEntry: true), Is.EqualTo(-1), "it is clicked with the pointer then");
        Assert.That(AtspiRoles.PickPressAction(["activate", "click"], isEntry: true), Is.EqualTo(1));
        Assert.That(AtspiRoles.PickPressAction(["open", "menu"], isEntry: true), Is.EqualTo(-1), "a file among icons");
        Assert.That(AtspiRoles.IsEntryOfAList("Cell"), Is.True);
        Assert.That(AtspiRoles.IsEntryOfAList("MenuItem"), Is.False);
    }

    [TestCase("menu item", "menu", true)]
    [TestCase("radio menu item", "menu", true)]
    [TestCase("list item", "list box", true)]
    [TestCase("table cell", "table", true)]
    [TestCase("menu", "menu", true, Description = "a submenu")]
    [TestCase("menu", "combo box", false, Description = "the list itself")]
    [TestCase("menu", "panel", false)]
    [TestCase("panel", "menu", false, Description = "a group of them")]
    [TestCase("separator", "menu", false)]
    public void WhatCanBeChosenInAListIsKnownFromWhatIsAroundIt(string role, string around, bool isEntry) =>
        Assert.That(AtspiRoles.IsEntry(role, around), Is.EqualTo(isEntry));

    [Test]
    public void StateBitsSpanBothWords()
    {
        ulong s = AtspiState.FromWords([(1u << AtspiState.Showing) | (1u << AtspiState.Focused), 1u << (AtspiState.ReadOnly - 32)]);
        Assert.That(AtspiState.Has(s, AtspiState.Showing), Is.True);
        Assert.That(AtspiState.Has(s, AtspiState.Focused), Is.True);
        Assert.That(AtspiState.Has(s, AtspiState.ReadOnly), Is.True);
        Assert.That(AtspiState.Has(s, AtspiState.Editable), Is.False);
    }

    [Test]
    public void RefsKnowTheNullObject()
    {
        Assert.That(new AtspiRef(":1.4", AtspiRef.NullPath).IsNull, Is.True);
        Assert.That(new AtspiRef(":1.4", "/org/a11y/atspi/accessible/12").IsNull, Is.False);
    }

    [Test]
    public void CdpTextExtraction()
    {
        Assert.That(LinuxWindowTextReader.ExtractCdpString("{\"id\":1,\"result\":{\"result\":{\"type\":\"string\",\"value\":\"Hello\"}}}"), Is.EqualTo("Hello"));
        Assert.That(LinuxWindowTextReader.ExtractCdpString("\"plain\""), Is.EqualTo("plain"));
        Assert.That(LinuxWindowTextReader.ExtractCdpString("not json"), Is.Null);
    }
}

[TestFixture]
public sealed class SessionTests
{
    private static Func<string, string?> Env(params (string K, string V)[] kv) =>
        k => kv.FirstOrDefault(p => p.K == k).V;

    [Test]
    public void DetectsX11()
    {
        var s = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "x11"), ("DISPLAY", ":0"), ("XDG_CURRENT_DESKTOP", "ubuntu:GNOME")));
        Assert.That(s.Server, Is.EqualTo(DisplayServer.X11));
        Assert.That(s.Backend, Is.EqualTo(BackendKind.X11));
        Assert.That(s.IsGnome, Is.True);
        Assert.That(s.Describe(), Is.EqualTo("ubuntu:GNOME on X11"));
    }

    [Test]
    public void DetectsWaylandWithXWayland()
    {
        var s = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("WAYLAND_DISPLAY", "wayland-0"), ("DISPLAY", ":0"), ("XDG_CURRENT_DESKTOP", "KDE")));
        Assert.That(s.Server, Is.EqualTo(DisplayServer.Wayland));
        Assert.That(s.Backend, Is.EqualTo(BackendKind.Portal));
        Assert.That(s.HasXDisplay, Is.True);
        Assert.That(s.IsKde, Is.True);
    }

    /// <summary>The window before the desktop's own question comes only when that question is going to come.</summary>
    [TestCase("wayland", false, false, true)]
    [TestCase("wayland", false, true, false)]
    [TestCase("wayland", true, false, false)]
    [TestCase("x11", false, false, false)]
    public void TheDesktopsQuestionGetsAWordBeforeIt(string sessionType, bool isSetupDone, bool remembersAnswer, bool expected)
    {
        var session = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", sessionType), ("DISPLAY", ":0")));
        Assert.That(Benson.Linux.UI.DesktopQuestionWindow.IsNeeded(session, isSetupDone, remembersAnswer), Is.EqualTo(expected));
    }

    [Test]
    public void BackendOverrideAndHeadless()
    {
        var forced = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "wayland"), ("WAYLAND_DISPLAY", "wayland-0"), ("DISPLAY", ":0"), ("BENSON_BACKEND", "x11")));
        Assert.That(forced.Backend, Is.EqualTo(BackendKind.X11));
        var xvfb = LinuxSession.Detect(Env(("DISPLAY", ":99")));
        Assert.That(xvfb.Server, Is.EqualTo(DisplayServer.X11));
        var ssh = LinuxSession.Detect(Env(("XDG_SESSION_TYPE", "tty")));
        Assert.That(ssh.Backend, Is.EqualTo(BackendKind.None));
    }

    [Test]
    public void InstanceCommandsFromFlags()
    {
        Assert.That(InstanceChannel.CommandForArgs(["--command-bar"]), Is.EqualTo("command-bar"));
        Assert.That(InstanceChannel.CommandForArgs(["--stop"]), Is.EqualTo("stop"));
        Assert.That(InstanceChannel.CommandForArgs(["--mcp"]), Is.Null);
        Assert.That(InstanceChannel.CommandForArgs([]), Is.Null);
    }

    [TestCase(null, ":0", "_0")]
    [TestCase(null, ":0.0", "_0")]
    [TestCase(null, "host.example:10.0", "host.example_10")]
    [TestCase(null, null, "0")]
    [TestCase("wayland-0", ":0", "wayland-0")]
    public void OneDisplayHasOneName(string? wayland, string? x11, string name) =>
        Assert.That(InstanceChannel.DisplayName(wayland, x11), Is.EqualTo(name));

    [Test]
    public void AutostartEntryQuotesThePath()
    {
        Assert.That(Autostart.QuoteExec("/home/a b/Benson"), Is.EqualTo("\"/home/a b/Benson\""));
        Assert.That(Autostart.QuoteExec("/x/$HOME`y\""), Is.EqualTo("\"/x/\\$HOME\\`y\\\"\""));
        string entry = Autostart.DesktopEntry("/opt/benson/Benson", "/opt/benson/Resources/benson.png");
        Assert.That(entry, Does.Contain("Exec=\"/opt/benson/Benson\""));
        Assert.That(entry, Does.Contain("Type=Application"));
        var parsed = DesktopEntries.Parse("benson.desktop", "/x", entry);
        Assert.That(parsed, Is.Not.Null);
        Assert.That(DesktopEntries.ParseExec(parsed!.Exec), Is.EqualTo(new[] { "/opt/benson/Benson" }));
    }

    [Test]
    public void FirstRunDefaultsAvoidDesktopShortcutsAndAddKeyringApps()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"benson-linux-defaults-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var state = new AppState(new Benson.Core.Security.InMemorySecretStore(), false, Path.Combine(dir, "s.json"), Path.Combine(dir, "e.log"));
            LinuxDefaults.ApplyFirstRun(state);
            Assert.That(state.TalkKeys, Is.EqualTo(KeyCombo.CtrlShiftSpace));
            Assert.That(state.ExcludedPrivacyApps, Does.Contain("Passwords and Keys"));
            Assert.That(state.ExcludedPrivacyApps, Does.Contain("KeePassXC"));
            Assert.That(state.ExcludedPrivacyApps, Does.Not.Contain("Windows Security"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Test]
    public void EnvironmentKeyIsOnlyForTheChosenProvider()
    {
        Func<string, string?> env = k => k switch { "BENSON_API_KEY" => "sk-test", "BENSON_PROVIDER" => "openai", _ => null };
        Assert.That(LinuxSecretStore.EnvironmentKey(SecretAccount.OpenAI, env), Is.EqualTo("sk-test"));
        Assert.That(LinuxSecretStore.EnvironmentKey(SecretAccount.Anthropic, env), Is.Null);
        Assert.That(LinuxSecretStore.EnvironmentKey(SecretAccount.Anthropic, _ => null), Is.Null);
    }

    [Test]
    public void SecretServiceItemsAreTaggedForBenson()
    {
        var attrs = SecretServiceStore.Attributes(SecretAccount.Anthropic);
        Assert.That(attrs["service"], Is.EqualTo(Benson.Core.BensonInfo.ServiceId));
        Assert.That(attrs["account"], Is.EqualTo("Anthropic"));
        Assert.That(SecretServiceStore.Attributes(SecretAccount.Jev, "test.service")["service"], Is.EqualTo("test.service"));
    }
}

[TestFixture]
public sealed class ToolsTests
{
    [Test]
    public void HelperEnvironmentDropsProviderKeysAndKeepsToolSettings()
    {
        var psi = new System.Diagnostics.ProcessStartInfo();
        psi.Environment["BENSON_API_KEY"] = "test-key";
        psi.Environment["OPENAI_API_KEY"] = "test-key";
        psi.Environment["OMP_THREAD_LIMIT"] = "2";
        ProcessRunner.ScrubEnvironment(psi);
        Assert.That(psi.Environment.ContainsKey("BENSON_API_KEY"), Is.False);
        Assert.That(psi.Environment.ContainsKey("OPENAI_API_KEY"), Is.False);
        Assert.That(psi.Environment["OMP_THREAD_LIMIT"], Is.EqualTo("2"));
    }

    [Test]
    public void ShellEnvironmentNeverCarriesKeys()
    {
        Func<string, string?> env = k => k switch
        {
            "HOME" => "/home/u",
            "DISPLAY" => ":0",
            "BENSON_API_KEY" => "sk-secret",
            "ANTHROPIC_API_KEY" => "sk-ant",
            "DBUS_SESSION_BUS_ADDRESS" => "unix:path=/run/user/1000/bus",
            _ => null
        };
        var e = LinuxSystemToolsEngine.SanitizedShellEnvironment(env);
        Assert.That(e.Values, Has.None.Contains("sk-"));
        Assert.That(e["HOME"], Is.EqualTo("/home/u"));
        Assert.That(e["DISPLAY"], Is.EqualTo(":0"));
        Assert.That(e.ContainsKey("DBUS_SESSION_BUS_ADDRESS"), Is.True);
        Assert.That(ProcessRunner.PrivateVariables, Does.Contain("BENSON_API_KEY"));
    }

    [TestCase("youtube.com", "https://youtube.com/")]
    [TestCase("http://example.org/a?b=1", "http://example.org/a?b=1")]
    public void NormalizesWebUrls(string raw, string expected)
    {
        Assert.That(LinuxSystemToolsEngine.TryNormalizeHttpUrl(raw, out var n), Is.True);
        Assert.That(n, Is.EqualTo(expected));
    }

    [TestCase("file:///etc/passwd")]
    [TestCase("https://user:pw@example.com")]
    [TestCase("javascript:alert(1)")]
    [TestCase("")]
    public void RejectsUnsafeUrls(string raw) =>
        Assert.That(LinuxSystemToolsEngine.TryNormalizeHttpUrl(raw, out _), Is.False);

    [TestCase("google-chrome.desktop", "Google Chrome")]
    [TestCase("firefox_firefox.desktop", "Firefox")]
    [TestCase("chromium_chromium.desktop", "Chromium")]
    [TestCase("brave-browser.desktop", "Brave Browser")]
    public void DefaultBrowserNames(string id, string expected) =>
        Assert.That(LinuxSystemToolsEngine.BrowserNameForDesktopId(id, []), Is.EqualTo(expected));

    [Test]
    public void RecorderUsesX11GrabWithEvenSizes()
    {
        var args = LinuxScreenRecorder.FfmpegArguments(":0", new RectD(0, 0, 1366, 767), "/tmp/out.mp4");
        Assert.That(args, Does.Contain("x11grab"));
        Assert.That(args, Does.Contain("1366x766"));
        Assert.That(args, Does.Contain(":0+0,0"));
        Assert.That(args[^1], Is.EqualTo("/tmp/out.mp4"));
        Assert.That(LinuxScreenRecorder.DefaultOutputPath(new DateTime(2026, 1, 2, 3, 4, 5)), Does.EndWith("Benson Recording 2026-01-02 03.04.05.mp4"));
    }
}

[TestFixture]
public sealed class AudioAndOcrTests
{
    private const string Sources = """
        Source #52
        	State: SUSPENDED
        	Name: alsa_output.pci-0000_00_1f.3.analog-stereo.monitor
        	Description: Monitor of Built-in Audio Analog Stereo
        	Monitor of Sink: alsa_output.pci-0000_00_1f.3.analog-stereo
        	Properties:
        		device.class = "monitor"
        Source #53
        	State: RUNNING
        	Name: alsa_input.pci-0000_00_1f.3.analog-stereo
        	Description: Built-in Audio Analog Stereo
        	Monitor of Sink: n/a
        	Properties:
        		device.bus = "pci"
        		device.form_factor = "internal"
        		device.class = "sound"
        Source #60
        	State: SUSPENDED
        	Name: bluez_input.AA_BB_CC_DD_EE_FF.0
        	Description: Headset Microphone
        	Monitor of Sink: n/a
        	Properties:
        		device.bus = "bluetooth"
        		device.form_factor = "headset"
        """;

    [TestCase("Mute: no", "Volume: front-left: 26214 /  40% / -23.88 dB,   front-right: 26214 /  40% / -23.88 dB", false)]
    [TestCase("Mute: no", "Volume: mono: 65536 / 100% / 0.00 dB", false)]
    [TestCase("Mute: yes", "Volume: mono: 65536 / 100% / 0.00 dB", true)]
    [TestCase("Mute: no", "Volume: front-left: 0 /   0% / -inf dB,   front-right: 0 /   0% / -inf dB", true)]
    [TestCase(null, null, true)]
    public void KnowsWhenNobodyWouldHearAReply(string? mute, string? volume, bool isOff) =>
        Assert.That(PulseAudioDevices.SoundIsOff(mute, volume), Is.EqualTo(isOff));

    /// <summary>"Mute" alone is about Benson only while no other app plays something.</summary>
    [Test]
    public void KnowsWhetherAnotherAppPlaysSomething()
    {
        static string Stream(int number, string corked, int pid) =>
            $"Sink Input #{number}\n\tDriver: PipeWire\n\tCorked: {corked}\n\tMute: no\n\tProperties:\n\t\tapplication.name = \"Some app\"\n\t\tapplication.process.id = \"{pid}\"\n\n";
        Assert.That(PulseAudioDevices.PlaysSomething(string.Empty, 7), Is.False);
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "no", 42), 7), Is.True);
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "yes", 42), 7), Is.False, "paused");
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "no", 7) + Stream(2, "yes", 42), 7), Is.False, "Benson's own voice");
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "no", 7) + Stream(2, "no", 42), 7), Is.True);

        static string Listens(string corked, int pid) => Stream(9, corked, pid).Replace("Sink Input", "Source Output");
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "no", 42), 7, Listens("no", 42)), Is.False, "a call: it listens too");
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "no", 42) + Stream(2, "no", 43), 7, Listens("no", 42)), Is.True, "and a film beside it");
        Assert.That(PulseAudioDevices.PlaysSomething(Stream(1, "no", 42), 7, Listens("yes", 42) + Listens("no", 7)), Is.True, "only Benson listens");

        Assert.That(PulseAudioDevices.HasCall(Stream(1, "no", 42), Listens("no", 42), 7), Is.True);
        Assert.That(PulseAudioDevices.HasCall(Stream(1, "no", 43), Listens("no", 42), 7), Is.False, "one records, another plays");
        Assert.That(PulseAudioDevices.HasCall(Stream(1, "no", 7), Listens("no", 7), 7), Is.False, "Benson itself");
        Assert.That(PulseAudioDevices.HasCall(Stream(1, "no", 42), Listens("yes", 42), 7), Is.False, "its microphone is off");
    }

    [Test]
    public void ParsesPactlSources_SkippingMonitors()
    {
        var list = PulseAudioDevices.ParseSources(Sources, "bluez_input.AA_BB_CC_DD_EE_FF.0");
        Assert.That(list.Select(d => d.Name), Is.EqualTo(new[] { "Built-in Audio Analog Stereo", "Headset Microphone" }));
        Assert.That(list[0].IsBuiltIn, Is.True);
        Assert.That(list[0].IsBluetooth, Is.False);
        Assert.That(list[1].IsBluetooth, Is.True);
        Assert.That(list[1].IsDefault, Is.True);
        Assert.That(PulseAudioDevices.ParseDefaultSourceFromInfo("Server Name: PulseAudio (on PipeWire 1.0.5)\nDefault Source: alsa_input.x\n"), Is.EqualTo("alsa_input.x"));
    }

    [Test]
    public void ParsesTesseractTsvIntoNormalizedLines()
    {
        const string tsv = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                           "1\t1\t0\t0\t0\t0\t0\t0\t200\t100\t-1\t\n" +
                           "5\t1\t1\t1\t1\t1\t10\t20\t40\t10\t95.5\tSave\n" +
                           "5\t1\t1\t1\t1\t2\t60\t20\t40\t10\t90\tfile\n" +
                           "5\t1\t2\t1\t1\t1\t10\t60\t50\t12\t10\tnoise\n" +
                           "5\t1\t3\t1\t1\t1\t100\t80\t50\t10\t88\tOK\n";
        var lines = TesseractOcr.ParseTsv(tsv, 200, 100);
        Assert.That(lines.Select(l => l.Text), Is.EqualTo(new[] { "Save file", "OK" }));
        Assert.That(lines[0].NormalizedBounds.X, Is.EqualTo(0.05).Within(1e-9));
        Assert.That(lines[0].NormalizedBounds.Width, Is.EqualTo(0.45).Within(1e-9));
        Assert.That(lines[0].Words, Has.Count.EqualTo(2));
        Assert.That(lines[0].Confidence, Is.InRange(0.9f, 0.95f));
    }

    [Test]
    public void ChimesAreShortQuietAndNonEmpty()
    {
        foreach (var cue in Enum.GetValues<SoundCue>())
        {
            var pcm = LinuxSoundCuePlayer.Synthesize(cue);
            Assert.That(pcm.Length, Is.InRange(2_000, 24_000));
            Assert.That(pcm.Max(s => Math.Abs((int)s)), Is.InRange(1_000, 8_000));
        }
    }
}

[TestFixture]
public sealed class PortalAndShortcutTests
{
    [Test]
    public void RequestPathFollowsThePortalRule() =>
        Assert.That(PortalRequests.RequestPath(":1.42", "benson7"), Is.EqualTo("/org/freedesktop/portal/desktop/request/1_42/benson7"));

    [Test]
    public void PortalTriggerSyntax()
    {
        Assert.That(PortalShortcutsMonitor.PortalTrigger(new HotkeyBinding(ShortcutUse.Talk, KeySyms.Space, true, false, true, false)), Is.EqualTo("CTRL+SHIFT+space"));
        Assert.That(PortalShortcutsMonitor.PortalTrigger(new HotkeyBinding(ShortcutUse.Stop, KeySyms.Escape, false, true, false, false)), Is.EqualTo("ALT+Escape"));
        Assert.That(PortalShortcutsMonitor.PortalTrigger(new HotkeyBinding(ShortcutUse.Talk, 0xffc2, false, false, false, true)), Is.EqualTo("LOGO+F5"));
        Assert.That(PortalShortcutsMonitor.PortalTrigger(new HotkeyBinding(ShortcutUse.Talk, ';', true, false, false, false)), Is.EqualTo("CTRL+semicolon"));
        var ids = GnomeShortcuts.Shortcuts.Select(s => PortalShortcutsMonitor.IdFor(s.Use)).ToList();
        Assert.That(ids, Is.Unique.And.Contains("command-bar"), "the desktop knows them by these names already");
    }

    [Test]
    public void GnomeGetsTheKeysTheUserChose()
    {
        var keys = new Dictionary<ShortcutUse, KeyCombo>
        {
            [ShortcutUse.Talk] = KeyCombo.CtrlShiftSpace,
            [ShortcutUse.Stop] = KeyCombo.Parse("Win+F4")!,
            [ShortcutUse.OnOff] = KeyCombo.Parse("Ctrl+Alt+J")!
        };
        Assert.That(GnomeShortcuts.Shortcuts.Select(s => GnomeShortcuts.Binding(keys, s.Use)),
            Is.EqualTo(new[] { "<Control><Shift>space", "<Super>F4", "<Control><Alt>j", "", "", "" }), "and none for what has no key");
        foreach (var shortcut in GnomeShortcuts.Shortcuts)
            Assert.That(Benson.Linux.App.InstanceChannel.CommandForArgs([shortcut.Flag]), Is.EqualTo(shortcut.Flag[2..]), "the running app knows it");
    }

    [Test]
    public void GnomeShortcutListKeepsExistingEntriesAndAddsBensonOnce()
    {
        Assert.That(GnomeShortcuts.ParseList("@as []"), Is.Empty);
        var existing = GnomeShortcuts.ParseList("['/org/gnome/settings-daemon/plugins/media-keys/custom-keybindings/custom0/']");
        var list = GnomeShortcuts.WithBensonEntries(existing);
        Assert.That(list[0], Does.EndWith("custom0/"));
        Assert.That(list, Has.Count.EqualTo(1 + GnomeShortcuts.Shortcuts.Length));
        Assert.That(GnomeShortcuts.WithBensonEntries(list), Has.Count.EqualTo(list.Count));
        string formatted = GnomeShortcuts.FormatList(list);
        Assert.That(GnomeShortcuts.ParseList(formatted), Is.EqualTo(list));
        Assert.That(formatted, Does.StartWith("['/org/gnome"));
    }
}

[TestFixture]
public sealed class LinuxPromptTests
{
    [Test]
    public void LinuxPromptNamesLinuxKeysAndStaysLean()
    {
        string p = Benson.Core.Networking.JarvisPrompts.SystemPrompt;
        Assert.That(p, Does.Contain("on this Linux computer"));
        Assert.That(p, Does.Contain("Super"));
        Assert.That(p, Does.Contain("Ctrl+Shift+V"));
        Assert.That(p, Does.Contain("AT-SPI"));
        Assert.That(p, Does.Not.Contain("Windows"));
        Assert.That(p, Does.Not.Contain("\u2014"));
        Assert.That(p, Does.Not.Contain("\u2013"));
        Assert.That(p, Does.Contain("check its current state"));
        Assert.That(p.Length, Is.LessThanOrEqualTo(4500));
        Assert.That(Benson.Core.Networking.JarvisPrompts.ExecuteBatchToolDescription, Does.Contain("Linux"));
        Assert.That(Benson.Core.Networking.JarvisPrompts.GetExecuteBatchSchemaNode().ToJsonString(), Does.Not.Contain("UIA"));
    }

    [Test]
    public void McpServerIdentifiesAsLinux()
    {
        Assert.That(Benson.Core.MCP.JarvisMcpServer.ServerName, Is.EqualTo("benson-linux"));
        string snippet = Benson.Core.MCP.JarvisMcpServer.McpConfigSnippet("/opt/benson/Benson");
        var node = JsonNode.Parse(snippet)!;
        Assert.That(node["mcpServers"]!["benson"]!["command"]!.GetValue<string>(), Is.EqualTo("/opt/benson/Benson"));
    }
}
