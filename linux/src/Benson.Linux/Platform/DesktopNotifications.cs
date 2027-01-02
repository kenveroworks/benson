using Benson.Core.Brain;
using Benson.Linux.Platform.DBus;
using Tmds.DBus.Protocol;

namespace Benson.Linux.Platform;

/// <summary>The desktop's own notifications (org.freedesktop.Notifications: GNOME, KDE, Xfce, Cinnamon, dunst, mako).</summary>
internal sealed class DesktopNotifications : IDisposable
{
    private const string Service = "org.freedesktop.Notifications", Path = "/org/freedesktop/Notifications";

    private readonly Action<string> _log;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Dictionary<string, uint> _shown = [];
    private DBusConnection? _bus;
    private IDisposable? _clicks;
    private bool _disposed;

    public DesktopNotifications(Action<string> log) => _log = log;

    /// <summary>One of Benson's was clicked.</summary>
    public event Action? Clicked;

    public void Send(AwayNotes.Note note) => _ = RunAsync(async bus =>
    {
        // The same question again takes the place of the one before.
        uint before = _shown.GetValueOrDefault(note.Id);
        _shown[note.Id] = await bus.CallAsync(Service, Path, Service, "Notify", "susssasa{sv}i", (ref MessageWriter w) =>
        {
            w.WriteString("Benson");
            w.WriteUInt32(before);
            w.WriteString("benson");
            w.WriteString(note.Title);
            // Some desktops read a few HTML tags in it.
            w.WriteString(note.Body.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"));
            w.WriteArray(new[] { "default", "Show" });
            var hints = w.WriteDictionaryStart();
            w.WriteDictionaryEntryStart();
            w.WriteString("desktop-entry");
            w.WriteVariantString("benson");
            w.WriteDictionaryEnd(hints);
            w.WriteInt32(-1);
        }, static (Message m, object? _) => m.GetBodyReader().ReadUInt32()).ConfigureAwait(false);
        _log($"Notification, as nobody is at the computer: {note.Title}");
    });

    public void Withdraw(string id) => _ = RunAsync(async bus =>
    {
        if (!_shown.Remove(id, out uint number)) return;
        await bus.CallVoidAsync(Service, Path, Service, "CloseNotification", "u", (ref MessageWriter w) => w.WriteUInt32(number)).ConfigureAwait(false);
    });

    private async Task RunAsync(Func<DBusConnection, Task> work)
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            if (_bus is null)
            {
                _bus = await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
                if (_bus is null) return;
                var rule = new MatchRule { Type = MessageType.Signal, Interface = Service, Member = "ActionInvoked" };
                _clicks = await _bus.WatchSignalAsync(rule, static (Message m, object? _) => m.GetBodyReader().ReadUInt32(), OnClicked).ConfigureAwait(false);
            }
            await work(_bus).ConfigureAwait(false);
        }
        // A desktop without notifications: the card is still there when they are back.
        catch (Exception ex) { _log($"No notification: {ex.GetType().Name}"); }
        finally { _oneAtATime.Release(); }
    }

    /// <summary>The signal goes to every program, also for the notifications of others.</summary>
    private void OnClicked(uint number)
    {
        if (_shown.ContainsValue(number)) Clicked?.Invoke();
    }

    public void Dispose()
    {
        _disposed = true;
        _clicks?.Dispose();
        _bus?.Dispose();
    }
}
