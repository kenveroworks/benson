using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Audio;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>Voice ID in Settings: whether it is on, the recordings it knows the user by, and its shortcut. A voice is recorded in its place.</summary>
internal sealed class VoiceIdPage : Panel
{
    private readonly AppState _state;
    private readonly VoiceIdSetup.Tools _tools;
    private readonly Border _card;
    private readonly TextBlock _detail = UiKit.Words(string.Empty, 11, UiKit.Muted, wrap: true), _loading = UiKit.Text(VoiceIdText.Loading, 12, UiKit.Muted);
    private readonly ToggleSwitch _switch;
    private readonly Button _setUp, _add, _again, _delete;
    private readonly Control _shortcut;
    private VoiceIdSetup? _setup;
    private bool _isShowing;

    public VoiceIdPage(AppState state, VoiceIdSetup.Tools tools, Control shortcut)
    {
        (_state, _tools, _shortcut) = (state, tools, shortcut);
        _switch = UiKit.Toggle(false, on => { if (!_isShowing) Turn(on); });
        _switch.Name = "VoiceIdSwitch";
        AutomationProperties.SetName(_switch, VoiceIdText.Title);
        _setUp = UiKit.Button(VoiceIdText.SetUp, () => SetUp(), primary: true);
        _add = UiKit.Button(VoiceIdText.AddRecording, () => SetUp(adding: true));
        _again = UiKit.Button(VoiceIdText.SetUpAgain, () => SetUp());
        _delete = UiKit.Button(VoiceIdText.Delete, Delete, destructive: true);

        var name = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { UiKit.Words(VoiceIdText.Title), _detail } };
        _switch.Margin = new Thickness(12, 0, -UiKit.BesideSwitch, 0);
        Grid.SetColumn(_switch, 1);
        _card = UiKit.Section(VoiceIdText.Experimental,
            new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name, _switch } },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _loading, _setUp, _add, _again, _delete } },
            shortcut,
            UiKit.Words(VoiceIdText.Limits, 11, UiKit.Muted, wrap: true));
        Children.Add(_card);
        Sync();
        AttachedToLogicalTree += (_, _) => state.PropertyChanged += Changed;
        DetachedFromLogicalTree += (_, _) =>
        {
            state.PropertyChanged -= Changed;
            End();
        };
    }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.VoiceId) or nameof(AppState.UseVoiceId) or nameof(AppState.IsVoiceIdLoading) or nameof(AppState.VoiceIdProblem)) Dispatcher.UIThread.Post(Sync);
    }

    private void Sync()
    {
        bool isHere = VoiceIdText.IsSetUpHere(_state), isLoading = _state.IsVoiceIdLoading;
        _isShowing = true;
        _switch.IsChecked = _state.IsVoiceIdOn;
        _isShowing = false;
        (_detail.Text, _detail.Foreground) = (VoiceIdText.Detail(_state), _state.VoiceIdProblem is null ? UiKit.Muted : UiKit.Amber);
        (_loading.IsVisible, _setUp.IsVisible) = (isLoading, !isHere && !isLoading);
        (_add.IsVisible, _again.IsVisible, _delete.IsVisible) = (isHere && VoiceIdText.CanAdd(_state), isHere, _state.VoiceId.HasVoice);
        _shortcut.IsVisible = _state.VoiceId.IsReady;
    }

    /// <summary>Without a voice to tell apart the switch would be on and do nothing: the setup comes first, and turns it on at its end.</summary>
    private void Turn(bool on)
    {
        if (!on || _state.VoiceId.IsReady)
        {
            _state.UseVoiceId = on;
            return;
        }
        Sync();
        SetUp();
    }

    private void Delete()
    {
        // It can't be undone, so one click by mistake is not enough.
        if (_delete.Content as string == VoiceIdText.DeleteSurely)
        {
            _state.DeleteVoiceId();
            return;
        }
        _delete.Content = VoiceIdText.DeleteSurely;
        DispatcherTimer.RunOnce(() => _delete.Content = VoiceIdText.Delete, TimeSpan.FromSeconds(3));
    }

    /// <summary>The model comes first, when it is not there yet.</summary>
    internal async void SetUp(bool adding = false)
    {
        if (_setup is not null || !await _state.GetVoiceIdModelAsync()) return;
        if (_setup is not null || TopLevel.GetTopLevel(this) is not { IsVisible: true }) return;
        var setup = _setup = new VoiceIdSetup(WakePhraseChoice.DisplayNameForPreset(_state.WakeWord), adding, _tools);
        _card.IsVisible = false;
        Children.Add(new VoiceIdRecorder(setup, End));
        setup.Record();
    }

    /// <summary>It is done, or closed: another page, or Settings went. What was being recorded is over then.</summary>
    internal void End()
    {
        if (_setup is not { } setup) return;
        _setup = null;
        setup.Close();
        if (Children.Count > 1) Children.RemoveAt(1);
        _card.IsVisible = true;
        Sync();
    }
}

/// <summary>Reading the sentences for Voice ID, one after the other (see <see cref="VoiceIdSetup"/>).</summary>
internal sealed class VoiceIdRecorder : Border
{
    private readonly VoiceIdSetup _setup;
    private readonly TextBlock _title, _progress, _sentence, _hint, _doneDetail;
    private readonly VoiceBars _bars = new();
    private readonly StackPanel _reading, _done;
    private readonly Button _said, _again, _another;

    public VoiceIdRecorder(VoiceIdSetup setup, Action close)
    {
        _setup = setup;
        _title = Line(13.5, UiKit.White, FontWeight.SemiBold);
        _progress = Line(12, UiKit.Muted);
        _sentence = Line(19, UiKit.White, FontWeight.Medium);
        _sentence.MinHeight = 56;
        _hint = Line(12.5, UiKit.Muted);
        _hint.MinHeight = 34;
        _doneDetail = Line(12.5, UiKit.Muted);

        var cancel = Key(VoiceIdSetup.Cancel, close);
        cancel.IsCancel = true;
        _said = Key(VoiceIdSetup.SaidIt, () => _ = setup.SaidAsync(), isMain: true);
        _again = Key(VoiceIdSetup.TryAgain, setup.Record, isMain: true);
        _another = Key(VoiceIdSetup.AddAnother, setup.Record);
        var title = Line(13.5, UiKit.White, FontWeight.SemiBold);
        title.Text = VoiceIdSetup.DoneTitle;
        var tick = new Avalonia.Controls.Shapes.Path
        {
            Data = UiKit.Geo("M3,13 L11,21 L27,4"), Stroke = CardKit.Green, StrokeThickness = 4, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center
        };
        _reading = Rows(Rows(2, _title, _progress), _sentence, _bars, _hint, Ends(cancel, _said, _again));
        _done = Rows(tick, Rows(4, title, _doneDetail), Ends(_another, Key(VoiceIdSetup.Done, close, isMain: true)));
        Child = CardKit.Card(new Panel { Children = { _reading, _done } }, 20);

        setup.Changed += () => Dispatcher.UIThread.Post(Sync);
        Sync();
    }

    private void Sync()
    {
        bool isDone = _setup.Now == VoiceIdSetup.Step.Finished, isRecording = _setup.Now == VoiceIdSetup.Step.Recording, isProblem = _setup.Now == VoiceIdSetup.Step.Problem;
        (_reading.IsVisible, _done.IsVisible) = (!isDone, isDone);
        if (isDone)
        {
            (_doneDetail.Text, _another.IsVisible) = (_setup.DoneDetail, _setup.CanAddAnother);
            return;
        }
        (_title.Text, _progress.Text, _sentence.Text, _hint.Text) = (_setup.Title, _setup.Progress, _setup.Sentence, _setup.Hint);
        _hint.Foreground = isProblem ? UiKit.Amber : UiKit.Muted;
        (_said.IsVisible, _again.IsVisible, _said.IsEnabled) = (!isProblem, isProblem, isRecording);
        _bars.Show(_setup.Levels, isRecording);
    }

    private static StackPanel Rows(params Control[] parts) => Rows(14, parts);

    private static StackPanel Rows(double gap, params Control[] parts)
    {
        var rows = new StackPanel { Spacing = gap };
        rows.Children.AddRange(parts);
        return rows;
    }

    private static TextBlock Line(double size, IBrush ink, FontWeight weight = FontWeight.Normal)
    {
        var line = UiKit.Words(string.Empty, size, ink, weight, wrap: true);
        line.TextAlignment = TextAlignment.Center;
        return line;
    }

    private static Button Key(string text, Action act, bool isMain = false)
    {
        var button = UiKit.Button(text, act, primary: isMain);
        (button.FontSize, button.Padding, button.IsDefault) = (12.5, new Thickness(16, 6), isMain);
        return button;
    }

    /// <summary>The first at the left, the others at the right.</summary>
    private static DockPanel Ends(Button left, params Button[] right)
    {
        var row = new DockPanel { LastChildFill = false, Children = { left } };
        foreach (var button in right)
        {
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        return row;
    }

    /// <summary>How loud it was lately, the newest at the right.</summary>
    private sealed class VoiceBars : Control
    {
        private const double Wide = 4, Gap = 3, High = 40;
        private IReadOnlyList<double> _levels = [];
        private bool _isRecording;

        public VoiceBars() => (Height, Width, HorizontalAlignment, IsHitTestVisible) = (High, VoiceIdSetup.Bars * (Wide + Gap) - Gap, HorizontalAlignment.Center, false);

        public void Show(IReadOnlyList<double> levels, bool isRecording)
        {
            (_levels, _isRecording) = (levels, isRecording);
            AutomationProperties.SetName(this, isRecording ? "Recording" : "Not recording");
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            for (int i = 0; i < _levels.Count; i++)
            {
                double high = Wide + (High - Wide) * _levels[i];
                context.DrawRectangle(_isRecording ? CardKit.Blue : CardKit.Rest, null, new Rect(i * (Wide + Gap), (High - high) / 2, Wide, high), Wide / 2, Wide / 2);
            }
        }
    }
}
