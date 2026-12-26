using System.Globalization;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>
/// Bounds for <c>wait_ms</c>, <c>pause</c>, <c>wait_for</c>, and optional <c>expect</c> checks on any step.
/// </summary>
public static class WaitPolicy
{
    /// <summary>Single-turn <c>wait</c>/<c>wait_ms</c> cap (2000 ms) so models do not burn turn time sleeping.</summary>
    public const int MinWaitMs = 50;
    public const int DefaultWaitMs = 500;
    public const int MaxWaitMs = 2000;

    /// <summary>Bounds for local condition polling (<c>wait_for</c> and per-step <c>expect</c>).</summary>
    public const int DefaultWaitForTimeoutMs = 3000;
    public const int DefaultExpectTimeoutMs = 2500;
    public const int MinTimeoutMs = 200;
    public const int MaxTimeoutMs = 15000;

    /// <summary>One <c>pause</c> is at most this long. It is only for a wait the user asked for.</summary>
    public const int MaxPauseSeconds = 60;

    public static int ClampedWaitMs(int? requestedMs) =>
        Math.Clamp(requestedMs ?? DefaultWaitMs, MinWaitMs, MaxWaitMs);

    public static int ClampedPauseSeconds(int? requested) =>
        Math.Clamp(requested ?? 1, 1, MaxPauseSeconds);

    /// <summary>A pause that the model adds by itself and that is shorter than this is of no use: every step waits for its own control.</summary>
    public const int ShortPauseSeconds = 3;

    /// <summary>
    /// Whether a pause is one the user wants, which the model shows by the words that the user said about it. One word
    /// says little: in "save it" the model may pause to "save".
    /// </summary>
    public static bool IsPauseWanted(string? inTheUsersWords, string command)
    {
        string given = Plain(inTheUsersWords), said = Plain(command);
        if (OnScreenLabelSearch.WordCount(given) < 2) return false;
        // Without spaces there are no words to compare, so it has to stand there as it is.
        if (given.Any(OnScreenLabelSearch.IsUnspacedScript)) return Joined(said).Contains(Joined(given), StringComparison.Ordinal);
        string[] words = given.Split(' ', StringSplitOptions.RemoveEmptyEntries), all = said.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Count(all.Contains) * 3 >= words.Length * 2;

        static string Plain(string? text) => string.Concat((text ?? string.Empty).Select(c =>
            char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? char.ToLowerInvariant(c) : ' '));
        static string Joined(string text) => text.Replace(" ", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>A step that does nothing but let time pass.</summary>
    public static bool OnlyWaits(string op) => op is "wait_ms" or "pause";

    public static int ClampedTimeout(int? requestedMs, int defaultMs) =>
        Math.Clamp(requestedMs ?? defaultMs, MinTimeoutMs, MaxTimeoutMs);
}
