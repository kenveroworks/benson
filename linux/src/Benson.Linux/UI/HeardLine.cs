using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>Small bars that move with the voice: whoever sees them move knows that Benson hears them.</summary>
internal sealed class VoiceWave : StackPanel
{
    private static readonly Transitions Moves = [new DoubleTransition { Property = HeightProperty, Duration = TimeSpan.FromSeconds(0.1), Easing = new QuadraticEaseOut() }];

    private readonly IReadOnlyList<(int Behind, double Share)> _shape;
    private readonly Border[] _bars;

    public VoiceWave(bool isWide = false)
    {
        _shape = isWide ? VoiceWaveShape.Wide : VoiceWaveShape.Small;
        (Orientation, Spacing, Height, Opacity, VerticalAlignment) = (Orientation.Horizontal, VoiceWaveShape.Gap, VoiceWaveShape.Height, 0.6, VerticalAlignment.Center);
        _bars = [.. _shape.Select(bar => new Border
        {
            Width = VoiceWaveShape.BarWidth, Height = VoiceWaveShape.BarHeight(bar.Share, 0), CornerRadius = new CornerRadius(VoiceWaveShape.BarWidth / 2),
            Background = UiKit.Hex("#FF3B9CFF"), VerticalAlignment = VerticalAlignment.Center
        })];
        Children.AddRange(_bars);
    }

    public void Follow(VoiceMeterState voice, bool isStill)
    {
        var recent = voice.Recent;
        Opacity = voice.Level > 0 ? 1 : 0.6;
        for (int i = 0; i < _bars.Length; i++)
        {
            var (behind, share) = _shape[i];
            _bars[i].Transitions = isStill ? null : Moves;
            _bars[i].Height = VoiceWaveShape.BarHeight(share, isStill ? 0 : recent[behind]);
        }
    }
}

/// <summary>A line of the bar: its own text or, while Benson listens, only the wave.</summary>
internal sealed class HearingLine : Grid
{
    private readonly TextBlock _usual;
    private readonly LiveCaption _caption;
    private readonly VoiceMeterState _voice;
    private readonly VoiceWave _wave = new(isWide: true) { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };

    public HearingLine(TextBlock usual, LiveCaption caption, VoiceMeterState voice)
    {
        (_usual, _caption, _voice) = (usual, caption, voice);
        (Margin, usual.Margin) = (usual.Margin, default);
        VerticalAlignment = VerticalAlignment.Center;
        Children.AddRange([usual, _wave]);
    }

    public bool Refresh(bool shows, bool isStill)
    {
        (_usual.IsVisible, _wave.IsVisible) = (!shows, shows);
        if (shows) AutomationProperties.SetName(_wave, _caption.HasText ? _caption.Spoken : StatusPillPolicy.ListeningLabel);
        ShowVoice(isStill);
        return shows;
    }

    public void ShowVoice(bool isStill)
    {
        if (_wave.IsVisible) _wave.Follow(_voice, isStill);
    }
}

/// <summary>A line of a card: its own text or, while the user speaks, their words with the unsure ones dimmed. It stays as large as its own text.</summary>
internal sealed class HeardLine : Grid
{
    private readonly TextBlock _usual;
    private readonly LiveCaption _caption;
    private readonly TextBlock _sure = UiKit.Text(string.Empty, 12, UiKit.Hex("#EBFFFFFF"), FontWeight.Medium), _unsure = UiKit.Text(string.Empty, 12, UiKit.Hex("#75FFFFFF"));
    private readonly StackPanel _words;

    private readonly double? _room;

    /// <param name="room">The widest the words may get.</param>
    public HeardLine(TextBlock usual, LiveCaption caption, double? room = null)
    {
        (_usual, _caption, _room) = (usual, caption, room);
        _sure.FontSize = _unsure.FontSize = usual.FontSize;
        (Margin, usual.Margin) = (usual.Margin, default);
        VerticalAlignment = VerticalAlignment.Center;
        _words = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Children = { _sure, _unsure } };
        Children.Add(usual);
        Children.Add(_words);
    }

    /// <summary>Only while Benson listens for a command do the words show.</summary>
    public bool Refresh(bool isListening)
    {
        bool shows = isListening && _caption.HasText;
        _usual.Opacity = shows ? 0 : 1;
        _words.IsVisible = shows;
        if (shows) Fit(Bounds.Width);
        return shows;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_words.IsVisible) Fit(e.NewSize.Width);
    }

    private void Fit(double room)
    {
        room = _room ?? room;
        var (sure, unsure) = LiveCaption.Fitting(_caption.Words, text => room <= 0 || WidthOf(text) <= room);
        _sure.Text = sure;
        _unsure.Text = unsure;
        _unsure.Margin = new Thickness(sure.Length > 0 && unsure.Length > 0 ? 3.5 : 0, 0, 0, 0);
        AutomationProperties.SetName(_sure, _caption.Spoken);
    }

    private double WidthOf(string text)
    {
        _sure.Text = text;
        _sure.Measure(Size.Infinity);
        return _sure.DesiredSize.Width + 4;
    }
}

/// <summary>
/// The line on a card that shows it is listening: bars that move with the voice, and beside them what was said so far. While
/// nobody speaks it says something else. It is one line high either way, so the card never moves under the words.
/// </summary>
internal sealed class ListeningLine : Grid
{
    private readonly HeardLine _words;
    private readonly VoiceWave _wave = new() { Margin = new Thickness(0, 0, 7, 0) };

    public ListeningLine(TextBlock usual, LiveCaption caption, double? room = null)
    {
        _words = new HeardLine(usual, caption, room);
        ColumnDefinitions = new ColumnDefinitions(room is null ? "Auto,*" : "Auto,Auto");
        SetColumn(_words, 1);
        Children.AddRange([_wave, _words]);
    }

    /// <summary>A card that cannot hear does not say that it can.</summary>
    public void Refresh(bool hearsAnswers, bool isInUse = true)
    {
        _wave.IsVisible = hearsAnswers && isInUse;
        _words.Refresh(hearsAnswers && isInUse);
    }

    public void ShowVoice(VoiceMeterState voice, bool isStill) => _wave.Follow(voice, isStill);
}
