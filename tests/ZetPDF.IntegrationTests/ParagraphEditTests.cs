using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class ParagraphEditTests
{
    [Fact]
    public async Task Paragraph_is_read_as_one_block_and_rewrapped_within_its_width()
    {
        using var host = new TestHost();
        var text = host.Get<ITextEditService>();
        var style = new TextStyle { FontFamily = "Arial", FontSize = 11, Color = PdfColor.Black };
        var pdf = SamplePdfFactory.Text(1);
        pdf = await text.AddTextAsync(pdf, 0, new PdfPoint(60, 400),
            "Zamawiający zobowiązuje się zapłacić wynagrodzenie w terminie czternastu dni od dnia doręczenia prawidłowo wystawionej faktury na rachunek wskazany przez wykonawcę w umowie.", style, maxWidth: 260);

        var paragraph = (await text.GetTextParagraphsAsync(pdf, 0)).Single(p => p.Text.StartsWith("Zamawiający", StringComparison.Ordinal));
        Assert.EndsWith("w umowie.", paragraph.Text);
        Assert.InRange(paragraph.Bounds.Width, 150, 265);
        Assert.True(paragraph.Bounds.Height > 30, "kilka linii");

        var longer = paragraph.Text.Replace("czternastu", "dwudziestu jeden") + " Po tym terminie naliczane są odsetki ustawowe za opóźnienie.";
        Assert.True(await text.CanRemoveTextBlockAsync(pdf, 0, paragraph.Id));
        var edited = await text.ReplaceTextBlockAsync(pdf, 0, paragraph.Id, longer, style);

        var after = (await text.GetTextParagraphsAsync(edited, 0)).Single(p => p.Text.StartsWith("Zamawiający", StringComparison.Ordinal));
        Assert.Equal(longer, after.Text);
        Assert.True(after.Bounds.Width <= paragraph.Bounds.Width * 1.03, $"{after.Bounds.Width} > {paragraph.Bounds.Width}");
        Assert.True(after.Bounds.Height > paragraph.Bounds.Height + 8);
        Assert.InRange(after.Bounds.Top, paragraph.Bounds.Top - 1.5, paragraph.Bounds.Top + 1.5);
        Assert.DoesNotContain("czternastu", string.Join(" ", (await text.GetTextBlocksAsync(edited, 0)).Select(b => b.Text)));
    }
}
