using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Indexing;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

/// <summary>Polecenia indeksu z wstążki: informacja o tekście na dysku przy budowaniu i okno zarządzania.</summary>
public class IndexCommandsTests
{
    [Fact]
    public void Build_prompt_tells_about_text_on_disk_and_manage_opens_window() => Sta.Run(async () =>
    {
        using var host = new TestHost(withShellFakes: true, initializeModules: true);
        var loc = host.Get<ILocalizationService>();
        var registry = host.Get<ICommandRegistry>();
        var folder = Path.GetDirectoryName(TestPaths.WriteSample(SamplePdfFactory.Text(1)))!;
        host.Dialogs.FolderToSelect = folder;

        Assert.True(registry.TryExecute(CommandIds.Index.BuildFolder));
        var index = host.Get<FullTextIndex>();
        await Sta.WaitFor(() => File.Exists(index.IndexFileFor(folder)), what: "indeks");

        Assert.Contains(host.Dialogs.Questions, q => q.Contains(loc["Edit.Index.Privacy"], StringComparison.Ordinal) && q.Contains(folder, StringComparison.Ordinal));

        await Sta.WaitFor(() => registry.GetHandler(CommandIds.Index.Manage)!.CanExecute(null), what: "polecenie aktywne");
        Assert.True(registry.TryExecute(CommandIds.Index.Manage));
        await Sta.WaitFor(() => host.Dialogs.DialogsShown.Any(t => t.Name == "IndexManageWindow"), what: "okno zarządzania");
        Assert.Empty(host.Dialogs.Errors);
    });

    [Fact]
    public void Closing_program_while_folder_is_being_indexed_raises_no_unhandled_error() => Sta.Run(async () =>
    {
        var unhandled = new List<Exception>();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) => { unhandled.Add(e.Exception); e.Handled = true; };
        var folder = TestPaths.NewDirectory();
        for (int i = 0; i < 25; i++) File.WriteAllBytes(Path.Combine(folder, $"plik {i}.pdf"), SamplePdfFactory.Text(3));
        var host = new TestHost(withShellFakes: true, initializeModules: true);
        host.Dialogs.FolderToSelect = folder;
        Assert.True(host.Get<ICommandRegistry>().TryExecute(CommandIds.Index.BuildFolder));
        await Task.Delay(50); // budowanie trwa

        host.Dispose();

        await Task.Delay(3000);
        Assert.Empty(unhandled);
        Assert.Empty(host.Dialogs.Errors);
    });
}
