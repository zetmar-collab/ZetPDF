using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security;
using ZetPDF.Security.Actions;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class ScanActionsTests
{
    [Fact]
    public async Task Built_in_scan_action_recognizes_text_and_removes_blank_pages()
    {
        using var host = new TestHost();
        var pages = host.Get<IPageOperations>();
        var pdf = await pages.InsertBlankAsync(SamplePdfFactory.Scanned(), 1, 2, PdfSize.A4);
        var input = Path.Combine(host.Home, "skan żółty.pdf");
        await File.WriteAllBytesAsync(input, pdf);
        var wizard = host.Get<IActionWizard>();
        var action = (await wizard.GetActionsAsync()).Single(a => a.Id == ActionWizard.ScansId);
        var report = await wizard.RunAsync(action, new[] { input }, new ActionRunOptions { OutputDirectory = Path.Combine(host.Home, "wynik") });
        var file = Assert.Single(report.Files);
        Assert.True(file.Success, file.Error);
        Assert.Contains("2, 3", file.Warning);
        var output = await File.ReadAllBytesAsync(file.OutputPath!);
        Assert.Equal(1, Inspect.PageCount(output));
        Assert.Contains("jaźń", await Inspect.PdfiumText(output));
        Assert.Equal(pdf, await File.ReadAllBytesAsync(input));
    }

    [Fact]
    public async Task Document_with_only_blank_pages_is_not_emptied()
    {
        using var host = new TestHost();
        var blank = await host.Get<IPageOperations>().DeleteAsync(await host.Get<IPageOperations>().InsertBlankAsync(SamplePdfFactory.Text(1), 1, 2, PdfSize.A4), new[] { 0 });
        var input = Path.Combine(host.Home, "puste.pdf");
        await File.WriteAllBytesAsync(input, blank);
        var action = new ActionDefinition { Id = "x", Name = "x", Steps = new[] { ActionWizard.Step(ActionStepTypes.RemoveBlankPages, new RemoveBlankPagesStepOptions()) } };
        var report = await host.Get<IActionWizard>().RunAsync(action, new[] { input }, new ActionRunOptions { OutputDirectory = Path.Combine(host.Home, "wynik") });
        Assert.True(report.Files[0].Success, report.Files[0].Error);
        Assert.NotNull(report.Files[0].Warning);
        Assert.Equal(2, Inspect.PageCount(await File.ReadAllBytesAsync(report.Files[0].OutputPath!)));
    }
}
