using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Ai;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class InvoiceBatchTests
{
    private sealed class Model : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/api/tags")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"models\":[{\"name\":\"m\"}]}") });
            // „gross” jest w dokumencie, „seller” model zmyślił, a numer wygląda jak formuła
            var reply = new JsonObject { ["gross"] = "Strona", ["seller"] = "=HYPERLINK(\"x\")" }.ToJsonString();
            var line = new JsonObject { ["message"] = new JsonObject { ["content"] = reply }, ["done"] = true }.ToJsonString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(line + "\n") });
        }
    }

    [Fact]
    public async Task Invoices_from_many_files_land_in_one_table_with_doubtful_values_marked()
    {
        using var host = new TestHost();
        var good = TestPaths.WriteSample(SamplePdfFactory.Text(2));
        var broken = TestPaths.WriteSample(SamplePdfFactory.NotAPdf());
        var (rows, cancelled) = await InvoiceBatch.ReadAsync(new AiService(new OllamaClient(new Model())), new AiSettings { Model = "m" },
            new[] { good, broken }, host.Get<ILocalizationService>());

        Assert.False(cancelled);
        Assert.Equal(2, rows.Count);
        Assert.Null(rows[0].Error);
        Assert.NotNull(rows[1].Error);
        Assert.Contains(rows[0].Fields, f => f.Key == "gross" && f.Found);
        Assert.Contains(rows[0].Fields, f => f.Key == "seller" && !f.Found);

        var labels = new InvoiceTableLabels("Plik", k => k, "Sprawdzić", "Strony", "Błąd", "Faktury");
        var csv = Path.Combine(host.Home, "f.csv");
        await InvoiceBatch.WriteAsync(rows, csv, labels);
        var lines = File.ReadAllLines(csv, Encoding.UTF8);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Plik;number;", lines[0]);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", lines[1]);
        Assert.Contains(";seller;1: gross;", lines[1]);

        var xlsx = Path.Combine(host.Home, "f.xlsx");
        await InvoiceBatch.WriteAsync(rows, xlsx, labels);
        using var doc = SpreadsheetDocument.Open(xlsx, false);
        var cells = doc.WorkbookPart!.WorksheetParts.Single().Worksheet.Descendants<Cell>().ToList();
        Assert.Empty(doc.WorkbookPart.WorksheetParts.Single().Worksheet.Descendants<CellFormula>());
        var seller = cells.Single(c => c.InnerText.StartsWith("=HYPERLINK", StringComparison.Ordinal));
        Assert.Equal(2u, seller.StyleIndex!.Value);
    }
}
