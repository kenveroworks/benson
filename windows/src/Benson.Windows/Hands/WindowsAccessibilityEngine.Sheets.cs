using System.Runtime.InteropServices;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

// The cells of a spreadsheet. Excel puts those on screen into its tree. LibreOffice has a million in its tree, so it only
// gives one when it is asked for that one.
public sealed partial class WindowsAccessibilityEngine
{
    private const string CellRole = "Cell";
    /// <summary>How many columns LibreOffice counts in a row, which gives a cell its number.</summary>
    private const int ColumnsInRow = 16_384;
    private const int MostRows = 80, MostColumns = 40;
    private const int TakeFocusAndSelect = 1 | 2;
    /// <summary>A filter can hide this many rows between those that are shown.</summary>
    private const int MostHidden = 2000;

    /// <summary>The sheet in front. <see cref="Asked"/> gives its cells by number, <see cref="Cells"/> has those that were in the tree.</summary>
    private sealed record Sheet(int Pid, ControlNode Table, IAccessible? Asked, IReadOnlyDictionary<CellAddress, ControlNode> Cells, ControlNode? NameBox);

    private Sheet? _sheet;

    /// <summary>The visible cells as text. Null when there is no sheet in the window.</summary>
    private string? ReadSheet(ControlNode root, ControlReading reading, int pid)
    {
        lock (_lock) _sheet = null;
        if (ControlTree.Sheet(string.Empty, reading.Cells) is not null)
        {
            var table = reading.Cells.Values.First().Around().First(a => !a.IsEntry);
            var nameBox = ControlTree.NameBox(root, table);
            lock (_lock) _sheet = new Sheet(pid, table, null, reading.Cells, nameBox);
            return ControlTree.Sheet(PrivacyRedactor.RedactText(ControlTree.Clean(table.Name)), reading.Cells, CellAddress.Chosen(nameBox?.Value));
        }
        // A large table that says nothing of what is in it.
        foreach (var table in root.All().Where(n => n is { Type: UiaType.Table or UiaType.DataGrid, Children.Count: 0, Box: { Width: > 120, Height: > 60 } }).Take(2))
        {
            try
            {
                if (ReadByNumber(root, table, pid) is { } text) return text;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or NotImplementedException)
            {
            }
        }
        return null;
    }

    private string? ReadByNumber(ControlNode root, ControlNode table, int pid)
    {
        // The table goes on behind the edge of the window.
        if (Visible(table) is not { Width: > 60, Height: > 30 } seen || Uia.Older(table) is not { } asked || CellAt(seen.X + 3, seen.Y + 3) is not { } first) return null;
        // One that is counted in another way would give the wrong cell.
        if (Cell(asked, first) is null) return null;
        // A sheet can end before the edge of the window.
        int lastRow = CellAt(seen.X + 3, seen.Bottom - 3)?.Row ?? first.Row + MostRows, lastColumn = CellAt(seen.Right - 3, seen.Y + 3)?.Column ?? first.Column + MostColumns;
        var rows = Shown(first.Row, lastRow, MostRows, r => new CellAddress(r, first.Column));
        var columns = Shown(first.Column, lastColumn, MostColumns, c => new CellAddress(first.Row, c));
        if (rows.Count == 0 || columns.Count == 0) return null;
        var nameBox = ControlTree.NameBox(root, table);
        lock (_lock) _sheet = new Sheet(pid, table, asked, new Dictionary<CellAddress, ControlNode>(), nameBox);

        var lines = new List<(int, List<(int, string)>)>();
        foreach (int row in rows)
        {
            var cells = new List<(int, string)>();
            foreach (int column in columns)
            {
                if (asked.get_accChild(NumberOf(new CellAddress(row, column))) is not IAccessible cell) continue;
                if (cell.get_accValue(0) is { Length: > 0 } says && ControlTree.Clean(says) is { Length: > 0 } text) cells.Add((column, PrivacyRedactor.RedactText(text)));
            }
            if (cells.Count > 0) lines.Add((row, cells));
        }
        return SheetText.Write(PrivacyRedactor.RedactText(ControlTree.Clean(table.Name)), rows, columns, CellAddress.Chosen(nameBox?.Value) ?? string.Empty, lines);

        CellAddress? CellAt(double x, double y) => asked.accHitTest((int)x, (int)y) is IAccessible cell ? CellAddress.Parse(cell.get_accName(0)) : null;

        // A hidden row has no height.
        List<int> Shown(int from, int to, int atMost, Func<int, CellAddress> address)
        {
            var shown = new List<int>();
            for (int i = from; i <= Math.Min(to, from + MostHidden) && shown.Count < atMost; i++)
                if (BoxOf(Cell(asked, address(i))) is { Width: >= 2, Height: >= 2 }) shown.Add(i);
            return shown;
        }
    }

    /// <summary>LibreOffice goes on saying of the first cell that it has the keyboard, and only of the window that it has the focus.</summary>
    private static bool IsAt(Sheet sheet, CellAddress at)
    {
        if (sheet.NameBox is { } box && Uia.ReadAgain(box)?.Value is { Length: > 0 } says) return CellAddress.Chosen(says) == at.ToString();
        return Uia.Focused() is { } focused && (CellAddress.Parse(focused.AutomationId) ?? CellAddress.Parse(focused.Name)) == at;
    }

    /// <summary>The part of it that is not behind the edge of what it is in.</summary>
    private static RectD Visible(ControlNode n)
    {
        var seen = n.Box ?? RectD.Empty;
        foreach (var around in n.Around())
            if (around.Box is { } box && !box.IsEmpty) seen = seen.Intersect(box);
        return seen;
    }

    private static int NumberOf(CellAddress at) => checked(1 + at.Row * ColumnsInRow + at.Column);

    /// <summary>The cell, when the one of that number really is called that.</summary>
    private static IAccessible? Cell(IAccessible sheet, CellAddress at) =>
        sheet.get_accChild(NumberOf(at)) is IAccessible cell && CellAddress.Parse(cell.get_accName(0)) == at ? cell : null;

    private static RectD? BoxOf(IAccessible? cell)
    {
        if (cell is null) return null;
        cell.accLocation(out int left, out int top, out int width, out int height, 0);
        return new RectD(left, top, width, height);
    }

    private Sheet? SheetInFront()
    {
        lock (_lock) return _sheet is { } sheet && GetFrontmostApp().Pid == sheet.Pid ? sheet : null;
    }

    public AXNodeSnapshot? FindCell(string address)
    {
        if (CellAddress.Parse(address) is not { } at || SheetInFront() is not { } sheet) return null;
        try
        {
            string? says;
            RectD? box;
            if (sheet.Asked is { } asked)
            {
                var cell = Cell(asked, at);
                box = BoxOf(cell);
                says = cell?.get_accValue(0);
            }
            else
            {
                var cell = CellInTree(sheet, at);
                box = cell?.Box;
                says = cell?.Value;
            }
            if (box is not { Width: >= 2, Height: >= 2 } b || !Visible(sheet.Table).Contains(b.Center)) return null;
            says = PrivacyRedactor.RedactText(ControlTree.Clean(says ?? string.Empty));
            return new AXNodeSnapshot(0, CellRole, at.ToString(), says.Length > 80 ? says[..80] : says, (int)Math.Round(b.X), (int)Math.Round(b.Y), (int)Math.Round(b.Width), (int)Math.Round(b.Height), IsEnabled: true) { Key = $"{sheet.Table.Key}!{at}" };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Excel says of a cell that it has the keyboard. LibreOffice only says it of its window, also when a picture is chosen.</summary>
    public bool? IsCellChosen()
    {
        if (SheetInFront() is null) return false;
        try
        {
            return Uia.Focused() is { } focused && (CellAddress.Parse(focused.AutomationId) ?? CellAddress.Parse(focused.Name)) is not null ? true : null;
        }
        catch
        {
            return null;
        }
    }

    private static ControlNode? CellInTree(Sheet sheet, CellAddress at)
    {
        var cell = sheet.Cells.TryGetValue(at, out var known) ? Uia.ReadAgain(known) : Uia.Cell(sheet.Table, at.Row, at.Column);
        return cell is { IsOffscreen: false } && (CellAddress.Parse(cell.AutomationId) ?? CellAddress.Parse(cell.Name)) == at ? cell : null;
    }

    private ToolExecResult GoToCell(CellAddress at)
    {
        if (SheetInFront() is not { } sheet) return new ToolExecResult(false, "the sheet is no longer in front");
        try
        {
            if (!IsElementAllowed(sheet.Table, out string blockReason)) return new ToolExecResult(false, blockReason);
            if (sheet.Asked is { } asked) Cell(asked, at)?.accSelect(TakeFocusAndSelect, 0);
            else if (CellInTree(sheet, at) is { } cell) Uia.Press(cell);
            // It says yes to this in any case, so what counts is where the keyboard is.
            for (int i = 0; i < 10; i++)
            {
                if (IsAt(sheet, at)) return new ToolExecResult(true, $"Went to cell {at}");
                Thread.Sleep(15);
            }
        }
        catch
        {
        }
        return new ToolExecResult(false, $"the sheet does not go to cell {at} by itself");
    }
}
