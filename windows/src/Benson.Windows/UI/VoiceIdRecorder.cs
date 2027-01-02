using Benson.Core.Audio;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfMedia = System.Windows.Media;

namespace Benson.Windows.UI;

/// <summary>Reading the sentences for Voice ID, one after the other, on its page in Settings (see <see cref="VoiceIdSetup"/>).</summary>
internal sealed class VoiceIdRecorder : WpfControls.ContentControl
{
    private readonly VoiceIdSetup _setup;
    private readonly SettingWords _title, _progress, _sentence, _hint, _doneDetail;
    private readonly VoiceBars _bars = new();
    private readonly SpacedRows _reading, _done;
    private readonly WpfControls.Button _said, _again, _another;

    public VoiceIdRecorder(VoiceIdSetup setup, Action close)
    {
        (_setup, Focusable) = (setup, false);
        _title = Line(13.5, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);
        _progress = Line(12, WpfHelpers.TextSecondaryBrush);
        _sentence = Line(19, WpfHelpers.WhiteBrush, Wpf.FontWeights.Medium);
        _sentence.MinHeight = 56;
        _hint = Line(12.5, WpfHelpers.TextSecondaryBrush);
        _hint.MinHeight = 34;
        _doneDetail = Line(12.5, WpfHelpers.TextSecondaryBrush);

        var cancel = Button(VoiceIdSetup.Cancel, close);
        cancel.IsCancel = true;
        _said = Button(VoiceIdSetup.SaidIt, () => _ = setup.SaidAsync(), isMain: true);
        _again = Button(VoiceIdSetup.TryAgain, setup.Record, isMain: true);
        _another = Button(VoiceIdSetup.AddAnother, setup.Record);
        var done = Button(VoiceIdSetup.Done, close, isMain: true);

        var title = Line(13.5, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);
        title.Text = VoiceIdSetup.DoneTitle;
        var tick = CardKit.Drawing("M3,13 L11,21 L27,4", CardKit.Green, 4);
        tick.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        _reading = CardKit.Stack(14, CardKit.Stack(2, _title, _progress), _sentence, _bars, _hint, Ends(cancel, _said, _again));
        _done = CardKit.Stack(14, tick, CardKit.Stack(4, title, _doneDetail), Ends(_another, done));
        Content = CardKit.Card(new WpfControls.Grid { Children = { _reading, _done } }, 20);

        setup.Changed += () =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(Sync);
        };
        Sync();
    }

    private void Sync()
    {
        bool isDone = _setup.Now == VoiceIdSetup.Step.Finished, isRecording = _setup.Now == VoiceIdSetup.Step.Recording, isProblem = _setup.Now == VoiceIdSetup.Step.Problem;
        (_reading.Visibility, _done.Visibility) = (CardKit.Shown(!isDone), CardKit.Shown(isDone));
        if (isDone)
        {
            _doneDetail.Text = _setup.DoneDetail;
            _another.Visibility = CardKit.Shown(_setup.CanAddAnother);
            return;
        }
        (_title.Text, _progress.Text, _sentence.Text, _hint.Text) = (_setup.Title, _setup.Progress, _setup.Sentence, _setup.Hint);
        _hint.Foreground = isProblem ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextSecondaryBrush;
        (_said.Visibility, _again.Visibility, _said.IsEnabled) = (CardKit.Shown(!isProblem), CardKit.Shown(isProblem), isRecording);
        _bars.Show(_setup.Levels, isRecording);
    }

    private static SettingWords Line(double size, WpfMedia.Brush ink, Wpf.FontWeight? weight = null)
    {
        var line = CardKit.Words(string.Empty, size, ink, weight, wrap: true);
        (line.TextAlignment, line.HorizontalAlignment) = (Wpf.TextAlignment.Center, Wpf.HorizontalAlignment.Stretch);
        return line;
    }

    private static WpfControls.Button Button(string text, Action act, bool isMain = false)
    {
        var button = WpfHelpers.MakeModernButton(text, act, cornerRadius: 7, padding: new Wpf.Thickness(16, 6, 16, 6), fontSize: 12.5, fontWeight: Wpf.FontWeights.Medium, isPrimary: isMain);
        button.IsDefault = isMain;
        return button;
    }

    /// <summary>The first at the left, the others at the right.</summary>
    private static WpfControls.DockPanel Ends(WpfControls.Button left, params WpfControls.Button[] right)
    {
        var row = new WpfControls.DockPanel { LastChildFill = false, Children = { left } };
        foreach (var button in right)
        {
            WpfControls.DockPanel.SetDock(button, WpfControls.Dock.Right);
            row.Children.Add(button);
        }
        return row;
    }

    /// <summary>How loud it was lately, the newest at the right.</summary>
    private sealed class VoiceBars : Wpf.FrameworkElement
    {
        private const double Wide = 4, Gap = 3, High = 40;
        private IReadOnlyList<double> _levels = [];
        private bool _isRecording;

        public VoiceBars() => (Height, Width, HorizontalAlignment) = (High, VoiceIdSetup.Bars * (Wide + Gap) - Gap, Wpf.HorizontalAlignment.Center);

        public void Show(IReadOnlyList<double> levels, bool isRecording)
        {
            (_levels, _isRecording) = (levels, isRecording);
            WpfAutomation.AutomationProperties.SetName(this, isRecording ? "Recording" : "Not recording");
            InvalidateVisual();
        }

        protected override void OnRender(WpfMedia.DrawingContext drawing)
        {
            var ink = _isRecording ? CardKit.Blue : CardKit.Rest;
            for (int i = 0; i < _levels.Count; i++)
            {
                double high = Wide + (High - Wide) * _levels[i];
                drawing.DrawRoundedRectangle(ink, null, new Wpf.Rect(i * (Wide + Gap), (High - high) / 2, Wide, high), Wide / 2, Wide / 2);
            }
        }
    }
}
