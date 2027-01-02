using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The keys for Benson's shortcuts. The Mac has the same tests (KeyComboTests).</summary>
[TestFixture]
public sealed class KeyComboTests
{
    private static KeyCombo Keys(KeyModifiers modifiers, string key) => KeyCombo.Of(modifiers, key)!;

    [Test]
    public void ChoicesFromTheOldListsKeepWorking()
    {
        foreach (var (text, combo) in new[]
                 {
                     ("AltSpace", Keys(KeyModifiers.Alt, "Space")), ("CtrlShiftSpace", Keys(KeyModifiers.Ctrl | KeyModifiers.Shift, "Space")),
                     ("CtrlSpace", Keys(KeyModifiers.Ctrl, "Space")), ("AltJ", Keys(KeyModifiers.Alt, "J")),
                     ("AltEsc", Keys(KeyModifiers.Alt, "Esc")), ("CtrlEsc", Keys(KeyModifiers.Ctrl, "Esc"))
                 })
            Assert.That(KeyCombo.Saved(text, ShortcutUse.PushToTalk), Is.EqualTo(combo), text);
        Assert.That(KeyCombo.Saved("DoubleEscOnly", ShortcutUse.Stop), Is.Null, "Esc twice only: no key of its own");
    }

    [Test]
    public void AKeyIsSavedAsTextAndReadBack()
    {
        foreach (var combo in new[]
                 {
                     Keys(KeyModifiers.Alt, "B"), Keys(KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Win, "Left"),
                     Keys(KeyModifiers.None, "F6"), Keys(KeyModifiers.Ctrl, "+"), Keys(KeyModifiers.Alt, "\u00d6")
                 })
            Assert.That(KeyCombo.Parse(combo.Text), Is.EqualTo(combo), combo.Text);
        Assert.That(Keys(KeyModifiers.Alt, "b").Text, Is.EqualTo("Alt+B"));
        foreach (string text in new[] { "", "Alt", "Alt+", "Hyper+B", "Alt+F99", "Shift+B", "B", "Alt+Banana" })
        {
            Assert.That(KeyCombo.Parse(text), Is.Null, text);
            Assert.That(KeyCombo.Saved(text, ShortcutUse.Talk), Is.EqualTo(KeyCombo.Standard(ShortcutUse.Talk)), "what cannot be read is the usual key");
        }
        Assert.That(KeyCombo.Saved(null, ShortcutUse.Talk), Is.EqualTo(KeyCombo.Standard(ShortcutUse.Talk)));
        Assert.That(KeyCombo.Saved(KeyCombo.None, ShortcutUse.Talk), Is.Null, "removed stays removed");
    }

    [Test]
    public void ItIsShownInWords()
    {
        Assert.That(Keys(KeyModifiers.Alt | KeyModifiers.Ctrl, "m").Name, Is.EqualTo("Ctrl + Alt + M"));
        Assert.That(Keys(KeyModifiers.Shift, "f3").Name, Is.EqualTo("Shift + F3"));
        Assert.That(Keys(KeyModifiers.Alt, "PageUp").Name, Is.EqualTo("Alt + Page Up"));
        Assert.That(KeyCombo.StopName(KeyCombo.AltEsc), Is.EqualTo("Alt + Esc / Esc\u00d72"));
        Assert.That(KeyCombo.StopName(null), Is.EqualTo("Esc\u00d72"));
    }

    [Test]
    public void WhatCanBeAShortcut()
    {
        string? Problem(KeyCombo combo, Dictionary<ShortcutUse, KeyCombo>? others = null, bool free = true) =>
            combo.ProblemFor(ShortcutUse.Stop, others ?? new Dictionary<ShortcutUse, KeyCombo>(), _ => free);

        Assert.That(Problem(Keys(KeyModifiers.Alt, "K")), Is.Null);
        Assert.That(Problem(Keys(KeyModifiers.None, "F8")), Is.Null);
        Assert.That(Problem(Keys(KeyModifiers.Shift, "F8")), Is.Null);
        Assert.That(Problem(Keys(KeyModifiers.None, "K")), Does.Contain("Hold Ctrl or Alt"));
        Assert.That(Problem(Keys(KeyModifiers.Shift, "K")), Does.Contain("Hold Ctrl or Alt"), "Shift alone types a capital");
        Assert.That(Problem(Keys(KeyModifiers.Alt, "F4")), Does.StartWith("Windows uses Alt + F4"));
        Assert.That(Problem(Keys(KeyModifiers.Win, "K")), Does.StartWith("Windows uses"));
        Assert.That(Problem(Keys(KeyModifiers.Alt, "K"), free: false), Does.StartWith("Another app has Alt + K"));

        var others = new Dictionary<ShortcutUse, KeyCombo>
        {
            [ShortcutUse.Talk] = Keys(KeyModifiers.Alt, "B"), [ShortcutUse.Stop] = Keys(KeyModifiers.Alt, "M"), [ShortcutUse.PushToTalk] = Keys(KeyModifiers.None, "F13")
        };
        Assert.That(Problem(Keys(KeyModifiers.Alt, "B"), others), Does.Contain("Talk to Benson"));
        Assert.That(Problem(Keys(KeyModifiers.None, "F13"), others), Does.Contain("Push to talk"), "the key to hold is taken too");
        Assert.That(Problem(Keys(KeyModifiers.Alt, "M"), others, free: false), Is.Null, "its own keys again");
    }

    [Test]
    public void KeysThatAppsUseThemselvesComeWithAWarning()
    {
        Assert.That(Keys(KeyModifiers.Ctrl, "B").Warning, Is.Not.Null);
        Assert.That(Keys(KeyModifiers.Ctrl | KeyModifiers.Shift, "B").Warning, Is.Null);
        Assert.That(Keys(KeyModifiers.Alt, "B").Warning, Is.Null);
        Assert.That(Keys(KeyModifiers.Ctrl, "F5").Warning, Is.Null);
        Assert.That(KeyCombo.CtrlEsc.Warning, Is.Null);
        Assert.That(Keys(KeyModifiers.Ctrl | KeyModifiers.Alt, "E").Warning, Is.Null, "AltGr + E still types the euro sign");
    }

    [Test]
    public void TypingWithAltGrIsNoShortcut()
    {
        const KeyModifiers both = KeyModifiers.Ctrl | KeyModifiers.Alt;
        Assert.That(KeyCombo.AreHeld(both, both, isRightAltDown: false), Is.True);
        Assert.That(KeyCombo.AreHeld(both, both, isRightAltDown: true), Is.False, "Windows says Ctrl and Alt for AltGr");
        Assert.That(KeyCombo.AreHeld(KeyModifiers.Alt, KeyModifiers.Alt, isRightAltDown: true), Is.True, "a keyboard without AltGr");
        Assert.That(KeyCombo.AreHeld(KeyModifiers.Alt, KeyModifiers.Alt | KeyModifiers.Shift, isRightAltDown: false), Is.False);
    }

    [Test]
    public void AKeyThatIsHeldDownIsOnePress()
    {
        var held = new HeldKey();
        held.Down(66, 1000);
        Assert.That(held.Repeats(66, 1500), Is.True);
        Assert.That(held.Repeats(66, 1530), Is.True);
        Assert.That(held.Repeats(77, 1540), Is.False);
        held.Up(66);
        Assert.That(held.Repeats(66, 1560), Is.False, "pressed again");
        held.Down(66, 2000);
        Assert.That(held.Repeats(66, 2000 + HeldKey.LongestPauseMs + 1), Is.False, "its release was missed");
    }

    [Test]
    public void NoTwoShortcutsShareKeysFromTheStart()
    {
        var all = Enum.GetValues<ShortcutUse>().Select(KeyCombo.Standard).OfType<KeyCombo>().ToList();
        Assert.That(all, Is.Unique);
        Assert.That(all.All(combo => combo.IsAllowed), Is.True);
    }

    [Test]
    public void TheKeyForNotesCameLater_SoItLeavesTheirOwnChoicesAlone()
    {
        using var folder = new NameCheckTests.TempFolder();
        string file = Path.Combine(folder.Path, "settings.json");
        var usual = KeyCombo.Standard(ShortcutUse.Notes)!;
        Assert.That(usual.Name, Is.EqualTo("Alt + Shift + N"), "Ctrl and Alt together type letters on some keyboards");
        var state = folder.NewState(new InMemorySecretStore());
        Assert.That(state.Shortcuts.GetValueOrDefault(ShortcutUse.Notes), Is.EqualTo(usual), "or it is never asked for");
        state.MuteKeys = usual;
        Assert.That(state.NotesKeys, Is.Null, "that is their key for something else");
        Assert.That(state.MuteKeys, Is.EqualTo(usual));
        state.NotesKeys = Keys(KeyModifiers.Alt, "K");
        Assert.That(SettingsStore.Load(file).NotesHotkey, Is.EqualTo("Alt+K"));
        state.NotesKeys = null;
        state.MuteKeys = null;
        Assert.That(state.NotesKeys, Is.Null, "removed stays removed");
    }

    [Test]
    public void KeysThatBensonPressesAreNotForBenson()
    {
        KeyCombo talk = Keys(KeyModifiers.Alt, "M"), other = Keys(KeyModifiers.Alt, "B");
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var presses = new List<(KeyCombo Combo, DateTime At)> { (talk, start) };
        Assert.That(KeyCombo.IsOwnPress(other, start.AddSeconds(0.1), presses), Is.False);
        Assert.That(KeyCombo.IsOwnPress(talk, start.AddSeconds(0.1), presses), Is.True);
        Assert.That(KeyCombo.IsOwnPress(talk, start.AddSeconds(0.2), presses), Is.False, "the next one is the user's");
        presses = [(talk, start)];
        Assert.That(KeyCombo.IsOwnPress(talk, start.AddSeconds(1), presses), Is.False, "that was long ago");
    }

    [Test]
    public void TheSettingsFileKeepsWhatWasChosen()
    {
        using var folder = new NameCheckTests.TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "settings.json"), """{"CommandBarHotkey":"AltJ","AbortHotkey":"DoubleEscOnly"}""");
        var state = folder.NewState(new InMemorySecretStore());
        Assert.That(state.TalkKeys, Is.EqualTo(Keys(KeyModifiers.Alt, "J")));
        Assert.That(state.StopKeys, Is.Null);

        using var broken = new NameCheckTests.TempFolder();
        File.WriteAllText(Path.Combine(broken.Path, "settings.json"), """{"CommandBarHotkey":3,"AbortHotkey":{"keys":[1]}}""");
        state = broken.NewState(new InMemorySecretStore());
        Assert.That(state.TalkKeys, Is.EqualTo(KeyCombo.AltSpace), "a shortcut that cannot be read is the usual one");
        Assert.That(state.StopKeys, Is.EqualTo(KeyCombo.AltEsc));
    }

    // ---------------- choosing ----------------

    private sealed class Keyboard : HeadlessRunTests.StubInput, IInputInjector
    {
        public new Action<KeyCombo>? Pressed;
        public bool IsTaken;
        public bool ChooseKeys(Action<KeyCombo>? pressed)
        {
            Pressed = pressed;
            return pressed is not null;
        }
        public bool IsFree(KeyCombo keys) => !IsTaken;
    }

    [Test]
    public void PressedKeysBecomeTheShortcut()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        var keyboard = new Keyboard();
        var recorder = new ShortcutRecorder(state, action => action()) { Input = keyboard };
        Assert.That(recorder.ButtonText(ShortcutUse.Talk), Is.EqualTo("Alt + Space"));

        recorder.Toggle(ShortcutUse.Talk);
        Assert.That(recorder.Recording, Is.EqualTo(ShortcutUse.Talk));
        Assert.That(recorder.HearsKeysItself, Is.True);
        Assert.That(recorder.ButtonText(ShortcutUse.Talk), Does.StartWith("Press the keys"));

        keyboard.Pressed!(Keys(KeyModifiers.None, "K"));
        Assert.That(recorder.Recording, Is.EqualTo(ShortcutUse.Talk), "it waits for others");
        Assert.That(recorder.NoteFor(ShortcutUse.Talk).IsProblem, Is.True);
        Assert.That(recorder.NoteFor(ShortcutUse.Stop).Text, Is.Null);
        Assert.That(state.TalkKeys, Is.EqualTo(KeyCombo.AltSpace), "the ones before stay");

        keyboard.Pressed!(Keys(KeyModifiers.Alt, "K"));
        Assert.That(recorder.Recording, Is.Null);
        Assert.That(keyboard.Pressed, Is.Null, "the shortcuts work again");
        Assert.That(state.TalkKeys, Is.EqualTo(Keys(KeyModifiers.Alt, "K")));
        Assert.That(recorder.NoteFor(ShortcutUse.Talk).Text, Is.Null);
    }

    [Test]
    public void EscAloneAndASecondClickLeaveItAsItWas()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        var keyboard = new Keyboard();
        var recorder = new ShortcutRecorder(state, action => action()) { Input = keyboard };
        recorder.Toggle(ShortcutUse.Stop);
        keyboard.Pressed!(Keys(KeyModifiers.None, "Esc"));
        Assert.That(recorder.Recording, Is.Null);
        recorder.Toggle(ShortcutUse.Stop);
        recorder.Toggle(ShortcutUse.Stop);
        Assert.That(recorder.Recording, Is.Null);
        Assert.That(state.StopKeys, Is.EqualTo(KeyCombo.AltEsc));
    }

    [Test]
    public void AShortcutCanBeRemovedAndBroughtBack()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        var keyboard = new Keyboard();
        var recorder = new ShortcutRecorder(state, action => action()) { Input = keyboard };
        recorder.Set(ShortcutUse.Talk, null);
        Assert.That(state.TalkKeys, Is.Null);
        Assert.That(recorder.ButtonText(ShortcutUse.Talk), Is.EqualTo("None"));

        keyboard.IsTaken = true;
        Assert.That(recorder.Choose(ShortcutUse.Talk, KeyCombo.AltSpace), Is.False);
        Assert.That(state.TalkKeys, Is.Null, "another app has them now");
        keyboard.IsTaken = false;
        Assert.That(recorder.Choose(ShortcutUse.Talk, KeyCombo.AltSpace), Is.True);
        Assert.That(state.TalkKeys, Is.EqualTo(KeyCombo.AltSpace));
    }
}
