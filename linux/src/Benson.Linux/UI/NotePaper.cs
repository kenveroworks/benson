using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Skia.Helpers;
using Benson.Core.State;
using SkiaSharp;

namespace Benson.Linux.UI;

/// <summary>The notes as a PDF. The text in it is text: it can be searched and copied. Points are its unit.</summary>
internal static class NotePaper
{
    private static readonly bool IsMetric = System.Globalization.RegionInfo.CurrentRegion.IsMetric;
    private static readonly Size Paper = IsMetric ? new(595, 842) : new(612, 792);
    private const double Side = 54, Top = 57, Indent = 14;

    private readonly record struct Row(TextLine Line, double X, double Y);

    /// <summary>One page of it.</summary>
    private sealed class Sheet(IReadOnlyList<Row> rows) : Control
    {
        public override void Render(DrawingContext context)
        {
            foreach (var row in rows) row.Line.Draw(context, new Point(row.X, row.Y));
        }
    }

    public static async Task<bool> PrintAsync(NoteCard card, string path)
    {
        var sheets = LayOut(card);
        // Whole or not at all: a file that breaks off is worse than none.
        using var memory = new MemoryStream();
        using (var document = SKDocument.CreatePdf(memory, new SKDocumentPdfMetadata { Title = card.Title, Creation = card.MadeAt.LocalDateTime }))
        {
            foreach (var rows in sheets)
            {
                var sheet = new Sheet(rows) { Width = Paper.Width, Height = Paper.Height };
                sheet.Measure(Paper);
                sheet.Arrange(new Rect(Paper));
                await DrawingContextHelper.RenderAsync(document.BeginPage((float)Paper.Width, (float)Paper.Height), sheet, new Rect(Paper), new Vector(96, 96));
                document.EndPage();
            }
            document.Close();
        }
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        memory.Position = 0;
        await memory.CopyToAsync(file);
        return true;
    }

    private static List<List<Row>> LayOut(NoteCard card)
    {
        List<List<Row>> sheets = [[]];
        double y = Top, end = Paper.Height - Top;
        NotePart? before = null;
        foreach (var part in card.Page())
        {
            var (size, weight, colour, room) = part.Kind switch
            {
                NotePartKind.Title => (20.0, FontWeight.SemiBold, "#FF15161A", 0.0),
                NotePartKind.Head => (10.0, before?.Kind == NotePartKind.Title ? FontWeight.Normal : FontWeight.SemiBold, "#FF6B6F7A", before?.Kind == NotePartKind.Title ? 3.0 : 16.0),
                _ => (11.0, FontWeight.Normal, "#FF15161A", before?.Kind == NotePartKind.Head ? 4.0 : before?.Kind == part.Kind && part.Kind == NotePartKind.Point ? 3.0 : 6.0)
            };
            double x = part.Kind == NotePartKind.Point ? Side + Indent : Side;
            var brush = UiKit.Hex(colour);
            TextLayout Text(string words) => new(words, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush, textWrapping: TextWrapping.Wrap, maxWidth: Paper.Width - Side - x, lineHeight: size * 1.45);
            var lines = Text(part.Text).TextLines;
            y += room;
            // A heading stays with what stands under it.
            if (y + lines[0].Height * (part.Kind == NotePartKind.Head ? 3 : 1) > end) Turn();
            if (part.Kind == NotePartKind.Point) sheets[^1].Add(new(Text("\u2022").TextLines[0], Side + 2, y));
            foreach (var line in lines)
            {
                if (y + line.Height > end) Turn();
                sheets[^1].Add(new(line, x, y));
                y += line.Height;
            }
            before = part;
        }
        return sheets;

        void Turn()
        {
            sheets.Add([]);
            y = Top;
        }
    }
}
