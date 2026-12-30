using System.Globalization;
using System.Text;

namespace Benson.Core.Accessibility;

/// <summary>A spreadsheet cell's place, from the address its app gives it as a name, such as "C7".</summary>
public readonly record struct CellAddress(int Row, int Column)
{
    public static CellAddress? Parse(string? name)
    {
        string s = (name ?? string.Empty).Trim();
        int letters = 0;
        int column = 0;
        while (letters < s.Length && letters < 4 && char.IsAsciiLetter(s[letters]))
        {
            column = column * 26 + (char.ToUpperInvariant(s[letters]) - 'A' + 1);
            letters++;
        }
        if (letters is 0 or > 3 || s.Length - letters is 0 or > 7) return null;
        return int.TryParse(s.AsSpan(letters), NumberStyles.None, CultureInfo.InvariantCulture, out int row) && row > 0 ? new CellAddress(row - 1, column - 1) : null;
    }

    public static string ColumnName(int column)
    {
        string name = string.Empty;
        for (int c = column + 1; c > 0; c = (c - 1) / 26) name = (char)('A' + (c - 1) % 26) + name;
        return name;
    }

    /// <summary>One cell or several, as a sheet writes them: "B4", "B4:C9". Null when it is something else.</summary>
    public static string? Chosen(string? says)
    {
        string s = (says ?? string.Empty).Replace("$", string.Empty, StringComparison.Ordinal).Trim();
        int colon = s.IndexOf(':');
        if (colon < 0) return Parse(s)?.ToString();
        return Parse(s[..colon]) is { } from && Parse(s[(colon + 1)..]) is { } to ? $"{from}:{to}" : null;
    }

    public override string ToString() => ColumnName(Column) + (Row + 1).ToString(CultureInfo.InvariantCulture);
}

public enum CellLines { None, Rows, Columns }

/// <summary>Several cells next to each other, written as sheets write it: "A1:C3", or whole rows "2:4" and columns "B:D".</summary>
public readonly record struct CellRange(CellAddress First, CellAddress Last)
{
    /// <summary>All of these rows or columns, and not only the cells between the two.</summary>
    public CellLines Whole { get; init; }

    /// <summary>Marking goes cell by cell, so what is larger is left to the app's own commands.</summary>
    public const int MostSteps = 400;

    public int Right => Last.Column - First.Column;
    public int Down => Last.Row - First.Row;

    public static CellRange? Parse(string? name)
    {
        string[] ends = (name ?? string.Empty).Split(':');
        if (ends.Length != 2 || CellAddress.Parse(ends[0]) is not { } a || CellAddress.Parse(ends[1]) is not { } b) return null;
        return new CellRange(new(Math.Min(a.Row, b.Row), Math.Min(a.Column, b.Column)), new(Math.Max(a.Row, b.Row), Math.Max(a.Column, b.Column)));
    }

    /// <summary>
    /// Whole rows or columns: "2", "2:4", "B", "B:D". Only to be asked where a sheet is open and nothing else has that
    /// name, because elsewhere "10:30" is a time and "2" a key.
    /// </summary>
    public static CellRange? ParseLines(string? name)
    {
        string[] ends = (name ?? string.Empty).Trim().Split(':');
        if (ends.Length > 2) return null;
        bool isRows = ends.All(e => e.Length > 0 && e.All(char.IsAsciiDigit)), isColumns = ends.All(e => e.Length > 0 && e.All(char.IsAsciiLetter));
        if (!isRows && !isColumns) return null;
        string Cell(string end) => isRows ? "A" + end : end + "1";
        return Parse($"{Cell(ends[0])}:{Cell(ends[^1])}") is { } range ? range with { Whole = isRows ? CellLines.Rows : CellLines.Columns } : null;
    }

    public override string ToString() => Whole switch
    {
        CellLines.Rows => $"{First.Row + 1}:{Last.Row + 1}",
        CellLines.Columns => $"{CellAddress.ColumnName(First.Column)}:{CellAddress.ColumnName(Last.Column)}",
        _ => $"{First}:{Last}"
    };
}

/// <summary>The visible part of a spreadsheet as a few lines of text.</summary>
public static class SheetText
{
    private const int MaxLength = 6000;

    public static string Write(string sheet, IReadOnlyList<int> rows, IReadOnlyList<int> columns, string selected, IReadOnlyList<(int Row, List<(int Column, string Text)> Cells)> lines)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{(sheet.Length > 0 ? sheet : "Sheet")}, cells {new CellAddress(rows[0], columns[0])} to {new CellAddress(rows[^1], columns[^1])} on screen");
        if (selected.Length > 0) text.Append(CultureInfo.InvariantCulture, $", {selected} selected");
        if (lines.Count == 0) text.Append(", all empty");
        // Else the model writes the address into some box of the app, and what comes after goes to the wrong place.
        text.Append(". `press`, `ax_set_value` or `draw` at a cell by its address (`target`: \"").Append(new CellAddress(rows[0], columns[0])).Append("\"). `press` \"").Append(new CellRange(new(rows[0], columns[0]), new(rows[0] + 1, columns[0] + 1))).Append("\" marks several, \"").Append(new CellRange(new(rows[0] + 1, 0), new(rows[0] + 1, 0)) { Whole = CellLines.Rows }).Append("\" a whole row, \"").Append(new CellRange(new(0, columns[0] + 1), new(0, columns[0] + 1)) { Whole = CellLines.Columns }).Append("\" a whole column");
        foreach (var (row, cells) in lines)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n{row + 1}: ").AppendJoin(" | ", cells.Select(c => $"{CellAddress.ColumnName(c.Column)}={(c.Text.Length > 60 ? c.Text[..60] + "..." : c.Text).ReplaceLineEndings(" ")}"));
            if (text.Length > MaxLength) return text.Append("\n...").ToString();
        }
        return text.ToString();
    }
}
