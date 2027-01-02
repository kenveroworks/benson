using System.Globalization;
using Benson.Core.Brain;
using Benson.Core.Security;

namespace Benson.Core.Live;

/// <summary>What a session costs. OpenRouter says it as it goes on. Until it does, it is worked out from the list prices.</summary>
/// <param name="isIncluded">In Benson Pro. Nobody pays for it on top.</param>
public sealed class LiveBill(LiveModel model, bool isIncluded = false)
{
    public LiveModel Model { get; } = model;
    public bool IsIncluded { get; } = isIncluded;
    /// <summary>Seconds.</summary>
    public double Heard, Said;
    public int Pictures;
    public double? Told { get; private set; }

    public double Estimated => Heard / 60 * Model.PerMinuteHeard() + Said / 60 * Model.PerMinuteSaid() + Pictures * Model.PerPicture();

    /// <summary>Counts toward the daily limit before it is on the books. At the end, this is what is still to be paid.</summary>
    public double EstimatedNotPaid => Told is null && !IsIncluded ? Estimated : 0;

    /// <summary>What has come on top since the last time.</summary>
    public double IsNow(double total)
    {
        double before = Told ?? 0;
        Told = Math.Max(total, before);
        return Math.Max(0, total - before);
    }

    public string Summary => string.Create(CultureInfo.InvariantCulture,
        $"{(int)Heard} s heard, {(int)Said} s spoken, {Pictures} pictures, {Cost}");

    private string Cost => IsIncluded ? $"included in {BensonPro.Name}" : string.Create(CultureInfo.InvariantCulture,
        $"{SpendingGuard.FormatUsd(Told ?? Estimated)}{(Told is null ? " by the list prices" : string.Empty)} (list: ${Estimated:0.0000})");
}

/// <summary>Something Benson does because of what was said in Live.</summary>
/// <param name="IsOwn">The user's words, as Benson's ear heard them. Otherwise the live model's, in which nothing counts as asked for.</param>
/// <param name="IsCertain">It was said to Benson: the decision says so, or its name was in it.</param>
/// <param name="Age">How long ago it was said, in seconds.</param>
public sealed record LiveWish(string Words, bool IsOwn = true, bool IsCertain = true, double Age = 0);

/// <param name="IsDone">False: it was stopped, or something else took its place.</param>
/// <param name="HasActed">Something happened on the screen.</param>
public sealed record LiveOutcome(bool IsDone = true, bool HasActed = false);

/// <summary>What is to come of something that was said in Live.</summary>
/// <param name="NeedsDoing">Something has to be done on the computer, or looked up. Otherwise it is talk.</param>
/// <param name="WantsWords">The user wants to hear something back.</param>
/// <param name="IsOver">They want the talk itself to end: "go to sleep now", "bye Benson".</param>
/// <param name="IsSure">False: nobody could be asked, so whether it was for Benson at all is still open.</param>
public sealed record LiveDecision(bool NeedsDoing, bool WantsWords, bool IsOver = false, bool IsSure = true)
{
    /// <summary>Without the model that decides.</summary>
    public static LiveDecision ByItsWords(string said, string wakeWord)
    {
        bool isTask = QuickAnswerPolicy.Classify(said, wakeWord) == QuickAnswerPolicy.Kind.Task;
        return new(isTask, !isTask || said.Contains('?'), IsSure: false);
    }
}
