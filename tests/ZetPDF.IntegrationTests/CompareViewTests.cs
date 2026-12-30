using System.Windows.Controls;
using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security.UI;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class CompareViewTests
{
    private static CompareChange Change(int i, int page, string a, string b) =>
        new(i, CompareChangeKind.Changed, page, page, a, b, new[] { new PdfRect(100, 100, 200, 120) }, new[] { new PdfRect(100, 100, 200, 120) });

    [Fact]
    public void Panes_scroll_together_and_filter_separates_text_from_graphics() => Sta.Run(async () =>
    {
        using var host = new TestHost(withShellFakes: true);
        var loc = host.Get<ILocalizationService>();
        loc.RegisterResources(ZetPDF.Security.SecurityModule.Strings);
        var renderer = host.Get<IPdfRenderer>();
        using var a = await renderer.OpenAsync(SamplePdfFactory.Text(4));
        using var b = await renderer.OpenAsync(SamplePdfFactory.Text(5));
        var result = new CompareResult("a", "b", 4, 5, new[] { (0, 0), (1, 1), (2, 3), (3, 4), (-1, 2) }, new[] { Change(0, 0, "x", "y"), Change(1, 3, "", ""), Change(2, 3, "z", "") });
        var w = new CompareWindow(loc, result, a, b, () => { }) { Width = 1000, Height = 600, ShowActivated = false, ShowInTaskbar = false, Left = -5000, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
        w.Show();
        try
        {
            var (left, right) = w.Panes;
            await Sta.WaitFor(() => left.ScrollableHeight > 100, 5000);
            await Task.Delay(300); // okno po pokazaniu przechodzi do pierwszej zmiany
            Assert.Equal(left.ExtentHeight, right.ExtentHeight, 1); // wstawiona strona ma po lewej pusty rząd
            left.ScrollToVerticalOffset(250);
            await Sta.WaitFor(() => Math.Abs(right.VerticalOffset - 250) < 1, 5000, "right 250");
            right.ScrollToVerticalOffset(400);
            await Sta.WaitFor(() => Math.Abs(left.VerticalOffset - 400) < 1, 5000, "left 400");

            Assert.Equal(3, w.ShownChanges.Count());
            w.Filter.SelectedIndex = 1;
            Assert.Equal(new[] { 0, 2 }, w.ShownChanges.Select(c => c.Index));
            w.Filter.SelectedIndex = 2;
            Assert.Equal(new[] { 1 }, w.ShownChanges.Select(c => c.Index));
            await Sta.WaitFor(() => left.VerticalOffset > 1000 && Math.Abs(left.VerticalOffset - right.VerticalOffset) < 1, 5000, "change"); // przejście do zmiany na 4. stronie
        }
        finally { w.Close(); }
    });

    [Fact]
    public async Task Report_is_exported_to_pdf_with_all_changes()
    {
        using var host = new TestHost();
        var changes = Enumerable.Range(0, 120).Select(i => Change(i, i % 3, "stary żółty tekst " + i, "nowy tekst " + new string('w', i))).ToList();
        var path = Path.Combine(host.Home, "Raport różnic.pdf");
        await host.Get<ICompareService>().ExportReportAsync(new CompareResult("umowa.pdf", "umowa 2.pdf", 3, 3, new[] { (0, 0) }, changes), path, CompareReportFormat.Pdf);
        var text = await host.Get<IConversionService>().PdfToTextAsync(File.ReadAllBytes(path), new TextExportOptions());
        Assert.Contains("umowa 2.pdf", text);
        Assert.Contains("stary żółty tekst 119", text);
        Assert.True(Inspect.PageCount(File.ReadAllBytes(path)) > 2);
    }
}
