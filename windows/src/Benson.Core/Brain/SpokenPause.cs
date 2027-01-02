using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// A spoken command goes to the model at the first short pause, so it may be half a sentence: "open the file I got from".
/// The model is told so and can answer with the step <c>keep_listening</c>. Then nothing is done or shown, and what the
/// person says next completes the command. If nothing comes, the model is asked once more about what there is.
/// A step and not a field of the answer, because steps are taken as they arrive, and models write fields after them.
/// </summary>
public static class SpokenPause
{
    public const string Op = "keep_listening";

    /// <summary>
    /// So long after the last word the person is taken to have finished. Of real people's pauses that are longer than the
    /// answer takes, two in three are over by then.
    /// </summary>
    public const double LimitSeconds = 2.5;

    /// <summary>
    /// Goes with the first request of a spoken command. A finished command that is held back costs more than half a sentence
    /// that is not, because what follows is joined to it anyway. So it asks for the step only when the words clearly break off.
    /// </summary>
    public const string MayGoOnNote =
        "(Sent at a short pause: the user may still be in the middle of the sentence. Only when the words clearly break off and " +
        "more must come (\"open the file I got from\") is the one step `keep_listening`: Benson then asks again with the whole " +
        "sentence. Act on anything that can be done or answered as it stands, also when it is short or ends in a small word " +
        "(\"log me in\", \"what is this for\").)";

    /// <summary>Goes with the second request, when nothing more was said.</summary>
    public const string SaidAllNote =
        "(The user has stopped speaking: this is all they said. Do it, or ask for the part that is missing.)";

    /// <summary>What was heard right after the command, when it was not clear that the user said it.</summary>
    public static string HeardAfterNote(string words)
    {
        var said = string.Join(' ', words.Replace('"', '\'').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (said.Length > 2_000) said = said[..2_000];
        return $"(Right after it, the microphone heard: \"{said}\". If that goes on with the command, it belongs to it. If not, " +
               "somebody else in the room said it: then leave it out completely, and do not use, type or answer it.)";
    }

    /// <summary>What a request says about the pause it was sent at. Null for a command that was typed: it is whole.</summary>
    /// <param name="saidAll">The model took the words for half a sentence before, and this is the second request.</param>
    public static string? Note(bool isSpoken, bool saidAll, string? heardAfter)
    {
        var after = heardAfter is null ? null : HeardAfterNote(heardAfter);
        if (saidAll) return after is null ? SaidAllNote : $"{after} {SaidAllNote}";
        return after ?? (isSpoken ? MayGoOnNote : null);
    }

    public static bool AsksToKeepListening(ModelPlanResponse plan) => plan.Actions.Any(a => a.Op == Op);

    /// <summary>
    /// The model takes the words for half a sentence and nothing of its answer has run, so it is asked once more about what
    /// there is. That goes for a typed command too, which has nothing to wait for.
    /// </summary>
    public static bool AsksAgain(ModelPlanResponse plan, int turn, bool saidAll, int stepsTaken) =>
        turn == 1 && !saidAll && stepsTaken == 0 && AsksToKeepListening(plan);

    /// <summary>The answer to the second request, which has nothing left to wait for.</summary>
    public static ModelPlanResponse WithoutWaiting(ModelPlanResponse plan) =>
        AsksToKeepListening(plan) ? plan with { Actions = [.. plan.Actions.Where(a => a.Op != Op)] } : plan;
}
