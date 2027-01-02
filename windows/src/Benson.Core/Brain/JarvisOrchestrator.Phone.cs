using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Phone;
using Benson.Core.Security;

namespace Benson.Core.Brain;

// What the user's phone may do here (PhoneDesk).
public sealed partial class JarvisOrchestrator
{
    /// <param name="typed">The user's own words came in: what the microphone was at is dropped, as when they are typed at the bar.</param>
    public PhoneDesk.Hands HandsForPhone(Action<string> typed) => new(
        words =>
        {
            typed(words);
            if (HasRunningTask || _state.PendingConfirmation is not null) InjectSteeringNote(words, fromOpenSession: false, mayAllow: false);
            else HandleUserCommand(words, fromOpenSession: false);
        },
        EmergencyStop,
        yes => _safety.Answer(yes, p => _state.PendingConfirmation = p, _tts.Stop),
        ct => PictureForOthersAsync(maxWidth: 1_600, quality: 70, ct),
        HearFromPhoneAsync);

    /// <summary>The screen, for the phone and for Live, with everything hidden that the AI isn't shown either. Null while such an app is in front.</summary>
    private async Task<byte[]?> PictureForOthersAsync(int maxWidth, int quality, CancellationToken ct)
    {
        if (_state.IsListeningPausedForLock) return null;
        var excluded = _state.ExcludedAppNameSet();
        var front = _ax.GetFrontmostApp();
        if (_state.EnablePrivacyShield && InTheWayOfPictures(excluded) is not null) return null;
        IReadOnlyList<RectD>? secret = null;
        try { secret = await Task.Run(() => _ax.CaptureFrontmostSnapshot(20, 9, excluded).SecureFieldRects, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { if (_state.EnablePrivacyShield) return null; }
        var frame = await CaptureFrameSafeAsync(front.Pid, _input.CurrentMouseLocation(), excluded, secret, null, null, maxWidth, ct, quality).ConfigureAwait(false);
        return frame?.JpegData is { Length: > 0 } picture ? picture : null;
    }

    private async Task<string?> HearFromPhoneAsync(short[] talk, CancellationToken ct)
    {
        string? said = _state.SpokenLanguageInUse is { } picked ? await TinySpeech.Shared.HearAsync(talk, picked, ct).ConfigureAwait(false)
            : _parakeet.IsModelDownloaded ? await _parakeet.TranscribePcm16Async(talk, string.Empty, ct).ConfigureAwait(false) : null;
        if (string.IsNullOrWhiteSpace(said) && EarlybirdLocalStt.IsAvailableOnDisk()) said = await _earlybird.TranscribeOfflinePcm16Async(talk, ct).ConfigureAwait(false);
        return said?.Trim();
    }
}
