using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class FreeRotationTests
{
    [Fact]
    public async Task Page_content_turns_clockwise_by_any_angle_and_stays_on_the_page()
    {
        using var host = new TestHost();
        var ops = host.Get<IPageOperations>();
        var objects = host.Get<IObjectEditService>();
        var pdf = SamplePdfFactory.Text(2);
        async Task<PdfRect> FirstText(byte[] bytes, int page) =>
            (await objects.GetObjectsAsync(bytes, page)).First(o => o.Kind == PageObjectKind.Text).Bounds;

        var before = await FirstText(pdf, 0);
        var turned = await ops.RotateContentAsync(pdf, new[] { 0 }, 180, fitToPage: false);
        var after = await FirstText(turned, 0);
        var page = (await host.Get<IPdfRenderer>().ProbeAsync(turned)).PageCount;
        Assert.Equal(2, page);
        // obrót o 180° wokół środka A4: lewa krawędź ↔ prawa, dół ↔ góra
        Assert.InRange(after.Right, 595 - before.Left - 2, 595 - before.Left + 2);
        Assert.InRange(after.Top, 842 - before.Bottom - 2, 842 - before.Bottom + 2);
        Assert.Equal(await FirstText(pdf, 1), await FirstText(turned, 1));

        var tilted = await ops.RotateContentAsync(pdf, new[] { 0 }, 15, fitToPage: true);
        var box = await FirstText(tilted, 0);
        Assert.True(box.Left >= 0 && box.Bottom >= 0 && box.Right <= 596 && box.Top <= 843, box.ToString());
        Assert.True(box.Height > before.Height + 5, "tekst powinien być przechylony");
    }
}
