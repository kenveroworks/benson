using System.ComponentModel;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Windows.Native;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// What came of the notes, under the bar: a short summary, what is to be done and what is still open, with Copy and Save. It
/// stays until the user closes it, and makes room for a question, an answer and whatever Benson does meanwhile. The same card as on Linux.
/// </summary>
internal sealed class NoteWindow : Wpf.Window
{
    private const double CardWidth = 380, Tallest = 420;
    private readonly AppState _state;
    private readonly WpfControls.StackPanel _parts = new();
    private readonly WpfControls.ScrollViewer _scroll;
    private readonly WpfControls.TextBlock _foot = Text(11.5, isQuiet: true);
    private readonly WpfControls.Button _copy, _save, _always;
    private readonly WpfControls.Border _card, _offer, _languageOffer;
    private readonly WpfControls.TextBlock _language = Words(new(NotePartKind.Title, string.Empty), isFirst: true), _aboutLanguage = Text(12, isQuiet: true);
    private NoteCard? _shown;
    private bool _isGone;

    /// <summary>An image is there. It has the same place, so the card waits until it is closed.</summary>
    public Func<bool> IsImageThere { get; set; } = static () => false;

    public NoteWindow(AppState state, Action<string> copy, Action save, Action<string> showInFolder, Action<OfferAnswer> answer)
    {
        _state = state;
        Title = "Benson Notes";
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        FontFamily = WpfHelpers.UiFont;

        _copy = Button("Copy", isMain: false, () =>
        {
            if (_state.NoteCard is not { } card) return;
            copy(card.Words);
            _copy!.Content = "Copied";
            var later = new WpfThreading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
            later.Tick += (_, _) => { later.Stop(); _copy.Content = "Copy"; };
            later.Start();
        });
        _save = Button("Save", isMain: true, () =>
        {
            if (_state.NoteCard?.SavedAs is { } path) showInFolder(path);
            else save();
        });
        _always = Button(CallOffer.Always, isMain: false, () =>
        {
            _state.TakesNotesInCalls = true;
            _always!.Content = CallOffer.IsAlways;
            _always.IsEnabled = false;
        });
        _scroll = new WpfControls.ScrollViewer { MaxHeight = Tallest, Content = _parts, VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto, Focusable = false };
        _foot.Margin = new Wpf.Thickness(0, 10, 0, 0);
        _card = Card(_scroll, _foot, Buttons(_always, _copy, _save, Button("Close", isMain: false, () => _state.NoteCard = null)));
        var detail = Text(12, isQuiet: true);
        (detail.Text, detail.Margin) = (CallOffer.Detail, new Wpf.Thickness(0, 6, 0, 0));
        _offer = Card(Words(new(NotePartKind.Title, CallOffer.Question), isFirst: true), detail, Buttons(
            Button(CallOffer.Never, isMain: false, () => answer(OfferAnswer.NeverAgain)),
            Button(CallOffer.NotNow, isMain: false, () => answer(OfferAnswer.NotNow)),
            Button(CallOffer.Yes, isMain: true, () => answer(OfferAnswer.TakeNotes))));
        _aboutLanguage.Margin = detail.Margin;
        _languageOffer = Card(_language, _aboutLanguage, Buttons(
            Button(LanguageOffer.No, isMain: false, () => _ = _state.Languages.AnswerOfferAsync(false)),
            Button(LanguageOffer.Yes, isMain: true, () => _ = _state.Languages.AnswerOfferAsync(true))));
        Content = _card;
        WpfAutomation.AutomationProperties.SetName(this, "Notes");
        Closing += (_, e) => { if (!_isGone) e.Cancel = true; };
        WpfHelpers.EnsureWindowHandle(this);
        HideFromPictures();
        _state.PropertyChanged += OnStateChanged;
    }

    /// <summary>The others in a call never see the offer, also when the user shares the screen.</summary>
    private void HideFromPictures() => WpfHelpers.SetStealthExcludeFromCapture(this, _state.StealthOnScreenShare || Content == _offer);

    private static WpfControls.Border Card(params Wpf.UIElement[] parts)
    {
        var all = new WpfControls.StackPanel();
        foreach (var part in parts) all.Children.Add(part);
        return new()
        {
            Width = CardWidth, CornerRadius = new Wpf.CornerRadius(17), Padding = new Wpf.Thickness(16, 14, 16, 14), Background = WpfHelpers.BlackBrush,
            BorderBrush = WpfHelpers.HexBrush("#1FFFFFFF"), BorderThickness = new Wpf.Thickness(1), Child = all
        };
    }

    /// <summary>The first one stands apart, at the left.</summary>
    private static WpfControls.DockPanel Buttons(WpfControls.Button apart, params WpfControls.Button[] others)
    {
        var right = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Right };
        foreach (var button in others) right.Children.Add(button);
        apart.Margin = default;
        WpfControls.DockPanel.SetDock(apart, WpfControls.Dock.Left);
        return new() { Margin = new Wpf.Thickness(0, 10, 0, 0), Children = { apart, right } };
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.NoteCard) or nameof(AppState.OffersNotes) or nameof(AppState.OfferedLanguage) or nameof(AppState.Phase) or nameof(AppState.TopBarPlace) or nameof(AppState.PendingConfirmation) or nameof(AppState.AnsweredQuestion) or nameof(AppState.ReplyText) or
                nameof(AppState.IsReplyOnlySpoken):
                Dispatcher.BeginInvoke(Sync);
                break;
            case nameof(AppState.StealthOnScreenShare):
                Dispatcher.BeginInvoke(HideFromPictures);
                break;
        }
    }

    public void Sync()
    {
        if (_isGone) return;
        if (_state.NoteCard is { } card) Draw(card);
        else _shown = null;
        var language = _state.OfferedLanguage;
        if (language is not null) (_language.Text, _aboutLanguage.Text) = (LanguageOffer.Question(language.Name), LanguageOffer.Detail(language.Name));
        var part = _shown is not null ? _card : _state.OffersNotes ? _offer : _languageOffer;
        if (_shown is null && !_state.OffersNotes && language is null || _state.Phase is JarvisPhase.Thinking or JarvisPhase.Acting || _state.QuestionOnScreen is not null || !string.IsNullOrWhiteSpace(_state.ReplyCardText) || IsImageThere() || _state.TopBarPlace is not { } place)
        {
            if (IsVisible) Hide();
            return;
        }
        if (Content != part)
        {
            Content = part;
            HideFromPictures();
        }
        part.Measure(new Wpf.Size(CardWidth, double.PositiveInfinity));
        double scale = place.Screen.Scale, width = CardWidth * scale, height = part.DesiredSize.Height * scale, gap = 7 * scale;
        var work = place.Screen.WorkArea;
        var at = new RectD(Math.Clamp(place.Bar.MidX - width / 2, work.X, Math.Max(work.X, work.Right - width)), place.OpensAbove ? place.WithList.Top - gap - height : place.WithList.Bottom + gap, width, height);
        // Before it shows, or it would be seen in its old place for a moment.
        WpfHelpers.SetWindowPhysicalBounds(this, at);
        if (IsVisible) return;
        Show();
        WpfHelpers.SetWindowPhysicalBounds(this, at);
    }

    private void Draw(NoteCard card)
    {
        if (ReferenceEquals(card, _shown)) return;
        if (_shown?.MadeAt != card.MadeAt)
        {
            _parts.Children.Clear();
            foreach (var part in card.Parts()) _parts.Children.Add(View(part, isFirst: _parts.Children.Count == 0));
            _scroll.ScrollToTop();
            (_always.Visibility, _always.IsEnabled, _always.Content) = (card.IsCall && !_state.TakesNotesInCalls ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed, true, CallOffer.Always);
        }
        _shown = card;
        _foot.Text = card.Foot;
        _save.Content = card.SavedAs is null ? "Save" : "Show in folder";
    }

    private static Wpf.UIElement View(NotePart part, bool isFirst)
    {
        if (part.Kind != NotePartKind.Point) return Words(part, isFirst);
        // Its second line stands under the first, not under the dot.
        var row = new WpfControls.Grid();
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(14) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition());
        var words = Words(part, isFirst);
        WpfControls.Grid.SetColumn(words, 1);
        row.Children.Add(Words(part with { Text = "\u2022" }, isFirst));
        row.Children.Add(words);
        return row;
    }

    private static WpfControls.TextBlock Words(NotePart part, bool isFirst)
    {
        var text = Text(part.Kind switch { NotePartKind.Title => 15, NotePartKind.Head => 12, _ => 13.2 }, isQuiet: part.Kind == NotePartKind.Head);
        text.Text = part.Text;
        if (part.Kind == NotePartKind.Title) text.FontWeight = Wpf.FontWeights.SemiBold;
        text.Margin = new Wpf.Thickness(0, isFirst ? 0 : part.Kind == NotePartKind.Head ? 12 : 6, 0, 0);
        return text;
    }

    private static WpfControls.TextBlock Text(double size, bool isQuiet) => new()
    {
        FontSize = size, LineHeight = size * 1.4, TextWrapping = Wpf.TextWrapping.Wrap, FontFamily = WpfHelpers.UiFont, Foreground = isQuiet ? WpfHelpers.HexBrush("#99FFFFFF") : WpfHelpers.WhiteBrush
    };

    private static WpfControls.Button Button(string name, bool isMain, Action press)
    {
        var button = WpfHelpers.MakeModernButton(
            content: name, onClick: press, cornerRadius: 11, padding: new Wpf.Thickness(12, 4, 12, 4), background: WpfHelpers.HexBrush(isMain ? "#FF0A6EED" : "#24FFFFFF"),
            hoverBackground: WpfHelpers.HexBrush(isMain ? "#FF2A84F5" : "#38FFFFFF"), pressedBackground: WpfHelpers.HexBrush(isMain ? "#FF0A5FCC" : "#48FFFFFF"), foreground: WpfHelpers.WhiteBrush,
            borderBrush: WpfHelpers.TransparentBrush, fontSize: 12, focusable: false);
        button.Margin = new Wpf.Thickness(6, 0, 0, 0);
        return button;
    }

    public RectD? ScreenRect() => IsVisible ? WpfHelpers.GetWindowPhysicalBounds(this) : null;

    public void End()
    {
        _isGone = true;
        _state.PropertyChanged -= OnStateChanged;
        Close();
    }
}
