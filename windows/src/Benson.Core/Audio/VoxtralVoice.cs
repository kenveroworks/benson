using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>
/// Voxtral, the voice by Mistral, through OpenRouter: natural, in many languages, and nothing to download. Only the text of a
/// reply goes out, and only to a place that keeps nothing. Without the key, the internet or credit the system voice speaks. The
/// same as the Mac app's VoxtralVoice.swift.
/// </summary>
public sealed class VoxtralVoice
{
    public const string Model = "mistralai/voxtral-mini-tts-3-1";
    public const double UsdPerCharacter = 0.000013;
    public const int Rate = 24_000;
    private const int PieceBytes = 4_800;
    private static readonly Uri Address = new(OpenRouterCatalog.BaseUrl + "/audio/speech");
    /// <summary>After so long without a sound the system voice says it.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(4), Longest = TimeSpan.FromSeconds(40);

    private readonly AppState _state;
    private readonly HttpClient _client;
    private readonly object _lock = new();
    /// <summary>The next sentence is made while this one is heard, so that there is no gap between them.</summary>
    private (string Sentence, DarianVoiceChoice Voice, VoxtralSound Sound)? _next;
    private double _warmAt = double.NegativeInfinity;

    public VoxtralVoice(AppState state) : this(state, LlmNetworking.CreateHardenedClient(Timeout.InfiniteTimeSpan)) { }

    internal VoxtralVoice(AppState state, HttpClient client) => (_state, _client) = (state, client);

    /// <summary>The connection is there before the first sentence is.</summary>
    public void WarmUp(DarianVoiceChoice voice)
    {
        if (!voice.IsVoxtral() || !_state.HasOpenRouterKey) return;
        lock (_lock)
        {
            if (IReplyListener.Clock - _warmAt <= 25) return;
            _warmAt = IReplyListener.Clock;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var request = new HttpRequestMessage(HttpMethod.Head, Address);
                using var _ = await _client.SendAsync(request, limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        });
    }

    public void GetReady(string sentence, DarianVoiceChoice voice)
    {
        lock (_lock)
        {
            if (_next is { } next && next.Sentence == sentence && next.Voice == voice) return;
            _next?.Sound.Dispose();
            _next = (sentence, voice, Make(sentence, voice));
        }
    }

    /// <summary>What was made ready is not wanted any more.</summary>
    public void Forget()
    {
        lock (_lock)
        {
            _next?.Sound.Dispose();
            _next = null;
        }
    }

    /// <summary>One sentence, as it comes in.</summary>
    public VoxtralSound Render(string sentence, DarianVoiceChoice voice)
    {
        lock (_lock)
        {
            var next = _next;
            _next = null;
            if (next is { } ready && ready.Sentence == sentence && ready.Voice == voice) return ready.Sound;
            next?.Sound.Dispose();
        }
        return Make(sentence, voice);
    }

    internal static HttpRequestMessage Request(string sentence, string voice, string key)
    {
        var body = new JsonObject
        {
            ["model"] = Model, ["input"] = sentence, ["voice"] = voice, ["response_format"] = "pcm",
            ["provider"] = new JsonObject { ["zdr"] = true, ["data_collection"] = "deny" }
        };
        var request = new HttpRequestMessage(HttpMethod.Post, Address) { Content = new StringContent(body.ToJsonString(LlmNetworking.JsonOptions), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.TryAddWithoutValidation("HTTP-Referer", OpenRouterCatalog.AppReferer);
        request.Headers.TryAddWithoutValidation("X-Title", OpenRouterCatalog.AppTitle);
        return request;
    }

    private VoxtralSound Make(string sentence, DarianVoiceChoice voice)
    {
        var sound = new VoxtralSound();
        if (voice.VoxtralName() is not { } name || _state.OpenRouterKey() is not { } key || SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd)) sound.Out.TryComplete();
        else _ = Task.Run(() => FetchAsync(sentence, name, key, sound));
        return sound;
    }

    private async Task FetchAsync(string sentence, string voice, string key, VoxtralSound sound)
    {
        long began = Stopwatch.GetTimestamp();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(sound.Unwanted);
            limit.CancelAfter(LongestWait);
            using var request = Request(sentence, voice, key);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _state.AppendLog($"Voxtral: not spoken, HTTP {(int)response.StatusCode}");
                return;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var piece = new byte[PieceBytes];
            var quiet = new LeadingQuiet();
            bool hasSound = false;
            for (int count = PieceBytes; count == PieceBytes && Stopwatch.GetElapsedTime(began) < Longest;)
            {
                limit.CancelAfter(LongestWait);
                count = await stream.ReadAtLeastAsync(piece, PieceBytes, throwOnEndOfStream: false, limit.Token).ConfigureAwait(false);
                short[] heard = quiet.Without(MemoryMarshal.Cast<byte, short>(piece.AsSpan(0, count / 2 * 2)));
                if (heard.Length == 0) continue;
                if (!hasSound)
                {
                    hasSound = true;
                    _state.AppendLog($"Voxtral: first sound after {(int)Stopwatch.GetElapsedTime(began).TotalMilliseconds} ms, {sentence.Length} characters");
                    _state.RecordUsage(0, 0, 0, sentence.Length * UsdPerCharacter, "OpenRouter");
                }
                sound.Out.TryWrite(heard);
            }
        }
        // What was heard of the sentence so far is not said a second time.
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { }
        finally { sound.Out.TryComplete(); }
    }
}

/// <summary>A sentence of Voxtral's, 16-bit samples at <see cref="VoxtralVoice.Rate"/>. Without any, nothing could say it.</summary>
public sealed class VoxtralSound : IDisposable
{
    private readonly Channel<short[]> _pieces = Channel.CreateUnbounded<short[]>();
    private readonly CancellationTokenSource _unwanted = new();

    internal ChannelWriter<short[]> Out => _pieces.Writer;
    internal CancellationToken Unwanted => _unwanted.Token;
    public ChannelReader<short[]> Pieces => _pieces.Reader;

    /// <summary>Nobody wants to hear it any more.</summary>
    public void Dispose()
    {
        _unwanted.Cancel();
        _pieces.Writer.TryComplete();
    }
}

/// <summary>The quarter of a second of silence that every sentence begins with.</summary>
internal sealed class LeadingQuiet
{
    /// <summary>Louder than this, of 32,767, is speech. What comes 40 ms before it stays.</summary>
    private const int Audible = 160, Kept = 24 * 40;
    private bool _isOver;

    public short[] Without(ReadOnlySpan<short> piece)
    {
        if (_isOver) return piece.ToArray();
        int first = piece.IndexOfAnyExceptInRange((short)-Audible, (short)Audible);
        if (first < 0) return [];
        _isOver = true;
        return piece[Math.Max(0, first - Kept)..].ToArray();
    }
}
