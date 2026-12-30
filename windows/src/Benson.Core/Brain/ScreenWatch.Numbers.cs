using System.Globalization;
using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

// Number fields and the boxes of a date: what they make of a text, and whether the keyboard has gone on to the next one by itself.
public sealed partial class ScreenWatch
{
    /// <summary>A box that is full passes the keyboard on within this time.</summary>
    internal const int PassOnMs = 100;

    /// <summary>The number field that the last step typed into.</summary>
    private AXNodeSnapshot? _filled;
    /// <summary>The same for the box of a date, and what was typed into it. The list shows all of its boxes as one field.</summary>
    private (AXNodeSnapshot Date, int Box, string Typed)? _filledBox;

    /// <summary>To be called right before text is typed into a number field, or into the box of a date that has the keyboard.</summary>
    public void BeforeNumber(AXNodeSnapshot field, string text)
    {
        BeforeTyping();
        _filledBox = DateField.IsOne(field.Role) && DateWriter.BoxWithKeyboard(ax, field) is { } box ? (field, box, text) : null;
    }

    /// <summary>A date was written, or a part of one. This box of it was the last to get a number.</summary>
    public void FilledBox(AXNodeSnapshot date, int box, string typed)
    {
        ReadValue(date);
        WasUsed(date);
        _filledBox = (date, box, typed);
    }

    /// <summary>A field with what it holds by now, or as it was when it is not to be found.</summary>
    public AXNodeSnapshot AsItIsNow(AXNodeSnapshot field) => Locate(field) ?? field;

    /// <summary>What a number field made of a text, see <see cref="NumberText.Took"/>, and what it holds. Null when it does not tell.</summary>
    private (bool? Took, string? Says) MadeOf(string text, AXNodeSnapshot before, AXNodeSnapshot? now)
    {
        // An empty field has no value. That it is empty is only known of one that held something or shows a hint now.
        string? says = now is null or { IsValueLeftOut: true } ? null : now.Value ?? (before.Value is null && now.Hint is null ? null : string.Empty);
        return (HoldsText(now, text) ? true : NumberText.Took(text, before.Value, says, _now.PageFrame is not null), says);
    }

    /// <summary>
    /// Waits for what a number field makes of the text that was typed into it: whether it took that, null when it does not
    /// tell, what it holds now, and which field that is. It can be the next one, when the keyboard had gone on already, and it
    /// is null when several took a part each.
    /// </summary>
    /// <param name="before">The field as it was before the typing.</param>
    /// <param name="isNamed">The text was for this very field, and not for wherever the keyboard was.</param>
    public async Task<(bool? Took, string Says, AXNodeSnapshot? Field)> TookNumberAsync(AXNodeSnapshot before, string text, bool isNamed, CancellationToken ct)
    {
        if (DateField.IsOne(before.Role)) return await TookPartAsync(text, ct).ConfigureAwait(false);
        _filled = before;
        bool isOne = NumberText.IsPlain(text);
        long start = _clock.NowMs;
        string? last = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = Locate(before);
            var (took, says) = MadeOf(text, before, now);
            // More than a number is still on its way as long as the field goes on changing. And where the same number was in it
            // already, the keys may not have got there yet.
            if (took == true && (says == before.Value ? _clock.NowMs - start >= PassOnMs : isOne || says == last)) return Taken(now!);
            if (took != true && InTheBoxes() is { Count: > 0 } boxes) return Taken([.. boxes]);
            bool isMixed = took == false && says == last && NumberText.IsMixed(text, before.Value, says);
            if (isMixed || _clock.NowMs - start >= (says is null ? TypedMs / 3 : MadeMs) || interrupted())
            {
                // The text went to wherever the keyboard is, and that is not here. A box that passed it on has had its part.
                bool isElsewhere = !isNamed && (says ?? string.Empty) == (before.Value ?? string.Empty) && IsMarkedElsewhere(before) && !BoxesWith(before).Exists(n => n.IsFocused);
                return (isElsewhere ? null : took, says ?? string.Empty, before);
            }
            last = says;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }

        (bool?, string, AXNodeSnapshot?) Taken(params AXNodeSnapshot[] by)
        {
            foreach (var n in by) Learn(n);
            _filled = by[^1];
            if (!SameControl(_filled, before)) _field = _filled;
            return (true, by[^1].Value ?? string.Empty, by is [var one] ? one : null);
        }

        // "27/2027" and "272027" go through the boxes of a week, and each of them shows its part. Or the keyboard had gone on to
        // the next one already, and the app had not said so yet.
        List<AXNodeSnapshot> InTheBoxes()
        {
            if (BoxesWith(before).Count < 2) return [];
            Read();
            var boxes = BoxesWith(before).SkipWhile(n => !SameControl(n, before)).ToList();
            // While the keyboard is in a box before the last one, the text has not gone through all of them.
            if (NumberText.LastPart(text, [.. boxes.Select(n => n.Value)]) is { } last && !boxes[..last].Exists(n => n.IsFocused)) return boxes[..(last + 1)];
            return isNamed ? [] : [.. boxes.Skip(1).Where(n => HoldsText(n, text) && !_listBeforeTyping.Nodes.Any(b => SameControl(b, n) && b.Value == n.Value)).Take(1)];
        }
    }

    /// <summary>The same for the box of a date and those behind it, whose places the list does not tell.</summary>
    private async Task<(bool? Took, string Says, AXNodeSnapshot? Field)> TookPartAsync(string text, CancellationToken ct)
    {
        long start = _clock.NowMs;
        while (_filledBox is var (date, box, _) && ax.ReadDate(date) is { Problem: null } now && box < now.Boxes.Count)
        {
            ct.ThrowIfCancellationRequested();
            string?[] row = [.. now.Boxes.Skip(box).Select(b => b.Holds?.ToString(CultureInfo.InvariantCulture))];
            int? last = NumberText.LastPart(text, row);
            bool took = NumberText.Holds(row[0], text) || last is not null;
            if (took || _clock.NowMs - start >= MadeMs || interrupted())
            {
                _filledBox = (date, box + (last ?? 0), text);
                // What it says now is no news for the steps after this one.
                ReadValue(date);
                return (took, DateField.InWords(now), null);
            }
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
        return (null, string.Empty, null);
    }

    /// <summary>The app marks something as having the keyboard, and that is not this field or anything around it.</summary>
    private bool IsMarkedElsewhere(AXNodeSnapshot field)
    {
        var marked = Read().Nodes.Where(n => n.IsFocused).ToList();
        return marked.Count > 0 && Locate(field) is var now && !marked.Exists(n => n.Frame.Intersects((now ?? field).Frame));
    }

    /// <summary>
    /// Whether the keyboard has gone on by itself from the number field or the box of a date that the last step typed into. The
    /// boxes of a date, a week or a code pass it on once no further digit fits in. What is typed next goes to the new one.
    /// </summary>
    public async Task<bool> WentOnAsync(CancellationToken ct)
    {
        if (_filledBox is null && (_filled is not { } filled || BoxesWith(filled).Count < 2)) return false;
        long end = _clock.NowMs + PassOnMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // A look at the list can take longer than all of that.
            bool isLast = _clock.NowMs >= end || interrupted();
            if (HasGoneOn()) return true;
            if (isLast) return false;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// To be asked before <paramref name="text"/> is typed where the keyboard is, by the step right behind the one that filled a
    /// box. Not every box passes the keyboard on when it is full: that for the year in Chromium waits for more digits. So the
    /// keyboard is brought to the next one when the text is for that.
    /// </summary>
    /// <returns>Why the text must not be typed, in words for the model.</returns>
    public async Task<string?> GoOnAsync(string? text, CancellationToken ct)
    {
        if (await WentOnAsync(ct).ConfigureAwait(false) || _filledBox is not var (date, box, typed)) return null;
        _filledBox = null;
        if (string.IsNullOrEmpty(text) || ax.ReadDate(date) is not { Problem: null } now || box >= now.Boxes.Count || !now.Boxes[box].HasKeyboard || DateField.PartsOf(now) is not { } parts) return null;
        // The same once more can be meant for another box, and nobody knows for which.
        if (text.Trim(' ') == typed) return DateField.FilledDetail(parts[box], text);
        var takes = DateField.Range(parts[box], now.Boxes[box], hasHalf: parts.Contains(DatePart.Half));
        if (!DateField.IsDone(typed, parts[box], takes, text, box + 1 < parts.Count ? parts[box + 1] : null)) return null;
        // A whole date is for all the boxes.
        if (DateField.Typed(text, box, now.Boxes, parts, string.Empty)?.Date is not null) return null;
        int next = now.Boxes.ToList().FindIndex(box + 1, b => b.IsEnabled);
        if (next >= 0) ax.FocusDate(date, next);
        bool isOn = await DateWriter.WaitsAsync(_clock, next >= 0 ? DateField.KeyboardMs : DateField.LateMs, () => DateWriter.BoxWithKeyboard(ax, date) is var at && (next >= 0 ? at == next : at != box), ct).ConfigureAwait(false);
        return isOn ? null : DateField.FilledDetail(parts[box], text);
    }

    private bool HasGoneOn()
    {
        if (_filledBox is var (date, box, _))
        {
            if (DateWriter.BoxWithKeyboard(ax, date) is not { } now || now == box) return false;
            _filledBox = null;
            return true;
        }
        if (Read().Nodes.FirstOrDefault(n => n.IsFocused && TargetResolver.TakesTyping(n.Role)) is not { } next || SameControl(next, _filled)) return false;
        (_field, _filled) = (next, null);
        return true;
    }

    /// <summary>Whether this is one of several number fields in a row in a page, which may pass the keyboard on when they are full.</summary>
    public bool MayPassOn(AXNodeSnapshot field) => _now.PageFrame is not null && TargetResolver.IsNumberField(field.Role) && BoxesWith(field).Count > 1;

    /// <summary>The number fields that stand in a row with this one and close to each other, as the boxes of a week or a code do.</summary>
    private List<AXNodeSnapshot> BoxesWith(AXNodeSnapshot field)
    {
        var row = _now.Nodes.Where(n => TargetResolver.IsNumberField(n.Role) && Math.Abs(n.Center.Y - field.Center.Y) < field.H / 2.0).OrderBy(n => n.X).ToList();
        int at = row.FindIndex(n => SameControl(n, field));
        if (at < 0) return [];
        int first = at, end = at + 1;
        while (first > 0 && IsClose(row[first - 1], row[first])) first--;
        while (end < row.Count && IsClose(row[end - 1], row[end])) end++;
        return row[first..end];

        static bool IsClose(AXNodeSnapshot left, AXNodeSnapshot right) => right.X - left.Frame.Right <= 2 * left.H;
    }
}
