using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Types what is not only for the one box of a date field that has the keyboard: a whole date, numbers for several boxes, and
/// what comes behind them. A number that its box cannot have is not typed. The same as <c>DateTyping.swift</c> on the Mac.
/// </summary>
/// <param name="seen">What is on screen now.</param>
/// <param name="write">Types as any other text is typed. In a chat a line break is not Enter alone, which sends.</param>
/// <param name="wentOn">Whether the keyboard has gone on by itself from the box that was filled last.</param>
/// <param name="filled">Is told of the last box that got a number: the field, the box, and what was typed into it.</param>
internal sealed class DateTyper(IAccessibilityEngine app, IInputInjector input, IWaitClock clock, Func<IReadOnlyList<AXNodeSnapshot>> seen, Func<string, Task> write, Func<Task<bool>> wentOn, Action<AXNodeSnapshot, int, string> filled)
{
    /// <summary>What a text comes to in the date field that has the keyboard.</summary>
    /// <param name="Parts">What its boxes are for. Null when nobody knows.</param>
    /// <param name="At">The box with the keyboard. Null when the app does not say which one has it.</param>
    internal sealed record Meant(AXNodeSnapshot Field, TypedDate Typed, IReadOnlyList<DatePart>? Parts, int? At);

    /// <param name="Typed">What went there of the text.</param>
    internal sealed record Done(bool Ok, string Detail, string Typed);

    /// <summary>What <paramref name="text"/> comes to where the keyboard is. Null when that is no date field, or the text is for the one box that has it.</summary>
    /// <param name="isSure">It was asked before, or the keyboard is known to be there.</param>
    public static async Task<Meant?> MeantByAsync(IAccessibilityEngine app, IWaitClock clock, IReadOnlyList<AXNodeSnapshot> seen, string? text, CancellationToken ct, bool isSure = false)
    {
        while (true)
        {
            if (!DateField.MayBeTyped(text) || DateWriter.WithKeyboard(app, seen) is not { } field || app.ReadDate(field) is not { Problem: null } now) return null;
            var parts = DateField.PartsOf(now);
            int? at = now.Boxes.ToList().FindIndex(b => b.HasKeyboard) is >= 0 and var box ? box : null;
            if (DateField.Typed(text!, at, now.Boxes, parts, TargetResolver.Describe(field.Role, field.Title)) is not { Numbers: not { Count: 1 } } typed) return null;
            // It would be wrong in another box, or take the place of another date. And a browser can tell a moment later that a
            // Tab has moved the keyboard.
            bool isRight = isSure || at is null || (typed.Date is not null && now.Boxes.Any(b => b.IsEmpty));
            if (isRight || !await DateWriter.WaitsAsync(clock, DateField.LateMs, () => DateWriter.BoxWithKeyboard(app, field) != at, ct).ConfigureAwait(false)) return new(field, typed, parts, at);
            isSure = true;
        }
    }

    /// <summary>Types a text for another program. Null when it is a text like any other.</summary>
    public static async Task<Done?> TypeAsync(IAccessibilityEngine app, IInputInjector input, string text, CancellationToken ct)
    {
        if (!DateField.MayBeTyped(text)) return null;
        var seen = app.CaptureFrontmostSnapshot().Nodes;
        if (await MeantByAsync(app, ScreenWatch.RealTime, seen, text, ct).ConfigureAwait(false) is not { } meant) return null;
        (AXNodeSnapshot Field, int Box)? last = null;
        return await new DateTyper(app, input, ScreenWatch.RealTime, () => seen, keys => input.TypeTextAsync(keys, ct), WentOnAsync, (field, box, _) => last = (field, box)).TypeAsync(meant, text, ct).ConfigureAwait(false);

        async Task<bool> WentOnAsync()
        {
            if (last is not var (field, box)) return false;
            last = null;
            return await DateWriter.WaitsAsync(ScreenWatch.RealTime, ScreenWatch.PassOnMs, () => DateWriter.BoxWithKeyboard(app, field) is { } now && now != box, ct).ConfigureAwait(false);
        }
    }

    public async Task<Done> TypeAsync(Meant meant, string text, CancellationToken ct)
    {
        var (field, typed, parts, at) = meant;
        if (typed.Refusal is { } why) return new(false, why, string.Empty);
        string inside = text[..^typed.Behind.Length];
        void Filled(int box, string digits) => filled(field, box, digits);
        var written = typed.Date is { } date
            ? await DateWriter.WriteAsync(app, input, clock, field, inside, date, ct, inOrder: typed.IsInOrder ? parts : null, filled: Filled).ConfigureAwait(false)
            : await DateWriter.FillAsync(app, input, clock, field, parts!, at!.Value, typed.Numbers!, ct, Filled).ConfigureAwait(false);
        return written.Ok && typed.Behind.Length > 0 ? await TypeBehindAsync(field, written.Output, inside, typed.Behind, ct).ConfigureAwait(false) : new(written.Ok, written.Output, inside);
    }

    /// <summary>
    /// Types what comes behind a date that the field holds now. The date can have got there without the keyboard, and in
    /// another place Enter would do something else, so nothing is typed until the field has it.
    /// </summary>
    /// <param name="written">What is said of the date.</param>
    public async Task<Done> TypeBehindAsync(AXNodeSnapshot field, string written, string inside, string behind, CancellationToken ct)
    {
        bool isThere = DateWriter.HasKeyboard(app, field);
        if (!isThere && app.ReadDate(field)?.Boxes.ToList().FindLastIndex(b => b.IsEnabled) is >= 0 and var box)
        {
            app.FocusDate(field, box);
            isThere = await DateWriter.WaitsAsync(clock, DateField.KeyboardMs, () => DateWriter.HasKeyboard(app, field), ct).ConfigureAwait(false);
        }
        if (!isThere || app.IsSecureInputEnabled()) return new(true, DateField.BehindDetail(written, behind, typed: false), inside);
        if (DateField.IsBreak(behind)) await write("\n").ConfigureAwait(false);
        else
        {
            var (isOn, next) = await TypeOnAsync(behind, ct).ConfigureAwait(false);
            if (next is not null) return new(next.Ok, $"{written}. {next.Detail}", next.Ok ? inside + behind : inside);
            if (isOn) return new(true, $"{written}. The Tab was {JarvisOrchestrator.WentOnDetail}", inside + behind);
        }
        return new(true, DateField.BehindDetail(written, behind, typed: true), inside + behind);
    }

    /// <summary>Types what comes behind a number or a date. When it is for a date, that gets the rest as one.</summary>
    /// <returns>
    /// WentOn: the keyboard had gone on without the first Tab, which would have skipped a field. Next: what came of the date
    /// behind it.
    /// </returns>
    public async Task<(bool WentOn, Done? Next)> TypeOnAsync(string text, CancellationToken ct)
    {
        string rest = text;
        bool isOn = false;
        while (rest.Length > 0)
        {
            string tab = string.Empty;
            if (rest[0] == '\t')
            {
                bool isFirst = rest.Length == text.Length, isNext = await wentOn().ConfigureAwait(false);
                rest = rest[1..];
                if (isNext) isOn |= isFirst;
                else if (DateField.MayBeTyped(rest) && seen().Any(n => DateField.IsOne(n.Role)))
                {
                    var was = AtNow();
                    await write("\t").ConfigureAwait(false);
                    isNext = await DateWriter.WaitsAsync(clock, DateField.LateMs, () => AtNow() is { Field: not null } now && now != was, ct).ConfigureAwait(false);
                }
                else tab = "\t";
                if (isNext && await MeantByAsync(app, clock, seen(), rest, ct, isSure: true).ConfigureAwait(false) is { } meant) return (isOn, await TypeAsync(meant, rest, ct).ConfigureAwait(false));
            }
            string part = rest.IndexOf('\t') is >= 0 and var end ? rest[..end] : rest;
            if (tab.Length + part.Length > 0) await write(tab + part).ConfigureAwait(false);
            rest = rest[part.Length..];
        }
        return (isOn, null);

        (AXNodeSnapshot? Field, int? Box) AtNow() => DateWriter.WithKeyboard(app, seen()) is { } field ? (field, DateWriter.BoxWithKeyboard(app, field)) : (null, null);
    }
}
