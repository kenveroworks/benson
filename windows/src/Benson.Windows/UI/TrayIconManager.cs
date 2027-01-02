using Benson.Core.Audio;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Core.Updates;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Windows system tray (notification area) icon and dynamic context menu manager.
/// Renders crisp 32×32 status-badged icons and destroys prior HICON handles to prevent GDI leaks.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly AppState _appState;
    private readonly WpfThreading.Dispatcher _dispatcher;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _commandBarItem;
    private readonly Forms.ToolStripMenuItem _liveItem;
    private readonly Forms.ToolStripMenuItem _stopItem;
    private readonly Forms.ToolStripMenuItem _quitItem;
    private readonly Forms.ToolStripMenuItem _stopWatchingItem;
    private readonly Forms.ToolStripMenuItem _voiceIdItem;
    private readonly Forms.ToolStripMenuItem _updateItem;
    private readonly Forms.ToolStripMenuItem _restartItem;
    private readonly Forms.ToolStripSeparator _updateSeparator = new();
    private readonly Forms.ToolStripItem[] _lastReplyItems;
    private readonly Drawing.Icon? _baseIcon;

    private Drawing.Icon? _currentIcon;
    private IntPtr _currentHIcon;
    private string _lastIconKey = string.Empty;
    private bool _disposed;

    public TrayIconManager(
        AppState appState,
        Action onToggleSettings,
        Action onShowSettings,
        Action onShowCommandBar,
        Action onToggleLive,
        Action onEmergencyStop,
        Action onNewSession,
        Action onStopWatching,
        Action onVoiceId,
        Action<string> onShowUpdate,
        Action onRestartToUpdate,
        Action<string> onCopy,
        Action onQuit,
        WpfThreading.Dispatcher? dispatcher = null)
    {
        _appState = appState;
        _dispatcher = dispatcher ?? Wpf.Application.Current?.Dispatcher ?? WpfThreading.Dispatcher.CurrentDispatcher;

        _baseIcon = TryLoadBaseIcon();

        _menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            Renderer = new Forms.ToolStripProfessionalRenderer(new DarkMenuColorTable()),
            BackColor = Drawing.Color.FromArgb(26, 28, 34),
            ForeColor = Drawing.Color.FromArgb(242, 244, 248)
        };

        _commandBarItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => onShowCommandBar());
        _liveItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => onToggleLive());
        _stopItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => onEmergencyStop());
        var newSessionItem = new Forms.ToolStripMenuItem("New Session", null, (_, _) => onNewSession());
        _stopWatchingItem = new Forms.ToolStripMenuItem("Stop Watching", null, (_, _) => onStopWatching());
        _voiceIdItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => onVoiceId());
        var settingsItem = new Forms.ToolStripMenuItem("Settings", null, (_, _) => onShowSettings());
        _quitItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => onQuit());

        _updateItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => { if (_appState.AvailableUpdateTag is { } tag) onShowUpdate(tag); });
        _restartItem = new Forms.ToolStripMenuItem(string.Empty, null, (_, _) => onRestartToUpdate());
        _menu.Items.AddRange(new Forms.ToolStripItem[] { _updateItem, _restartItem, _updateSeparator });
        _menu.Items.Add(_commandBarItem);
        _menu.Items.Add(_liveItem);
        _menu.Items.Add(_stopItem);
        _menu.Items.Add(newSessionItem);
        _menu.Items.Add(_stopWatchingItem);
        _lastReplyItems =
        [
            new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Show Last Reply", null, (_, _) => _appState.RecallLastReply()),
            new Forms.ToolStripMenuItem("Copy Last Reply", null, (_, _) => { if (_appState.LastReplyText is { } last) onCopy(last); })
        ];
        _menu.Items.AddRange(_lastReplyItems);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(_voiceIdItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new Forms.ToolStripMenuItem("Report a Bug\u2026", null, (_, _) => WpfHelpers.OpenInBrowser(AboutBenson.Bug, _appState)));
        _menu.Items.Add(new Forms.ToolStripMenuItem("Send Feedback\u2026", null, (_, _) => WpfHelpers.OpenInBrowser(AboutBenson.Feedback, _appState)));
        _menu.Items.Add(_quitItem);

        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "Benson",
            ContextMenuStrip = _menu,
            Visible = false
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                onToggleSettings();
        };
        _notifyIcon.BalloonTipClicked += (_, _) => NotificationClicked?.Invoke();
        _menu.Opening += (_, _) => RefreshMenuLabelsCore();

        RefreshMenuLabelsCore();
        UpdatePhaseCore(_appState.Phase, _appState.IsWakeListeningEnabled, _appState.IsSessionAwake);
        _notifyIcon.Visible = true;
    }

    public void UpdatePhase(JarvisPhase phase, bool wakeEnabled, bool awake)
    {
        RunOnUi(() => UpdatePhaseCore(phase, wakeEnabled, awake));
    }

    public void RefreshMenuLabels()
    {
        RunOnUi(RefreshMenuLabelsCore);
    }

    private void RefreshMenuLabelsCore()
    {
        if (_disposed) return;
        _commandBarItem.Text = _appState.TalkKeys is { } keys ? $"Command Bar ({keys.Name} twice)" : "Command Bar";
        string? live = LiveText.InMenu(_appState);
        (_liveItem.Visible, _liveItem.Text, _liveItem.ToolTipText) = (live is not null, live ?? string.Empty, LiveText.MenuHelp(_appState));
        _stopItem.Text = $"Stop ({KeyCombo.StopName(_appState.StopKeys)})";
        _voiceIdItem.Text = VoiceIdText.InMenu(_appState);
        _quitItem.Text = $"Quit {AssistantName.Current}";
        string? newTag = _appState.AvailableUpdateTag, ready = _appState.UpdateStatus is { State: UpdateState.Ready } update ? update.Version : null;
        _updateItem.Visible = newTag is not null;
        _updateItem.Text = $"Update Available: {newTag}\u2026";
        _restartItem.Visible = ready is not null;
        _restartItem.Text = $"Restart to Update to {ready}";
        _updateSeparator.Visible = newTag is not null || ready is not null;
        _stopWatchingItem.Visible = _appState.ActiveWatcherSummary is not null;
        _stopWatchingItem.ToolTipText = _appState.ActiveWatcherSummary;
        foreach (var item in _lastReplyItems) item.Visible = _appState.LastReplyText is not null;
    }

    private void UpdatePhaseCore(JarvisPhase phase, bool wakeEnabled, bool awake)
    {
        if (_disposed) return;
        bool isMuted = _appState.IsMuted && phase == JarvisPhase.Sleeping;
        string key = $"{phase}|{(wakeEnabled ? 1 : 0)}|{(awake ? 1 : 0)}|{(isMuted ? 1 : 0)}|{AssistantName.Current}";
        if (_lastIconKey == key) return;
        _lastIconKey = key;

        Drawing.Color dotColor;
        string tip;
        if (!wakeEnabled)
        {
            dotColor = Drawing.Color.FromArgb(142, 142, 147); // Muted gray
            tip = "Listening paused";
        }
        else if (isMuted)
        {
            dotColor = Drawing.Color.FromArgb(142, 142, 147);
            tip = "Microphone muted";
        }
        else
        {
            switch (phase)
            {
                case JarvisPhase.Listening:
                    dotColor = Drawing.Color.FromArgb(58, 199, 255); // Cyan
                    tip = "Listening";
                    break;
                case JarvisPhase.Thinking:
                    dotColor = Drawing.Color.FromArgb(130, 142, 255); // Indigo
                    tip = "Thinking";
                    break;
                case JarvisPhase.Acting:
                    dotColor = Drawing.Color.FromArgb(46, 148, 255); // Azure
                    tip = "Working";
                    break;
                case JarvisPhase.Confirming:
                    dotColor = Drawing.Color.FromArgb(255, 179, 64); // Amber
                    tip = "Waiting for you";
                    break;
                case JarvisPhase.Error:
                    dotColor = Drawing.Color.FromArgb(255, 82, 82); // Red
                    tip = "Error";
                    break;
                default:
                    dotColor = awake
                        ? Drawing.Color.FromArgb(56, 208, 118)  // Bright green (awake session)
                        : Drawing.Color.FromArgb(48, 180, 96);  // Green (standby)
                    tip = awake ? "Active session" : "Standby";
                    break;
            }
        }

        tip = $"{AssistantName.Current}: {tip}";
        _notifyIcon.Text = tip.Length <= 63 ? tip : tip[..63];
        SwapIcon(RenderStatusIcon(dotColor, !wakeEnabled));
    }

    private void SwapIcon((Drawing.Icon Icon, IntPtr HIcon) next)
    {
        var oldIcon = _currentIcon;
        var oldHIcon = _currentHIcon;

        _currentIcon = next.Icon;
        _currentHIcon = next.HIcon;
        _notifyIcon.Icon = _currentIcon;

        oldIcon?.Dispose();
        WpfHelpers.DestroyIconSafe(oldHIcon);
    }

    private (Drawing.Icon Icon, IntPtr HIcon) RenderStatusIcon(Drawing.Color dotColor, bool dimmed)
    {
        using var bmp = new Drawing.Bitmap(32, 32, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic;
            g.Clear(Drawing.Color.Transparent);

            if (_baseIcon is not null)
            {
                using var picture = _baseIcon.ToBitmap();
                using var fade = new Drawing.Imaging.ImageAttributes();
                fade.SetColorMatrix(new Drawing.Imaging.ColorMatrix { Matrix33 = dimmed ? 0.5f : 1f });
                g.DrawImage(picture, new Drawing.Rectangle(0, 0, 32, 32), 0, 0, picture.Width, picture.Height, Drawing.GraphicsUnit.Pixel, fade);
            }
            else
            {
                // The icon file is missing: a plain disc and pointer.
                using var disc = new Drawing.SolidBrush(Drawing.Color.FromArgb(dimmed ? 128 : 255, 15, 116, 245));
                g.FillEllipse(disc, 1, 1, 30, 30);
                using var pointer = new Drawing.SolidBrush(Drawing.Color.FromArgb(dimmed ? 128 : 255, 255, 255, 255));
                g.FillPolygon(pointer, [new Drawing.PointF(9, 9), new(26, 15), new(18.5f, 18.5f), new(15, 26)]);
            }

            // Bottom-right status indicator dot with dark cutout ring
            using var cutoutBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(250, 16, 18, 24));
            g.FillEllipse(cutoutBrush, 19, 19, 12, 12);
            using var dotBrush = new Drawing.SolidBrush(dotColor);
            g.FillEllipse(dotBrush, 21, 21, 8, 8);
        }

        IntPtr hIcon = bmp.GetHicon();
        var icon = Drawing.Icon.FromHandle(hIcon);
        return (icon, hIcon);
    }

    private static Drawing.Icon? TryLoadBaseIcon()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources", "AppIcon.ico");
            if (File.Exists(path))
                return new Drawing.Icon(path, new Drawing.Size(32, 32));
        }
        catch { }
        return null;
    }

    public event Action? NotificationClicked;

    /// <summary>Windows shows it as one of its own notifications, and keeps it in the list of them.</summary>
    public void Notify(string title, string text) => RunOnUi(() =>
    {
        // Without a text Windows takes none.
        try { _notifyIcon.ShowBalloonTip(10_000, title, text.Length > 0 ? text : "Unlock to read it.", Forms.ToolTipIcon.None); }
        catch { }
    });

    private void RunOnUi(Action action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        void Cleanup()
        {
            try
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Icon = null;
                _notifyIcon.Dispose();
                _menu.Dispose();
            }
            catch { }
            _currentIcon?.Dispose();
            _currentIcon = null;
            WpfHelpers.DestroyIconSafe(_currentHIcon);
            _currentHIcon = IntPtr.Zero;
            _baseIcon?.Dispose();
        }
        if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished && !_dispatcher.CheckAccess())
            _dispatcher.Invoke(Cleanup);
        else
            Cleanup();
    }

    private sealed class DarkMenuColorTable : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Bg = Drawing.Color.FromArgb(26, 28, 34);
        private static readonly Drawing.Color Border = Drawing.Color.FromArgb(58, 62, 72);
        private static readonly Drawing.Color Hover = Drawing.Color.FromArgb(52, 130, 240);

        public override Drawing.Color MenuBorder => Border;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color SeparatorDark => Border;
        public override Drawing.Color SeparatorLight => Bg;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
    }
}
