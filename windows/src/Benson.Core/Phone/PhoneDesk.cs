using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Phone;

/// <summary>What a yes on the phone takes, for the question that is open.</summary>
public enum PhoneYes
{
    /// <summary>The PIN.</summary>
    Pin,
    /// <summary>Face ID or the fingerprint.</summary>
    Face,
    /// <summary>It is answered at the computer. The phone can still say no.</summary>
    Computer
}

/// <summary>
/// Benson from the user's phone. The phone opens a page that this computer serves itself, on the own wifi or through the user's
/// own Tailscale, so there is nobody in between. It is paired once with a code on the screen. What is said there is the user's
/// own command, like one that is typed at the bar; a yes to a question takes more than having the phone in hand.
/// </summary>
public sealed class PhoneDesk : IDisposable
{
    /// <summary>What the phone may do here.</summary>
    /// <param name="Say">A command, or a word about the task that runs. It never answers a question with yes.</param>
    /// <param name="Picture">The screen as the AI would get it, with everything hidden that is hidden there. Null when there is none.</param>
    /// <param name="Hear">What was said into the phone, 16 kHz. Null when speech is not recognised on this computer.</param>
    public sealed record Hands(
        Action<string> Say,
        Action Stop,
        Action<bool> Answer,
        Func<CancellationToken, Task<byte[]?>> Picture,
        Func<short[], CancellationToken, Task<string?>>? Hear = null);

    /// <summary>How long the code on the screen can be used, and how long a new phone may then say how its yes is proved.</summary>
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5), SettingUp = TimeSpan.FromMinutes(10);
    /// <summary>The longest a phone waits for news in one request.</summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(20);
    private const int MostLines = 40, LongestLine = 4_000, LongestWords = 2_000, LongestTalk = 60 * 16_000, MostKept = 512;
    /// <summary>A minute of speech in base64 and what is around it. A new phone sends only its name.</summary>
    private const int LongestRequest = LongestTalk * 2 * 4 / 3 + 4_096, LongestPairing = 2_048;

    private readonly AppState _state;
    private readonly Hands _hands;
    private readonly PhoneStore _phones;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    /// <summary>New with every start, so nothing that was sent before can be sent again.</summary>
    private readonly string _start = PhoneSeal.Text(RandomNumberGenerator.GetBytes(12));
    private readonly Dictionary<string, SortedSet<long>> _numbers = [];
    private readonly List<(int Id, string Who, string Text)> _lines = [];
    private readonly Dictionary<string, (byte[] Number, int Question)> _asked = [];
    private TaskCompletionSource _news = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private (byte[] Key, DateTimeOffset Until)? _code;
    private PhoneServer? _server;
    private PendingConfirmation? _question;
    private int _questionId, _lineId, _version;
    private bool _isAnswered = true;
    /// <summary>What the phone reads when the task it asked for ends without a word.</summary>
    private string _ending = Done;
    private const string Done = "Done.", Stopped = "Stopped.", Left = "OK, I left it.";
    private Seen _seen = new(false, null, null, false, null, null);

    /// <summary>What of the computer's state the phone shows. The rest, as the level of the microphone, is no news.</summary>
    private sealed record Seen(bool IsBusy, string? Now, string? Reply, bool IsLocked, string? Note, PendingConfirmation? Question);

    /// <param name="file">Where the paired phones are kept. Null keeps them only in memory.</param>
    public PhoneDesk(AppState state, ISecretStore secrets, Hands hands, string? file, TimeProvider? time = null)
    {
        (_state, _hands, _time) = (state, hands, time ?? TimeProvider.System);
        _phones = new PhoneStore(secrets, file);
        _phones.Changed += () => Changed?.Invoke();
        _state.PropertyChanged += (_, _) => Look();
    }

    /// <summary>For Settings: a phone came, went or was used, or the way to them changed. On any thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<PairedPhone> Phones => _phones.All;
    public bool IsOpen { get { lock (_lock) return _server is not null; } }
    public int Port { get { lock (_lock) return _server?.Port ?? 0; } }

    // ---------------- the way in ----------------

    /// <summary>Lets phones in. False when no port is free.</summary>
    /// <param name="onlyFromHere">Tailscale brings them: then the wifi gets no door at all.</param>
    public bool Open(int port, bool onlyFromHere)
    {
        lock (_lock)
        {
            _server?.Dispose();
            _server = PhoneServer.Start(onlyFromHere ? IPAddress.Loopback : IPAddress.Any, port > 0 ? port : PhoneServer.FirstPort, LongestFrom, AnswerAsync);
        }
        Changed?.Invoke();
        return IsOpen;
    }

    public void Close()
    {
        lock (_lock)
        {
            _server?.Dispose();
            (_server, _code) = (null, null);
        }
        Changed?.Invoke();
    }

    /// <summary>What the code on the screen says: the page, and behind the # the key for this one pairing. A browser sends nobody what is behind it.</summary>
    /// <param name="page">Where the phone finds this computer, as "http://192.168.1.5:47113".</param>
    public string NewCode(string page)
    {
        byte[] key = RandomNumberGenerator.GetBytes(PhoneSeal.KeyBytes);
        lock (_lock) _code = (key, _time.GetUtcNow() + CodeLife);
        return $"{page}/#p={PhoneSeal.Text(key)}";
    }

    public void DropCode() { lock (_lock) _code = null; }

    /// <summary>A code is on the screen and can still be used.</summary>
    public bool HasCode => Code() is not null;

    public void Remove(PairedPhone phone)
    {
        _phones.Remove(phone.Id);
        // Whatever it is waiting for ends now.
        News();
    }

    private int LongestFrom(string? phone) => phone == Pairing ? (Code() is null ? 0 : LongestPairing) : _phones.Find(phone) is null ? 0 : LongestRequest;

    private byte[]? Code() { lock (_lock) return _code is { } code && _time.GetUtcNow() < code.Until ? code.Key : null; }

    // ---------------- requests ----------------

    private const string Pairing = "pair";
    private static readonly PhoneServer.Reply Nothing = new(404, "text/plain", []), Refused = new(403, "text/plain", []);

    private async Task<PhoneServer.Reply> AnswerAsync(PhoneServer.Request request, byte[] body, CancellationToken ct)
    {
        if (request is { Method: "GET", Path: "/" }) return PhonePage.Page;
        if (request is { Method: "GET", Path: "/icon.png" }) return PhonePage.Icon;
        if (request is not { Method: "POST", Path: "/m", Phone: { } id }) return Nothing;
        return await SealedAsync(id, body, ct).ConfigureAwait(false) is { } sealedReply ? new(200, "application/octet-stream", sealedReply) : Refused;
    }

    /// <summary>Opens a request, does it, and seals the answer to exactly this request. Null when it is not from a phone of the user.</summary>
    internal async Task<byte[]?> SealedAsync(string id, byte[] body, CancellationToken ct)
    {
        var phone = id == Pairing ? null : _phones.Find(id);
        byte[]? key = id == Pairing ? Code() : phone is null ? null : _phones.KeyOf(phone);
        if (key is null || PhoneSeal.Open(key, $"ask:{id}", body) is not { } plain) return null;
        JsonObject? asked;
        long number;
        try
        {
            asked = JsonNode.Parse(plain) as JsonObject;
            if (asked?["n"] is not JsonValue n || !n.TryGetValue(out number)) return null;
        }
        catch (JsonException) { return null; }
        var answer = await DoAsync(id, key, phone, asked, number, ct).ConfigureAwait(false);
        return PhoneSeal.Seal(key, $"answer:{id}:{number}", Encoding.UTF8.GetBytes(answer.ToJsonString()));
    }

    private static JsonObject Problem(string what) => new() { ["problem"] = what };

    private async Task<JsonObject> DoAsync(string id, byte[] key, PairedPhone? phone, JsonObject asked, long number, CancellationToken ct)
    {
        try
        {
            if (phone is null) return Pair(key, (string?)asked["name"]);
            // The phone learns the number of this start first. What was overheard before it is worth nothing.
            if ((string?)asked["s"] != _start) return new JsonObject { ["s"] = _start };
            if (!IsNew(id, number)) return Problem("again");
            switch ((string?)asked["op"])
            {
                case "look": return await NewsAsync(phone, (int?)asked["v"] ?? -1, ct).ConfigureAwait(false);
                case "say": return Say((string?)asked["text"]);
                case "stop":
                    lock (_lock) _ending = Stopped;
                    _hands.Stop();
                    return [];
                case "answer": return Answer(phone, asked);
                case "number": return Number(phone, (int?)asked["id"] ?? 0);
                case "guard": return Guard(phone, asked);
                case "screen": return await ScreenAsync((string?)asked["have"], ct).ConfigureAwait(false);
                case "hear": return await HearAsync((string?)asked["pcm"], ct).ConfigureAwait(false);
                case "forget": Remove(phone); return [];
                default: return Problem("unknown");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Problem("unknown"); }
    }

    /// <param name="have">The mark of the picture the phone shows. The same one isn't sent again: the phone asks about every second.</param>
    private async Task<JsonObject> ScreenAsync(string? have, CancellationToken ct)
    {
        if (await _hands.Picture(ct).ConfigureAwait(false) is not { } picture) return Problem("screen");
        string mark = Convert.ToHexString(SHA256.HashData(picture))[..16];
        return mark == have ? new() { ["same"] = true } : new() { ["jpeg"] = Convert.ToBase64String(picture), ["p"] = mark };
    }

    /// <summary>A number counts once. They go up, but two requests may overtake each other.</summary>
    private bool IsNew(string id, long number)
    {
        lock (_lock)
        {
            if (!_numbers.TryGetValue(id, out var seen)) _numbers[id] = seen = [];
            if (seen.Count >= MostKept && number <= seen.Min) return false;
            if (!seen.Add(number)) return false;
            // The lowest stays as the mark below which nothing counts any more.
            if (seen.Count > MostKept) seen.Remove(seen.Min);
            return true;
        }
    }

    private JsonObject Pair(byte[] key, string? name)
    {
        string called = new([.. (name ?? string.Empty).Where(static c => !char.IsControl(c)).Take(40)]);
        if (called.Trim().Length == 0) called = "Phone";
        lock (_lock)
        {
            // The first one that uses it has it.
            if (_code is not { } code || !ReferenceEquals(code.Key, key)) return Problem("code");
            _code = null;
        }
        var phone = new PairedPhone { Id = PhoneSeal.Text(RandomNumberGenerator.GetBytes(9)), Name = called.Trim(), PairedAt = _time.GetUtcNow() };
        if (!_phones.Add(phone)) return Problem("full");
        _state.ShowBarNote($"{phone.Name} can use {AssistantName.Current}", 3);
        _state.AppendLog($"Phone: paired {phone.Name}");
        return new JsonObject
        {
            ["id"] = phone.Id,
            ["key"] = PhoneSeal.Text(_phones.KeyOf(phone)),
            ["s"] = _start
        };
    }

    /// <summary>How a yes of this phone is proved. Only right after pairing, so a phone somebody else holds can't be given a new PIN or face.</summary>
    private JsonObject Guard(PairedPhone phone, JsonObject asked)
    {
        if (_time.GetUtcNow() > phone.PairedAt + SettingUp) return Problem("late");
        if ((string?)asked["pin"] is { } pin)
        {
            if (phone.HasPin || !PairedPhone.IsPin(pin)) return Problem("pin");
            _phones.Change(phone.Id, p => p.HasPin ? p : p.WithPin(pin));
            // Another page of this phone still shows the question.
            News();
            return [];
        }
        if (phone.PassKey is not null || TakeNumber(phone.Id, 0) is not { } number) return Problem("face");
        byte[]? made = PhoneSeal.Bytes((string?)asked["key"]);
        string? passId = (string?)asked["pass"];
        if (passId is not { Length: > 0 and < 1_400 } || PassKeyProof.MadeFor(made, PhoneSeal.Bytes((string?)asked["client"]), number) is not { } origin) return Problem("face");
        _phones.Change(phone.Id, p => p with { PassKey = made, PassId = passId, PassOrigin = origin });
        News();
        return [];
    }

    /// <summary>The number the phone signs for one question. Zero: for the key it makes when it is new.</summary>
    private JsonObject Number(PairedPhone phone, int question)
    {
        byte[] number = RandomNumberGenerator.GetBytes(32);
        lock (_lock) _asked[phone.Id] = (number, question);
        return new JsonObject { ["number"] = PhoneSeal.Text(number), ["pass"] = phone.PassId };
    }

    private byte[]? TakeNumber(string phone, int question)
    {
        lock (_lock) return _asked.Remove(phone, out var asked) && asked.Question == question ? asked.Number : null;
    }

    // ---------------- what the phone says ----------------

    private JsonObject Say(string? words)
    {
        string text = (words ?? string.Empty).Trim();
        if (text.Length is 0 or > LongestWords) return Problem("words");
        if (_state.IsListeningPausedForLock) return Problem("locked");
        // A yes in words needs no PIN and no face, so on the phone it counts for nothing.
        if (_state.PendingConfirmation is { } open && SaysYes(text, open)) return Problem("press");
        AddLine("you", text);
        lock (_lock) (_isAnswered, _ending) = (false, Done);
        _hands.Say(text);
        return [];
    }

    private bool SaysYes(string text, PendingConfirmation open) =>
        MessageAnswer.Read(text, _state.WakeWord, VoiceLexicon.Active, filterSideTalk: false).Kind == MessageAnswerKind.Yes || open.ButtonNamedIn(text, _state.WakeWord) == true;

    /// <summary>
    /// What it takes to say yes to this on that phone. Over the wifi alone, with a PIN, only to open or read a page: what is
    /// sent, paid, deleted or run is agreed to at the computer, or with a face or a finger.
    /// </summary>
    internal static PhoneYes Takes(PendingConfirmation question, PairedPhone phone) =>
        phone.PassKey is not null ? PhoneYes.Face
        : question.OnlyOpens && phone is { HasPin: true, IsPinLocked: false } ? PhoneYes.Pin
        : PhoneYes.Computer;

    private JsonObject Answer(PairedPhone phone, JsonObject asked)
    {
        int id = (int?)asked["id"] ?? 0;
        PendingConfirmation? question;
        lock (_lock) question = id == _questionId ? _question : null;
        if (question is null || !ReferenceEquals(question, _state.PendingConfirmation)) return Problem("gone");
        if ((bool?)asked["yes"] != true)
        {
            _state.AppendLog($"Phone: turned down on {phone.Name}");
            lock (_lock) _ending = Left;
            _hands.Answer(false);
            return [];
        }
        switch (Takes(question, phone))
        {
            case PhoneYes.Face:
                if (TakeNumber(phone.Id, id) is not { } number ||
                    !PassKeyProof.IsRight(phone, number, PhoneSeal.Bytes((string?)asked["about"]), PhoneSeal.Bytes((string?)asked["client"]), PhoneSeal.Bytes((string?)asked["signature"]))) return Problem("face");
                break;
            case PhoneYes.Pin:
                bool isRight = false;
                var after = _phones.Change(phone.Id, p => { (isRight, p) = p.Try((string?)asked["pin"]); return p; });
                if (!isRight) { News(); return Problem(after is { IsPinLocked: true } ? "pin-locked" : "pin"); }
                break;
            default: return Problem("computer");
        }
        // The question may have changed while the phone's owner looked at it.
        if (!ReferenceEquals(question, _state.PendingConfirmation)) return Problem("gone");
        _state.AppendLog($"Phone: allowed on {phone.Name}");
        _hands.Answer(true);
        return [];
    }

    private async Task<JsonObject> HearAsync(string? talk, CancellationToken ct)
    {
        if (_hands.Hear is not { } hear) return Problem("deaf");
        byte[] bytes = Convert.FromBase64String(talk ?? string.Empty);
        if (bytes.Length < 2 * 1_600 || bytes.Length > 2 * LongestTalk) return Problem("words");
        var samples = new short[bytes.Length / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
        return await hear(samples, ct).ConfigureAwait(false) is { Length: > 0 } text ? new JsonObject { ["text"] = text } : Problem("words");
    }

    // ---------------- what the phone sees ----------------

    private Seen Now()
    {
        bool isBusy = _state.Phase is JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming or JarvisPhase.Paused;
        string? now = isBusy ? StatusPillPolicy.ResolvedStatusTitle(_state.Phase, _state.LiveStatusText, false, null, false, null, _state.LiveStatusTarget) : null;
        return new Seen(isBusy, now, _state.ReplyText is { Length: > 0 } reply ? reply : null, _state.IsListeningPausedForLock, _state.BarNote, _state.PendingConfirmation);
    }

    /// <summary>Something here changed. Most of it means nothing to the phone.</summary>
    private void Look()
    {
        var now = Now();
        lock (_lock)
        {
            var before = _seen;
            if (now == before) return;
            _seen = now;
            if (!ReferenceEquals(now.Question, before.Question))
            {
                _question = now.Question;
                if (_question is not null) _questionId++;
            }
            if (now.Reply is { } reply && reply != before.Reply)
            {
                // It is written word by word: the same line grows.
                if (before.Reply is { } start && reply.StartsWith(start, StringComparison.Ordinal) && _lines is [.., (_, "benson", _)]) _lines[^1] = _lines[^1] with { Text = Short(reply) };
                else AddLineLocked("benson", reply);
                _isAnswered = true;
            }
            // A short word at the bar is all the answer that some commands get.
            if (!_isAnswered && now.Note is { Length: > 0 } note && note != before.Note)
            {
                AddLineLocked("benson", note);
                _isAnswered = true;
            }
            if (!_isAnswered && before.IsBusy && !now.IsBusy)
            {
                AddLineLocked("benson", _state.ErrorPillLabel is not null ? _state.LastErrorMessage ?? "That didn\u2019t work." : _ending);
                _isAnswered = true;
            }
        }
        News();
    }

    private static string Short(string text) => text.Length <= LongestLine ? text : text[..LongestLine] + "\u2026";

    private void AddLine(string who, string text)
    {
        lock (_lock) AddLineLocked(who, text);
        News();
    }

    private void AddLineLocked(string who, string text)
    {
        _lines.Add((++_lineId, who, Short(text)));
        if (_lines.Count > MostLines) _lines.RemoveAt(0);
    }

    private void News()
    {
        TaskCompletionSource news;
        lock (_lock)
        {
            _version++;
            (news, _news) = (_news, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        news.TrySetResult();
    }

    /// <summary>What the phone shows, as soon as it is not what it has.</summary>
    private async Task<JsonObject> NewsAsync(PairedPhone phone, int has, CancellationToken ct)
    {
        _phones.Change(phone.Id, p => p.SeenAt is { } seen && _time.GetUtcNow() - seen < TimeSpan.FromMinutes(1) ? p : p with { SeenAt = _time.GetUtcNow() });
        long since = Stopwatch.GetTimestamp();
        while (true)
        {
            Task news;
            int version;
            lock (_lock) (news, version) = (_news.Task, _version);
            if (_phones.Find(phone.Id) is not { } now) return Problem("removed");
            if (version != has) return Shown(now, version);
            var rest = LongestWait - Stopwatch.GetElapsedTime(since);
            if (rest <= TimeSpan.Zero) return new JsonObject { ["v"] = version };
            try
            {
                await news.WaitAsync(rest, ct).ConfigureAwait(false);
                // Words come one by one: a few of them go together.
                await Task.Delay(60, ct).ConfigureAwait(false);
            }
            catch (TimeoutException) { }
        }
    }

    private JsonObject Shown(PairedPhone phone, int version)
    {
        var now = Now();
        var shown = new JsonObject
        {
            ["v"] = version,
            ["busy"] = now.IsBusy,
            ["now"] = now.Now,
            ["locked"] = now.IsLocked,
            ["hears"] = _hands.Hear is not null,
            ["pin"] = phone.HasPin,
            ["face"] = phone.PassKey is not null,
            ["new"] = _time.GetUtcNow() <= phone.PairedAt + SettingUp
        };
        lock (_lock)
        {
            shown["lines"] = new JsonArray([.. _lines.Select(static l => (JsonNode)new JsonObject { ["id"] = l.Id, ["who"] = l.Who, ["text"] = l.Text })]);
            if (_question is { } question && ReferenceEquals(question, _state.PendingConfirmation))
            {
                var copy = ConfirmCopy.For(question);
                shown["ask"] = new JsonObject
                {
                    ["id"] = _questionId,
                    ["title"] = copy.Title,
                    ["text"] = copy.Message,
                    ["detail"] = Short(copy.Detail),
                    ["code"] = copy.DetailIsCode,
                    ["yes"] = copy.Allow,
                    ["no"] = copy.Deny,
                    ["takes"] = Takes(question, phone).ToString().ToLowerInvariant()
                };
            }
        }
        return shown;
    }

    public void Dispose() => Close();
}
