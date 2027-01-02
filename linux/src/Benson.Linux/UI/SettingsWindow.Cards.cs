using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>General, Model, Voice, Privacy and Usage as cards, and behind the Advanced card of a page what is rarely needed.</summary>
internal sealed partial class SettingsWindow
{
    /// <summary>What follows the state on the cards that are shown.</summary>
    private Action? _syncUpdate, _syncSource, _syncMicrophone, _syncVoicePack;
    /// <summary>The provider whose key was just found to work, and the one that did not take it.</summary>
    private LLMProviderChoice? _proved, _refused;
    /// <summary>The field for the key of the provider.</summary>
    private TextBox? _keyBox;
    private Control? _sendPermissionsCard;
    private Action? _syncLimit, _syncTime;
    /// <summary>The cards that change with the shortcuts.</summary>
    private readonly List<Action> _shortcutCards = [];

    private static StackPanel Cards(params Control?[] parts) => CardKit.Stack([.. parts.OfType<Control>()]);

    private static CardGrid Beside(double narrowest, params Control?[] cards)
    {
        var grid = new CardGrid(narrowest);
        grid.Children.AddRange(cards.OfType<Control>());
        return grid;
    }

    private Button? AdvancedCard() => _page is { } page && page.Advanced() is { } what ? CardKit.Advanced(what, () => Go(page, null, Part.Advanced)) : null;

    private static T Help<T>(T control, string text) where T : Control
    {
        ToolTip.SetTip(control, text);
        return control;
    }

    // ---------------- General ----------------

    private StackPanel BuildGeneral()
    {
        _shortcutStatus = CardKit.Note(null, isProblem: true);
        ShowShortcutStatus();
        return Cards(
            BuildBar(),
            CardKit.Heading(SettingsCards.Shortcuts),
            Beside(SettingsCards.Usual, [.. SettingsCards.ShortcutCards.Select(card => ShortcutCard(card.Use, card.Title, card.Use == ShortcutUse.Stop && !_host.SeesInput ? "Whatever it is doing." : card.Detail))]),
            _shortcutStatus,
            _host.DesktopHoldsShortcuts ? CardKit.Note($"On Wayland your desktop holds the shortcuts, not {AssistantName.Current}: it asks you once for each, and may keep the keys it has. Change them in its keyboard settings.") : null,
            CardKit.Heading(SettingsCards.You),
            Beside(SettingsCards.Usual, CallsYouCard(), PersonalityCard(), LoginCard(), UpdateCard()),
            AdvancedCard());
    }

    /// <summary>A picture of the bar, and right below it what changes it.</summary>
    private Border BuildBar()
    {
        var picture = new BarPicture(_state);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), Margin = new Thickness(8, 7) };
        void Add(string title, string detail, bool isOn, Action<bool> turn)
        {
            var toggle = CardKit.Switch(title, isOn, on => { turn(on); picture.Sync(); });
            var part = Help(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, HorizontalAlignment = HorizontalAlignment.Center, Children = { UiKit.Words(title, 13, UiKit.White, FontWeight.SemiBold), toggle } }, detail);
            Grid.SetColumn(part, row.Children.Count);
            row.Children.Add(part);
        }
        Add(SettingsCards.ShowBar, SettingsCards.ShowBarDetail, _state.AlwaysShowCommandBar, on => _state.AlwaysShowCommandBar = on);
        Add(MascotText.Title, MascotText.Detail, _state.ShowsMascot, on => _state.ShowsMascot = on);
        Add(Tips.Title, Tips.Detail, _state.ShowsTips, on => _state.ShowsTips = on);
        _shortcutCards.Add(picture.Sync);
        return CardKit.Card(new StackPanel { Children = { picture, row } }, 0);
    }

    /// <summary>The keys of a shortcut. A click anywhere on it, then the new keys.</summary>
    private Panel ShortcutCard(ShortcutUse use, string title, string detail)
    {
        var place = new ContentControl();
        var words = new CardWords(new CardText(string.Empty, title, detail));
        var note = UiKit.Words(string.Empty, 11.5, UiKit.Muted, wrap: true);
        var card = CardKit.Pressable(new StackPanel { Spacing = 9, Children = { place, words, note } }, () => _recorder.Toggle(use));
        (card.Name, card.Tag) = ("ShortcutCard", use);
        // Beside the button, not in it: these do not wait for keys.
        var usual = UiKit.Button("\u21BA", () => { if (KeyCombo.Standard(use) is { } standard) _recorder.Choose(use, standard); }, tip: $"Back to {KeyCombo.Standard(use)?.Name}");
        (usual.Background, usual.Foreground, usual.Padding) = (UiKit.Transparent, UiKit.Muted, new Thickness(5, 1));
        AutomationProperties.SetName(usual, $"{title}: back to the usual shortcut");
        var remove = CardKit.Cross(SettingsCards.NoKeyForThis, () => _recorder.Set(use, null), UiKit.Muted);
        AutomationProperties.SetName(remove, $"{title}: remove the shortcut");
        var side = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 7, 0), Children = { usual, remove } };
        var whole = new Panel { Children = { card, side } };
        void Sync()
        {
            var combo = _state.KeysFor(use);
            bool isRecording = _recorder.Recording == use, isPointedAt = whole.IsPointerOver;
            place.Content = isRecording ? SettingsPictures.NoKeys(SettingsCards.PressKeys, CardKit.Link) : combo is null ? SettingsPictures.NoKeys(SettingsCards.NoKey, UiKit.Muted) : SettingsPictures.Keys(combo.Caps);
            CardKit.Choose(card, isRecording);
            Point();
            usual.IsVisible = combo != KeyCombo.Standard(use) && !isRecording;
            var (text, isProblem) = _recorder.NoteFor(use);
            (note.Text, note.IsVisible, note.Foreground) = (text ?? string.Empty, text is not null, isProblem ? UiKit.Amber : UiKit.Muted);
            AutomationProperties.SetName(card, $"{title}: {combo?.Name ?? "no key"}. {detail} Press, then press the new keys");
        }
        void Point()
        {
            bool isRecording = _recorder.Recording == use, isPointedAt = whole.IsPointerOver;
            if (isRecording) words.Offer(SettingsCards.LeavesKeys);
            else if (isPointedAt) words.Offer(SettingsCards.ClickToChange);
            else words.Say(detail);
            // There for whoever goes from one to the next with the keyboard.
            remove.IsVisible = _state.KeysFor(use) is not null && !isRecording;
            remove.Opacity = isPointedAt || remove.IsFocused ? 1 : 0;
        }
        whole.PointerEntered += (_, _) => Point();
        whole.PointerExited += (_, _) => Point();
        remove.GotFocus += (_, _) => Point();
        remove.LostFocus += (_, _) => Point();
        Sync();
        _shortcutCards.Add(Sync);
        return whole;
    }

    private Border CallsYouCard()
    {
        var callMe = CallMe();
        (callMe.MinWidth, callMe.MaxWidth, callMe.TextAlignment) = (0, 92, TextAlignment.Center);
        var card = CardKit.Card(SettingsCards.CallsYou, callMe);
        callMe.HorizontalAlignment = HorizontalAlignment.Stretch;
        return card;
    }

    private Border PersonalityCard()
    {
        var write = Help(UiKit.Button(SettingsCards.WriteIt, () => _host.OpenPersonaFile?.Invoke()), "Opens persona.md");
        write.IsVisible = _state.Persona == Persona.Own;
        return Help(CardKit.Card(SettingsCards.Personality, null, CardKit.Wide(SettingsCards.Personality.Title, PersonalityChoice(write)), write), $"Changes only how replies are worded, never what {AssistantName.Current} does or asks.");
    }

    private Border LoginCard()
    {
        var words = new CardWords(SettingsCards.OpenAtLogin);
        var toggle = CardKit.Switch(SettingsCards.OpenAtLogin.Title, _host.LaunchAtLogin(), on =>
        {
            _launchAtLoginChoice = on;
            if (_host.SetLaunchAtLogin(on)) words.Say(SettingsCards.OpenAtLogin);
            else words.Say("That did not work here.", isProblem: true);
        });
        toggle.Name = "LaunchAtLogin";
        return CardKit.Card(words, SettingsCards.OpenAtLogin.Icon, toggle);
    }

    private Border UpdateCard()
    {
        var words = new CardWords(SettingsCards.UpdateItself);
        var restart = UiKit.Button(UpdateText.Restart, _host.RestartToUpdate, primary: true);
        _syncUpdate = () =>
        {
            words.Say(SettingsCards.UpdateNow(_state.UpdateStatus));
            restart.IsVisible = _state.UpdateStatus.State == UpdateState.Ready;
        };
        _syncUpdate();
        return Help(CardKit.Card(words, SettingsCards.UpdateItself.Icon, CardKit.Switch(SettingsCards.UpdateItself.Title, _state.UpdatesAutomatically, on => _state.UpdatesAutomatically = on), restart),
            UpdateText.SwitchDetail(_host.UpdatesInstallWhenIdle));
    }

    private StackPanel BuildGeneralAdvanced()
    {
        var holdMode = UiKit.Row("When you hold it", UiKit.Combo(Enum.GetValues<PushToTalkMode>().Select(m => (m, m.DisplayName())), _state.PushToTalkMode, m => _state.PushToTalkMode = m),
            "Give a command, or dictate cleaned-up text.");
        holdMode.IsVisible = _state.PushToTalkTrigger != PushToTalkTrigger.Off;
        Button? copy = null;
        copy = UiKit.Button("Copy config", () =>
        {
            _host.CopyToClipboard(JarvisMcpServer.McpConfigSnippet(Environment.ProcessPath));
            FlashButton(copy!, SettingsCards.Copied, "Copy config");
        });
        return new StackPanel
        {
            Children =
            {
                UiKit.Section(SettingsCards.Shortcuts,
                    ShortcutRow(ShortcutUse.Mute, "Mute the microphone", $"What {AssistantName.Current} is doing goes on, and you can type."),
                    UiKit.Row("Push to talk", UiKit.Combo(Enum.GetValues<PushToTalkTrigger>().Select(t => (t, t.DisplayName())), _state.PushToTalkTrigger, v =>
                    {
                        _state.PushToTalkTrigger = v;
                        holdMode.IsVisible = v != PushToTalkTrigger.Off;
                    }), "Hold this key to speak without the wake phrase."),
                    holdMode,
                    BuildDesktopShortcuts()),
                UiKit.Section("Automation",
                    UiKit.Row("Terminal commands", UiKit.Toggle(_state.AllowShellCommands, v => _state.AllowShellCommands = v),
                        $"Lets {AssistantName.Current} run short bash commands in a clean environment; risky ones always ask. Its own app and tab shortcuts always work.")),
                UiKit.Section("Other AI apps",
                    UiKit.Row("MCP server", copy, $"Lets Claude Code, Codex or Grok Build drive {AssistantName.Current} safely.")),
                UiKit.Section("Setup",
                    UiKit.Row("Run setup again", UiKit.Button("Open setup\u2026", () =>
                    {
                        _runsSetupAgain = true;
                        Go(null);
                    }), "Shows the first-run page: model, microphone and voice pack."))
            }
        };
    }

    // ---------------- Model ----------------

    private StackPanel BuildModel()
    {
        bool isPro = ShownProvider == LLMProviderChoice.Pro;
        // The card of the plan stands in for the one of the key, or below it where the plan is not in use.
        Control source = isPro ? ProCard() : BensonPro.IsOffered(_state) ? CardKit.Stack(SourceCard(), ProCard()) : SourceCard();
        bool isThere = SettingsCards.Source(_state, ShownProvider).IsThere;
        return Cards(
            // Without it nothing else here matters.
            isThere ? null : source,
            CardKit.Heading(SettingsCards.WhichAI),
            ModelCards(),
            CardKit.Note(SettingsCards.ModelNote(_state)),
            isThere ? source : null,
            CardKit.Heading(SettingsCards.HowHard),
            EffortCards(),
            CardKit.Note(SettingsCards.EffortNote(_state)),
            AdvancedCard());
    }

    /// <summary>The models of the provider in use, and at the end the way to all the others. The setup asks for no more than it needs.</summary>
    private CardGrid ModelCards()
    {
        var picks = SettingsCards.Models(_state, ShownProvider);
        return Beside(SettingsCards.OfModel, [.. picks.Where(pick => _page is not null || pick.IsChosen || pick.Choose is not null).Select(pick => Help(
            new PickCard(pick.Id, pick.Name, pick.Badge, pick.Detail, new SettingsIcon(pick.Icon, CardKit.IconSize), pick.IsChosen, () =>
            {
                if (pick.Opens == PickOpens.List && _page is not null) Go(SettingsTab.Model, null, Part.Models);
                else if (pick.Opens == PickOpens.Advanced && _page is not null) Go(SettingsTab.Model, null, Part.Advanced);
                else if (pick.Choose is { } choose && !pick.IsChosen)
                {
                    choose();
                    RebuildOn(pick.Id);
                }
            }), pick.Id.Length > 0 ? pick.Id : pick.Name))]);
    }

    /// <summary>The page is built anew, and who goes through it with the keyboard stays where they were.</summary>
    private void RebuildOn(string id) => Dispatcher.UIThread.Post(() =>
    {
        bool hadFocus = FocusManager?.GetFocusedElement() is PickCard;
        Rebuild();
        if (hadFocus) Dispatcher.UIThread.Post(() => FindPick(id)?.Focus(), DispatcherPriority.Loaded);
    });

    private PickCard? FindPick(string id) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_body).OfType<PickCard>().FirstOrDefault(card => card.Tag as string == id);

    /// <summary>Everything OpenRouter has, and a model by its ID.</summary>
    private StackPanel BuildModelList()
    {
        void Choose(string id)
        {
            _state.OpenRouterModelId = id;
            Dispatcher.UIThread.Post(() => Go(SettingsTab.Model));
        }
        var section = UiKit.Section(null);
        var rows = (StackPanel)section.Child!;
        if (_host.LoadModels is { } load) rows.Children.Add(new OpenRouterModelList(_state.OpenRouterModelId, load, Choose));
        rows.Children.Add(UiKit.Row("Model ID", TextField(_state.OpenRouterModelId, v => _state.OpenRouterModelId = v), $"For example {OpenRouterCatalog.DefaultModel}."));
        return new StackPanel { Children = { section } };
    }

    /// <summary>Where the model comes from, whether that works, and what to do about it.</summary>
    private Border SourceCard()
    {
        var provider = ShownProvider;
        var source = SettingsCards.Source(_state, provider);
        bool isRouter = provider == LLMProviderChoice.OpenRouter && !source.IsThere;
        var words = new CardWords(new CardText(string.Empty, source.Title, source.Detail)) { VerticalAlignment = VerticalAlignment.Center };
        var works = CardKit.Badge(SettingsCards.Works);
        var cancel = UiKit.Button("Cancel", _signIn.Cancel);
        var paste = UiKit.Button(SettingsCards.PasteKey, () => OpenProvider(true));
        var act = UiKit.Button(source.Button, () =>
        {
            if (isRouter) _ = SignInAsync(null);
            else OpenProvider(!source.IsThere);
        }, primary: !source.IsThere);
        act.Name = "SourceButton";
        void Sync()
        {
            bool isWaiting = isRouter && _signIn.IsWaiting, isRejected = source.IsThere && (_refused == provider || _state.WasKeyTurnedDown);
            string? problem = isRejected ? SettingsCards.TurnedDown : isRouter ? _signIn.Problem : null;
            words.Say(problem ?? (isWaiting ? SettingsCards.Approve : source.Detail), problem is not null);
            works.IsVisible = source.IsThere && !isRejected && (_proved == provider || _state.HasAnsweredToday(provider));
            cancel.IsVisible = isWaiting;
            paste.IsVisible = isRouter && !isWaiting;
            act.IsVisible = !isWaiting;
        }
        Sync();
        _syncSource = Sync;
        var side = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { works, cancel, paste, act } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(side, 2);
        var card = CardKit.Card(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children = { new SettingsIcon("privacy", CardKit.IconSize), words, side } });
        card.Name = "SourceCard";
        return card;
    }

    private void OpenProvider(bool atKey)
    {
        Go(SettingsTab.Model, null, Part.Advanced);
        if (atKey) Dispatcher.UIThread.Post(() => _keyBox?.Focus(), DispatcherPriority.Loaded);
    }

    private CardGrid EffortCards()
    {
        var cards = new Dictionary<SimpleEffortLevel, PickCard>();
        foreach (var level in Enum.GetValues<SimpleEffortLevel>())
        {
            var bars = SettingsPictures.Bars((SettingsCards.Speed, SettingsCards.SpeedOf(level), CardKit.Green), (SettingsCards.Care, SettingsCards.CareOf(level), CardKit.Blue));
            cards[level] = Help(new PickCard(level.ToString(), level.ToString(), null, level.ShortDetail(), bars, _state.ReasoningEffort.ToSimpleEffort() == level, () =>
            {
                _state.ReasoningEffort = level.ToReasoningEffort();
                foreach (var (other, card) in cards) card.IsChosen = other == level;
            }), SettingsCards.EffortHelp(level));
        }
        return Beside(SettingsCards.Usual, [.. cards.Values]);
    }

    private StackPanel BuildModelAdvanced()
    {
        var stack = new StackPanel();
        AddProvider(stack);
        if (HelperModels.IsOffered(_state.ProviderChoice, _state.HasJevKey)) stack.Children.Add(UiKit.Section(null, [.. HelperModelRows()]));
        if (_state.ProviderChoice == LLMProviderChoice.OpenRouter) stack.Children.Add(CardKit.Note(OpenRouterCatalog.QuickPickNote));
        return stack;
    }

    // ---------------- Voice ----------------

    private StackPanel BuildVoice()
    {
        var answers = AnswerStep(out var aloud);
        var steps = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*,Auto,*"), ColumnSpacing = 7 };
        foreach (var part in new Control[] { NameStep(), SettingsPictures.Arrow(), ListenStep(), SettingsPictures.Arrow(), answers })
        {
            Grid.SetColumn(part, steps.Children.Count);
            steps.Children.Add(part);
        }
        var speed = SpeedCard();
        aloud(voice => speed.IsVisible = SettingsCards.HasSpeed(voice));
        var sound = Beside(SettingsCards.Usual, MicrophoneCard(), Help(CardKit.Card(SettingsCards.Chimes, CardKit.Switch(SettingsCards.Chimes.Title, _state.EnableChimes, on => _state.EnableChimes = on)), SettingsCards.ChimesHelp), NamesCard(), speed);
        return Cards(MissingCard(), steps, CardKit.Heading(SettingsCards.Sound), sound, AdvancedCard());
    }

    /// <summary>Shown first, while the voice pack is not there.</summary>
    private Border MissingCard()
    {
        var words = new CardWords(new CardText("voice", string.Empty, string.Empty)) { VerticalAlignment = VerticalAlignment.Center };
        var open = UiKit.Button("Open\u2026", () => Go(SettingsTab.Voice, null, Part.Advanced), primary: true);
        Grid.SetColumn(words, 1);
        Grid.SetColumn(open, 2);
        var card = CardKit.Card(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children = { new SettingsIcon("voice", CardKit.IconSize), words, open } });
        card.Name = "MissingVoicePack";
        _syncVoicePack = () =>
        {
            var missing = SettingsCards.MissingVoicePack(_state);
            card.IsVisible = missing is not null;
            if (missing is not null) words.Say(missing);
        };
        _syncVoicePack();
        return card;
    }

    private Border NameStep()
    {
        var bubble = new SpeechBubble(string.Empty, isMine: true);
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var own = OwnWakePhrase();
        ComboBox? combo = null;
        void Sync()
        {
            bool isOwn = combo?.SelectedIndex == combo?.ItemCount - 1;
            var (title, detail) = SettingsCards.Says(_state.WakeWord, isOwn);
            words.Say(new CardText(string.Empty, title, detail));
            bubble.Text = WakePhraseChoice.DisplayNameForPreset(_state.WakeWord);
        }
        combo = CardKit.Wide("Wake phrase", WakePhrase(own));
        combo.SelectionChanged += (_, _) => Sync();
        own.LostFocus += (_, _) => Sync();
        own.TextChanged += (_, _) => { if (own.IsFocused) bubble.Text = own.Text is { Length: > 0 } typed ? typed : SettingsCards.ItsName; };
        Sync();
        return SettingsPictures.Step(1, SettingsCards.YouSay, bubble, words, new StackPanel { Spacing = 7, Children = { combo, own } });
    }

    private Border ListenStep()
    {
        var ring = new MinutesRing(_state.OpenMicMinutes);
        var (title, detail) = SettingsCards.Listens(_state.OpenMicMinutes);
        var words = new CardWords(new CardText(string.Empty, title, detail));
        var choice = UiKit.Combo(OpenMicWindow.Choices.Select(m => (m, OpenMicWindow.Label(m))), _state.OpenMicMinutes, minutes =>
        {
            ring.Minutes = _state.OpenMicMinutes = minutes;
            var (now, then) = SettingsCards.Listens(minutes);
            words.Say(new CardText(string.Empty, now, then));
        });
        return SettingsPictures.Step(2, SettingsCards.ItListens, ring, words, Help(CardKit.Wide("Keep listening for", choice), SettingsCards.ListensHelp));
    }

    /// <param name="followed">Takes what else changes with the choice between text and a voice.</param>
    private Border AnswerStep(out Action<Action<DarianVoiceChoice>> followed)
    {
        var bubble = new SpeechBubble(SettingsCards.Done, isMine: false);
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var preview = UiKit.Button(string.Empty, _host.PreviewVoice);
        preview.Content = SettingsPictures.Loudspeaker(UiKit.White);
        AutomationProperties.SetName(preview, "Preview voice");
        Action<DarianVoiceChoice>? others = null;
        void Sync()
        {
            bool isAloud = _state.VoiceReplyChoice != DarianVoiceChoice.Off;
            var (title, detail, isProblem) = SettingsCards.Answers(_state.VoiceReplyChoice, _state.HasOpenRouterKey);
            words.Say(new CardText(string.Empty, title, detail, IsProblem: isProblem));
            bubble.IsAloud = preview.IsVisible = isAloud;
            others?.Invoke(_state.VoiceReplyChoice);
        }
        var voices = CoreEnumExtensions.VoicesOffered(_state.HasOpenRouterKey, _state.VoiceReplyChoice).Select(v => (v, v == DarianVoiceChoice.Off ? SettingsCards.TextOnly : v.DisplayName())).ToArray();
        var choice = UiKit.Combo(voices, voices.Any(v => v.v == _state.VoiceReplyChoice) ? _state.VoiceReplyChoice : DarianVoiceChoice.Pico, v =>
        {
            _state.VoiceReplyChoice = v;
            Sync();
        });
        followed = follow =>
        {
            others += follow;
            Sync();
        };
        Sync();
        DockPanel.SetDock(preview, Dock.Right);
        preview.Margin = new Thickness(7, 0, 0, 0);
        return SettingsPictures.Step(3, SettingsCards.ItAnswers,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { new BensonMarkView(32) { Figure = _state.MarkFigure }, bubble } }, words,
            new DockPanel { Children = { preview, Help(CardKit.Wide("Read replies aloud", choice), "The named voices run on this computer, except those of Voxtral. System uses speech-dispatcher or eSpeak NG when installed.") } });
    }

    private Border MicrophoneCard()
    {
        var devices = new List<(string, string)> { (string.Empty, "System default") };
        try { devices.AddRange(_host.Devices.GetInputDevices().Select(d => (d.Id, d.Name + (d.IsDefault ? " (default)" : string.Empty)))); } catch { }
        // One that is unplugged stays chosen.
        if (_state.SelectedAudioInputDeviceId is { Length: > 0 } saved && !devices.Exists(d => d.Item1 == saved)) devices.Add((saved, "Saved device (not connected)"));
        var input = UiKit.Combo(devices, _state.SelectedAudioInputDeviceId ?? string.Empty, v => _state.SelectedAudioInputDeviceId = v.Length == 0 ? null : v);
        var words = new CardWords(SettingsCards.Microphone(_state, null));
        var bars = new MicrophoneBars(_state);
        var retry = UiKit.Button("Try again", _host.RetryMicrophone);
        var turnOn = UiKit.Button("Turn on", () => _host.SetListening(true), primary: true);
        _syncMicrophone = () =>
        {
            string? failure = _host.MicFailure();
            words.Say(SettingsCards.Microphone(_state, failure));
            retry.IsVisible = failure is not null;
            turnOn.IsVisible = failure is null && !_state.IsWakeListeningEnabled;
            bars.Hears = failure is null;
        };
        _syncMicrophone();
        return CardKit.Card(words, "mic", bars, Help(CardKit.Wide("Microphone", input), "The built-in mic is used instead of a Bluetooth headset's when both are there."), retry, turnOn);
    }

    /// <summary>The names Benson should get right, each with a cross to take it away. The newest comes first.</summary>
    private Border NamesCard()
    {
        var names = new OwnWords(() => _state.OwnWords, words => _state.OwnWords = words);
        var chips = new WrapPanel { Name = "OwnNames" };
        void Fill()
        {
            chips.Children.Clear();
            foreach (var word in _state.OwnWords.Reverse())
            {
                chips.Children.Add(Help(CardKit.Chip(word.Name, () =>
                {
                    _state.OwnWords = [.. _state.OwnWords.Where(other => other.Name != word.Name)];
                    Fill();
                }), word.Heard.Count == 0 ? word.Name : $"Heard as {string.Join(", ", word.Heard.Select(SettingsText.Quoted))}"));
            }
            chips.IsVisible = chips.Children.Count > 0;
        }
        Fill();
        var add = CardKit.Asks(UiKit.Button(SettingsCards.Add, () => { }), SettingsCards.NameOrWord, "Add", text =>
        {
            names.Add(text);
            Fill();
            // The field stays, for the next one.
            return false;
        });
        AutomationProperties.SetName(add, "Add a name");
        return Help(CardKit.Card(SettingsCards.Names, add, chips), "It also learns one when you type or spell what it misheard.");
    }

    private Border SpeedCard() => CardKit.Card(SettingsCards.VoiceSpeed, null,
        CardKit.Wide("Voice speed", UiKit.Combo(Enum.GetValues<ReplyVoiceSpeed>().Select(s => (s, s.ToString())), _state.ReplyVoiceSpeed, s => _state.ReplyVoiceSpeed = s)));

    private StackPanel BuildVoiceAdvanced()
    {
        // Speech recognition picks itself: Earlybird hears the wake phrase and the voice pack transcribes commands.
        var download = VoicePackDownload();
        _voicePackRemove = UiKit.Button("Remove", _host.RemoveParakeet, destructive: true);
        SyncVoicePackButtons();
        Control[] recognition =
        [
            UiKit.Words("Speech is recognized on this computer.", 12, UiKit.Muted, wrap: true),
            .. _state.Languages.IsOffered ? LanguageRows() : [],
            VoicePackLineText(),
            Side(download, _voicePackRemove)
        ];
        return new StackPanel
        {
            Children =
            {
                UiKit.Section("Listening",
                    UiKit.Row("Listen for the wake word", UiKit.Toggle(_state.IsWakeListeningEnabled, v => _host.SetListening(v)), "Listening pauses by itself while the computer is locked or asleep."),
                    MicLine(),
                    Side(UiKit.Button("Retry microphone", _host.RetryMicrophone))),
                UiKit.Section("Speech recognition", recognition)
            }
        };
    }

    private Action? _syncLanguage;

    /// <summary>For who is not understood well: their own language, with a recognizer made for it.</summary>
    private Control[] LanguageRows()
    {
        var languages = _state.Languages;
        var pick = UiKit.Combo(SpokenLanguageSetup.Choices(_state.SpeechPlan), _state.SpokenLanguage, languages.Pick);
        var note = UiKit.Words(string.Empty, 12, UiKit.Muted, wrap: true);
        var again = UiKit.Button(SpokenLanguageSetup.TryAgain, () => languages.Pick(_state.SpokenLanguage));
        _syncLanguage = () =>
        {
            note.Text = _state.SpokenLanguageNote ?? string.Empty;
            note.IsVisible = _state.SpokenLanguageNote is not null;
            again.IsVisible = _state.SpokenLanguageFailed;
        };
        _syncLanguage();
        return [UiKit.Row(SpokenLanguageSetup.Title, pick, SpokenLanguageSetup.Detail), note, again];
    }

    // ---------------- Privacy ----------------

    private StackPanel BuildPrivacy()
    {
        _sendPermissions = new StackPanel { Spacing = 9 };
        _sendPermissionsCard = CardKit.Card(_sendPermissions);
        FillSendPermissions();
        var (sees, clicks) = _host.CanDo?.Invoke() ?? (true, true);
        return Cards(
            CardKit.Heading(SettingsCards.WhatItCanDo),
            Beside(SettingsCards.OfPermission,
                AbilityCard(SettingsCards.HearsYou, _host.MicFailure() is null, "No microphone is working."),
                AbilityCard(SettingsCards.SeesScreen, sees, "Not possible in this session."),
                AbilityCard(SettingsCards.Clicks, clicks, "Not possible in this session."),
                AbilityCard(SettingsCards.Keys, _host.SeesInput, "Your desktop holds the keys.")),
            CardKit.Heading(SettingsCards.WhenItAsks),
            Beside(SettingsCards.OfQuestion, AsksFirstCard()),
            _sendPermissionsCard,
            CardKit.Heading(SettingsCards.NeverLooksAt),
            HiddenCard(MaskingLine(inSection: false)),
            Help(CardKit.Card(SettingsCards.Remembers, CardKit.Switch(SettingsCards.Remembers.Title, _state.RemembersConversation, on => _state.RemembersConversation = on)), SettingsCards.RemembersHelp),
            AdvancedCard());
    }

    /// <summary>What Benson can do in this session. The desktop decides it, so there is nothing to allow.</summary>
    private static Border AbilityCard(CardText text, bool works, string otherwise) =>
        CardKit.Card(works ? text : text with { Detail = otherwise, IsProblem = true }, works ? CardKit.Badge(SettingsCards.Works) : null);

    private Border AsksFirstCard()
    {
        var toggle = CardKit.Switch(SettingsCards.AsksFirst.Title, _state.RequireVoiceConfirmation, on => _state.RequireVoiceConfirmation = on);
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        var side = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { toggle, new CardWords(SettingsCards.AsksFirst) } };
        Grid.SetColumn(side, 1);
        return Help(CardKit.Card(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, Children = { SettingsPictures.Question(), side } }), SettingsCards.AsksFirstHelp);
    }

    /// <summary>The apps and sites that are hidden, and the place for one more.</summary>
    private Border HiddenCard(Control masking)
    {
        var all = new WrapPanel { Name = "HiddenAppsAndSites" };
        void Fill()
        {
            all.Children.Clear();
            foreach (string name in _state.ExcludedEntries())
            {
                all.Children.Add(new HiddenThing(name, () =>
                {
                    _state.RemoveExcludedEntry(name);
                    Fill();
                }));
            }
            all.Children.Add(HiddenThing.Another(typed =>
            {
                // One list for apps and sites: a web address is kept as its host.
                _state.AddExcludedEntry(typed);
                Dispatcher.UIThread.Post(Fill);
                return true;
            }));
        }
        Fill();
        var card = CardKit.Card(new StackPanel { Spacing = 10, Children = { all, UiKit.Words(SettingsCards.HiddenAlready, 12, UiKit.Muted, wrap: true), masking } });
        return _state.LastRedactionCount > 0 ? Help(card, $"{_state.LastRedactionCount} covered in the last picture.") : card;
    }

    private StackPanel BuildPrivacyAdvanced()
    {
        var section = UiKit.Section(null, UiKit.Words(_host.PlatformSummary(), 12, UiKit.Muted, wrap: true));
        foreach (var (name, value) in _host.Capabilities()) ((StackPanel)section.Child!).Children.Add(UiKit.Row(name, UiKit.Words(value, 12, UiKit.Muted)));
        return new StackPanel { Children = { section } };
    }

    // ---------------- Usage ----------------

    private StackPanel BuildUsage() => Cards([
        .. _state.UsesPro ? ProUsage() : [],
        .. SettingsCards.ShowsCosts(_state) ? CostCards() : [],
        CardKit.Heading(SettingsCards.TimeWith),
        Beside(SettingsCards.OfSpending, TimeCard(SettingsCards.Today, 1), TimeCard(SettingsCards.Days30, 30)),
        CardKit.Heading(SettingsCards.WhatItDid),
        LogCard(),
        ReportCard()
    ]);

    private Control[] CostCards() =>
    [
        CardKit.Heading(_state.UsesPro ? SettingsCards.OwnKeys : SettingsCards.WhatItCosts),
        Beside(SettingsCards.Usual,
            AmountCard(_sessionCost = CardKit.Figure(), SettingsCards.ThisSession, SettingsCards.ThisSessionDetail, UiKit.Button(SettingsCards.NewSession, _host.NewSession, tip: SettingsCards.NewSessionHelp)),
            AmountCard(_monthCost = CardKit.Figure(), SettingsCards.Days30, SettingsCards.Days30Detail),
            AmountCard(_quarterCost = CardKit.Figure(), SettingsCards.Days90, SettingsCards.Days90Detail)),
        Beside(SettingsCards.OfSpending, LimitCard(), ProviderCard())
    ];

    private static Border AmountCard(TextBlock sum, string title, string detail, Control? control = null, Control? more = null)
    {
        // Linux has wider letters: the button beside the amount gets by with less room around its words.
        if (control is Button small) small.Padding = new Thickness(6, 4);
        var top = CardKit.Top(sum, control);
        var rows = new StackPanel { Spacing = 7, Children = { top, new CardWords(new CardText(string.Empty, title, detail)) } };
        if (more is not null) rows.Children.Add(more);
        return CardKit.Card(rows);
    }

    private Border TimeCard(string title, int days)
    {
        var figure = CardKit.Figure();
        var words = new CardWords(new CardText(string.Empty, title, string.Empty));
        void Sync()
        {
            var (seconds, commands) = _state.TimeWithBenson(days);
            CardKit.Tell(figure, TimeTogether.Parts(seconds));
            words.Say(SettingsCards.Commands(commands));
        }
        _syncTime += Sync;
        Sync();
        return Help(CardKit.Card(new StackPanel { Spacing = 7, Children = { CardKit.Top(figure, null), words } }), SettingsCards.TimeHelp);
    }

    private Border LimitCard()
    {
        var limit = UiKit.Combo(DailyLimitChoices(), _state.DailySpendLimitUsd, v =>
        {
            _state.DailySpendLimitUsd = v;
            ShowSpending();
        });
        limit.MinWidth = 86;
        AutomationProperties.SetName(limit, "Daily spending limit");
        var bar = new ShareBar();
        var today = UiKit.Words(string.Empty, 11.5, UiKit.Muted);
        void Sync()
        {
            double spent = _state.TodaySpendUsd;
            bar.Show(SettingsCards.ShareOfLimit(spent, _state.DailySpendLimitUsd));
            today.Text = SettingsCards.SpentToday(spent, _state.DailySpendLimitUsd);
        }
        _syncLimit = Sync;
        Sync();
        return Help(CardKit.Card(SettingsCards.DailyLimit, limit, bar, today),
            $"A single command that passes {SpendingGuard.FormatUsd(SpendingGuard.FirstCommandCheckpointUsd)} asks before it goes on, too.");
    }

    private Border ProviderCard()
    {
        _providerCost = new StackPanel { Spacing = 5 };
        var card = CardKit.Card(SettingsCards.WhoWasPaid, null, _providerCost);
        _providerRow = card;
        ShowSpending();
        return card;
    }

    private Border LogCard()
    {
        _logText = new SelectableTextBlock { FontFamily = new FontFamily("monospace"), FontSize = 10.5, Foreground = UiKit.Muted, TextWrapping = TextWrapping.Wrap };
        var scroll = new ScrollViewer { Name = "ActivityLog", MaxHeight = 220, Content = _logText };
        // Shown from its end, where the newest line is.
        scroll.Loaded += (_, _) => scroll.ScrollToEnd();
        _logScroll = scroll;
        AutomationProperties.SetName(_logScroll, SettingsCards.ActivityLog.Title);
        _clearLog = UiKit.Button("Clear", _state.ClearLog, tip: "Clear the activity log (in memory and on disk)");
        _clearLog.VerticalAlignment = VerticalAlignment.Center;
        ShowLog();
        var words = new CardWords(SettingsCards.ActivityLog) { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_clearLog, 2);
        return CardKit.Card(new StackPanel
        {
            Spacing = 9,
            Children =
            {
                new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children = { new SettingsIcon(SettingsCards.ActivityLog.Icon, CardKit.IconSize), words, _clearLog } },
                new Border { Background = UiKit.Hex("#0CFFFFFF"), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Child = _logScroll }
            }
        });
    }

    private Border ReportCard()
    {
        Button? copy = null;
        copy = UiKit.Button(SettingsCards.CopyReport, () =>
        {
            _host.CopyToClipboard(_host.DiagnosticsText());
            FlashButton(copy!, SettingsCards.Copied, SettingsCards.CopyReport);
        }, tip: "You can paste it into a GitHub issue.");
        return CardKit.Card(SettingsCards.SomethingWrong, copy);
    }

    private static void FlashButton(Button button, string done, string usual)
    {
        button.Content = done;
        DispatcherTimer.RunOnce(() => button.Content = usual, TimeSpan.FromSeconds(1.8));
    }
}
