using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Benson.Core.State;
using Orientation = System.Windows.Controls.Orientation;
using Size = System.Windows.Size;

namespace Benson.Windows.UI;

/// <summary>Small bars that move with the voice: whoever sees them move knows that Benson hears them.</summary>
internal sealed class VoiceWave : StackPanel
{
    private readonly IReadOnlyList<(int Behind, double Share)> _shape;
    private readonly Border[] _bars;

    public VoiceWave(bool isWide = false)
    {
        _shape = isWide ? VoiceWaveShape.Wide : VoiceWaveShape.Small;
        (Orientation, Height, Opacity, VerticalAlignment) = (Orientation.Horizontal, VoiceWaveShape.Height, 0.6, VerticalAlignment.Center);
        _bars = [.. _shape.Select((bar, i) => new Border
        {
            Width = VoiceWaveShape.BarWidth, Height = VoiceWaveShape.BarHeight(bar.Share, 0), CornerRadius = new CornerRadius(VoiceWaveShape.BarWidth / 2),
            Margin = new Thickness(i == 0 ? 0 : VoiceWaveShape.Gap, 0, 0, 0), Background = WpfHelpers.HexBrush("#FF3B9CFF"), VerticalAlignment = VerticalAlignment.Center
        })];
        foreach (var bar in _bars) Children.Add(bar);
    }

    public void Follow(VoiceMeterState voice, bool isStill)
    {
        var recent = voice.Recent;
        Opacity = voice.Level > 0 ? 1 : 0.6;
        for (int i = 0; i < _bars.Length; i++)
        {
            var (behind, share) = _shape[i];
            double height = VoiceWaveShape.BarHeight(share, isStill ? 0 : recent[behind]);
            _bars[i].BeginAnimation(HeightProperty, isStill ? null : new DoubleAnimation(height, TimeSpan.FromSeconds(0.1)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            if (isStill) _bars[i].Height = height;
        }
    }
}

/// <summary>A line of the bar: its own text or, while Benson listens, only the wave.</summary>
internal sealed class HearingLine : Grid
{
    private readonly TextBlock _usual;
    private readonly LiveCaption _caption;
    private readonly VoiceMeterState _voice;
    private readonly VoiceWave _wave = new(isWide: true) { Visibility = Visibility.Collapsed, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };

    public HearingLine(TextBlock usual, LiveCaption caption, VoiceMeterState voice)
    {
        (_usual, _caption, _voice) = (usual, caption, voice);
        VerticalAlignment = VerticalAlignment.Center;
        Children.Add(usual);
        Children.Add(_wave);
    }

    public bool Refresh(bool shows, bool isStill)
    {
        _usual.Visibility = shows ? Visibility.Collapsed : Visibility.Visible;
        _wave.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        if (shows) AutomationProperties.SetName(_wave, _caption.HasText ? _caption.Spoken : StatusPillPolicy.ListeningLabel);
        ShowVoice(isStill);
        return shows;
    }

    public void ShowVoice(bool isStill)
    {
        if (_wave.Visibility == Visibility.Visible) _wave.Follow(_voice, isStill);
    }
}

/// <summary>A line of a card: its own text or, while the user speaks, their words with the unsure ones dimmed. It stays as large as its own text.</summary>
internal sealed class HeardLine : Grid
{
    private readonly TextBlock _usual;
    private readonly LiveCaption _caption;
    private readonly TextBlock _sure = Words(FontWeights.Medium, "#EBFFFFFF"), _unsure = Words(FontWeights.Normal, "#75FFFFFF");
    private readonly StackPanel _words = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

    private readonly double? _room;

    /// <param name="room">The widest the words may get.</param>
    public HeardLine(TextBlock usual, LiveCaption caption, double? room = null)
    {
        (_usual, _caption, _room) = (usual, caption, room);
        _sure.FontSize = _unsure.FontSize = usual.FontSize;
        VerticalAlignment = VerticalAlignment.Center;
        _words.Children.Add(_sure);
        _words.Children.Add(_unsure);
        Children.Add(usual);
        Children.Add(_words);
    }

    /// <summary>Only while Benson listens for a command do the words show.</summary>
    public bool Refresh(bool isListening)
    {
        bool shows = isListening && _caption.HasText;
        _usual.Visibility = shows ? Visibility.Hidden : Visibility.Visible;
        _words.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        if (shows) Fit(ActualWidth);
        return shows;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_words.Visibility == Visibility.Visible) Fit(sizeInfo.NewSize.Width);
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
        _sure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _sure.DesiredSize.Width + 4;
    }

    private static TextBlock Words(FontWeight weight, string color) => new()
    {
        FontFamily = WpfHelpers.UiFont, FontSize = 12, FontWeight = weight, Foreground = WpfHelpers.HexBrush(color), VerticalAlignment = VerticalAlignment.Center
    };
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
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = room is null ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        SetColumn(_words, 1);
        Children.Add(_wave);
        Children.Add(_words);
    }

    /// <summary>A card that cannot hear does not say that it can.</summary>
    public void Refresh(bool hearsAnswers)
    {
        _wave.Visibility = hearsAnswers ? Visibility.Visible : Visibility.Collapsed;
        _words.Refresh(hearsAnswers);
    }

    public void ShowVoice(VoiceMeterState voice, bool isStill) => _wave.Follow(voice, isStill);
}
