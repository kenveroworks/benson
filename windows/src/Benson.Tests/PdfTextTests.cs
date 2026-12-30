using Benson.Core.Brain;
using NUnit.Framework;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Benson.Tests;

[TestFixture]
public class PdfTextTests
{
    private static byte[] Pdf(params (string Text, double X, double Y)[][] pages)
    {
        var pdf = new PdfDocumentBuilder();
        var font = pdf.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var page in pages)
        {
            var at = pdf.AddPage(PageSize.A4);
            foreach (var (text, x, y) in page) at.AddText(text, 12, new PdfPoint(x, y), font);
        }
        return pdf.Build();
    }

    [Test]
    public void ATable_IsReadRowByRow_WithATabBetweenItsCells() =>
        Assert.That(PdfText.Read(Pdf(
            [("Invoice 17", 50, 760), ("Item", 50, 700), ("Price", 300, 700), ("Blue pens", 50, 684), ("3.50", 300, 684), ("Total", 50, 668), ("3.50", 300, 668)],
            [("Thank you", 50, 760)]), 10_000),
            Is.EqualTo("[Page 1]\nInvoice 17\n\nItem\tPrice\nBlue pens\t3.50\nTotal\t3.50\n\n[Page 2]\nThank you"));

    [Test]
    public void AColumnIsReadToItsEnd_BeforeTheOneNextToIt() =>
        Assert.That(PdfText.Read(Pdf([("The lease ends with", 50, 700), ("a notice of one month.", 50, 686), ("Pets are welcome", 320, 700), ("in the garden.", 320, 686)]), 10_000),
            Is.EqualTo("[Page 1]\nThe lease ends with\na notice of one month.\n\nPets are welcome\nin the garden."));

    [Test]
    public void ReadingStops_WhenThereIsEnough() =>
        Assert.That(PdfText.Read(Pdf([.. Enumerable.Range(1, 30).Select(i => new[] { ($"This is what page {i} says", 50.0, 700.0) })]), 100), Does.Contain("page 3").And.Not.Contain("page 9"));

    /// <summary>A contract is decided on its last page.</summary>
    [Test]
    public async Task ALongPdf_ShowsItsLastPageToo()
    {
        string path = Path.Combine(Path.GetTempPath(), $"benson-{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(path, Pdf([.. Enumerable.Range(1, 40).Select(i => new[] { ($"This is what page {i} says about the garden", 50.0, 700.0) })]));
            var read = await FileTools.ReadFileAsync(path, maxChars: 400);
            Assert.That(read.Text, Does.Contain("what page 1 says").And.Contain("what page 40 says").And.Not.Contain("what page 20 says"));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public async Task APdf_SaysWhatIsWrongWithIt()
    {
        Assert.That(PdfText.Read("no PDF at all"u8.ToArray(), 1000), Is.Null);
        Assert.That(PdfText.Read(Pdf([]), 1000), Is.Empty, "a page without a word is a picture");

        string path = Path.Combine(Path.GetTempPath(), $"benson-{Guid.NewGuid():N}.pdf");
        try
        {
            await File.WriteAllBytesAsync(path, Pdf([]));
            Assert.That((await FileTools.ReadFileAsync(path)).Text, Does.StartWith("That PDF has no text in it"));
            await File.WriteAllBytesAsync(path, Pdf([("Card 4532 0151 1283 0366", 50, 700)]));
            Assert.That((await FileTools.ReadFileAsync(path)).Text, Does.StartWith($"FILE {path} (document):\n[Page 1]\nCard").And.Not.Contain("0366"));
        }
        finally { File.Delete(path); }
    }

    private static readonly string Lease = string.Join('\n', Enumerable.Range(1, 60).Select(i => i switch
    {
        1 => "[Page 1]", 30 => "[Page 2]", 12 => "The rent is due on the first of the month.", 44 => "The tenant may keep a dog", 45 => "or other small pets in the flat.", _ => $"This is the rule with the number {i} for the tenant."
    }));

    [Test]
    public void OnlyThePlacesThatAQuestionIsAboutAreTold_WithThePageTheyAreOn()
    {
        string pets = TextSearch.Around(Lease, "is the tenant allowed pets", 400)!;
        Assert.That(pets, Does.StartWith("…\n[Page 2]\n…\n").And.Contain("The tenant may keep a dog\nor other small pets in the flat.\n").And.EndWith("…"));
        Assert.That(pets, Has.Length.LessThanOrEqualTo(400).And.Not.Contain("rent is due"));
        Assert.That(TextSearch.Around(Lease, "when is the rent due", 300), Does.Contain("[Page 1]").And.Contain("first of the month").And.Not.Contain("dog"));
        Assert.That(TextSearch.Around(Lease, "swimming pool", 300), Is.Null);
    }

    [Test]
    public void AParagraphInOneLongLine_IsNotToldWhole()
    {
        string text = string.Join(' ', Enumerable.Range(1, 900).Select(i => i == 700 ? "helicopter" : $"word{i}"));

        Assert.That(TextSearch.Around(text, "helicopter", 1500), Does.Contain("helicopter").And.Not.Contain("word12 ").And.Length.LessThan(2500));
    }
}
