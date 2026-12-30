using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Pages.Engine;
using ZetPDF.Pages.Optimizer;
using ZetPDF.Rendering;
using ZetPDF.TestData;

namespace ZetPDF.Pages.Tests;

public class CompressAndScanTests
{
    private static readonly PdfiumRenderer Renderer = new();
    private static byte[] Photo { get; } = Pdf.WithImage(1600, 1600, noise: true);

    // ------------------------------------------------------------------ kompresja do rozmiaru

    [Fact]
    public async Task Compression_reaches_the_target_with_the_best_quality_that_fits()
    {
        var service = new OptimizerService(Renderer);
        var easy = await service.CompressToSizeAsync(Photo, 1_000_000);
        var hard = await service.CompressToSizeAsync(Photo, 150_000);
        foreach (var (r, target) in new[] { (easy, 1_000_000L), (hard, 150_000L) })
        {
            Assert.True(r.TargetReached, $"{r.SizeAfter} > {target}");
            Assert.True(r.SizeAfter <= target);
            Assert.Equal(r.Pdf.LongLength, r.SizeAfter);
            Assert.Contains("Czerwony tekst", Pdf.Text(r.Pdf, 0));
        }
        Assert.True(easy.JpegQuality > hard.JpegQuality, $"{easy.JpegQuality} / {hard.JpegQuality}");
        Assert.True(easy.SizeAfter > hard.SizeAfter);
        Assert.False(easy.ExcessiveLoss);
    }

    [Fact]
    public async Task Compression_reports_an_unreachable_target_and_excessive_loss()
    {
        var r = await new OptimizerService(Renderer).CompressToSizeAsync(Photo, 1_000);
        Assert.False(r.TargetReached);
        Assert.True(r.ExcessiveLoss);
        Assert.True(r.SizeAfter < Photo.LongLength);
    }

    [Fact]
    public async Task Document_that_already_fits_is_left_unchanged()
    {
        var pdf = SamplePdfFactory.Text(1);
        var r = await new OptimizerService(Renderer).CompressToSizeAsync(pdf, 5_000_000);
        Assert.Same(pdf, r.Pdf);
        Assert.True(r.TargetReached);
        Assert.False(r.ExcessiveLoss);
    }

    // ------------------------------------------------------------------ puste i powtórzone strony

    private static async Task<byte[]> Mixed()
    {
        // 0 tekst, 1 pusta, 2 tekst (inny), 3 kopia strony 0, 4 pusta
        var ops = new PageOperations();
        var pdf = await ops.InsertBlankAsync(SamplePdfFactory.Text(2), 1, 1, PdfSize.A4);
        pdf = await ops.DuplicateAsync(pdf, new[] { 0 });       // kopia zaraz po oryginale
        pdf = await ops.MoveAsync(pdf, new[] { 1 }, 4);
        return await ops.InsertBlankAsync(pdf, 4, 1, PdfSize.A4);
    }

    [Theory]
    [InlineData(PageScanTolerance.Low)]
    [InlineData(PageScanTolerance.Medium)]
    [InlineData(PageScanTolerance.High)]
    public async Task Blank_and_duplicate_pages_are_found(PageScanTolerance tolerance)
    {
        var r = await new PageInspector(Renderer).FindAsync(await Mixed(), new PageScanOptions { Tolerance = tolerance });
        Assert.Equal(new[] { 1, 4 }, r.Blank);
        Assert.Equal(new DuplicatePage(3, 0), Assert.Single(r.Duplicates));
    }

    [Fact]
    public async Task Page_with_white_text_or_a_single_word_is_not_blank()
    {
        var pdf = ExtraSamples.WithLiteralText(new[] { "Umowa" });
        foreach (var t in Enum.GetValues<PageScanTolerance>())
            Assert.Empty((await new PageInspector(Renderer).FindAsync(pdf, new PageScanOptions { Tolerance = t })).Blank);
    }

    [Fact]
    public async Task Dust_on_a_scanned_blank_page_is_tolerated_only_when_asked()
    {
        var pdf = Pdf.WithDust(dots: 12);
        Assert.Empty((await new PageInspector(Renderer).FindAsync(pdf, new PageScanOptions { Tolerance = PageScanTolerance.Low })).Blank);
        Assert.Equal(new[] { 0 }, (await new PageInspector(Renderer).FindAsync(pdf, new PageScanOptions { Tolerance = PageScanTolerance.Medium })).Blank);
    }

    [Fact]
    public async Task Same_paper_scanned_twice_is_a_duplicate_only_at_high_tolerance_and_different_scans_never()
    {
        var a = SamplePdfFactory.Scanned("Umowa najmu lokalu zawarta w Krakowie", 150);
        var b = SamplePdfFactory.Scanned("Zestawienie faktur za rok ubiegły i bieżący", 150);
        var shifted = Pdf.Shifted(a, 2.2, 1.4);
        async Task<PageScanResult> Find(byte[] x, byte[] y, PageScanTolerance t)
        {
            var pdf = await new PageOperations().MergeAsync(new[] { new MergeSource("a.pdf", Data: x), new MergeSource("b.pdf", Data: y) }, new MergeOptions());
            return await new PageInspector(Renderer).FindAsync(pdf, new PageScanOptions { Tolerance = t });
        }
        Assert.Empty((await Find(a, shifted, PageScanTolerance.Medium)).Duplicates);
        Assert.Single((await Find(a, shifted, PageScanTolerance.High)).Duplicates);
        foreach (var t in Enum.GetValues<PageScanTolerance>()) Assert.Empty((await Find(a, b, t)).Duplicates);
    }

    [Fact]
    public async Task Options_limit_what_is_searched()
    {
        var pdf = await Mixed();
        var inspector = new PageInspector(Renderer);
        Assert.Empty((await inspector.FindAsync(pdf, new PageScanOptions { FindBlank = false })).Blank);
        Assert.Empty((await inspector.FindAsync(pdf, new PageScanOptions { FindDuplicates = false })).Duplicates);
    }
}
