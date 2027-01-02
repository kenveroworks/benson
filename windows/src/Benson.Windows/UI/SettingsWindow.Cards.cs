using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Windows.Hands;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>General, Model, Voice, Privacy and Usage as cards, and behind the Advanced card of a page what is rarely needed.</summary>
public sealed partial class SettingsWindow
{
    /// <summary>Each brings one thing on the pages up to date, whether its page shows or not.</summary>
    private readonly List<Action> _follow = [];
    /// <summary>The cards that change with the shortcuts.</summary>
    private readonly List<Action> _shortcutCards = [];
    private readonly AskField _ask = new();
    private Action? _syncSource, _syncMicrophone, _syncHeard, _syncCosts;
    /// <summary>The provider whose key was just found to work, and the one that did not take it.</summary>
    private LLMProviderChoice? _proved, _refused;

    private static CardGrid Beside(double narrowest, params Wpf.UIElement?[] cards)
    {
        var grid = new CardGrid(narrowest);
        foreach (var card in cards)
            if (card is not null) grid.Children.Add(card);
        return grid;
    }

    private CardButton? AdvancedCard(SettingsTab page) => page.Advanced() is { } what ? CardKit.Advanced(what, () => Go(page, null, Part.Advanced)) : null;

    private static T Help<T>(T control, string text) where T : Wpf.FrameworkElement
    {
        control.ToolTip = text;
        return control;
    }

    /// <summary>Now, and whenever something changes.</summary>
    private void Follow(Action sync)
    {
        _follow.Add(sync);
        Quietly(sync);
    }

    /// <summary>What a switch shows then is not what the user chose just now.</summary>
    private void Quietly(Action show)
    {
        bool before = _isSyncing;
        _isSyncing = true;
        try { show(); }
        finally { _isSyncing = before; }
    }

    private WpfControls.CheckBox Switch(string name, Func<bool> now, Action<bool> turn)
    {
        var toggle = Switch(name, now(), turn);
        Follow(() => toggle.IsChecked = now());
        return toggle;
    }

    private WpfControls.ComboBox Combo<T>(string name, IEnumerable<(T Value, string Label)> choices, Func<T> now, Action<T> pick, double width = ControlWidth) where T : notnull
    {
        var combo = Combo(name, choices, now(), pick, width);
        Follow(() => SelectComboByTag(combo, now()));
        return combo;
    }

    private static WpfControls.Button Primary(string text, Action act) =>
        WpfHelpers.MakeModernButton(text, act, cornerRadius: 6, padding: new Wpf.Thickness(12, 4, 12, 4), fontSize: 12, isPrimary: true);

    /// <summary>Says for a moment that it is done.</summary>
    private WpfControls.Button CopyButton(string text, Action copy)
    {
        WpfControls.Button button = null!;
        button = Small(text, () =>
        {
            copy();
            button.Content = SettingsCards.Copied;
            FlashLater(1800, () => button.Content = text);
        });
        return button;
    }

    // MARK: - General

    private SpacedRows BuildGeneral() => CardKit.Stack(
        BuildBar(),
        CardKit.Heading(SettingsCards.Shortcuts),
        Beside(SettingsCards.Usual, [.. SettingsCards.ShortcutCards.Select(card => ShortcutCard(card.Use, card.Title, card.Detail))]),
        CardKit.Heading(SettingsCards.You),
        Beside(SettingsCards.Usual, CallsYouCard(), PersonalityCard(), LoginCard(), UpdateCard()),
        AdvancedCard(SettingsTab.General));

    /// <summary>A picture of the bar, and right below it what changes it.</summary>
    private WpfControls.Border BuildBar()
    {
        var picture = new BarPicture(_appState);
        var row = new WpfControls.Grid { Margin = new Wpf.Thickness(8, 11, 8, 11) };
        void Add(string title, string detail, Func<bool> now, Action<bool> turn)
        {
            var part = Help(CardKit.Line(9, CardKit.Words(title, 13, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold), Switch(title, now, turn)), detail);
            part.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
            WpfControls.Grid.SetColumn(part, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            row.Children.Add(part);
        }
        Add(SettingsCards.ShowBar, SettingsCards.ShowBarDetail, () => _appState.AlwaysShowCommandBar, on => _appState.AlwaysShowCommandBar = on);
        Add(MascotText.Title, MascotText.Detail, () => _appState.ShowsMascot, on => _appState.ShowsMascot = on);
        Add(Tips.Title, Tips.Detail, () => _appState.ShowsTips, on => _appState.ShowsTips = on);
        Follow(picture.Sync);
        return CardKit.Card(new WpfControls.StackPanel { Children = { picture, row } }, 0);
    }

    /// <summary>The keys of a shortcut. A click anywhere on it, then the new keys.</summary>
    private WpfControls.Grid ShortcutCard(ShortcutUse use, string title, string detail)
    {
        var place = new WpfControls.Border();
        var words = new CardWords(new CardText(string.Empty, title, detail));
        var note = CardKit.Words(string.Empty, 11.5, WpfHelpers.TextSecondaryBrush, wrap: true);
        var card = new CardButton(CardKit.Stack(9, place, words, note), () => _recorder.Toggle(use));
        // Beside the button, not in it: these do not wait for keys.
        var usual = WpfHelpers.MakeModernButton("\u21BA", () => { if (KeyCombo.Standard(use) is { } standard) _recorder.Choose(use, standard); }, cornerRadius: 9, padding: new Wpf.Thickness(5, 1, 5, 2),
            background: WpfHelpers.TransparentBrush, foreground: WpfHelpers.TextSecondaryBrush, borderBrush: WpfHelpers.TransparentBrush, fontSize: 13, toolTip: $"Back to {KeyCombo.Standard(use)?.Name}");
        WpfAutomation.AutomationProperties.SetName(usual, $"{title}: back to the usual shortcut");
        var remove = CardKit.Cross(SettingsCards.NoKeyForThis, () => _recorder.Set(use, null), WpfHelpers.TextSecondaryBrush);
        WpfAutomation.AutomationProperties.SetName(remove, $"{title}: remove the shortcut");
        var side = CardKit.Line(2, usual, remove);
        (side.HorizontalAlignment, side.VerticalAlignment, side.Margin) = (Wpf.HorizontalAlignment.Right, Wpf.VerticalAlignment.Top, new Wpf.Thickness(0, 7, 7, 0));
        var whole = new WpfControls.Grid { Background = WpfHelpers.TransparentBrush, Children = { card, side } };
        string? drawn = null;
        void Sync()
        {
            var combo = _appState.KeysFor(use);
            bool isRecording = _recorder.Recording == use;
            string now = isRecording ? SettingsCards.PressKeys : combo?.Name ?? SettingsCards.NoKey;
            if (now != drawn)
                place.Child = isRecording ? SettingsPictures.NoKeys(now, WpfHelpers.AccentBlueBrush) : combo is null ? SettingsPictures.NoKeys(now, WpfHelpers.TextSecondaryBrush) : SettingsPictures.Keys(combo.Caps);
            drawn = now;
            card.IsChosen = isRecording;
            usual.Visibility = CardKit.Shown(combo != KeyCombo.Standard(use) && !isRecording);
            var (text, isProblem) = _recorder.NoteFor(use);
            CardKit.Say(note, text);
            note.Foreground = isProblem ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextSecondaryBrush;
            WpfAutomation.AutomationProperties.SetName(card, $"{title}: {combo?.Name ?? "no key"}. {detail} Press, then press the new keys");
            Point();
        }
        void Point()
        {
            bool isRecording = _recorder.Recording == use, isPointedAt = whole.IsMouseOver;
            card.IsPointedAt = isPointedAt;
            if (isRecording) words.Offer(SettingsCards.LeavesKeys);
            else if (isPointedAt) words.Offer(SettingsCards.ClickToChange);
            else words.Say(detail);
            // There for whoever goes from one to the next with the keyboard.
            remove.Visibility = CardKit.Shown(_appState.KeysFor(use) is not null && !isRecording);
            remove.Opacity = isPointedAt || remove.IsKeyboardFocused ? 1 : 0;
        }
        whole.MouseEnter += (_, _) => Point();
        whole.MouseLeave += (_, _) => Point();
        remove.IsKeyboardFocusedChanged += (_, _) => Point();
        Sync();
        _shortcutCards.Add(Sync);
        return whole;
    }

    private WpfControls.Border CallsYouCard()
    {
        var (holder, name, hint) = WpfHelpers.MakeDarkTextBox("Nothing", _appState.CallMe, width: 80);
        name.MaxLength = Personas.LongestName;
        name.TextAlignment = Wpf.TextAlignment.Center;
        hint.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        WpfAutomation.AutomationProperties.SetName(name, $"What {AssistantName.Current} calls you");
        OnCommit(name, () => { _appState.CallMe = name.Text; name.Text = _appState.CallMe; });
        Follow(() => { if (!name.IsKeyboardFocusWithin) name.Text = _appState.CallMe; });
        return CardKit.Card(SettingsCards.CallsYou, holder);
    }

    private WpfControls.Border PersonalityCard()
    {
        var write = Help(Small(SettingsCards.WriteIt, () => new PersonaFile().OpenInDefaultEditor(_tools)), "Opens persona.md");
        write.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        var choice = Combo(SettingsCards.Personality.Title, Personas.All.Select(static p => (p, p.DisplayName())), () => _appState.Persona, p => _appState.Persona = p);
        foreach (var item in choice.Items.OfType<WpfControls.ComboBoxItem>()) item.ToolTip = item.Tag is Persona persona ? persona.Style() : null;
        Follow(() => write.Visibility = CardKit.Shown(_appState.Persona == Persona.Own));
        return Help(CardKit.Card(SettingsCards.Personality, null, CardKit.Wide(choice), write), $"Changes only how replies are worded, never what {AssistantName.Current} does or asks.");
    }

    private WpfControls.Border LoginCard()
    {
        var words = new CardWords(SettingsCards.OpenAtLogin);
        WpfControls.CheckBox toggle = null!;
        toggle = Switch(SettingsCards.OpenAtLogin.Title, () => LaunchAtLogin.IsEnabled, on =>
        {
            try
            {
                LaunchAtLogin.Set(on);
                words.Say(SettingsCards.OpenAtLogin);
            }
            catch (Exception ex)
            {
                words.Say($"That did not work here: {ex.Message}", isProblem: true);
                Quietly(() => toggle.IsChecked = LaunchAtLogin.IsEnabled);
            }
        });
        return CardKit.Card(words, SettingsCards.OpenAtLogin.Icon, toggle);
    }

    private WpfControls.Border UpdateCard()
    {
        var words = new CardWords(SettingsCards.UpdateItself);
        var progress = new WpfControls.ProgressBar { IsIndeterminate = true, Height = 3, BorderThickness = new Wpf.Thickness(0) };
        var restart = Primary(UpdateText.Restart, () => OnRestartToUpdate?.Invoke());
        restart.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        Follow(() =>
        {
            var status = _appState.UpdateStatus;
            words.Say(SettingsCards.UpdateNow(status));
            progress.Visibility = CardKit.Shown(status.State is UpdateState.Downloading or UpdateState.Installing);
            restart.Visibility = CardKit.Shown(status.State == UpdateState.Ready);
        });
        return Help(CardKit.Card(words, SettingsCards.UpdateItself.Icon, Switch(SettingsCards.UpdateItself.Title, () => _appState.UpdatesAutomatically, on => _appState.UpdatesAutomatically = on), progress, restart),
            UpdateText.SwitchDetail(installsWhenIdle: true));
    }

    private SpacedRows BuildGeneralAdvanced()
    {
        var holdMode = Row("When you hold it", "Give a command, or dictate cleaned-up text.",
            Combo("When you hold it", Enum.GetValues<PushToTalkMode>().Select(static m => (m, m.DisplayName())), () => _appState.PushToTalkMode, m => _appState.PushToTalkMode = m));
        Follow(() => holdMode.Visibility = CardKit.Shown(_appState.PushToTalkTrigger != PushToTalkTrigger.Off));
        return CardKit.Stack(
            Section(SettingsCards.Shortcuts,
                ShortcutRow(ShortcutUse.Mute, "Mute the microphone", $"What {AssistantName.Current} is doing goes on, and you can type."),
                Row("Push to talk", "Hold this key to speak without the wake phrase.",
                    Combo("Push to talk", Enum.GetValues<PushToTalkTrigger>().Select(static t => (t, t.DisplayName())), () => _appState.PushToTalkTrigger, t => _appState.PushToTalkTrigger = t)),
                holdMode),
            Section("Automation",
                SwitchRow("Terminal commands", $"Lets {AssistantName.Current} run PowerShell commands and scripts; risky ones always ask. Its own app and tab shortcuts always work.",
                    () => _appState.AllowShellCommands, on => _appState.AllowShellCommands = on)),
            Section("Other AI apps",
                Row("MCP server", $"Lets Claude Code, Codex or Grok Build drive {AssistantName.Current} safely (Benson.exe --mcp).", CopyButton("Copy config", () => CopyText(JarvisMcpServer.McpConfigSnippet())))),
            _onRerunSetup is { } setup ? Section("Setup", Row("Run setup again", "Model, microphone and voice pack, step by step.", Small("Open setup\u2026", setup))) : null);
    }

    // MARK: - Model

    private SpacedRows BuildModel()
    {
        var ofKey = SourceCard();
        // The card of the plan stands in for it, or below it where the plan is not in use.
        Follow(() => ofKey.Visibility = CardKit.Shown(_appState.ProviderChoice != LLMProviderChoice.Pro));
        var source = CardKit.Stack(ofKey, ProCard());
        WpfControls.Border first = new(), after = new();
        // Without it nothing else here matters.
        Follow(() =>
        {
            var place = SettingsCards.Source(_appState).IsThere ? after : first;
            if (place.Child == source) return;
            (first.Child, after.Child) = (null, null);
            place.Child = source;
        });
        SettingWords ofModel = CardKit.Note(null), ofEffort = CardKit.Note(null);
        Follow(() =>
        {
            CardKit.Say(ofModel, SettingsCards.ModelNote(_appState));
            CardKit.Say(ofEffort, SettingsCards.EffortNote(_appState));
        });
        return CardKit.Stack(
            first,
            CardKit.Heading(SettingsCards.WhichAI),
            ModelCards(),
            ofModel,
            after,
            CardKit.Heading(SettingsCards.HowHard),
            EffortCards(),
            ofEffort,
            AdvancedCard(SettingsTab.Model));
    }

    /// <summary>The models of the provider in use, and at the end the way to all the others.</summary>
    private CardGrid ModelCards()
    {
        var grid = new CardGrid(SettingsCards.OfModel);
        IReadOnlyList<ModelPick> shown = [];
        static (string, string, string?, string, PickOpens) What(ModelPick pick) => (pick.Id, pick.Name, pick.Badge, pick.Detail, pick.Opens);
        Follow(() =>
        {
            var picks = SettingsCards.Models(_appState);
            // The same ones stay, and with them the place of whoever goes through them with the keyboard.
            if (!picks.Select(What).SequenceEqual(shown.Select(What)))
            {
                grid.Children.Clear();
                foreach (var pick in picks)
                {
                    PickCard card = null!;
                    card = Help(new PickCard(pick.Name, pick.Badge, pick.Detail, new SettingsIcon(pick.Icon, CardKit.IconSize), pick.IsChosen, () =>
                    {
                        if (pick.Opens == PickOpens.List) Go(SettingsTab.Model, null, Part.Models);
                        else if (pick.Opens == PickOpens.Advanced) Go(SettingsTab.Model, null, Part.Advanced);
                        else if (!card.IsChosen) pick.Choose?.Invoke();
                    }), pick.Id.Length > 0 ? pick.Id : pick.Name);
                    grid.Children.Add(card);
                }
            }
            shown = picks;
            for (int i = 0; i < picks.Count; i++)
                if (grid.Children[i] is PickCard card && card.IsChosen != picks[i].IsChosen) card.IsChosen = picks[i].IsChosen;
        });
        return grid;
    }

    /// <summary>Everything OpenRouter has, and a model by its ID.</summary>
    private SpacedRows BuildModelList()
    {
        _openRouterPicker = new OpenRouterModelPickerControl { SelectedModelId = _appState.OpenRouterModelId };
        _openRouterPicker.SelectionChanged += id =>
        {
            if (_isSyncing || string.IsNullOrWhiteSpace(id)) return;
            _appState.OpenRouterModelId = id;
            Go(SettingsTab.Model);
        };
        Follow(() => _openRouterPicker.SelectedModelId = _appState.OpenRouterModelId);
        var (holder, field, _) = WpfHelpers.MakeDarkTextBox(OpenRouterCatalog.DefaultModel, _appState.OpenRouterModelId, width: 300);
        WpfAutomation.AutomationProperties.SetName(field, "Model ID");
        OnCommit(field, () =>
        {
            if (field.Text.Trim() is { Length: > 0 } id) _appState.OpenRouterModelId = id;
            field.Text = _appState.OpenRouterModelId;
        });
        Follow(() => { if (!field.IsKeyboardFocusWithin) field.Text = _appState.OpenRouterModelId; });
        return CardKit.Stack(Section(null, _openRouterPicker, Row("Model ID", $"For example {OpenRouterCatalog.DefaultModel}.", holder)));
    }

    /// <summary>Where the model comes from, whether that works, and what to do about it.</summary>
    private WpfControls.Border SourceCard()
    {
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var works = CardKit.Badge(SettingsCards.Works);
        var cancel = Small("Cancel", _signIn.Cancel);
        var paste = Small(SettingsCards.PasteKey, () => OpenProvider(atKey: true));
        var change = Small(SettingsCards.Change, () => OpenProvider(atKey: false));
        var connect = Primary(string.Empty, () =>
        {
            if (_appState.ProviderChoice == LLMProviderChoice.OpenRouter) _ = SignInAsync();
            else OpenProvider(atKey: true);
        });
        void Sync()
        {
            var source = SettingsCards.Source(_appState);
            var provider = _appState.ProviderChoice;
            bool isRouter = provider == LLMProviderChoice.OpenRouter && !source.IsThere, isWaiting = isRouter && _signIn.IsWaiting;
            bool isRejected = source.IsThere && (_refused == provider || _appState.WasKeyTurnedDown);
            string? problem = isRejected ? SettingsCards.TurnedDown : isRouter ? _signIn.Problem : null;
            words.Say(new CardText(string.Empty, source.Title, problem ?? (isWaiting ? SettingsCards.Approve : source.Detail), IsProblem: problem is not null));
            works.Visibility = CardKit.Shown(source.IsThere && !isRejected && (_proved == provider || _appState.HasAnsweredToday(provider)));
            cancel.Visibility = CardKit.Shown(isWaiting);
            paste.Visibility = CardKit.Shown(isRouter && !isWaiting);
            change.Visibility = CardKit.Shown(source.IsThere);
            connect.Visibility = CardKit.Shown(!source.IsThere && !isWaiting);
            connect.Content = source.Button;
        }
        _syncSource = Sync;
        Follow(Sync);
        return CardKit.Card(CardKit.Across(12, new SettingsIcon("privacy", CardKit.IconSize), words, CardKit.Line(8, works, cancel, paste, change, connect)));
    }

    private void OpenProvider(bool atKey)
    {
        Go(SettingsTab.Model, null, Part.Advanced);
        if (!atKey) return;
        var row = _appState.ProviderChoice.Listed() switch
        {
            LLMProviderChoice.OpenRouter => _openRouterKeyRow,
            LLMProviderChoice.OpenAI => _openAIKeyRow,
            LLMProviderChoice.DeepSeek => _deepSeekKeyRow,
            LLMProviderChoice.Gemini => _geminiKeyRow,
            LLMProviderChoice.Custom => _customKeyRow,
            _ => _anthropicKeyRow
        };
        // Once the page is there.
        Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Input, new Action(() => { if (row.Box.IsVisible) row.Box.Focus(); }));
    }

    /// <summary>There is another key now. Null while nobody knows whether it works.</summary>
    private void KeyChanged(bool? works)
    {
        _appState.ForgetKeyProblem();
        (_proved, _refused) = (works == true ? _appState.ProviderChoice : null, works == false ? _appState.ProviderChoice : null);
        _syncSource?.Invoke();
    }

    private CardGrid EffortCards()
    {
        var cards = new CardGrid();
        foreach (var level in Enum.GetValues<SimpleEffortLevel>())
        {
            var bars = SettingsPictures.Bars((SettingsCards.Speed, SettingsCards.SpeedOf(level), CardKit.Green), (SettingsCards.Care, SettingsCards.CareOf(level), CardKit.Blue));
            bool IsNow() => _appState.ReasoningEffort.ToSimpleEffort() == level;
            var card = Help(new PickCard(level.ToString(), null, level.ShortDetail(), bars, IsNow(), () => _appState.ReasoningEffort = level.ToReasoningEffort()), SettingsCards.EffortHelp(level));
            Follow(() => { if (card.IsChosen != IsNow()) card.IsChosen = IsNow(); });
            cards.Children.Add(card);
        }
        return cards;
    }

    // MARK: - Voice

    private SpacedRows BuildVoice()
    {
        var steps = new WpfControls.Grid();
        void Add(Wpf.FrameworkElement part, bool isArrow = false)
        {
            WpfControls.Grid.SetColumn(part, steps.ColumnDefinitions.Count);
            steps.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = isArrow ? Wpf.GridLength.Auto : new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            if (isArrow) part.Margin = new Wpf.Thickness(7, 0, 7, 0);
            steps.Children.Add(part);
        }
        Add(NameStep());
        Add(SettingsPictures.Arrow(), isArrow: true);
        Add(ListenStep());
        Add(SettingsPictures.Arrow(), isArrow: true);
        Add(AnswerStep());
        var speed = CardKit.Card(SettingsCards.VoiceSpeed, null,
            CardKit.Wide(Combo("Voice speed", Enum.GetValues<ReplyVoiceSpeed>().Select(static s => (s, s.ToString())), () => _appState.ReplyVoiceSpeed, s => _appState.ReplyVoiceSpeed = s)));
        Follow(() => speed.Visibility = CardKit.Shown(SettingsCards.HasSpeed(_appState.VoiceReplyChoice)));
        var chimes = Help(CardKit.Card(SettingsCards.Chimes, Switch(SettingsCards.Chimes.Title, () => _appState.EnableChimes, on => _appState.EnableChimes = on)), SettingsCards.ChimesHelp);
        return CardKit.Stack(MissingCard(), steps, CardKit.Heading(SettingsCards.Sound), Beside(SettingsCards.Usual, MicrophoneCard(), chimes, NamesCard(), speed), AdvancedCard(SettingsTab.Voice));
    }

    /// <summary>Shown first, while the voice pack is not there.</summary>
    private WpfControls.Border MissingCard()
    {
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var card = CardKit.Card(CardKit.Across(12, new SettingsIcon("voice", CardKit.IconSize), words, Primary("Open\u2026", () => Go(SettingsTab.Voice, null, Part.Advanced))));
        Follow(() =>
        {
            var missing = SettingsCards.MissingVoicePack(_appState);
            card.Visibility = CardKit.Shown(missing is not null);
            if (missing is not null) words.Say(missing);
        });
        return card;
    }

    private WpfControls.Border NameStep()
    {
        var bubble = new SpeechBubble(string.Empty, isMine: true);
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        // The phrase stays until another name is typed, so there is always one that Benson listens for.
        bool isNaming = false;
        WakePhraseChoice Now() => isNaming ? WakePhraseChoice.CustomChoice : WakePhraseChoice.From(_appState.WakeWord);
        var (holder, own, _) = WpfHelpers.MakeDarkTextBox(SettingsCards.ForExample);
        WpfAutomation.AutomationProperties.SetName(own, SettingsCards.AnotherName);
        void Sync()
        {
            bool isOwn = Now().IsCustom, isTyping = own.IsKeyboardFocusWithin;
            var (title, detail) = SettingsCards.Says(_appState.WakeWord, isOwn);
            words.Say(new CardText(string.Empty, title, detail));
            holder.Visibility = CardKit.Shown(isOwn);
            if (!isTyping) own.Text = isOwn && !isNaming ? _appState.WakeWord : string.Empty;
            bubble.Text = isTyping ? own.Text.Trim() is { Length: > 0 } typed ? typed : SettingsCards.ItsName : WakePhraseChoice.DisplayNameForPreset(_appState.WakeWord);
        }
        var combo = Combo("Wake phrase", WakePhraseChoice.DefaultPresets.Select(static p => (WakePhraseChoice.FromPreset(p), WakePhraseChoice.DisplayNameForPreset(p))).Append((WakePhraseChoice.CustomChoice, SettingsCards.AnotherName)), Now, choice =>
        {
            isNaming = choice.IsCustom && !WakePhraseChoice.From(_appState.WakeWord).IsCustom;
            if (choice.Preset is { } phrase) _appState.WakeWord = phrase;
            Sync();
            if (isNaming) Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Input, new Action(() => own.Focus()));
        });
        OnCommit(own, () =>
        {
            if (own.Text.Trim() is not { Length: > 0 } name) return;
            isNaming = false;
            _appState.WakeWord = name;
            Quietly(() => SelectComboByTag(combo, Now()));
        });
        own.TextChanged += (_, _) => { if (own.IsKeyboardFocusWithin) Sync(); };
        own.LostKeyboardFocus += (_, _) => Sync();
        Follow(Sync);
        return SettingsPictures.Step(1, SettingsCards.YouSay, bubble, words, CardKit.Stack(7, CardKit.Wide(combo), holder));
    }

    private WpfControls.Border ListenStep()
    {
        var ring = new MinutesRing(_appState.OpenMicMinutes);
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        int drawn = 0;
        Follow(() =>
        {
            if (drawn == _appState.OpenMicMinutes) return;
            ring.Minutes = drawn = _appState.OpenMicMinutes;
            var (title, detail) = SettingsCards.Listens(drawn);
            words.Say(new CardText(string.Empty, title, detail));
        });
        var choice = Combo("Keep listening for", OpenMicWindow.Choices.Select(static m => (m, OpenMicWindow.Label(m))), () => _appState.OpenMicMinutes, m => _appState.OpenMicMinutes = m);
        return SettingsPictures.Step(2, SettingsCards.ItListens, ring, words, Help(CardKit.Wide(choice), SettingsCards.ListensHelp));
    }

    private WpfControls.Border AnswerStep()
    {
        var mark = new BensonMarkView(32);
        var bubble = new SpeechBubble(SettingsCards.Done, isMine: false);
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var preview = WpfHelpers.MakeModernButton(SettingsPictures.Loudspeaker(WpfHelpers.WhiteBrush), () =>
        {
            if (_appState.VoiceReplyChoice != DarianVoiceChoice.Off) _tts.Speak("Ready whenever you need me.", _appState.VoiceReplyChoice);
        }, cornerRadius: 7, padding: new Wpf.Thickness(11, 0, 11, 0));
        preview.Height = 27;
        WpfAutomation.AutomationProperties.SetName(preview, "Preview voice");
        Follow(() =>
        {
            var voice = _appState.VoiceReplyChoice;
            bool isAloud = voice != DarianVoiceChoice.Off, isMissing = isAloud && voice != DarianVoiceChoice.Pico && !_tts.IsDarianBinaryAvailable(voice);
            var (title, detail, isProblem) = SettingsCards.Answers(voice, _appState.HasOpenRouterKey);
            words.Say(new CardText(string.Empty, title, isMissing ? $"The {voice.DisplayName()} voice is missing here, so you hear the Windows voice." : detail, IsProblem: isMissing || isProblem));
            mark.Figure = _appState.MarkFigure;
            bubble.IsAloud = isAloud;
            preview.Visibility = CardKit.Shown(isAloud);
        });
        var offered = CoreEnumExtensions.VoicesOffered(hasOpenRouterKey: true).Concat(new[] { DarianVoiceChoice.Nano, DarianVoiceChoice.Clear }.Where(v => v == _appState.VoiceReplyChoice || _tts.IsDarianBinaryAvailable(v)));
        var choice = Combo("Read replies aloud", offered.Select(static v => (v, v == DarianVoiceChoice.Off ? SettingsCards.TextOnly : v.DisplayName())), () => _appState.VoiceReplyChoice, v => _appState.VoiceReplyChoice = v);
        Follow(() =>
        {
            var voices = CoreEnumExtensions.VoicesOffered(_appState.HasOpenRouterKey, _appState.VoiceReplyChoice);
            foreach (var one in choice.Items.OfType<WpfControls.ComboBoxItem>())
                if (one.Tag is DarianVoiceChoice voice && voice.IsVoxtral()) (one.Visibility, one.IsEnabled) = (CardKit.Shown(voices.Contains(voice)), voices.Contains(voice));
        });
        WpfControls.DockPanel.SetDock(preview, WpfControls.Dock.Right);
        preview.Margin = new Wpf.Thickness(7, 0, 0, 0);
        return SettingsPictures.Step(3, SettingsCards.ItAnswers, CardKit.Line(9, mark, bubble), words,
            new WpfControls.DockPanel { Children = { preview, Help(CardKit.Wide(choice), "The named voices run on this computer, except those of Voxtral.") } });
    }

    private WpfControls.Border MicrophoneCard()
    {
        // Its devices are filled in each time Settings opens.
        _micDeviceCombo = Combo("Microphone", [(string.Empty, "System default")], string.Empty, id => _appState.SelectedAudioInputDeviceId = string.IsNullOrWhiteSpace(id) ? null : id);
        Follow(() => SelectComboByTag(_micDeviceCombo, _appState.SelectedAudioInputDeviceId ?? string.Empty));
        var words = new CardWords(SettingsCards.Microphone(_appState, null));
        var bars = new MicrophoneBars(_appState);
        var retry = Small("Try again", RetryMicrophone);
        var turnOn = Primary("Turn on", () => Listen(true));
        retry.HorizontalAlignment = turnOn.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        _syncMicrophone = () =>
        {
            string? failure = MicFailure();
            words.Say(SettingsCards.Microphone(_appState, failure));
            retry.Visibility = CardKit.Shown(failure is not null);
            turnOn.Visibility = CardKit.Shown(failure is null && !_appState.IsWakeListeningEnabled);
            bars.Hears = failure is null;
        };
        _syncHeard += () => { if (bars.IsVisible) bars.InvalidateVisual(); };
        Follow(_syncMicrophone);
        return CardKit.Card(words, "mic", bars, Help(CardKit.Wide(_micDeviceCombo), "The built-in mic is used instead of a Bluetooth headset's when both are there."), retry, turnOn);
    }

    private const string NotAllowed = "Windows does not allow it.";

    private string? MicFailure()
    {
        try
        {
            if (_getMicFailureDetail?.Invoke() is { } detail && !string.IsNullOrWhiteSpace(detail)) return detail.Trim();
        }
        catch { }
        return _appState.Permissions.Microphone ? null : NotAllowed;
    }

    private void RetryMicrophone()
    {
        _onRetryMicrophone?.Invoke();
        RefreshMicStatus();
    }

    /// <summary>The names Benson should get right, each with a cross to take it away. The newest comes first.</summary>
    private WpfControls.Border NamesCard()
    {
        var names = new OwnWords(() => _appState.OwnWords, words => _appState.OwnWords = words);
        var chips = new WpfControls.WrapPanel();
        string? shown = null;
        void Fill()
        {
            string now = string.Join('\n', _appState.OwnWords.Select(static word => $"{word.Name}\t{string.Join('\t', word.Heard)}"));
            if (now == shown) return;
            shown = now;
            chips.Children.Clear();
            foreach (var word in _appState.OwnWords.Reverse())
            {
                chips.Children.Add(Help(CardKit.Chip(word.Name, () =>
                {
                    _appState.OwnWords = [.. _appState.OwnWords.Where(other => other.Name != word.Name)];
                    Fill();
                }), word.Heard.Count == 0 ? word.Name : $"Heard as {string.Join(", ", word.Heard.Select(SettingsText.Quoted))}"));
            }
            chips.Visibility = CardKit.Shown(chips.Children.Count > 0);
        }
        Follow(Fill);
        WpfControls.Button add = null!;
        add = Small(SettingsCards.Add, () => _ask.Open(add, SettingsCards.NameOrWord, "Add", text =>
        {
            names.Add(text);
            Fill();
            // The field stays, for the next one.
            return false;
        }));
        WpfAutomation.AutomationProperties.SetName(add, "Add a name");
        return Help(CardKit.Card(SettingsCards.Names, add, chips), "It also learns one when you type or spell what it misheard.");
    }

    private SpacedRows BuildVoiceAdvanced()
    {
        var heard = Words(string.Empty);
        _syncHeard += () => heard.Text = _appState.PopoverMetrics.LastHeardPreview is { } last && !string.IsNullOrWhiteSpace(last) ? SettingsText.Quoted(last) : "Nothing yet.";
        return CardKit.Stack(
            Section("Listening",
                Row("Listen for the wake word", "Pauses by itself while the computer is locked or asleep.", ListeningSwitch()),
                Row("Last heard", heard, Small("Retry microphone", RetryMicrophone))),
            BuildSpeech());
    }

    // MARK: - Privacy

    private SpacedRows BuildPrivacy()
    {
        _sendPermissionsCard = CardKit.Card(_sendPermissions);
        Follow(FillSendPermissions);
        return CardKit.Stack(
            CardKit.Heading(SettingsCards.WhatItCanDo),
            Beside(SettingsCards.OfPermission,
                AbilityCard(SettingsCards.HearsYou, static can => can.Microphone, NotAllowed, "Allow\u2026", OpenMicrophonePrivacySettings),
                AbilityCard(SettingsCards.SeesScreen, static can => can.ScreenRecording, "It does not work right now.", "Check again", CheckAgain),
                AbilityCard(SettingsCards.Clicks, static can => can.Accessibility, "It does not work right now.", "Check again", CheckAgain),
                AbilityCard(SettingsCards.Keys, static _ => true, string.Empty, string.Empty, static () => { })),
            CardKit.Heading(SettingsCards.WhenItAsks),
            Beside(SettingsCards.OfQuestion, AsksFirstCard()),
            _sendPermissionsCard,
            CardKit.Heading(SettingsCards.NeverLooksAt),
            HiddenCard(),
            Beside(SettingsCards.OfPrivacy,
                Help(NamedCard(static () => SettingsCards.HidesInShares, Switch(SettingsCards.HidesInShares.Title, () => _appState.StealthOnScreenShare, on => _appState.StealthOnScreenShare = on)), SettingsCards.HidesInSharesHelp),
                Help(CardKit.Card(SettingsCards.Remembers, Switch(SettingsCards.Remembers.Title, () => _appState.RemembersConversation, on => _appState.RemembersConversation = on)), SettingsCards.RemembersHelp)),
            AdvancedCard(SettingsTab.Privacy));

        void CheckAgain()
        {
            _onRefreshPermissions();
            RefreshMicStatus();
        }
    }

    /// <summary>A card whose words name Benson. They follow when it gets another name.</summary>
    private WpfControls.Border NamedCard(Func<CardText> text, Wpf.FrameworkElement control, params Wpf.UIElement[] more)
    {
        var words = new CardWords(text());
        Follow(() => words.Say(text()));
        return CardKit.Card(words, text().Icon, control, more);
    }

    /// <summary>A heading with Benson's name in it, which the user can change while the window is open.</summary>
    private SettingWords NamedHeading(Func<string> text)
    {
        var line = CardKit.Heading(text());
        Follow(() => line.Text = text());
        return line;
    }

    /// <summary>What Benson can do, and the way to allow it where Windows does not. Only the microphone has a switch there.</summary>
    private WpfControls.Border AbilityCard(CardText text, Func<PermissionStatus, bool> isAllowed, string otherwise, string button, Action act)
    {
        var words = new CardWords(text);
        var badge = CardKit.Badge($"{SettingsCards.Allowed} \u2713");
        var allow = Small(button, act);
        Follow(() =>
        {
            bool isThere = isAllowed(_appState.Permissions);
            words.Say(isThere ? text : text with { Detail = otherwise, IsProblem = true });
            badge.Visibility = CardKit.Shown(isThere);
            allow.Visibility = CardKit.Shown(!isThere);
        });
        return CardKit.Card(words, text.Icon, new WpfControls.Grid { Children = { badge, allow } });
    }

    private WpfControls.Border AsksFirstCard()
    {
        var toggle = Switch(SettingsCards.AsksFirst.Title, () => _appState.RequireVoiceConfirmation, on => _appState.RequireVoiceConfirmation = on);
        toggle.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        return Help(CardKit.Card(CardKit.Across(14, SettingsPictures.Question(), CardKit.Stack(5, toggle, new CardWords(SettingsCards.AsksFirst)))), SettingsCards.AsksFirstHelp);
    }

    /// <summary>The apps and sites that are hidden, and the place for one more.</summary>
    private WpfControls.Border HiddenCard()
    {
        var all = new WpfControls.WrapPanel();
        var another = HiddenThing.Another(button => _ask.Open(button, SettingsCards.HideExample, SettingsCards.Hide, typed =>
        {
            // One list for apps and sites: a web address is kept as its host.
            if (_appState.AddExcludedEntry(typed) is not null) _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
            return true;
        }));
        var card = CardKit.Card(CardKit.Stack(all, CardKit.Words(SettingsCards.HiddenAlready, 12, WpfHelpers.TextSecondaryBrush, wrap: true)));
        string? shown = null;
        Follow(() =>
        {
            card.ToolTip = _appState.LastRedactionCount > 0 ? $"{_appState.LastRedactionCount} covered in the last picture." : null;
            if (shown == _appState.ExcludedPrivacyApps) return;
            shown = _appState.ExcludedPrivacyApps;
            all.Children.Clear();
            foreach (string name in _appState.ExcludedEntries())
            {
                all.Children.Add(new HiddenThing(name, () =>
                {
                    _appState.RemoveExcludedEntry(name);
                    _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
                }));
            }
            all.Children.Add(another);
        });
        return card;
    }

    // MARK: - Usage

    private SpacedRows BuildUsage()
    {
        (_sessionCostText, _monthCostText, _quarterCostText) = (CardKit.Figure(), CardKit.Figure(), CardKit.Figure());
        (_todayTimeText, _monthTimeText) = (CardKit.Figure(), CardKit.Figure());
        CardWords today = new(new CardText(string.Empty, SettingsCards.Today, string.Empty)), month = new(new CardText(string.Empty, SettingsCards.Days30, string.Empty));
        _sayCommands = (day, days) =>
        {
            today.Say(SettingsCards.Commands(day));
            month.Say(SettingsCards.Commands(days));
        };
        Wpf.UIElement[] costs =
        [
            NamedHeading(() => _appState.UsesPro ? SettingsCards.OwnKeys : SettingsCards.WhatItCosts),
            Beside(SettingsCards.Usual,
                AmountCard(_sessionCostText, SettingsCards.ThisSession, SettingsCards.ThisSessionDetail, Help(Small(SettingsCards.NewSession, _onNewSession), SettingsCards.NewSessionHelp)),
                AmountCard(_monthCostText, SettingsCards.Days30, SettingsCards.Days30Detail),
                AmountCard(_quarterCostText, SettingsCards.Days90, SettingsCards.Days90Detail)),
            Beside(SettingsCards.OfSpending, LimitCard(), ProviderCard())
        ];
        _syncCosts = () =>
        {
            foreach (var part in costs) part.Visibility = CardKit.Shown(SettingsCards.ShowsCosts(_appState));
        };
        Follow(_syncCosts);
        return CardKit.Stack([
            .. ProUsage(),
            .. costs,
            NamedHeading(static () => SettingsCards.TimeWith),
            Beside(SettingsCards.OfSpending,
                Help(CardKit.Card(CardKit.Stack(7, CardKit.Top(_todayTimeText, null), today)), SettingsCards.TimeHelp),
                Help(CardKit.Card(CardKit.Stack(7, CardKit.Top(_monthTimeText, null), month)), SettingsCards.TimeHelp)),
            CardKit.Heading(SettingsCards.WhatItDid),
            LogCard(),
            CardKit.Card(SettingsCards.SomethingWrong, Help(CopyButton(SettingsCards.CopyReport, CopyDiagnosticsReport), "You can paste it into a GitHub issue."))
        ]);

    }

    private static WpfControls.Border AmountCard(WpfControls.TextBlock sum, string title, string detail, Wpf.FrameworkElement? control = null, Wpf.UIElement? more = null) =>
        CardKit.Card(CardKit.Stack(7, CardKit.Top(sum, control), new CardWords(new CardText(string.Empty, title, detail)), more));

    private WpfControls.Border LimitCard()
    {
        var limit = Combo("Daily spending limit", SpendingGuard.DailyLimitChoicesUsd.Select(static v => (v, SpendingGuard.FormatUsd(v))), _appState.DailySpendLimitUsd, v => _appState.DailySpendLimitUsd = v, width: 86);
        var bar = new ShareBar();
        var today = CardKit.Words(string.Empty, 11.5, WpfHelpers.TextSecondaryBrush);
        void Sync()
        {
            double most = _appState.DailySpendLimitUsd, spent = _appState.TodaySpendUsd;
            // One that was set by saying it.
            if (!limit.Items.OfType<WpfControls.ComboBoxItem>().Any(item => item.Tag is double choice && choice == most))
                limit.Items.Add(new WpfControls.ComboBoxItem { Content = SpendingGuard.FormatUsd(most), Tag = most });
            SelectComboByTag(limit, most);
            bar.Show(SettingsCards.ShareOfLimit(spent, most));
            today.Text = SettingsCards.SpentToday(spent, most);
        }
        Follow(Sync);
        return Help(NamedCard(static () => SettingsCards.DailyLimit, limit, bar, today),
            $"A single command that passes {SpendingGuard.FormatUsd(SpendingGuard.FirstCommandCheckpointUsd)} asks before it goes on, too.");
    }

    private WpfControls.Border ProviderCard()
    {
        _providers = new WpfControls.StackPanel();
        return _providerCard = CardKit.Card(SettingsCards.WhoWasPaid, null, _providers);
    }

    private WpfControls.Border LogCard()
    {
        _logBoxText = new SettingWords { FontFamily = WpfHelpers.MonoFont, FontSize = 10.5, Foreground = WpfHelpers.TextSecondaryBrush, TextWrapping = Wpf.TextWrapping.Wrap };
        _logScroll = new WpfControls.ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto, Content = _logBoxText };
        // Shown from its end, where the newest line is.
        _logScroll.IsVisibleChanged += (_, _) => { if (_logScroll.IsVisible) _logScroll.ScrollToEnd(); };
        WpfAutomation.AutomationProperties.SetName(_logScroll, SettingsCards.ActivityLog.Title);
        _clearLogBtn = Help(Small("Clear", _appState.ClearLog), "Clear the activity log (in memory and on disk)");
        return CardKit.Card(CardKit.Stack(9,
            CardKit.Across(12, new SettingsIcon(SettingsCards.ActivityLog.Icon, CardKit.IconSize), new CardWords(SettingsCards.ActivityLog), _clearLogBtn),
            new WpfControls.Border { Background = WpfHelpers.HexBrush("#0CFFFFFF"), CornerRadius = new Wpf.CornerRadius(8), Padding = new Wpf.Thickness(10), Child = _logScroll }));
    }
}
