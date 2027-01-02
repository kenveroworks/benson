using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Live;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>The window around the pages: the sidebar, the title of a page, and the card of every feature.</summary>
internal sealed partial class SettingsWindow
{
    private const string BackSign = "\u2039", SetupTitle = "Set up";
    private static readonly IBrush SidebarBg = UiKit.Hex("#FF111215");
    private static readonly IBrush Chosen = UiKit.Hex("#24FFFFFF");

    /// <summary>What of a page is shown: its cards, what is behind the Advanced card, or the list of all models.</summary>
    internal enum Part { Cards, Advanced, Models }

    private readonly StackPanel _sidebar = new() { Spacing = 2 };
    private readonly Button _version = new() { Name = "SettingsVersion" };
    private readonly StackPanel _head = new() { Margin = new Thickness(0, 6, 0, 3), Spacing = 8 };
    private readonly ScrollViewer _body = new() { Name = "SettingsPage" };
    /// <summary>The page shown. Null for a first setup, or one that was asked for again.</summary>
    private SettingsTab? _page;
    /// <summary>The feature whose page is open. Null on Features for the cards.</summary>
    private SettingsFeature? _feature;
    private Part _part;
    /// <summary>Brings the cards up to date.</summary>
    private Action? _syncCards;

    /// <summary>What Benson does here. A feature whose part did not start has no card.</summary>
    internal IReadOnlyList<SettingsFeature> Features => [.. Enum.GetValues<SettingsFeature>().Where(feature => feature switch
    {
        SettingsFeature.Phone => _host.Phone is not null,
        SettingsFeature.VoiceId => _host.VoiceId is not null,
        SettingsFeature.Live => _state.LiveOffer.IsThere,
        SettingsFeature.ToDo => _host.ToDos is not null,
        SettingsFeature.Skills => _host.Skills is not null,
        SettingsFeature.MiniApps => _host.MiniApps?.Invoke() is not null,
        _ => true
    })];

    private void BuildFrame()
    {
        var foot = new Border { Padding = new Thickness(6, 8), Child = _version };
        _version.Background = UiKit.Transparent;
        _version.Foreground = UiKit.Muted;
        _version.BorderThickness = new Thickness(0);
        _version.FontSize = 11;
        _version.HorizontalAlignment = HorizontalAlignment.Stretch;
        _version.HorizontalContentAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(_version, SettingsTab.About.Summary());
        _version.Click += (_, _) => Go(SettingsTab.About);
        DockPanel.SetDock(foot, Dock.Bottom);
        var side = new Border { Width = 200, Background = SidebarBg, Padding = new Thickness(10, 16, 10, 4), Child = new DockPanel { Children = { foot, _sidebar } } };
        _sidebar.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(side, Dock.Left);
        Content = new DockPanel { Children = { side, _body } };
    }

    /// <summary>Builds the page anew, where it is scrolled to.</summary>
    public void Rebuild()
    {
        Title = $"{AssistantName.Current} Settings";
        if (Content is null) BuildFrame();
        // Setup is done, or closed: its row is gone.
        if (_page is null && !IsSetup) _page = SettingsTab.General;
        if (_feature is { } shown && !Features.Contains(shown)) _feature = null;
        Forget();
        FillSidebar();
        FillHead();
        (_head.Parent as Panel)?.Children.Remove(_head);
        // The title goes along with the page. In a wide window both stay in the middle.
        _body.Content = new Border { Padding = new Thickness(20, 12, 20, 24), VerticalAlignment = VerticalAlignment.Top, Child = new StackPanel { Spacing = SettingsCards.Gap, MaxWidth = SettingsCards.Widest, Children = { _head, BuildPage() } } };
        RefreshUpdateLine();
        HearLevel();
    }

    /// <summary>What was on the page before is not brought up to date any more.</summary>
    private void Forget()
    {
        _maskingLines.Clear();
        _wakePhrases.Clear();
        _voicePackLines.Clear();
        _voicePackDownloads.Clear();
        _micLines.Clear();
        _shortcutRows.Clear();
        (_syncCards, _syncSignIn, _keyStatus, _voicePackRemove, _shortcutStatus) = (null, null, null, null, null);
        (_sessionCost, _monthCost, _quarterCost, _providerCost, _providerRow) = (null, null, null, null, null);
        (_updateAvailable, _updateLine, _updateProgress, _restartToUpdate) = (null, null, null, null);
        (_logText, _logScroll, _clearLog) = (null, null, null);
        _sendPermissions = new StackPanel();
        _shortcutCards.Clear();
        _voiceIdPage = null;
        (_syncUpdate, _syncSource, _syncMicrophone, _syncVoicePack, _syncLimit, _syncTime) = (null, null, null, null, null, null);
        (_keyBox, _sendPermissionsCard, _syncPro) = (null, null, null);
    }

    private Control BuildPage() => (_page, _part) switch
    {
        (null, _) => BuildSetup(),
        (SettingsTab.General, Part.Advanced) => BuildGeneralAdvanced(),
        (SettingsTab.General, _) => BuildGeneral(),
        (SettingsTab.Features, _) => _feature is { } feature ? BuildFeature(feature) : BuildCards(),
        (SettingsTab.Model, Part.Advanced) => BuildModelAdvanced(),
        (SettingsTab.Model, Part.Models) => BuildModelList(),
        (SettingsTab.Model, _) => BuildModel(),
        (SettingsTab.Voice, Part.Advanced) => BuildVoiceAdvanced(),
        (SettingsTab.Voice, _) => BuildVoice(),
        (SettingsTab.Privacy, Part.Advanced) => BuildPrivacyAdvanced(),
        (SettingsTab.Privacy, _) => BuildPrivacy(),
        (SettingsTab.Usage, _) => BuildUsage(),
        _ => BuildAbout()
    };

    /// <summary>How loud it is is only looked at while the bars beside the microphone can be seen.</summary>
    private void HearLevel() => _state.PopoverMetrics.SetPopoverVisible(IsVisible && _page == SettingsTab.Voice && _part == Part.Cards);

    /// <summary>Shows a page, the page of a feature, or another part of a page. Null is the setup.</summary>
    internal void Go(SettingsTab? page, SettingsFeature? feature = null, Part part = Part.Cards)
    {
        _recorder.Stop();
        (_page, _feature, _part) = (page, feature, part);
        Rebuild();
        _body.Offset = default;
    }

    /// <summary>Opens the window: on the setup while there is one, otherwise on General.</summary>
    public void Open() => Bring(() => Go(IsSetup ? null : SettingsTab.General));

    /// <summary>Settings opens where the phone can be added.</summary>
    public void ShowPhone() => Bring(() => Go(SettingsTab.Features, SettingsFeature.Phone));

    /// <summary>Opens the window on the page it was on, or closes it.</summary>
    public void ToggleWindow() => Dispatcher.UIThread.Post(() =>
    {
        if (IsVisible) Hide();
        else Bring(() => Go(IsSetup ? null : _page, _feature, _part));
    });

    /// <summary>From the menu of the icon: the voice is recorded right away.</summary>
    public void ShowVoiceIdSetup() => Bring(() =>
    {
        Go(SettingsTab.Features, SettingsFeature.VoiceId);
        // Once the window is there.
        Dispatcher.UIThread.Post(() => _voiceIdPage?.SetUp(), DispatcherPriority.Background);
    });

    private void Bring(Action go) => Dispatcher.UIThread.Post(() =>
    {
        go();
        if (!IsVisible) Show();
        Activate();
    });

    // ---------------- Sidebar and title ----------------

    private void FillSidebar()
    {
        _sidebar.Children.Clear();
        if (IsSetup) _sidebar.Children.Add(PageRow(SetupTitle, SettingsTab.General.Id(), _page is null, () => Go(null)));
        foreach (var page in SettingsText.InSidebar)
            _sidebar.Children.Add(PageRow(page.Title(), page.Id(), _page == page, () => Go(page)));
    }

    private static Button PageRow(string title, string icon, bool isChosen, Action open)
    {
        var row = UiKit.Button(string.Empty, open);
        row.Name = "PageRow";
        row.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { new SettingsIcon(icon, 22), UiKit.Text(title, 13) } };
        row.Padding = new Thickness(8, 5);
        row.CornerRadius = new CornerRadius(8);
        row.Background = isChosen ? Chosen : UiKit.Transparent;
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(row, title);
        AutomationProperties.SetItemStatus(row, isChosen ? "Selected" : string.Empty);
        return row;
    }

    private void FillHead()
    {
        _head.Children.Clear();
        if (_feature is { } feature)
        {
            _head.Children.Add(Back("BackToFeatures", SettingsTab.Features));
            _head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 13, Children = { new SettingsIcon(feature.Id(), 44), Titles(feature.Title(), feature.Summary()) } });
        }
        else if (_page is { } page && _part != Part.Cards)
        {
            _head.Children.Add(Back("BackToPage", page));
            _head.Children.Add(_part == Part.Models ? Titles("All models", "What OpenRouter has, or one by its ID.") : Titles(SettingsText.AdvancedTitle, page.Advanced() ?? string.Empty));
        }
        else
        {
            _head.Children.Add(Titles(_page?.Title() ?? SetupTitle, _page?.Summary() ?? "A model and a microphone, and you can start."));
        }
    }

    /// <summary>The way back to the cards of a page.</summary>
    private Button Back(string name, SettingsTab page)
    {
        var back = UiKit.Button($"{BackSign} {page.Title()}", () => Go(page));
        back.Name = name;
        (back.Background, back.Foreground, back.FontSize, back.Padding, back.HorizontalAlignment) = (UiKit.Transparent, CardKit.Link, 13, new Thickness(0, 2, 8, 2), HorizontalAlignment.Left);
        return back;
    }

    private static StackPanel Titles(string title, string summary) => new()
    {
        Spacing = 1,
        VerticalAlignment = VerticalAlignment.Center,
        Children = { UiKit.Words(title, 22, UiKit.White, FontWeight.Bold), UiKit.Words(summary, 13, UiKit.Muted, wrap: true) }
    };

    private void ShowVersion() =>
        _version.Content = SettingsText.VersionLine(Version, _state.AvailableUpdateTag, _state.UpdateStatus.State, UpdateChecker.GetLastCheckedAt() is not null);

    // ---------------- Features ----------------

    private CardGrid BuildCards()
    {
        var grid = new CardGrid(SettingsCards.OfFeature);
        foreach (var feature in Features) grid.Children.Add(BuildCard(feature));
        if (_host.Phone is { } phone)
        {
            void Changed() => Dispatcher.UIThread.Post(() => _syncCards?.Invoke());
            grid.AttachedToLogicalTree += (_, _) => phone.Changed += Changed;
            grid.DetachedFromLogicalTree += (_, _) => phone.Changed -= Changed;
        }
        _syncCards?.Invoke();
        return grid;
    }

    /// <summary>One feature: what it does, and whether it is on, or what to say for it.</summary>
    private Panel BuildCard(SettingsFeature feature)
    {
        var state = UiKit.Text(string.Empty, 12);
        var how = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(12, 7),
            Children = { UiKit.Text(SettingsText.HowItWorks, 12, CardKit.Link, FontWeight.Medium), CardKit.Chevron(CardKit.Link, 0.8) }
        };
        var card = CardKit.Pressable(new StackPanel
        {
            Children =
            {
                new StackPanel
                {
                    Spacing = 2, Margin = new Thickness(12, 12, 12, 9),
                    Children =
                    {
                        new SettingsIcon(feature.Id(), CardKit.IconSize) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 7) },
                        UiKit.Text(feature.Title(), 13.5, UiKit.White, FontWeight.SemiBold), UiKit.Text(feature.Summary(), 12, UiKit.Muted), state
                    }
                },
                new Border { Height = 1, Background = UiKit.Hex("#17FFFFFF") },
                how
            }
        }, () => Go(SettingsTab.Features, feature));
        (card.Name, card.Tag, card.Padding) = ("FeatureCard", feature, new Thickness(0.4));
        card.Resources["ButtonBorderBrushPointerOver"] = card.Resources["ButtonBorderBrushPressed"] = CardKit.Blue;
        AutomationProperties.SetName(card, $"{feature.Title()}. {feature.Summary()}");

        // Under the mouse the card comes up a little. What sees the mouse stays where it is.
        var lift = new Border
        {
            CornerRadius = card.CornerRadius, Child = card, BoxShadow = Shadow(0), RenderTransform = TransformOperations.Parse("translateY(0px)"),
            Transitions =
            [
                new Avalonia.Animation.TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromSeconds(0.14) },
                new Avalonia.Animation.BoxShadowsTransition { Property = Border.BoxShadowProperty, Duration = TimeSpan.FromSeconds(0.14) }
            ]
        };
        var whole = new Panel { Background = Brushes.Transparent, Children = { lift } };
        void Point(bool isPointedAt)
        {
            lift.RenderTransform = TransformOperations.Parse(isPointedAt ? "translateY(-2px)" : "translateY(0px)");
            lift.BoxShadow = Shadow((byte)(isPointedAt ? 0x47 : 0));
            (card.BorderThickness, card.Padding) = isPointedAt ? (new Thickness(1.4), default) : (new Thickness(1), new Thickness(0.4));
        }
        whole.PointerEntered += (_, _) => Point(true);
        whole.PointerExited += (_, _) => Point(false);

        if (SwitchOf(feature) is not { } onOff)
        {
            (state.Text, state.Foreground) = feature == SettingsFeature.Background && _host.BackgroundTasks?.Invoke() is null && _host.NoOwnBrowser?.Invoke() is not null
                ? ("Not set up", UiKit.Muted) : (feature.Say(), UiKit.White);
            return whole;
        }
        state.Foreground = UiKit.Muted;
        bool isShowing = false;
        var toggle = UiKit.Toggle(onOff.IsOn(), on => { if (!isShowing) onOff.Turn(on); });
        toggle.Name = $"{feature}Switch";
        (toggle.HorizontalAlignment, toggle.VerticalAlignment, toggle.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, 9, 13 - UiKit.BesideSwitch, 0));
        AutomationProperties.SetName(toggle, feature.Title());
        whole.Children.Add(toggle);
        _syncCards += () =>
        {
            isShowing = true;
            toggle.IsChecked = onOff.IsOn();
            isShowing = false;
            state.Text = onOff.Says();
        };
        return whole;

        static BoxShadows Shadow(byte strength) => new(new BoxShadow { OffsetY = 4, Blur = 12, Color = Color.FromArgb(strength, 0, 0, 0) });
    }

    private (Func<bool> IsOn, Action<bool> Turn, Func<string> Says)? SwitchOf(SettingsFeature feature)
    {
        static string OnOff(bool isOn) => isOn ? SettingsText.On : SettingsText.Off;
        return feature switch
        {
            SettingsFeature.Phone when _host.Phone is { } phone => (() => phone.IsOn, on => _ = phone.SwitchAsync(on), () => SettingsText.OfPhones(phone.IsOn, phone.Phones.Count)),
            SettingsFeature.CallNotes => (() => _state.TakesNotesInCalls, on => _state.TakesNotesInCalls = on, () => OnOff(_state.TakesNotesInCalls)),
            SettingsFeature.VoiceId => (() => _state.IsVoiceIdOn, TurnVoiceId, () => VoiceIdText.Status(_state)),
            // What it costs and what it sends stands on its page, so that is where it goes on.
            SettingsFeature.Live => (() => _state.UsesLive, on => { if (on) Go(SettingsTab.Features, feature); else _state.UsesLive = false; }, () => LiveText.OnCard(_state.UsesLive)),
            SettingsFeature.Memory => (() => _state.UsesMemory, on => _state.UsesMemory = on, () => _state.UsesMemory ? feature.Say() : SettingsText.Off),
            _ => null
        };
    }

    private VoiceIdPage? _voiceIdPage;

    private void TurnVoiceId(bool on)
    {
        if (on && !_state.VoiceId.IsReady) ShowVoiceIdSetup();
        else _state.UseVoiceId = on;
    }

    private Control BuildFeature(SettingsFeature feature) => feature switch
    {
        SettingsFeature.Phone when _host.Phone is { } phone => BuildPhone(phone),
        SettingsFeature.CallNotes => BuildCallNotes(),
        SettingsFeature.VoiceId when _host.VoiceId is { } tools => _voiceIdPage = new VoiceIdPage(_state, tools, ShortcutRow(ShortcutUse.VoiceId, VoiceIdText.KeyTitle, null)),
        SettingsFeature.Live => BuildLive(),
        SettingsFeature.Memory => BuildMemory(),
        SettingsFeature.ToDo when _host.ToDos is { } list => BuildToDos(list),
        SettingsFeature.Skills when _host.Skills is { } skills => new SkillsPage(_state, skills),
        SettingsFeature.Schedule => new SchedulePage(_host.Scheduler ?? LocalScheduler.Shared, item => _host.RunScheduled?.Invoke(item), _host.Skills?.Store),
        SettingsFeature.Images => BuildImages(),
        SettingsFeature.MiniApps when _host.MiniApps?.Invoke() is { } apps => new MiniAppsPage(apps),
        SettingsFeature.Background => BuildBackground(),
        _ => SayIt(feature)
    };

    private StackPanel BuildLive()
    {
        var offer = _state.LiveOffer;
        var privacy = UiKit.Words(offer.Privacy, 11, UiKit.Muted, wrap: true);
        if (!offer.IsThere)
            return new StackPanel { Children = { UiKit.Section(null, UiKit.Words(LiveText.Title, 12.5), UiKit.Words(LiveText.NeedsKey, 11, UiKit.Muted, wrap: true), privacy), SayIt(SettingsFeature.Live) } };
        var price = UiKit.Words(LiveText.Price(_state, _pro.Plan), 11, UiKit.Muted, wrap: true);
        var turn = UiKit.Toggle(_state.UsesLive, on => _state.UsesLive = on);
        var model = UiKit.Combo(offer.Models.Select(static m => (m, LiveText.Choice(m))), offer.Model, chosen =>
        {
            _state.LiveModel = chosen;
            (price.Text, privacy.Text) = (LiveText.Price(_state, _pro.Plan), _state.LiveOffer.Privacy);
        });
        // How much of the month is left changes with every talk.
        _syncPro += () => price.Text = LiveText.Price(_state, _pro.Plan);
        LookAtPro();
        (turn.Name, model.Name) = ("UsesLive", "LiveModel");
        return new StackPanel { Children = { UiKit.Section(null, UiKit.Row(LiveText.Title, turn, LiveText.Detail), UiKit.Row(LiveText.Voice, model), price, privacy), SayIt(SettingsFeature.Live) } };
    }

    private StackPanel BuildBackground()
    {
        var page = new StackPanel { Children = { SayIt(SettingsFeature.Background) } };
        if (_host.BackgroundTasks?.Invoke() is { } tasks)
            page.Children.Add(UiKit.Section(null, UiKit.Row(OwnBrowserText.Title, UiKit.Button(OwnBrowserText.Clear, () => _ = tasks.ClearAsync(), tip: OwnBrowserText.ClearHelp), OwnBrowserText.Detail)));
        else if (_host.NoOwnBrowser?.Invoke() is { } why)
            page.Children.Insert(0, UiKit.Section(null, UiKit.Words(OwnBrowserText.Title, 13), UiKit.Words(why, 12, UiKit.Muted, wrap: true)));
        return page;
    }

    /// <summary>What to say for a feature that needs no setting.</summary>
    private static Border SayIt(SettingsFeature feature)
    {
        var section = UiKit.Section(SettingsText.SayIt, [.. feature.Lines().Select(static line => UiKit.Row(line.Title, UiKit.Words(SettingsText.Quoted(line.Words), 12.5)))]);
        if (feature.Footer() is not null) ((StackPanel)section.Child!).Children.Add(Footer(feature));
        return section;
    }

    private static TextBlock Footer(SettingsFeature feature) => UiKit.Words(feature.Footer() ?? string.Empty, 11, UiKit.Muted, wrap: true);
}
