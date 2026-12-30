namespace Benson.Core.Audio;

/// <summary>
/// Where to go in the guide that is on the screen, said or typed: done at once and without the model, as its buttons are.
/// One rule: it says which way, and besides that only small words. "Go to the next tab" names something, so that goes to the
/// model, which can move the guide too when it is said in other words. The same rule as on the Mac (GuideOrder.swift).
/// </summary>
public enum GuideOrder { Next, Back, Done }

public static class GuideOrders
{
    private static readonly Dictionary<string, GuideOrder> Ways = new()
    {
        ["next"] = GuideOrder.Next, ["continue"] = GuideOrder.Next, ["back"] = GuideOrder.Back, ["previous"] = GuideOrder.Back, ["done"] = GuideOrder.Done
    };
    private static readonly HashSet<string> Small = ["", "a", "am", "go", "i", "is", "m", "me", "move", "on", "one", "s", "show", "step", "the", "to", "what"];

    public static GuideOrder? Read(string said, string wakeWord)
    {
        var ways = ShortOrder.Words(said, wakeWord)?.Where(word => !Small.Contains(word))
            .Select(word => Ways.TryGetValue(word, out var way) ? way : (GuideOrder?)null).Distinct().ToList();
        return ways is [{ } only] ? only : null;
    }
}
