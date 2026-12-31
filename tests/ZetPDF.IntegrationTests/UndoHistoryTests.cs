using ZetPDF.App.Dialogs;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class UndoHistoryTests
{
    [Fact]
    public async Task History_lists_states_and_jumps_several_steps_at_once()
    {
        using var host = new TestHost();
        var session = (await host.Documents.OpenAsync(TestPaths.WriteSample(SamplePdfFactory.Text(1))))!;
        for (int i = 2; i <= 4; i++)
        {
            var bytes = SamplePdfFactory.Text(i);
            await session.ExecuteAsync(new DelegateDocumentCommand("K" + i, (_, _, _) => Task.FromResult(bytes), DocumentChangeKind.PageStructure));
        }
        int changes = 0;
        session.Changed += (_, _) => changes++;

        await session.History.JumpAsync(-2);
        Assert.Equal(1, changes);
        Assert.Equal(2, Pages(session));
        Assert.Equal(new[] { "K2" }, session.History.UndoDescriptionKeys);
        Assert.Equal(new[] { "K3", "K4" }, session.History.RedoDescriptionKeys);

        // lista od najnowszego stanu; Steps to liczba kroków od bieżącego
        var states = UndoHistoryWindow.States(session.History);
        Assert.Equal(new (int, string?)[] { (2, "K4"), (1, "K3"), (0, "K2"), (-1, null) }, states);

        await session.History.JumpAsync(10);
        Assert.Equal(4, Pages(session));
        await session.History.JumpAsync(-10);
        Assert.Equal(1, Pages(session));
        Assert.False(session.History.CanUndo);
    }

    private static int Pages(IPdfDocumentSession s) => UglyToad.PdfPig.PdfDocument.Open(s.Current.GetSharedBytes()).NumberOfPages;
}
