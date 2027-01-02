using System.Diagnostics;
using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.State;

// What the cards in Settings ask about the model: whether its key works.
public sealed partial class AppState
{
    /// <summary>A model of this provider answered today, so its key is known to work.</summary>
    public bool HasAnsweredToday(LLMProviderChoice provider)
    {
        string? name = provider switch
        {
            LLMProviderChoice.OpenRouter => "OpenRouter",
            LLMProviderChoice.OpenAI => "OpenAI",
            LLMProviderChoice.DeepSeek => "DeepSeek",
            LLMProviderChoice.Gemini => "Gemini",
            LLMProviderChoice.Anthropic or LLMProviderChoice.Auto => "Anthropic",
            // Those cost nothing here, so there is no record of them.
            _ => null
        };
        if (name is null) return false;
        string today = RollingUsageLedger.DayKey(DateTimeOffset.Now);
        lock (_usageLock) return _settings.MonthlyUsageBuckets.Any(day => day.DayKey == today && day.UsdByProvider?.GetValueOrDefault(name) > 0);
    }

    /// <summary>The last request was turned down for its key, less than an hour ago, and nothing was asked since.</summary>
    public bool WasKeyTurnedDown =>
        LastErrorAt is { } at && IsKeyProblem(LastErrorMessage) && DateTimeOffset.UtcNow - at < TimeSpan.FromHours(1) && !(LastHeardCommandAt > at);

    /// <summary>There is another key now.</summary>
    public void ForgetKeyProblem()
    {
        if (IsKeyProblem(LastErrorMessage)) (LastErrorMessage, LastErrorAt) = (null, null);
    }

    /// <summary>The words of <see cref="ErrorPresenter"/> and the providers for a key they do not take.</summary>
    internal static bool IsKeyProblem(string? message) => message is not null
        && new[] { ErrorPresenter.CustomKeyRejectedMessage, "rejected your api key", "api key was rejected", "key is not allowed" }.Any(words => message.Contains(words, StringComparison.OrdinalIgnoreCase));

    // ---------------- time with Benson ----------------

    private readonly TimeTogether _together = new();

    private void CountTime(JarvisPhase phase)
    {
        double seconds;
        lock (_usageLock) seconds = _together.Turned(phase, Stopwatch.GetElapsedTime(0).TotalSeconds);
        if (seconds > 0) KeepTime(seconds, 0);
        // Written when Benson is done, so that nothing it does waits for the disk.
        if (phase is JarvisPhase.Sleeping or JarvisPhase.Error && seconds > 0) Persist();
    }

    public void CountCommand() => KeepTime(0, 1);

    public (double Seconds, int Commands) TimeWithBenson(int days)
    {
        lock (_usageLock) return RollingUsageLedger.Time(_settings.MonthlyUsageBuckets, days);
    }

    private void KeepTime(double seconds, int commands)
    {
        lock (_usageLock) _settings.MonthlyUsageBuckets = RollingUsageLedger.RecordTime(_settings.MonthlyUsageBuckets, seconds, commands);
        OnPropertyChanged(nameof(TimeWithBenson));
    }
}
