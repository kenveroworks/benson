using System.Globalization;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

// Pressing and setting a control of a list.
public sealed partial class WindowsAccessibilityEngine
{
    /// <summary>Asks the app to press the control. Never clicks, except on an entry it had to scroll to: that is for the caller, who first looks whether something lies over it.</summary>
    public ToolExecResult Press(AXNodeSnapshot node, bool backgroundOnly = false)
    {
        if (node.Role == CellRole && CellAddress.Parse(node.Title) is { } address) return GoToCell(address);
        if (NodeOf(node) is not { } known) return new ToolExecResult(false, $"{Name(node)} is no longer known; look again");
        if (!node.InPopup) CloseOpenList(known);
        return Press(known, node, backgroundOnly);
    }

    /// <summary>
    /// Closes the drop-down that is open before something else is pressed. The click of a person does that by itself, and in
    /// older apps does nothing but that. When the app is asked to press, the list would stay open over the rest.
    /// </summary>
    private void CloseOpenList(ControlNode other)
    {
        List<ControlNode> open;
        lock (_lock) open = [.. _openLists.Where(l => l.Type == UiaType.ComboBox && l.Key != other.Key && other.Around().All(a => a.Key != l.Key))];
        foreach (var list in open) InTime(() => Quietly(() => { Uia.CloseList(list); return list; }), PressMs, null);
    }

    private static string Name(AXNodeSnapshot node) => $"{node.Role} \"{node.Title}\"";

    private ToolExecResult Press(ControlNode known, AXNodeSnapshot node, bool backgroundOnly = false)
    {
        if (!IsElementAllowed(known, out string blockReason)) return new ToolExecResult(false, blockReason);
        if (node.Role == DateField.Role) return PressDate(known, node);
        // A field is pressed to write in it, and what it calls its action is often something else.
        if (node.Role is "Edit" or "Document" or "Spinner")
        {
            try
            {
                Uia.SetFocus(known);
                return new ToolExecResult(true, $"Pressed {Name(node)}");
            }
            catch
            {
                return new ToolExecResult(false, $"{Name(node)} does not take the keyboard this way");
            }
        }
        if (node.IsOutOfView) Quietly(() => Uia.BringIntoView(known) ? known : null);
        var outcome = PressOnce(known);
        if (outcome == PressOutcome.NotPressed && node.IsOutOfView && ClickOnceInView(known, backgroundOnly)) outcome = PressOutcome.Pressed;
        return outcome switch
        {
            PressOutcome.Pressed => new ToolExecResult(true, $"Pressed {Name(node)}"),
            PressOutcome.Uncertain => PressCheck.Uncertain($"Pressed {Name(node)}"),
            _ => new ToolExecResult(false, $"{Name(node)} has no press action")
        };
    }

    /// <summary>
    /// Clicks an entry that was scrolled to just now. Nobody else knows its place, and an app can be wrong about it, so it is
    /// clicked only when it is what the app finds there.
    /// </summary>
    private bool ClickOnceInView(ControlNode entry, bool backgroundOnly) => InTime(() =>
    {
        if (Quietly(() => Uia.ReadAgain(entry)) is not { IsOffscreen: false, Box: { Width: >= 2, Height: >= 2 } box }) return false;
        if (Quietly(() => Uia.At(box.Center)) is not { } there || (there.Key != entry.Key && there.Name != entry.Name)) return false;
        if (!IsPointAllowedForRawInput(box.Center, out _)) return false;
        Win32.SendTaggedLeftClick(box.Center.X, box.Center.Y, preserveCursor: backgroundOnly || !Win32.KeyboardFollowsPointer());
        return true;
    }, PressMs, false);

    /// <summary>For callers that do not click themselves: what the app cannot press is clicked.</summary>
    public ToolExecResult Press(int id, bool backgroundOnly = false)
    {
        (ControlNode Node, AXNodeSnapshot Snapshot) listed;
        lock (_lock)
        {
            if (!_listed.TryGetValue(id, out listed)) return new ToolExecResult(false, $"UI element #{id} not found in cache");
        }
        var pressed = Press(listed.Node, listed.Snapshot);
        if (pressed.Ok || PressCheck.IsUncertain(pressed.Output) || !IsElementAllowed(listed.Node, out _)) return pressed;

        ControlNode? now;
        try { now = Uia.ReadAgain(listed.Node); }
        catch { now = null; }
        if (now?.Box is not { Width: >= 2, Height: >= 2 } box || now.IsOffscreen) return new ToolExecResult(false, $"UI element #{id} is not on screen any more");
        if (!IsPointAllowedForRawInput(box.Center, out string blockReason)) return new ToolExecResult(false, blockReason);
        Win32.SendTaggedLeftClick(box.Center.X, box.Center.Y, preserveCursor: backgroundOnly || !Win32.KeyboardFollowsPointer());
        return new ToolExecResult(true, backgroundOnly ? $"Background clicked UI element #{id}" : $"Clicked center of UI element #{id}");
    }

    public ToolExecResult SetValue(int id, string value, bool backgroundOnly = false)
    {
        (ControlNode Node, AXNodeSnapshot Snapshot) listed;
        lock (_lock)
        {
            if (!_listed.TryGetValue(id, out listed)) return new ToolExecResult(false, $"UI element #{id} not found in cache");
        }
        return SetValue(listed.Node, listed.Snapshot, value, backgroundOnly);
    }

    public ToolExecResult SetValue(AXNodeSnapshot node, string value, bool backgroundOnly = false) => NodeOf(node) is { } known
        ? SetValue(known, node, value, backgroundOnly)
        : new ToolExecResult(false, $"{Name(node)} is no longer known; look again");

    private static bool IsInOldDropDown(ControlNode n) => n is { Type: UiaType.Edit, Parent: { Type: UiaType.ComboBox, Window: not 0 } } && n.Window != IntPtr.Zero;

    private ToolExecResult SetValue(ControlNode known, AXNodeSnapshot node, string value, bool backgroundOnly)
    {
        if (IsSecureInputEnabled()) return new ToolExecResult(false, "Paused: secure password field is focused");
        if (known.IsPassword) return new ToolExecResult(false, "Blocked: password input");
        if (node.Title == SensitiveFields.Title) return new ToolExecResult(false, "Blocked: sensitive field");
        if (!IsElementAllowed(known, out string blockReason)) return new ToolExecResult(false, blockReason);
        // Its boxes are typed into one by one, which takes the keyboard.
        if (node.Role == DateField.Role) return new ToolExecResult(false, DateField.InFrontOnly(Name(node)));
        // Old drop-downs show what is put in here, and their program is not told of it. It hears of what is chosen from the list.
        if (node.Role == "ComboBox") return new ToolExecResult(false, $"{Name(node)} has to be chosen from its list");
        // Browsers say yes to setting a check box as well, and leave it as it was.
        if (node.Role is not ("Edit" or "Document" or "Spinner" or "Slider")) return new ToolExecResult(false, $"{Name(node)} is no field; press it instead");

        return InTime(Set, PressMs, new ToolExecResult(false, $"{Name(node)} did not answer"));

        ToolExecResult Set()
        {
            try
            {
                // It may have become a password field, or have been greyed out.
                if (Uia.ReadAgain(known) is not { } now) return new ToolExecResult(false, $"{Name(node)} is gone");
                if (now.IsPassword) return new ToolExecResult(false, "Blocked: password input");
                if (!now.IsEnabled) return new ToolExecResult(false, $"{Name(node)} is disabled");
                if (!backgroundOnly && now is { CanFocus: true, HasFocus: false })
                {
                    try { Uia.SetFocus(known); } catch { }
                }
                // LibreOffice shows the size that is put in here and does not use it: Enter only counts for what was typed.
                if (node.NeedsEnter && !backgroundOnly) return new ToolExecResult(false, $"{Name(node)} has to be typed into");
                // The old drop-down fields, such as the file name in every "Save as", show it and go on with what they held.
                if (IsInOldDropDown(known)) return new ToolExecResult(false, $"{Name(node)} has to be typed into");
                // Firefox and Thunderbird show the text, but their page is not told of it. In Chrome and Edge neither is one that
                // has made a number field itself, and the boxes of a week say yes and stay as they were.
                if (!backgroundOnly && (Uia.IsGecko(known) || (node.Role == "Spinner" && Uia.ToolkitOf(known) == "Chrome")))
                    return new ToolExecResult(false, $"{Name(node)} has to be typed into");
                // The number of such a field counts at once. Its text often counts only once the field has been left.
                var numbered = now.Number is not null ? known : known.Parent is { Type: UiaType.Spinner, Number: not null } whole ? whole : null;
                if (numbered is not null && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && Tried(() => Uia.SetNumber(numbered, number)))
                    return new ToolExecResult(true, $"Set {Name(node)}");
                if (now.IsReadOnly == false && Tried(() => Uia.SetText(known, value))) return new ToolExecResult(true, $"Set {Name(node)}");
                return new ToolExecResult(false, $"{Name(node)} does not accept a value");
            }
            catch (Exception ex)
            {
                return new ToolExecResult(false, $"{Name(node)} does not accept a value: {ex.Message}");
            }
        }

        static bool Tried(Func<bool> set)
        {
            try { return set(); }
            catch { return false; }
        }
    }

    // ---------------- finding one in a list ----------------

    public AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return null;
        var excluded = GetLiveExcludedApps();
        var snap = snapshot ?? CaptureFrontmostSnapshot(maxElements: 100, maxDepth: 9, excludedAppNames: excluded);
        if (snap.IsPrivacyBlocked || IsSnapshotBlocked(snap, excluded) || snap.Nodes.Count == 0) return null;

        return snap.Nodes.FirstOrDefault(n => n.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
               ?? snap.Nodes.FirstOrDefault(n => n.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
               ?? snap.Nodes.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null)
    {
        string q = (query ?? string.Empty).Trim();
        var excluded = GetLiveExcludedApps();
        var snap = snapshot ?? CaptureFrontmostSnapshot(maxElements: 90, maxDepth: 9, excludedAppNames: excluded);
        if (snap.IsPrivacyBlocked || IsSnapshotBlocked(snap, excluded)) return null;
        var inputs = snap.Nodes.Where(n => n.Role is "Edit" or "Document" or "ComboBox" or "Spinner").ToList();
        if (q.Length > 0)
        {
            var hit = inputs.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) ?? FindBestMatch(q, snap);
            if (hit is not null) return hit;
        }
        return inputs.FirstOrDefault(n => n.IsFocused) ?? inputs.FirstOrDefault();
    }

    private static bool IsSnapshotBlocked(AccessibilitySnapshot snap, IReadOnlySet<string> excluded) =>
        PrivacyAppPolicy.IsSystemSecurityOrSelf(snap.ProcessIdOrBundle, snap.Pid) ||
        PrivacyAppPolicy.IsPrivacyBlocked(snap.AppName, snap.ProcessIdOrBundle, excluded);
}
