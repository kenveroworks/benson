using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

// Fields for a date or a time: found for a typing step, and filled in part by part.
public sealed partial class JarvisOrchestrator
{
    /// <summary>The date field that a typing step is for. Null when it is for something else.</summary>
    private async Task<StepTarget?> FindDateAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        var watch = run.Watch;
        if (TargetResolver.DateFieldFor(step, run.EndedWithPress ? run.Last : null, watch.Seen.Nodes) is { } field)
            return StepTarget.Of(await watch.FollowAsync(field, ct).ConfigureAwait(false));
        if (!GoesToTheCursor(step) || await DateTyper.MeantByAsync(_ax, watch.Clock, watch.Now.Nodes, step.Text, ct).ConfigureAwait(false) is not { } meant) return null;
        if ((meant.Typed.Refusal ?? await TextWouldGoElsewhereAsync(run, ct).ConfigureAwait(false)) is { } why) return StepTarget.Missing(why);
        // Words behind the date go to another field, so they are judged as any other text.
        return string.IsNullOrWhiteSpace(meant.Typed.Behind) ? new StepTarget { Control = meant.Field, At = meant.Field.Center, ByName = true } : null;
    }

    /// <summary>Types what is for a date or comes behind one, as the other texts of this reply are typed.</summary>
    private DateTyper DateTyperFor(StepRun run, CancellationToken ct)
    {
        var (watch, front) = (run.Watch, _ax.GetFrontmostApp());
        return new(_ax, _input, watch.Clock, () => watch.Now.Nodes, WriteAsync, () => watch.WentOnAsync(ct), watch.FilledBox);

        async Task WriteAsync(string keys)
        {
            await (keys == "\n" ? TypeLineBreakAsync(front, TitleOf(run, front), run.BrowserUrl, ct) : TypeWithoutSendingAsync(keys, front, TitleOf(run, front), run.BrowserUrl, ct)).ConfigureAwait(false);
            watch.KeyboardLeft();
        }
    }

    /// <summary>Its boxes take keys, and keys go to the app in front.</summary>
    /// <param name="isTyped">A Tab or a line break behind it is typed as well then, as in any other field.</param>
    /// <param name="isAtCursor">The text is for wherever the keyboard is, so it can also be a part of a date.</param>
    private async Task<SingleExecResult> WriteDateAsync(StepRun run, AXNodeSnapshot field, string text, CancellationToken ct, bool isTyped = false, bool isAtCursor = false)
    {
        var watch = run.Watch;
        var front = _ax.GetFrontmostApp();
        if (front.Pid != watch.Now.Pid) return new(false, DateField.InFrontOnly(TargetResolver.Describe(field.Role, field.Title, _state.EnablePrivacyShield)));
        watch.BeforeTyping();
        var token = _input.BeginAgentActing();
        DateTyper.Done done;
        bool isEmptied = text.Length == 0 && !isTyped;
        try
        {
            var typer = DateTyperFor(run, ct);
            if (isAtCursor && await DateTyper.MeantByAsync(_ax, watch.Clock, [field], text, ct, isSure: true).ConfigureAwait(false) is { } meant) done = await typer.TypeAsync(meant, text, ct).ConfigureAwait(false);
            else
            {
                var written = isEmptied ? await DateWriter.EmptyAsync(_ax, _input, watch.Clock, field, ct).ConfigureAwait(false)
                    : await DateWriter.WriteAsync(_ax, _input, watch.Clock, field, text, ct, filled: (box, digits) => watch.FilledBox(field, box, digits)).ConfigureAwait(false);
                string behind = DateField.Behind(text), inside = text[..^behind.Length];
                done = written.Ok && isTyped && behind.Length > 0 ? await typer.TypeBehindAsync(field, written.Output, inside, behind, ct).ConfigureAwait(false) : new(written.Ok, written.Output, inside);
            }
        }
        finally { _input.EndAgentActing(token); }
        // What it says now is no news for the steps after this one.
        watch.ReadValue(field);
        watch.WasUsed(field);
        if (!done.Ok) return new(false, done.Detail);
        if (!isEmptied)
        {
            NoteTypedText(done.Typed);
            _journal.Record(ReversibleEntry.TypedText(text.Length, front.ProcessName, front.AppName, front.MainWindowHandle));
        }
        return new(true, done.Detail, LastClickLogical: field.Center);
    }
}
