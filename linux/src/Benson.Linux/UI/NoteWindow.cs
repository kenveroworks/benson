using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>
/// What came of the notes, under the bar: a short summary, what is to be done and what is still open, with Copy and Save. It
/// stays until the user closes it, and makes room for a question, an answer and whatever Benson does meanwhile.
/// </summary>
internal sealed class NoteWindow : Window
{
    internal const double CardWidth = 380, Around = 12, Tallest = 420;
    private readonly AppState _state;
    private readonly StackPanel _parts = new() { Spacing = 6 };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _foot = UiKit.Text(string.Empty, 11.5, UiKit.Muted, wrap: true);
    private readonly Button _copy, _save, _always;
    private readonly Border _card, _offer, _languageOffer;
    private readonly TextBlock _language = Words(new(NotePartKind.Title, string.Empty)), _aboutLanguage = UiKit.Text(string.Empty, 12, UiKit.Muted, wrap: true);
    private NoteCard? _shown;
    private bool _isGone;

    /// <summary>An image is there. It has the same place, so the card waits until it is closed.</summary>
    public Func<bool> IsImageThere { get; set; } = static () => false;

    public NoteWindow(AppState state, Action<string> copy, Action save, Action<string> showInFolder, Action<OfferAnswer> answer)
    {
        _state = state;
        Title = "Benson Notes";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        SizeToContent = SizeToContent.Height;
        Width = CardWidth + 2 * Around;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;

        _copy = UiKit.Button("Copy", () =>
        {
            if (_state.NoteCard is not { } card) return;
            copy(card.Words);
            _copy!.Content = "Copied";
            DispatcherTimer.RunOnce(() => _copy.Content = "Copy", TimeSpan.FromSeconds(1.8));
        });
        _save = UiKit.Button("Save", () =>
        {
            if (_state.NoteCard?.SavedAs is { } path) showInFolder(path);
            else save();
        }, primary: true);
        _always = UiKit.Button(CallOffer.Always, () =>
        {
            _state.TakesNotesInCalls = true;
            _always!.Content = CallOffer.IsAlways;
            _always.IsEnabled = false;
        });
        // The bar for scrolling lies over the content here, so it gets a place beside the words.
        _parts.Margin = new Thickness(0, 0, 12, 0);
        _scroll = new ScrollViewer { MaxHeight = Tallest, Content = _parts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, -12, 0) };
        _card = Card(_scroll, _foot, Buttons(_always, _copy, _save, UiKit.Button("Close", () => _state.NoteCard = null)));
        _offer = Card(Words(new(NotePartKind.Title, CallOffer.Question)), UiKit.Text(CallOffer.Detail, 12, UiKit.Muted, wrap: true), Buttons(
            UiKit.Button(CallOffer.Never, () => answer(OfferAnswer.NeverAgain)),
            UiKit.Button(CallOffer.NotNow, () => answer(OfferAnswer.NotNow)),
            UiKit.Button(CallOffer.Yes, () => answer(OfferAnswer.TakeNotes), primary: true)));
        _languageOffer = Card(_language, _aboutLanguage, Buttons(
            UiKit.Button(LanguageOffer.No, () => _ = _state.Languages.AnswerOfferAsync(false)),
            UiKit.Button(LanguageOffer.Yes, () => _ = _state.Languages.AnswerOfferAsync(true), primary: true)));
        Content = _card;
        AutomationProperties.SetName(this, "Notes");
        Closing += (_, e) => { if (!_isGone) e.Cancel = true; };
        WindowHints.SetWindowType(this, "NOTIFICATION");
        WindowHints.TakeKeyboard(this, false);
        WindowHints.KeepOnEveryDesktop(this);
        _state.PropertyChanged += OnStateChanged;
    }

    private static Border Card(params Control[] parts)
    {
        var all = new StackPanel { Spacing = 10 };
        all.Children.AddRange(parts);
        return new()
        {
            Width = CardWidth, CornerRadius = new CornerRadius(17), Padding = new Thickness(16, 14), Margin = new Thickness(Around), Background = UiKit.Black,
            BorderBrush = UiKit.Hex("#1FFFFFFF"), BorderThickness = new Thickness(1), Child = all
        };
    }

    /// <summary>The first one stands apart, at the left.</summary>
    private static DockPanel Buttons(Button apart, params Button[] others)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.AddRange(others);
        DockPanel.SetDock(apart, Dock.Left);
        return new() { Children = { apart, right } };
    }

    internal string FootText => _foot.Text ?? string.Empty;
    internal string SaveText => _save.Content as string ?? string.Empty;
    internal IEnumerable<string> PartTexts => _parts.Children.Select(static part => part is Grid point ? string.Join(' ', point.Children.OfType<TextBlock>().Select(static t => t.Text)) : ((TextBlock)part).Text ?? string.Empty);

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.NoteCard) or nameof(AppState.OffersNotes) or nameof(AppState.OfferedLanguage) or nameof(AppState.Phase) or nameof(AppState.TopBarPlace) or nameof(AppState.PendingConfirmation) or nameof(AppState.AnsweredQuestion) or nameof(AppState.ReplyText) or
            nameof(AppState.IsReplyOnlySpoken)) Dispatcher.UIThread.Post(Sync);
    }

    public void Sync()
    {
        if (_isGone) return;
        if (_state.NoteCard is { } card) Draw(card);
        else _shown = null;
        var language = _state.OfferedLanguage;
        if (language is not null) (_language.Text, _aboutLanguage.Text) = (LanguageOffer.Question(language.Name), LanguageOffer.Detail(language.Name));
        if (_shown is null && !_state.OffersNotes && language is null)
        {
            if (IsVisible) Hide();
            return;
        }
        var part = _shown is not null ? _card : _state.OffersNotes ? _offer : _languageOffer;
        if (Content != part) Content = part;
        if (_state.Phase is JarvisPhase.Thinking or JarvisPhase.Acting || _state.QuestionOnScreen is not null || !string.IsNullOrWhiteSpace(_state.ReplyCardText) || IsImageThere() || _state.TopBarPlace is null)
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible) Show();
        Place();
    }

    private void Draw(NoteCard card)
    {
        if (ReferenceEquals(card, _shown)) return;
        if (_shown?.MadeAt != card.MadeAt)
        {
            _parts.Children.Clear();
            foreach (var part in card.Parts()) _parts.Children.Add(View(part));
            _scroll.Offset = default;
            (_always.IsVisible, _always.IsEnabled, _always.Content) = (card.IsCall && !_state.TakesNotesInCalls, true, CallOffer.Always);
        }
        _shown = card;
        _foot.Text = card.Foot;
        _save.Content = card.SavedAs is null ? "Save" : "Show in folder";
    }

    private static Control View(NotePart part)
    {
        if (part.Kind != NotePartKind.Point) return Words(part);
        // Its second line stands under the first, not under the dot.
        var words = Words(part);
        Grid.SetColumn(words, 1);
        return new Grid { ColumnDefinitions = new("14,*"), Children = { Words(part with { Text = "\u2022" }), words } };
    }

    private static TextBlock Words(NotePart part)
    {
        var text = part.Kind switch
        {
            NotePartKind.Title => UiKit.Text(part.Text, 15, UiKit.White, wrap: true),
            NotePartKind.Head => UiKit.Text(part.Text, 12, UiKit.Muted, wrap: true),
            _ => UiKit.Text(part.Text, 13.2, UiKit.White, wrap: true)
        };
        if (part.Kind == NotePartKind.Title) text.FontWeight = FontWeight.SemiBold;
        if (part.Kind == NotePartKind.Head) text.Margin = new Thickness(0, 6, 0, 0);
        text.LineHeight = text.FontSize * 1.4;
        return text;
    }

    // Above the bar it grows upwards, so it is placed again whenever its height changes.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && IsVisible) Place();
    }

    private void Place()
    {
        if (_state?.TopBarPlace is not { } place) return;
        double scale = place.Screen.Scale, width = (CardWidth + 2 * Around) * scale, height = ClientSize.Height * scale, gap = (7 - Around) * scale;
        double x = Math.Clamp(place.Bar.MidX - width / 2, place.Screen.WorkArea.X, Math.Max(place.Screen.WorkArea.X, place.Screen.WorkArea.Right - width));
        double y = place.OpensAbove ? place.WithList.Top - gap - height : place.WithList.Bottom + gap;
        var target = new PixelPoint((int)Math.Round(x), (int)Math.Round(y));
        if (Position != target) Position = target;
    }

    public RectD? ScreenRect()
    {
        if (!IsVisible) return null;
        double scale = _state.TopBarPlace?.Screen.Scale ?? 1;
        return new RectD(Position.X, Position.Y, ClientSize.Width * scale, ClientSize.Height * scale).InsetBy(Around * scale, Around * scale);
    }

    public void DisposeWindow()
    {
        _isGone = true;
        _state.PropertyChanged -= OnStateChanged;
        try { Close(); } catch (InvalidOperationException) { }
    }
}
