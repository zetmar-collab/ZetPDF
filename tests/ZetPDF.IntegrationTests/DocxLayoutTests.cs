using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class DocxLayoutTests
{
    [Fact]
    public async Task Docx_keeps_the_table_and_the_two_text_columns()
    {
        using var host = new TestHost();
        var text = host.Get<ITextEditService>();
        var ops = host.Get<IPageOperations>();
        var style = new TextStyle { FontFamily = "Arial", FontSize = 10, Color = PdfColor.Black };
        var pdf = SamplePdfFactory.Text(1);
        // druga strona: pusta kopia pierwszej nie istnieje, więc treść dokładamy pod istniejącą próbką
        async Task Add(double x, double y, string s) => pdf = await text.AddTextAsync(pdf, 0, new PdfPoint(x, y), s, style);
        double top = 520;
        foreach (var row in new[] { new[] { "Towar", "Ilość", "Cena" }, new[] { "Śruby", "100", "12,50" }, new[] { "Nakrętki", "250", "8,00" } })
        {
            await Add(60, top, row[0]);
            await Add(250, top, row[1]);
            await Add(420, top, row[2]);
            top -= 16;
        }
        for (int i = 0; i < 5; i++)
        {
            await Add(60, 380 - i * 13, $"lewa kolumna wiersz numer {i + 1} tekstu");
            await Add(320, 380 - i * 13, $"prawa kolumna wiersz numer {i + 1} tekstu");
        }

        var path = Path.Combine(host.Home, "w.docx");
        await host.Get<IConversionService>().PdfToDocxAsync(pdf, path, new DocxExportOptions());

        using var word = WordprocessingDocument.Open(path, false);
        var body = word.MainDocumentPart!.Document.Body!;
        var table = Assert.Single(body.Elements<Table>());
        var cells = table.Elements<TableRow>().Select(r => r.Elements<TableCell>().Select(c => c.InnerText).ToArray()).ToList();
        Assert.Equal(3, cells.Count);
        Assert.Equal(new[] { "Śruby", "100", "12,50" }, cells[1]);
        Assert.Contains(body.Descendants<Columns>(), c => c.ColumnCount?.Value == 2);
        var all = body.InnerText;
        Assert.True(all.IndexOf("lewa kolumna wiersz numer 5", StringComparison.Ordinal) < all.IndexOf("prawa kolumna wiersz numer 1", StringComparison.Ordinal), all);
        Assert.Empty(new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(word));
    }
}
