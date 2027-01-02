using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Live;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>The window around the pages: the sidebar, the title of a page, and the card of every feature.</summary>
public sealed partial class SettingsWindow
{
    private const double UsualWidth = 880, UsualHeight = 690, SidebarWidth = 198, Round = 14, Edge = 12;
    private const string BackSign = "\u2039", NotSetUp = "Not set up";
    private static readonly WpfMedia.Brush SidebarBg = WpfHelpers.HexBrush("#FF111215");
    private static readonly WpfMedia.Brush Chosen = WpfHelpers.HexBrush("#24FFFFFF");

    /// <summary>What of a page is shown: its cards, what is behind the Advanced card, or the list of all models.</summary>
    private enum Part { Cards, Advanced, Models }

    /// <summary>Every page is made once, because what stands on it is kept up to date while another one shows.</summary>
    private readonly Dictionary<SettingsTab, Wpf.UIElement> _pages = [];
    private readonly Dictionary<SettingsTab, Wpf.UIElement> _advancedPages = [];
    private readonly Dictionary<SettingsFeature, Wpf.UIElement> _featurePages = [];
    private Wpf.UIElement _modelList = null!;
    private readonly Dictionary<SettingsTab, WpfControls.Button> _pageRows = [];
    private readonly Dictionary<SettingsFeature, Wpf.UIElement> _cards = [];
    private readonly WpfControls.StackPanel _head = new() { Margin = new Wpf.Thickness(0, 0, 0, 3) };
    /// <summary>The title and the page below it. In a wide window both stay in the middle.</summary>
    private readonly SpacedRows _column = new(SettingsCards.Gap) { MaxWidth = SettingsCards.Widest, VerticalAlignment = Wpf.VerticalAlignment.Top };
    private readonly WpfControls.ScrollViewer _body = new()
    {
        VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = WpfControls.ScrollBarVisibility.Disabled,
        PanningMode = WpfControls.PanningMode.VerticalOnly,
        Margin = new Wpf.Thickness(0, 0, 2, 2)
    };
    private WpfControls.Button _versionBtn = null!;
    private WpfControls.Button _clearDrawingsBtn = null!;
    private WpfControls.TextBlock? _backgroundCardState;
    /// <summary>Brings the switches and the lines of the cards up to date.</summary>
    private Action? _syncCards;
    private SettingsTab _page = SettingsTab.General;
    /// <summary>The feature whose page is open. Null on Features for the cards.</summary>
    private SettingsFeature? _feature;
    private Part _part;

    private WpfControls.Border BuildFrame()
    {
        var side = BuildSidebar();
        var close = CardKit.Cross("Close", HideWindow, WpfHelpers.TextSecondaryBrush);
        (close.HorizontalAlignment, close.VerticalAlignment, close.Padding, close.Margin) = (Wpf.HorizontalAlignment.Right, Wpf.VerticalAlignment.Top, new Wpf.Thickness(8), new Wpf.Thickness(0, 9, 10, 0));
        // Stays while the page is scrolled, and the window is moved by it.
        var top = new WpfControls.Grid { Height = 34, Background = WpfHelpers.TransparentBrush, Children = { close } };
        top.MouseLeftButtonDown += Drag;
        side.MouseLeftButtonDown += Drag;
        // The bar for scrolling takes the rest of the room at the right.
        var around = new WpfControls.Border { Padding = new Wpf.Thickness(20, 0, 9, 24), Child = _column };
        _body.Content = around;
        // As wide without it as with it.
        void Fit() => around.Padding = new Wpf.Thickness(20, 0, _body.ComputedVerticalScrollBarVisibility == Wpf.Visibility.Visible ? 9 : 18, 24);
        Fit();
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(WpfControls.ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, typeof(WpfControls.ScrollViewer))
            .AddValueChanged(_body, (_, _) => Fit());
        _column.Children.Add(_head);

        BuildUpdateBanner();
        _updateBanner.Margin = new Wpf.Thickness(20, 0, 20, 10);
        _updateBanner.Visibility = Wpf.Visibility.Collapsed;
        WpfControls.DockPanel.SetDock(top, WpfControls.Dock.Top);
        WpfControls.DockPanel.SetDock(_updateBanner, WpfControls.Dock.Top);
        WpfControls.DockPanel.SetDock(side, WpfControls.Dock.Left);
        return new WpfControls.Border
        {
            Background = CardKit.Window,
            BorderBrush = WpfHelpers.HexBrush("#2AFFFFFF"),
            BorderThickness = new Wpf.Thickness(1),
            CornerRadius = new Wpf.CornerRadius(Round),
            SnapsToDevicePixels = true,
            Child = new WpfControls.Grid { Children = { new WpfControls.DockPanel { Children = { side, top, _updateBanner, _body } }, _ask } }
        };

        void Drag(object sender, WpfInput.MouseButtonEventArgs e)
        {
            if (e.ButtonState != WpfInput.MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private WpfControls.Border BuildSidebar()
    {
        _statusDot = new WpfShapes.Ellipse { Width = 9, Height = 9, Fill = WpfHelpers.AccentGreenBrush, VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 9, 0) };
        _subtitleText = new WpfControls.TextBlock { FontSize = 11, Foreground = WpfHelpers.TextSecondaryBrush };
        var name = new WpfControls.StackPanel
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Children =
            {
                new WpfControls.TextBlock { Text = AssistantName.Current, FontFamily = WpfHelpers.DisplayFont, FontSize = 16, FontWeight = Wpf.FontWeights.SemiBold, Foreground = WpfHelpers.WhiteBrush, TextTrimming = Wpf.TextTrimming.CharacterEllipsis },
                _subtitleText
            }
        };
        var listens = ListeningSwitch();
        listens.ToolTip = "Listen for the wake word";
        WpfControls.DockPanel.SetDock(_statusDot, WpfControls.Dock.Left);
        WpfControls.DockPanel.SetDock(listens, WpfControls.Dock.Right);
        var header = new WpfControls.DockPanel { Margin = new Wpf.Thickness(8, 0, 6, 14), Children = { _statusDot, listens, name } };

        var rows = new WpfControls.StackPanel();
        foreach (var page in SettingsText.InSidebar)
        {
            var words = new WpfControls.TextBlock { Text = page.Title(), VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(9, 0, 0, 0) };
            var row = WpfHelpers.MakeModernButton(
                new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, Children = { new SettingsIcon(page.Id(), 22), words } },
                () => Go(page), cornerRadius: 8, padding: new Wpf.Thickness(8, 5, 8, 5), background: WpfHelpers.TransparentBrush, hoverBackground: Chosen,
                borderBrush: WpfHelpers.TransparentBrush, fontSize: 13, fontWeight: Wpf.FontWeights.Medium, contentAlignment: Wpf.HorizontalAlignment.Left);
            row.Margin = new Wpf.Thickness(0, 0, 0, 2);
            WpfAutomation.AutomationProperties.SetName(row, page.Title());
            _pageRows[page] = row;
            rows.Children.Add(row);
        }

        _clearDrawingsBtn = Small("Clear drawings", () => _appState.ClearDrawings());
        _clearDrawingsBtn.Margin = new Wpf.Thickness(8, 0, 8, 8);
        _versionBtn = WpfHelpers.MakeModernButton(string.Empty, () => Go(SettingsTab.About), cornerRadius: 8, padding: new Wpf.Thickness(8, 5, 8, 5), background: WpfHelpers.TransparentBrush, hoverBackground: Chosen,
            foreground: WpfHelpers.TextSecondaryBrush, borderBrush: WpfHelpers.TransparentBrush, fontSize: 11, fontWeight: Wpf.FontWeights.Normal, toolTip: SettingsTab.About.Summary(), contentAlignment: Wpf.HorizontalAlignment.Left);
        var foot = new WpfControls.StackPanel { Children = { _clearDrawingsBtn, _versionBtn } };

        WpfControls.DockPanel.SetDock(header, WpfControls.Dock.Top);
        WpfControls.DockPanel.SetDock(foot, WpfControls.Dock.Bottom);
        return new WpfControls.Border
        {
            Width = SidebarWidth,
            Background = SidebarBg,
            CornerRadius = new Wpf.CornerRadius(Round - 1, 0, 0, Round - 1),
            Padding = new Wpf.Thickness(10, 16, 10, 8),
            Child = new WpfControls.DockPanel { Children = { header, foot, rows } }
        };
    }

    private void BuildPages(SkillEditing? skills)
    {
        _pages[SettingsTab.General] = BuildGeneral();
        _pages[SettingsTab.Model] = BuildModel();
        _pages[SettingsTab.Voice] = BuildVoice();
        _pages[SettingsTab.Privacy] = BuildPrivacy();
        _pages[SettingsTab.Usage] = BuildUsage();
        _pages[SettingsTab.About] = BuildAbout();
        _advancedPages[SettingsTab.General] = BuildGeneralAdvanced();
        _advancedPages[SettingsTab.Model] = BuildModelAdvanced();
        _advancedPages[SettingsTab.Voice] = BuildVoiceAdvanced();
        _modelList = BuildModelList();

        if (_phone is { } phone) _featurePages[SettingsFeature.Phone] = BuildPhone(phone);
        _featurePages[SettingsFeature.CallNotes] = BuildCallNotes();
        if (_voiceIdTools is not null) _featurePages[SettingsFeature.VoiceId] = BuildVoiceId();
        _featurePages[SettingsFeature.Live] = BuildLive();
        _featurePages[SettingsFeature.Memory] = BuildMemory();
        if (_toDos is { } list) _featurePages[SettingsFeature.ToDo] = BuildToDos(list);
        _featurePages[SettingsFeature.Ramble] = SayIt(SettingsFeature.Ramble);
        if (skills is not null) _featurePages[SettingsFeature.Skills] = Section(null, new SkillsCard(_appState, skills));
        _featurePages[SettingsFeature.Schedule] = Page(
            Section(null, new ScheduleCard(LocalScheduler.Shared, item => _onRunScheduled?.Invoke(item), skills?.Store)), SayIt(ScheduleText.Examples));
        _featurePages[SettingsFeature.Images] = BuildImages();
        _featurePages[SettingsFeature.MiniApps] = BuildMiniApps();
        _featurePages[SettingsFeature.Guide] = SayIt(SettingsFeature.Guide);
        _featurePages[SettingsFeature.Background] = BuildBackground();

        // In the order of the shared file. A feature whose part did not start has no card.
        var cards = new CardGrid(SettingsCards.OfFeature);
        foreach (var feature in Enum.GetValues<SettingsFeature>().Where(_featurePages.ContainsKey))
            cards.Children.Add(_cards[feature] = BuildCard(feature));
        Follow(() => _cards[SettingsFeature.Live].Visibility = CardKit.Shown(_appState.LiveOffer.IsThere));
        if (_phone is not null) _phone.Changed += () => RunOnUi(SyncCards);
        _pages[SettingsTab.Features] = cards;
    }

    /// <summary>Shows a page, the page of a feature, or another part of a page.</summary>
    private void Go(SettingsTab page, SettingsFeature? feature = null, Part part = Part.Cards)
    {
        _recorder.Stop();
        _ask.Close();
        ClearAllPasswordBoxes();
        (_page, _feature, _part) = (page, feature, part);
        foreach (var (tab, row) in _pageRows)
        {
            row.Background = tab == page ? Chosen : WpfHelpers.TransparentBrush;
            WpfAutomation.AutomationProperties.SetItemStatus(row, tab == page ? "Selected" : string.Empty);
        }
        FillHead();
        if (_column.Children.Count > 1) _column.Children.RemoveAt(1);
        _column.Children.Add(feature is { } shown ? _featurePages[shown] : part switch { Part.Advanced => _advancedPages[page], Part.Models => _modelList, _ => _pages[page] });
        _body.ScrollToTop();
        if (part == Part.Models) _openRouterPicker.Look();
    }

    private void FillHead()
    {
        _head.Children.Clear();
        if (_feature is { } feature)
        {
            _head.Children.Add(Back(SettingsTab.Features));
            _head.Children.Add(CardKit.Across(13, new SettingsIcon(feature.Id(), 44), Titles(feature.Title(), feature.Summary())));
        }
        else if (_part != Part.Cards)
        {
            _head.Children.Add(Back(_page));
            _head.Children.Add(_part == Part.Models ? Titles("All models", "What OpenRouter has, or one by its ID.") : Titles(SettingsText.AdvancedTitle, _page.Advanced() ?? string.Empty));
        }
        else _head.Children.Add(Titles(_page.Title(), _page.Summary()));
    }

    /// <summary>The way back to the cards of a page.</summary>
    private WpfControls.Button Back(SettingsTab page)
    {
        var back = WpfHelpers.MakeModernButton($"{BackSign} {page.Title()}", () => Go(page), cornerRadius: 6, padding: new Wpf.Thickness(0, 2, 8, 2),
            background: WpfHelpers.TransparentBrush, hoverBackground: WpfHelpers.TransparentBrush, pressedBackground: WpfHelpers.TransparentBrush, foreground: WpfHelpers.AccentBlueBrush,
            borderBrush: WpfHelpers.TransparentBrush, fontSize: 13, fontWeight: Wpf.FontWeights.Normal);
        (back.HorizontalAlignment, back.Margin) = (Wpf.HorizontalAlignment.Left, new Wpf.Thickness(0, 0, 0, 8));
        return back;
    }

    private static WpfControls.StackPanel Titles(string title, string summary) => new()
    {
        VerticalAlignment = Wpf.VerticalAlignment.Center,
        Children =
        {
            new SettingWords { Text = title, FontFamily = WpfHelpers.DisplayFont, FontSize = 22, FontWeight = Wpf.FontWeights.Bold, Foreground = WpfHelpers.WhiteBrush },
            Words(summary, 13)
        }
    };

    // MARK: - Features

    /// <summary>One feature: what it does, and whether it is on, or what to say for it.</summary>
    private LiftedCard BuildCard(SettingsFeature feature)
    {
        var state = CardKit.Text(feature.Say(), 12, WpfHelpers.WhiteBrush);
        var icon = new SettingsIcon(feature.Id(), CardKit.IconSize) { HorizontalAlignment = Wpf.HorizontalAlignment.Left, Margin = new Wpf.Thickness(0, 0, 0, 7) };
        var what = CardKit.Stack(2, icon, CardKit.Text(feature.Title(), 13.5, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold), CardKit.Text(feature.Summary(), 12, WpfHelpers.TextSecondaryBrush), state);
        what.Margin = new Wpf.Thickness(12, 12, 12, 9);
        var how = CardKit.Line(5, CardKit.Text(SettingsText.HowItWorks, 12, WpfHelpers.AccentBlueBrush, Wpf.FontWeights.Medium), CardKit.Chevron(WpfHelpers.AccentBlueBrush, 0.8));
        how.Margin = new Wpf.Thickness(12, 7, 12, 7);
        var card = new CardButton(new WpfControls.StackPanel { Children = { what, new WpfControls.Border { Height = 1, Background = WpfHelpers.HexBrush("#17FFFFFF") }, how } }, () => Go(SettingsTab.Features, feature), isFeature: true);
        WpfAutomation.AutomationProperties.SetName(card, $"{feature.Title()}. {feature.Summary()}");
        var whole = new LiftedCard(card);

        if (SwitchOf(feature) is not { } onOff)
        {
            if (feature == SettingsFeature.Background) _backgroundCardState = state;
            return whole;
        }
        state.Foreground = WpfHelpers.TextSecondaryBrush;
        var toggle = Switch(feature.Title(), onOff.IsOn(), onOff.Turn);
        (toggle.HorizontalAlignment, toggle.VerticalAlignment, toggle.Margin) = (Wpf.HorizontalAlignment.Right, Wpf.VerticalAlignment.Top, new Wpf.Thickness(0, 13, 13, 0));
        whole.Children.Add(toggle);
        _syncCards += () =>
        {
            toggle.IsChecked = onOff.IsOn();
            state.Text = onOff.Says();
        };
        return whole;
    }

    private (Func<bool> IsOn, Action<bool> Turn, Func<string> Says)? SwitchOf(SettingsFeature feature)
    {
        static string OnOff(bool isOn) => isOn ? SettingsText.On : SettingsText.Off;
        return feature switch
        {
            SettingsFeature.Phone when _phone is { } phone => (() => phone.IsOn, on => _ = phone.SwitchAsync(on), () => SettingsText.OfPhones(phone.IsOn, phone.Phones.Count)),
            SettingsFeature.CallNotes => (() => _appState.TakesNotesInCalls, on => _appState.TakesNotesInCalls = on, () => OnOff(_appState.TakesNotesInCalls)),
            SettingsFeature.VoiceId => (() => _appState.IsVoiceIdOn, TurnVoiceId, () => VoiceIdText.Status(_appState)),
            SettingsFeature.Live => (() => _appState.UsesLive, TurnLive, () => LiveText.OnCard(_appState.UsesLive)),
            SettingsFeature.Memory => (() => _appState.UsesMemory, on => _appState.UsesMemory = on, () => _appState.UsesMemory ? feature.Say() : SettingsText.Off),
            _ => null
        };
    }

    /// <summary>What a switch shows is not what the user chose just now.</summary>
    private void SyncCards() => Quietly(() => _syncCards?.Invoke());

    private void ShowVersion() =>
        _versionBtn.Content = SettingsText.VersionLine(_versionString.TrimStart('v'), _appState.AvailableUpdateTag, _appState.UpdateStatus.State, UpdateChecker.GetLastCheckedAt() is not null);

    private WpfControls.Border BuildCallNotes() => Section(null,
        SwitchRow(JarvisOrchestrator.CallNotesTitle, JarvisOrchestrator.CallNotesDetail, () => _appState.TakesNotesInCalls, on => _appState.TakesNotesInCalls = on),
        ShortcutRow(ShortcutUse.Notes, JarvisOrchestrator.NotesKeyTitle, JarvisOrchestrator.NotesKeyDetail),
        SwitchRow(CallOffer.Title, CallOffer.SettingDetail, () => _appState.SuggestsCallNotes, on => _appState.SuggestsCallNotes = on));

    /// <summary>What it costs and what it sends stands on its page, so that is where it goes on.</summary>
    private void TurnLive(bool on)
    {
        if (on) Go(SettingsTab.Features, SettingsFeature.Live);
        else _appState.UsesLive = false;
        SyncCards();
    }

    private SpacedRows BuildLive()
    {
        var needsKey = Row(LiveText.Title, LiveText.NeedsKey);
        var turn = SwitchRow(LiveText.Title, LiveText.Detail, () => _appState.UsesLive, on => _appState.UsesLive = on);
        var price = Words(string.Empty);
        var voices = Combo("Live voice", LiveModels.All.Select(static m => (m, LiveText.Choice(m))), () => _appState.LiveOffer.Model, m => _appState.LiveModel = m, width: 260);
        var model = Row(LiveText.Voice, price, voices);
        var privacy = Words(string.Empty, 11);
        Follow(() =>
        {
            var offer = _appState.LiveOffer;
            (needsKey.Visibility, turn.Visibility, model.Visibility) = (CardKit.Shown(!offer.IsThere), CardKit.Shown(offer.IsThere), CardKit.Shown(offer.IsThere));
            foreach (var voice in voices.Items.OfType<WpfControls.ComboBoxItem>()) voice.Visibility = CardKit.Shown(voice.Tag is LiveModel m && offer.Models.Contains(m));
            privacy.Text = offer.Privacy;
        });
        // How much of the month is left changes with every talk.
        FollowPro(price, () => price.Text = LiveText.Price(_appState, _pro.Plan));
        return Page(Section(null, needsKey, turn, model, privacy), SayIt(SettingsFeature.Live));
    }

    private SpacedRows BuildMemory()
    {
        var detail = Words(string.Empty);
        Follow(() => detail.Text = JarvisMemoryStore.Detail(_appState.UsesMemory));
        var memory = Row("Personal memory", detail, Switch("Personal memory", () => _appState.UsesMemory, on => _appState.UsesMemory = on));
        var learns = Switch(JarvisMemoryStore.LearnsTitle, () => _appState.LearnsFacts, on => _appState.LearnsFacts = on);
        Follow(() => learns.IsEnabled = _appState.UsesMemory);
        var clearMemory = Small("Clear", () =>
        {
            _memory.Clear();
            detail.Text = JarvisMemoryStore.Cleared;
            FlashLater(2000, () => detail.Text = JarvisMemoryStore.Detail(_appState.UsesMemory));
        }, isDestructive: true);
        WpfAutomation.AutomationProperties.SetName(clearMemory, "Clear personal memory");
        var shortcuts = Words(VoiceShortcutStore.Detail);
        var clearShortcuts = Small("Clear", () =>
        {
            _voiceShortcuts.Clear();
            shortcuts.Text = VoiceShortcutStore.Cleared;
            FlashLater(2000, () => shortcuts.Text = VoiceShortcutStore.Detail);
        }, isDestructive: true);
        WpfAutomation.AutomationProperties.SetName(clearShortcuts, "Clear voice shortcuts");
        return Page(
            Section("What it remembers",
                memory,
                Side(Small("Open memory.md", () => _memory.OpenInDefaultEditor(_tools)), clearMemory),
                Row(JarvisMemoryStore.LearnsTitle, JarvisMemoryStore.LearnsDetail, learns),
                Footer(SettingsFeature.Memory)),
            Section(VoiceShortcutStore.Title,
                shortcuts,
                Side(Small("Open shortcuts.md", () => _voiceShortcuts.OpenInDefaultEditor(_tools)), clearShortcuts)));
    }

    private SpacedRows BuildToDos(ToDoList list)
    {
        // A way to the list when it was put away.
        var show = Small(string.Empty, () => { if (list.IsShown) list.Hide(); else list.Show(); });
        void Sync() => (show.Content, show.IsEnabled) = (list.IsShown ? "Hide the list" : "Show the list", list.Tasks.Count > 0);
        Sync();
        list.Changed += () => RunOnUi(Sync);
        return Page(Section(null, Row("The list", "Its + adds one by typing.", show)), SayIt(SettingsFeature.ToDo));
    }

    /// <summary>What to say for a feature that needs no setting.</summary>
    private static WpfControls.Border SayIt(SettingsFeature feature)
    {
        var lines = feature.Lines().Select(static line => (line.Title, SettingsText.Quoted(line.Words)));
        return feature.Footer() is null ? SayIt(lines) : SayIt(lines, Footer(feature));
    }

    private static WpfControls.Border SayIt(IEnumerable<(string Title, string Example)> lines, params Wpf.UIElement[] below) =>
        Section(SettingsText.SayIt, [.. lines.Select(static line => Row(line.Title, string.Empty, Words(line.Example, TitleSize, WpfHelpers.TextPrimaryBrush))), .. below]);

    private static WpfControls.TextBlock Footer(SettingsFeature feature) => Words(feature.Footer() ?? string.Empty, 11);
}
