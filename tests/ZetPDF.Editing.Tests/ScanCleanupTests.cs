using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Utilities;
using ZetPDF.Editing.Scanning;
using ZetPDF.TestData;

namespace ZetPDF.Editing.Tests;

public class ScanCleanupTests
{
    private const string Line = "Protokół odbioru technicznego budynku mieszkalnego numer";

    /// <summary>Skan z tekstem, szarożółtym papierem, czarnym pasem po lewej i u góry; obrócony o podany kąt.</summary>
    private static async Task<byte[]> ScanAsync(double angle, int quarter)
    {
        PdfSharpEdit.EnsureInitialized();
        using var text = new PdfDocument();
        var page = text.AddPage();
        page.Width = XUnit.FromPoint(595); page.Height = XUnit.FromPoint(842);
        using (var g = XGraphics.FromPdfPage(page))
            for (int i = 0; i < 24; i++) g.DrawString(Line + " " + (i + 100), new XFont("Arial", 13), XBrushes.Black, 80, 110 + i * 27);
        using var doc = await TestEnv.Renderer.OpenAsync(PdfSharpEdit.Save(text));
        var b = Deskew.Rotate(await doc.RenderPageAsync(0, RenderRequest.ForDpi(200)), -angle);
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
            {
                int o = y * b.Stride + x * 4;
                double shade = 0.80 + 0.12 * x / b.Width;
                b.Bgra[o] = (byte)(b.Bgra[o] * shade * 0.9); b.Bgra[o + 1] = (byte)(b.Bgra[o + 1] * shade); b.Bgra[o + 2] = (byte)(b.Bgra[o + 2] * shade);
                if (x < 50 || y < 40) b.Bgra[o] = b.Bgra[o + 1] = b.Bgra[o + 2] = 12;
            }
        b = ScanImage.RotateQuarter(b, quarter);
        var png = Imaging.ImageCodec.EncodePng(Imaging.ImageCodec.ToBitmapSource(b, 200));
        using var scan = new PdfDocument();
        ConversionService.AddImagePage(scan, new Imaging.PreparedImage(png, b.Width, b.Height, 200, 200), new ImageToPdfOptions { PageSize = ImagePageSize.FitImage, Margin = 0 });
        return PdfSharpEdit.Save(scan);
    }

    private static int Gray(RenderedBitmap b, double fx, double fy)
    {
        int o = (int)(fy * (b.Height - 1)) * b.Stride + (int)(fx * (b.Width - 1)) * 4;
        return (b.Bgra[o] + b.Bgra[o + 1] + b.Bgra[o + 2]) / 3;
    }

    [Fact]
    public async Task Crooked_upside_down_scan_is_straightened_cleaned_and_recognized()
    {
        var pdf = await ScanAsync(2.4, 180);
        var r = await new ScanCleanupService(TestEnv.Renderer, TestEnv.Ocr()).CleanAsync(pdf, new ScanCleanupOptions());
        Assert.Equal(new[] { 0 }, r.CleanedPages);
        Assert.True(r.TextRecognized);
        Assert.True(r.Pdf.Length < pdf.Length);
        var text = await TestEnv.PdfiumText(r.Pdf);
        Assert.Contains("Protokół odbioru technicznego", text);
        Assert.True(text.IndexOf("100", StringComparison.Ordinal) < text.IndexOf("120", StringComparison.Ordinal));
        using var doc = await TestEnv.Renderer.OpenAsync(r.Pdf);
        var b = await doc.RenderPageAsync(0, RenderRequest.ForDpi(150));
        Assert.True(Math.Abs(Deskew.EstimateAngle(b)) < 0.4, "angle " + Deskew.EstimateAngle(b));
        foreach (var (x, y) in new[] { (0.005, 0.5), (0.5, 0.005), (0.95, 0.97), (0.06, 0.6) }) Assert.True(Gray(b, x, y) > 245, $"{x},{y}: {Gray(b, x, y)}");
    }

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    public async Task Sideways_scan_is_turned_and_page_keeps_its_paper_size(int quarter)
    {
        var r = await new ScanCleanupService(TestEnv.Renderer, TestEnv.Ocr()).CleanAsync(await ScanAsync(0, quarter), new ScanCleanupOptions { RecognizeText = false });
        using var doc = await TestEnv.Renderer.OpenAsync(r.Pdf);
        Assert.InRange(doc.Pages[0].DisplaySize.Width, 594.5, 595.5);
        var words = await TestEnv.Ocr().RecognizeBitmapAsync(await doc.RenderPageAsync(0, RenderRequest.ForDpi(200)), "pol");
        Assert.True(words.Count(w => w.Text == "budynku") > 15);
    }

    [Fact]
    public async Task Pages_with_real_text_are_left_alone()
    {
        var pdf = SamplePdfFactory.Text(2);
        var service = new ScanCleanupService(TestEnv.Renderer, TestEnv.Ocr());
        var r = await service.CleanAsync(pdf, new ScanCleanupOptions());
        Assert.Same(pdf, r.Pdf);
        Assert.Equal(new[] { 0, 1 }, r.SkippedPages);
        Assert.Null(await service.PreviewAsync(pdf, 0, new ScanCleanupOptions()));
    }

    [Fact]
    public async Task Earlier_ocr_layer_is_replaced_not_doubled()
    {
        var service = new ScanCleanupService(TestEnv.Renderer, TestEnv.Ocr());
        var once = (await service.CleanAsync(await ScanAsync(0, 0), new ScanCleanupOptions())).Pdf;
        var twice = await service.CleanAsync(once, new ScanCleanupOptions());
        Assert.Single(twice.CleanedPages);
        Assert.Equal(24, TestEnv.Squash(await TestEnv.PdfiumText(twice.Pdf)).Split("mieszkalnego").Length - 1);
    }

    [Fact]
    public void Thin_line_reaching_the_edge_survives_edge_removal()
    {
        int w = 1000, h = 1400;
        var data = new byte[w * h * 4];
        Array.Fill(data, (byte)255);
        for (int x = 0; x < w; x++) for (int y = 700; y < 703; y++) { int o = (y * w + x) * 4; data[o] = data[o + 1] = data[o + 2] = 0; }
        for (int y = 0; y < h; y++) for (int x = w - 30; x < w; x++) { int o = (y * w + x) * 4; data[o] = data[o + 1] = data[o + 2] = 0; }
        var r = ScanImage.RemoveEdges(new RenderedBitmap(w, h, w * 4, data, 1));
        Assert.Equal(0, r.Bgra[(701 * w + 3) * 4]);
        Assert.Equal(255, r.Bgra[(300 * w + w - 5) * 4]);
    }
}
