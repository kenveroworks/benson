using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

// Typing into number fields.
public sealed partial class JarvisOrchestrator
{
    internal const string WentOnDetail = "not pressed, because the keyboard had gone on to the next field by itself";

    /// <summary>Tab, or the right arrow, which goes to the next box of a date or a code.</summary>
    private static bool GoesToTheNextField(ActionStep step) => step.Op is "key" or "hotkey" && SafetyGate.KeyTokens(step) is ["tab" or "right" or "arrowright"];

    /// <summary>The number field that text goes into now, or the date of which a box has the keyboard. Such a box takes numbers as well.</summary>
    private AXNodeSnapshot? NumberFieldAt(ScreenWatch watch, AXNodeSnapshot? field, string text) =>
        (field ?? watch.KeyboardField()) is { } into ? TargetResolver.IsNumberField(into.Role) ? into : null
        : NumberText.IsPlain(text) ? DateWriter.WithKeyboard(_ax, watch.Now.Nodes) : null;

    /// <summary>
    /// Types into the number field that has the keyboard. Such a field takes only what it likes, so what was typed counts
    /// once the field shows it.
    /// </summary>
    /// <param name="behind">What follows from a Tab or a line break on. That leaves the field or sends a form, so it waits until the field has taken the text.</param>
    /// <param name="isNamed">The text is for this very field, and not for wherever the keyboard is.</param>
    private async Task<SingleExecResult> TypeNumberAsync(StepRun run, AXNodeSnapshot field, string text, string behind, bool isNamed, CancellationToken ct)
    {
        var watch = run.Watch;
        field = watch.AsItIsNow(field);
        watch.BeforeNumber(field, text);
        var front = _ax.GetFrontmostApp();
        Task WriteAsync(string part) => TypeWithoutSendingAsync(part, front, TitleOf(run, front), run.BrowserUrl, ct);
        await WriteAsync(text).ConfigureAwait(false);
        NoteTypedText(text);
        _journal.Record(ReversibleEntry.TypedText(text.Length, front.ProcessName, front.AppName, front.MainWindowHandle));
        watch.WasUsed(field);
        var (took, says, into) = await watch.TookNumberAsync(field, text, isNamed, ct).ConfigureAwait(false);
        // Where the app keeps the old number, "3" makes "23" of a 2.
        bool isMixed = took == false && NumberText.IsMixed(text, field.Value, says);
        if (isMixed && !isNamed && run.Before is { Ok: true, Detail: not WentOnDetail, Step: var last })
        {
            // With a key such as End the steps went there to write on.
            if (last.Op is "key" or "hotkey" && SafetyGate.KeyTokens(last) is not [.., "tab" or "enter" or "return"]) (took, isMixed) = (true, false);
            // The number of the step before is not wiped out. This one can have been for the next field, so it is told.
            else if (Types(last.Op)) isMixed = false;
        }
        if (isMixed)
        {
            _input.PressHotkey(["ctrl", "a"]);
            await WriteAsync(text).ConfigureAwait(false);
            (took, says, into) = await watch.TookNumberAsync(field with { Value = says }, text, isNamed: true, ct).ConfigureAwait(false);
        }
        run.Typed = took == true && behind.Length == 0 && into is not null && NumberText.IsPlain(text) && StaysInField(text) ? (into, text) : null;
        if (took == false) return new(false, NumberText.Told(text, $"'{ScreenReceipt.NameFor(field)}'", says, behind.Length > 0));
        var (wentOn, next) = await DateTyperFor(run, ct).TypeOnAsync(behind, ct).ConfigureAwait(false);
        if (next?.Ok != false) NoteTypedText(behind);
        if (took is null && next is null && !await watch.TookTextAsync(ct).ConfigureAwait(false)) return new(false, NobodyTook(text));
        int more = next is not null ? 0 : wentOn ? behind.Length - 1 : behind.Length;
        string then = next is not null ? $". {next.Detail}" : wentOn ? $". The Tab was {WentOnDetail}" : string.Empty;
        return new(next?.Ok != false, TargetResolver.TypedDetail(text.Length + more, front.AppName) + (isMixed ? InPlaceOf(field.Value!) : string.Empty) + then);
    }
}
