using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Benson.Core.Brain;

/// <summary>
/// The words in a Word, Excel, PowerPoint or OpenDocument file. Such a file is a zip of XML, so no office program is
/// needed. Pictures and formulas are left out, each row of a table is one line with tabs in it, and a number reads the way
/// the sheet shows it.
/// </summary>
public static class OfficeText
{
    /// <summary>So much XML is unpacked at most. A small file can unpack to any size.</summary>
    private const long MostXml = 48L * 1024 * 1024;

    /// <summary>A table can say that an empty cell or row is repeated a million times.</summary>
    private const int MostRepeats = 64;

    private static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true, CheckCharacters = false };

    public static bool IsKnown(string extension) => extension.ToLowerInvariant() is "docx" or "docm" or "dotx" or "xlsx" or "xlsm" or "pptx" or "pptm" or "ppsx" or "odt" or "ods" or "odp" or "ott" or "ots" or "otp";

    /// <summary>Null when the file is none of these, is locked with a password or is broken.</summary>
    /// <param name="most">Reading stops soon after so many characters.</param>
    public static string? Read(byte[] file, int most, CancellationToken ct = default)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
            var from = new Source(zip, ct);
            var text = new Lines(most);
            if (from.Has("content.xml")) ReadOpenDocument(from, text);
            else if (from.Has("word/document.xml")) ReadParts(from, text, ["word/document.xml"], null);
            else if (from.Has("xl/workbook.xml")) ReadWorkbook(from, text);
            else if (from.Has("ppt/presentation.xml")) ReadParts(from, text, Listed(from, "ppt/presentation.xml", "sldId").Select(s => s.Path), "Slide");
            else return null;
            return text.ToString();
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or NotSupportedException or FormatException)
        {
            return null;
        }
    }

    // ---------------- Word and PowerPoint ----------------

    /// <summary>Both call a paragraph "p", a piece of text "t", a table row "tr" and a cell "tc".</summary>
    private static void ReadParts(Source from, Lines text, IEnumerable<string> parts, string? each)
    {
        int number = 0;
        foreach (string part in parts)
        {
            if (each is not null) text.Heading($"{each} {++number}");
            using var xml = from.Open(part);
            int cells = 0;
            while (xml is not null && !text.IsFull && xml.Read())
            {
                bool starts = xml.NodeType == XmlNodeType.Element, ends = xml.NodeType == XmlNodeType.EndElement;
                switch (xml.LocalName)
                {
                    // Word keeps the text of a drawing twice, the second time for programs that cannot show the first.
                    case "Fallback" when starts && !xml.IsEmptyElement: Skip(xml); break;
                    case "t" when starts: text.Add(TextOf(xml)); break;
                    case "tab" when starts && xml.Depth > 0 && !xml.HasAttributes: text.Add("\t"); break;
                    case "br" or "cr" when starts: text.Add(cells > 0 ? " " : "\n"); break;
                    case "tc" when starts && !xml.IsEmptyElement: cells++; break;
                    case "tc" when ends: cells--; text.EndCell(); break;
                    case "tr" when ends: text.EndRow(); break;
                    case "p" when ends: if (cells > 0) text.Add(" "); else text.EndLine(); break;
                }
            }
        }
    }

    // ---------------- OpenDocument ----------------

    private static void ReadOpenDocument(Source from, Lines text)
    {
        using var xml = from.Open("content.xml");
        int cells = 0, paragraphs = 0, repeats = 1, page = 0, row = 0, rows = 1;
        bool isSheets = false;
        while (xml is not null && !text.IsFull && xml.Read())
        {
            if (xml.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.CDATA) { if (paragraphs > 0) text.Add(xml.Value); continue; }
            bool starts = xml.NodeType == XmlNodeType.Element, ends = xml.NodeType == XmlNodeType.EndElement, isEmpty = xml.IsEmptyElement;
            switch (xml.LocalName)
            {
                case "tracked-changes" or "annotation" or "forms" when starts && !isEmpty: Skip(xml); break;
                case "page" when starts && xml.Prefix == "draw": text.Heading($"Slide {++page}"); break;
                case "spreadsheet" when starts: isSheets = true; break;
                case "table" when starts && isSheets && xml.GetAttribute("name", xml.NamespaceURI) is { } name: text.Heading(name); row = 0; break;
                case "p" or "h" when starts && !isEmpty: paragraphs++; break;
                case "p" or "h" when ends: paragraphs--; if (cells > 0) text.Add(" "); else text.EndLine(); break;
                case "s" when starts: text.Add(new string(' ', Repeats(xml, "c"))); break;
                case "tab" when starts: text.Add("\t"); break;
                case "line-break" when starts: text.Add(cells > 0 ? " " : "\n"); break;
                case "table-cell" or "covered-table-cell" when starts:
                    repeats = Repeats(xml, "number-columns-repeated");
                    if (isEmpty) text.EndCell(repeats); else cells++;
                    break;
                case "table-cell" or "covered-table-cell" when ends: cells--; text.EndCell(repeats); repeats = 1; break;
                case "table-row" when starts && isSheets:
                    rows = int.TryParse(xml.GetAttribute("number-rows-repeated", xml.NamespaceURI), NumberStyles.None, CultureInfo.InvariantCulture, out int many) ? many : 1;
                    text.Add($"{row + 1}");
                    text.EndCell();
                    break;
                case "table-row" when ends:
                    if (isSheets) text.EndRow($"{row + 1}"); else text.EndRow();
                    row += rows;
                    break;
            }
        }
    }

    private static int Repeats(XmlReader xml, string name) =>
        int.TryParse(xml.GetAttribute(name, xml.NamespaceURI), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, 1, MostRepeats) : 1;

    // ---------------- Excel ----------------

    private static void ReadWorkbook(Source from, Lines text)
    {
        var shared = new List<string>();
        using (var xml = from.Open("xl/sharedStrings.xml"))
        {
            var one = new StringBuilder();
            while (xml is not null && xml.Read())
            {
                if (xml is { NodeType: XmlNodeType.Element, LocalName: "rPh", IsEmptyElement: false }) Skip(xml);
                else if (xml is { NodeType: XmlNodeType.Element, LocalName: "t" }) one.Append(TextOf(xml));
                if (xml.LocalName == "si" && (xml.NodeType == XmlNodeType.EndElement || xml.IsEmptyElement)) { shared.Add(one.ToString()); one.Clear(); }
            }
        }
        var formats = NumberFormats(from);
        foreach (var sheet in Listed(from, "xl/workbook.xml", "sheet"))
        {
            text.Heading(sheet.Name);
            using var xml = from.Open(sheet.Path);
            string kind = string.Empty, value = string.Empty;
            int column = 0, at = 0, row = 0, style = 0;
            while (xml is not null && !text.IsFull && xml.Read())
            {
                bool starts = xml.NodeType == XmlNodeType.Element, ends = xml.NodeType == XmlNodeType.EndElement;
                if (starts && xml.LocalName == "row") { at = 0; row = int.TryParse(xml.GetAttribute("r"), out int r) ? r : row + 1; if (!xml.IsEmptyElement) { text.Add($"{row}"); text.EndCell(); } }
                else if (starts && xml.LocalName == "c")
                {
                    column = ColumnOf(xml.GetAttribute("r")) ?? at + 1;
                    (kind, value) = (xml.GetAttribute("t") ?? string.Empty, string.Empty);
                    style = int.TryParse(xml.GetAttribute("s"), out int s) ? s : 0;
                }
                else if (starts && xml.LocalName is ("v" or "t")) value += TextOf(xml);
                if (ends && xml.LocalName == "c" && value.Length > 0)
                {
                    if (column - at > 1) text.EndCell(Math.Min(column - at - 1, MostRepeats));
                    at = column;
                    text.Add(kind == "s" && int.TryParse(value, out int i) && i >= 0 && i < shared.Count ? shared[i]
                        : kind == "b" ? value == "1" ? "TRUE" : "FALSE"
                        : kind is ("" or "n") ? AsShown(value, style >= 0 && style < formats.Count ? formats[style] : null) : value);
                    text.EndCell();
                }
                if (ends && xml.LocalName == "row") text.EndRow($"{row}");
            }
        }
    }

    private static int? ColumnOf(string? cell)
    {
        int column = 0;
        foreach (char c in cell ?? string.Empty)
        {
            if (!char.IsAsciiLetterUpper(c)) break;
            column = column * 26 + (c - 'A' + 1);
        }
        return column is > 0 and <= 16_384 ? column : null;
    }

    /// <summary>
    /// How each style of a cell shows a number: "0.00%", "yyyy-mm-dd" or nothing special. A date is kept as the number of
    /// days since 1900 and a share of 9.1% as 0.0910384615384615, so only the style says what the user sees.
    /// </summary>
    private static List<string?> NumberFormats(Source from)
    {
        var (own, found) = (new Dictionary<int, string>(), new List<string?>());
        using var xml = from.Open("xl/styles.xml");
        bool isInCells = false;
        while (xml is not null && xml.Read())
        {
            if (xml.LocalName == "cellXfs") { isInCells = xml.NodeType == XmlNodeType.Element && !xml.IsEmptyElement; continue; }
            if (xml.NodeType != XmlNodeType.Element) continue;
            if (xml.LocalName == "numFmt" && int.TryParse(xml.GetAttribute("numFmtId"), out int id) && xml.GetAttribute("formatCode") is { } code) own[id] = code;
            else if (isInCells && xml.LocalName == "xf")
                found.Add(!int.TryParse(xml.GetAttribute("numFmtId"), out int format) ? null : own.TryGetValue(format, out string? mine) ? mine : BuiltIn(format));
        }
        return found;
    }

    /// <summary>The formats that Excel knows by number only. Those of a country (5 to 8, 41 to 44) are kept without its currency.</summary>
    private static string? BuiltIn(int format) => format switch
    {
        1 => "0",
        2 => "0.00",
        3 or 5 or 6 or 37 or 38 or 41 or 42 => "#,##0",
        4 or 7 or 8 or 39 or 40 or 43 or 44 => "#,##0.00",
        9 => "0%",
        10 => "0.00%",
        >= 14 and <= 22 or >= 45 and <= 47 => "yyyy-mm-dd",
        _ => null
    };

    private static string AsShown(string value, string? format)
    {
        if (IsDateFormat(format)) return AsDate(value);
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n)) return value;
        if (Pattern(format) is { } pattern) return n.ToString(pattern, CultureInfo.InvariantCulture).Trim();
        // Without a format of its own a cell shows up to 11 digits, and long whole numbers are often no amounts but names of something.
        return value.AsSpan().IndexOfAny('.', 'e', 'E') < 0 ? value : Math.Abs(n) is >= 1e-4 and < 1e11 ? n.ToString("0.##########", CultureInfo.InvariantCulture) : n.ToString("G11", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The same in the words of .NET, which mean nearly the same as those of Excel. Null for what they do not have in
    /// common, such as fractions and conditions: the number then stands as it is.
    /// </summary>
    private static string? Pattern(string? format)
    {
        if (string.IsNullOrEmpty(format)) return null;
        var pattern = new StringBuilder(format.Length);
        int sections = 1;
        bool hasDigits = false;
        for (int i = 0; i < format.Length; i++)
        {
            char c = format[i];
            switch (c)
            {
                case '"':
                    int end = format.IndexOf('"', i + 1);
                    if (end < 0) return null;
                    foreach (char q in format.AsSpan(i + 1, end - i - 1)) pattern.Append('\\').Append(q);
                    i = end;
                    break;
                case '\\' when i + 1 < format.Length: pattern.Append(c).Append(format[++i]); break;
                // Room as wide as the next character, or that character repeated until the cell is full.
                case '_' or '*': i++; break;
                case '[':
                    int close = format.IndexOf(']', i);
                    if (close < 0 || format[i + 1] is '<' or '>' or '=') return null;
                    // [$€-407] is a currency, everything else a colour or a country.
                    if (format[i + 1] == '$')
                        foreach (char q in format.AsSpan(i + 2, close - i - 2)) { if (q == '-') break; pattern.Append('\\').Append(q); }
                    i = close;
                    break;
                case ';':
                    if (++sections > 3) i = format.Length; else pattern.Append(c);
                    break;
                case '/' or '@': return null;
                // A digit that leaves room when there is none, so that the points stand below each other.
                case '?': hasDigits = true; pattern.Append('#'); break;
                case '\'': pattern.Append("\\'"); break;
                case '0' or '#': hasDigits = true; pattern.Append(c); break;
                default: pattern.Append(c); break;
            }
        }
        return hasDigits ? pattern.ToString() : null;
    }

    private static bool IsDateFormat(string? code)
    {
        bool isQuoted = false, isBracketed = false;
        for (int i = 0; i < (code?.Length ?? 0); i++)
        {
            char c = char.ToLowerInvariant(code![i]);
            if (c == '\\') { i++; continue; }
            if (c == '"') isQuoted = !isQuoted;
            else if (c == '[') isBracketed = true;
            else if (c == ']') isBracketed = false;
            else if (!isQuoted && !isBracketed && c is ('y' or 'm' or 'd' or 'h')) return true;
        }
        return false;
    }

    private static string AsDate(string days)
    {
        if (!double.TryParse(days, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || n is < 0 or > 2_958_465) return days;
        var date = DateTime.FromOADate(n);
        string format = n < 1 ? "HH:mm:ss" : Math.Abs(n - Math.Round(n)) < 1e-9 ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss";
        return date.ToString(format, CultureInfo.InvariantCulture);
    }

    // ---------------- what they have in common ----------------

    /// <summary>The sheets or slides in the order the user sees them. The main part names them and a second one says where each is.</summary>
    private static List<(string Name, string Path)> Listed(Source from, string main, string element)
    {
        string folder = main[..(main.LastIndexOf('/') + 1)];
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var xml = from.Open($"{folder}_rels/{main[folder.Length..]}.rels"))
            while (xml is not null && xml.Read())
                if (xml is { NodeType: XmlNodeType.Element, LocalName: "Relationship" } && xml.GetAttribute("Id") is { } id && xml.GetAttribute("Target") is { } target)
                    places[id] = target.StartsWith('/') ? target[1..] : folder + target;
        var found = new List<(string, string)>();
        using (var xml = from.Open(main))
            while (xml is not null && xml.Read())
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == element && xml.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships") is { } id && places.TryGetValue(id, out string? path))
                    found.Add((xml.GetAttribute("name") ?? string.Empty, path));
        return found;
    }

    private static string TextOf(XmlReader xml)
    {
        if (xml.IsEmptyElement) return string.Empty;
        var text = new StringBuilder();
        int depth = xml.Depth;
        while (xml.Read() && xml.Depth > depth)
            if (xml.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA) text.Append(xml.Value);
        return text.ToString();
    }

    /// <summary>To the end of this element, so that the next reading goes on behind it.</summary>
    private static void Skip(XmlReader xml)
    {
        int depth = xml.Depth;
        while (xml.Read() && xml.Depth > depth) { }
    }

    private sealed class Source(ZipArchive zip, CancellationToken ct)
    {
        private long _left = MostXml;

        public bool Has(string name) => zip.GetEntry(name) is not null;

        public XmlReader? Open(string name)
        {
            ct.ThrowIfCancellationRequested();
            if (zip.GetEntry(name) is not { } entry) return null;
            // What the zip says about the size can be a lie, so it is counted.
            using var packed = entry.Open();
            var unpacked = new MemoryStream();
            var buffer = new byte[81_920];
            int read;
            while ((read = packed.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                if ((_left -= read) < 0) throw new InvalidDataException("too much XML");
                unpacked.Write(buffer, 0, read);
            }
            unpacked.Position = 0;
            return XmlReader.Create(unpacked, Safe);
        }
    }

    private sealed class Lines(int most)
    {
        private readonly StringBuilder _all = new(), _line = new();

        public bool IsFull => _all.Length + _line.Length > most;

        public void Add(string text) => _line.Append(text);

        public void Heading(string name)
        {
            EndLine();
            while (_all.Length > 0 && _all[^1] == '\n') _all.Length--;
            _all.Append(_all.Length > 0 ? "\n\n" : string.Empty).Append('[').Append(name.Trim()).Append("]\n");
        }

        /// <summary>Each cell begins where the one before it ended, so what a cell says is without the spaces around it.</summary>
        public void EndCell(int times = 1)
        {
            while (_line.Length > 0 && _line[^1] == ' ') _line.Length--;
            string cell = LastCell();
            _line.Append('\t');
            for (int i = 1; i < times; i++) _line.Append(cell).Append('\t');
        }

        private string LastCell()
        {
            int at = _line.Length;
            while (at > 0 && _line[at - 1] != '\t') at--;
            return _line.ToString(at, _line.Length - at);
        }

        /// <param name="number">A row with nothing but its number in it is left out.</param>
        public void EndRow(string? number = null)
        {
            if (number is not null && _line.ToString().Trim() == number) _line.Clear();
            else EndLine();
        }

        public void EndLine()
        {
            string line = _line.ToString().TrimEnd();
            _line.Clear();
            // Two empty lines say no more than one.
            if (line.Length > 0 || (_all.Length > 0 && !_all.ToString(Math.Max(0, _all.Length - 2), Math.Min(2, _all.Length)).EndsWith("\n\n", StringComparison.Ordinal))) _all.Append(line).Append('\n');
        }

        public override string ToString()
        {
            EndLine();
            return _all.ToString().Trim();
        }
    }
}
