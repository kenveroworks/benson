using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Phone;

/// <summary>What Settings shows and switches: whether phones may use Benson, how they get here, and which.</summary>
public sealed class PhoneRemote : IDisposable
{
    public const string Section = "Phone";
    public const string Title = "Phone access";
    public const string Detail = "Opens in your phone\u2019s browser. This computer has to be on and unlocked.";
    public const string Way = "Connection", AddOne = "Add a phone", Unpair = "Remove", Scan = "Scan with your phone\u2019s camera.";

    public static string NameOf(PhoneWay way) => way == PhoneWay.Tailscale ? "Anywhere, with Tailscale" : "Same wifi";

    public static string DetailOf(PhoneWay way) => way == PhoneWay.Tailscale
        ? "Needs Tailscale on both. You can talk, and allow things with your face or fingerprint."
        : "Use a wifi you trust. Sending, paying and deleting are allowed at the computer.";

    private readonly AppState _state;
    private readonly Tailscale _tailscale;
    private readonly PhoneDesk _desk;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly object _lock = new();
    private string? _page;
    private bool _isWatched, _isAdding;
    private int _paired;
    private CancellationTokenSource? _showing;

    public PhoneRemote(AppState state, ISecretStore secrets, PhoneDesk.Hands hands, string? file, Tailscale? tailscale = null)
    {
        (_state, _tailscale) = (state, tailscale ?? Tailscale.OnThisComputer());
        _desk = new PhoneDesk(state, secrets, hands, file);
        _paired = Phones.Count;
        _desk.Changed += () => { if (!CountPhones()) { Changed?.Invoke(); CloseWhenNobodyIsLeft(); } };
    }

    /// <summary>On any thread.</summary>
    public event Action? Changed;

    public bool IsOn => _state.PhoneRemoteOn;
    public PhoneWay Path => _state.PhoneWay;
    public IReadOnlyList<PairedPhone> Phones => _desk.Phones;

    /// <summary>Why phones can't get here right now, and what helps. Null when they can.</summary>
    public string? Problem { get; private set; }

    /// <summary>The app has started: phones that were let in before get in again. Without one there is nobody to open for.</summary>
    public void Start()
    {
        if (IsOn && Phones.Count > 0) _ = OpenAsync();
    }

    public Task SwitchAsync(bool isOn)
    {
        _state.PhoneRemoteOn = isOn;
        lock (_lock) _isAdding = false;
        // Without a phone the door opens with the first code.
        Renew();
        return !isOn ? CloseAsync(Path) : Phones.Count > 0 ? OpenAsync() : Task.CompletedTask;
    }

    // ---------------- the code ----------------

    /// <summary>What the code on the screen says. Null when there is none (yet).</summary>
    public string? Code { get; private set; }

    /// <summary>The code is there by itself until a phone is. After that it takes a click.</summary>
    public bool ShowsCode => IsOn && (_isAdding || Phones.Count == 0);

    /// <summary>Settings is open at this place, or no longer. A code that nobody looks at is no longer good.</summary>
    public void Watch(bool isWatched)
    {
        lock (_lock)
        {
            if (isWatched == _isWatched) return;
            _isWatched = isWatched;
            _isAdding &= isWatched;
        }
        Renew();
    }

    public void Add()
    {
        lock (_lock) _isAdding = true;
        Renew();
    }

    /// <summary>A phone has used the code, or one has gone.</summary>
    private bool CountPhones()
    {
        lock (_lock)
        {
            int now = Phones.Count;
            if (now == _paired) return false;
            (_paired, _isAdding) = (now, false);
        }
        Renew();
        return true;
    }

    private void Renew()
    {
        CancellationToken? show = null;
        lock (_lock)
        {
            _showing?.Cancel();
            (_showing, Code) = (null, null);
            _desk.DropCode();
            if (_isWatched && ShowsCode) show = (_showing = new CancellationTokenSource()).Token;
        }
        Changed?.Invoke();
        if (show is { } ct) _ = ShowCodesAsync(ct);
        else CloseWhenNobodyIsLeft();
    }

    /// <summary>One code after the other, or <see cref="Problem"/> says why no phone can get here. It looks again: the wifi may come back, and Tailscale may be switched on meanwhile.</summary>
    private async Task ShowCodesAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await OpenAsync(ct).ConfigureAwait(false);
                lock (_lock)
                {
                    ct.ThrowIfCancellationRequested();
                    Code = _page is { } page && Problem is null ? _desk.NewCode(page) : null;
                }
                Changed?.Invoke();
                await Task.Delay(Code is null ? TimeSpan.FromSeconds(5) : PhoneDesk.CodeLife - TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { CloseWhenNobodyIsLeft(); }
    }

    /// <summary>No phone, no code: then nothing listens here. The one that was just removed is told first.</summary>
    private void CloseWhenNobodyIsLeft()
    {
        bool IsNobodyLeft() => _desk.IsOpen && Phones.Count == 0 && !_desk.HasCode && !(_isWatched && ShowsCode);
        if (IsNobodyLeft()) _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ => IsNobodyLeft() ? CloseAsync(Path) : Task.CompletedTask, TaskScheduler.Default);
    }

    public async Task GoAsync(PhoneWay way)
    {
        var before = Path;
        if (way == before) return;
        // Nothing opens the old way again meanwhile.
        lock (_lock) _showing?.Cancel();
        await CloseAsync(before).ConfigureAwait(false);
        _state.PhoneWay = way;
        if (IsOn && Phones.Count > 0) await OpenAsync().ConfigureAwait(false);
        Renew();
    }

    public void Remove(PairedPhone phone) => _desk.Remove(phone);

    private async Task OpenAsync(CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!IsOn) return;
            (_page, Problem) = Path == PhoneWay.Tailscale ? await ThroughTailscaleAsync().ConfigureAwait(false) : OverWifi();
        }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }

    private (string?, string?) OverWifi()
    {
        if (PhoneAddress.OnThisNetwork() is not { } address) return (null, "This computer isn\u2019t on a network right now.");
        return Listens(onlyFromHere: false) ? ($"http://{address}:{_desk.Port}", null) : (null, NoPort);
    }

    private const string NoPort = "No way in is free on this computer. Restart it and try again.";

    private async Task<(string?, string?)> ThroughTailscaleAsync()
    {
        var there = await _tailscale.LookAsync(CancellationToken.None).ConfigureAwait(false);
        if (!there.IsThere) return (null, "Tailscale isn\u2019t on this computer. Get it free at tailscale.com, here and on your phone.");
        if (there.Name is null) return (null, "Tailscale is off or signed out.");
        if (!Listens(onlyFromHere: true)) return (null, NoPort);
        return await _tailscale.OpenAsync(_desk.Port, CancellationToken.None).ConfigureAwait(false) is { } trouble
            ? (null, $"Tailscale says: {trouble}")
            : ($"https://{there.Name}:{_desk.Port}", null);
    }

    /// <summary>One that is open already stays, so that a phone that is waiting is not cut off.</summary>
    private bool Listens(bool onlyFromHere)
    {
        if (_desk.IsOpen) return true;
        if (!_desk.Open(_state.PhonePort, onlyFromHere)) return false;
        // The address on the phone has the port in it.
        _state.PhonePort = _desk.Port;
        return true;
    }

    private async Task CloseAsync(PhoneWay way)
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            int port = _desk.Port;
            _desk.Close();
            if (way == PhoneWay.Tailscale && port > 0) await _tailscale.CloseAsync(port, CancellationToken.None).ConfigureAwait(false);
            (_page, Problem) = (null, null);
        }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }

    /// <summary>"Used today", for the list in Settings.</summary>
    public static string LastUsed(PairedPhone phone, DateTime now)
    {
        if (phone.SeenAt is not { } seen) return "Not used yet";
        int days = (now.Date - seen.ToLocalTime().Date).Days;
        return days <= 0 ? "Used today" : days == 1 ? "Used yesterday" : $"Used {days} days ago";
    }

    public void Dispose()
    {
        lock (_lock) _showing?.Cancel();
        _desk.Dispose();
    }
}
