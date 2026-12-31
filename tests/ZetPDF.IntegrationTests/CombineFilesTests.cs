using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class CombineFilesTests
{
    [Fact]
    public async Task Combine_keeps_bookmarks_and_form_fields_like_merge_does()
    {
        using var host = new TestHost();
        var files = new[] { TestPaths.WriteSample(SamplePdfFactory.WithBookmarks(2)), TestPaths.WriteSample(SamplePdfFactory.WithForm()) };

        var pdf = await host.Get<IConversionService>().CombineFilesAsync(files);

        Assert.NotEmpty(await host.Get<IFormService>().GetFieldsAsync(pdf));
        Assert.True(PdfSharpEdit.Read(pdf, d => d.Internals.Catalog.Elements.ContainsKey("/Outlines")));
    }
}
