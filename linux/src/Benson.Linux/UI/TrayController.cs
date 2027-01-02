using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Benson.Core.Audio;
using Benson.Core.Live;
using Benson.Core.Networking;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Linux.App;

namespace Benson.Linux.UI;

/// <summary>
/// The tray (StatusNotifierItem) icon and menu. GNOME shows it with the AppIndicator extension, which
/// Ubuntu enables by default; KDE, Xfce, Cinnamon and MATE show it natively.
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly LinuxBensonApplication _app;
    private readonly AppState _state;
    private readonly TrayIcon _icon;
    private readonly NativeMenuItem _listening, _live, _stopWatching, _showLastReply, _copyLastReply, _update, _restart, _voiceId, _quit;
    private readonly NativeMenuItemSeparator _updateSeparator = new();

    private TrayController(LinuxBensonApplication app, AppState state, Action<string> copy)
    {
        _app = app;
        _state = state;
        var menu = new NativeMenu();
        _update = Item(string.Empty, _app.ShowUpdate);
        _restart = Item(string.Empty, _app.RestartToUpdate);
        menu.Items.Add(_update);
        menu.Items.Add(_restart);
        menu.Items.Add(_updateSeparator);
        menu.Items.Add(Item("Type a command", () => _app.ToggleCommandBar()));
        _listening = new NativeMenuItem { Header = "Listening", ToggleType = NativeMenuItemToggleType.CheckBox, IsChecked = state.IsWakeListeningEnabled };
        _listening.Click += (_, _) => _app.ToggleListening();
        menu.Items.Add(_listening);
        _live = Item(string.Empty, () => _app.ToggleLive());
        menu.Items.Add(_live);
        menu.Items.Add(Item("Stop", () => _app.Stop()));
        menu.Items.Add(Item("New session", () => _app.NewSession()));
        _stopWatching = Item("Stop watching", () => _app.StopWatching());
        menu.Items.Add(_stopWatching);
        menu.Items.Add(new NativeMenuItemSeparator());
        _showLastReply = Item("Show last reply", () => _state.RecallLastReply());
        _copyLastReply = Item("Copy last reply", () => { if (_state.LastReplyText is { } last) copy(last); });
        menu.Items.Add(_showLastReply);
        menu.Items.Add(_copyLastReply);
        menu.Items.Add(new NativeMenuItemSeparator());
        _voiceId = Item(string.Empty, _app.TurnVoiceId);
        menu.Items.Add(_voiceId);
        menu.Items.Add(Item("Settings", () => _app.ShowSettingsWindow()));
        menu.Items.Add(Item($"{AboutBenson.Bug.Title}\u2026", () => _app.OpenLink(AboutBenson.Bug)));
        menu.Items.Add(Item($"{AboutBenson.Feedback.Title}\u2026", () => _app.OpenLink(AboutBenson.Feedback)));
        _quit = Item(string.Empty, () => _app.RequestQuit());
        menu.Items.Add(_quit);

        _icon = new TrayIcon
        {
            ToolTipText = "Benson",
            Menu = menu,
            IsVisible = true
        };
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Benson/Assets/tray.png"));
            _icon.Icon = new WindowIcon(stream);
        }
        catch
        {
        }
        _icon.Clicked += (_, _) => _app.ToggleSettings();
        if (Application.Current is { } current)
            TrayIcon.SetIcons(current, new TrayIcons { _icon });
        Refresh();
    }

    public static TrayController? TryCreate(LinuxBensonApplication app, AppState state, Action<string> copy)
    {
        try { return new TrayController(app, state, copy); }
        catch { return null; }
    }

    private static NativeMenuItem Item(string header, Action onClick)
    {
        var item = new NativeMenuItem { Header = header };
        item.Click += (_, _) =>
        {
            try { onClick(); } catch { }
        };
        return item;
    }

    public void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            bool listening = _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock;
            _listening.IsChecked = _state.IsWakeListeningEnabled;
            string? live = LiveText.InMenu(_state);
            (_live.Header, _live.IsVisible) = (live ?? string.Empty, live is not null);
            _stopWatching.IsVisible = _state.ActiveWatcherSummary is not null;
            _voiceId.Header = VoiceIdText.InMenu(_state);
            _quit.Header = $"Quit {AssistantName.Current}";
            _update.Header = $"{UpdateText.Available(_state.AvailableUpdateTag)}\u2026";
            _update.IsVisible = _state.AvailableUpdateTag is not null;
            _restart.Header = $"{UpdateText.Restart} to {_state.UpdateStatus.Version}";
            _restart.IsVisible = _state.UpdateStatus.State == UpdateState.Ready;
            _updateSeparator.IsVisible = _update.IsVisible || _restart.IsVisible;
            _showLastReply.IsEnabled = _copyLastReply.IsEnabled = _state.LastReplyText is not null;
            string label = DiagnosticsReport.TrayAccessibilityLabel(_state.Phase, listening, _state.IsMuted);
            string? extra = DiagnosticsReport.TrayTooltip(
                _state.ActiveWatcherSummary,
                _app.MicFailure,
                _state.LastErrorMessage,
                _state.LastErrorAt,
                _state.AvailableUpdateTag,
                _state.IsListeningPausedForLock,
                _state.IsSessionAwake);
            if (_state.IsMuted) extra = "Microphone muted";
            _icon.ToolTipText = extra is null ? label : $"{label}\n{extra}";
        });
    }

    public void Dispose()
    {
        try
        {
            _icon.IsVisible = false;
            _icon.Dispose();
        }
        catch
        {
        }
    }
}
