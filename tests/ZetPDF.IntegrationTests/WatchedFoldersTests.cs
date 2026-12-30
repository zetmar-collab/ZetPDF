using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security;
using ZetPDF.Security.Actions;
using ZetPDF.Security.Watching;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class WatchedFoldersTests
{
    private static async Task<(TestHost Host, FolderWatchService Watch, WatchedFolder Folder)> CreateAsync(bool includeExisting = true, Action<string>? before = null)
    {
        var host = new TestHost();
        host.Get<ILocalizationService>().RegisterResources(SecurityModule.Strings);
        await host.Get<IActionWizard>().SaveActionAsync(new ActionDefinition
        {
            Id = "user.meta", Name = "Tytuł", Steps = new[] { ActionWizard.Step(ActionStepTypes.Metadata, new MetadataStepOptions { Subject = "z folderu" }) },
        });
        var folder = new WatchedFolder { Folder = Path.Combine(host.Home, "skany żółte"), OutputFolder = Path.Combine(host.Home, "gotowe"), ActionId = "user.meta", Suffix = "_ok" };
        Directory.CreateDirectory(folder.Folder);
        before?.Invoke(folder.Folder);
        var watch = host.Get<FolderWatchService>();
        watch.Save(new[] { folder }, folder, includeExisting);
        return (host, watch, folder);
    }

    private static async Task Scan(FolderWatchService w, int times = 2) { for (int i = 0; i < times; i++) await w.ScanAsync(default); }

    [Fact]
    public async Task New_file_is_processed_once_after_it_stops_changing()
    {
        var (host, watch, folder) = await CreateAsync();
        using var _ = host;
        var file = Path.Combine(folder.Folder, "umowa.pdf");
        await File.WriteAllBytesAsync(file, SamplePdfFactory.Text(1));
        await Scan(watch, 1);
        Assert.Empty(watch.Items); // dopiero pierwszy przegląd: plik może się jeszcze zapisywać
        using (File.Open(file, FileMode.Open, FileAccess.Write, FileShare.Read)) await Scan(watch, 2);
        Assert.Empty(watch.Items); // inny program trzyma plik
        await Scan(watch, 4);
        var item = Assert.Single(watch.Items);
        Assert.Equal(WatchState.Done, item.State);
        Assert.Equal(Path.Combine(folder.OutputFolder, "umowa_ok.pdf"), item.Output);
        Assert.Single(Directory.GetFiles(folder.OutputFolder));
        Assert.True(File.Exists(file));
        Assert.DoesNotContain("umowa", await File.ReadAllTextAsync(Path.Combine(host.Get<IAppPaths>().LocalDataDirectory, "watched.json")));
    }

    [Fact]
    public async Task Existing_files_are_skipped_unless_requested_and_overwritten_file_is_processed_again()
    {
        var (host, watch, folder) = await CreateAsync(includeExisting: false, before: d => File.WriteAllBytes(Path.Combine(d, "stary.pdf"), SamplePdfFactory.Text(1)));
        using var _ = host;
        await Scan(watch, 3);
        Assert.Empty(watch.Items);
        await File.WriteAllBytesAsync(Path.Combine(folder.Folder, "stary.pdf"), SamplePdfFactory.Text(2));
        await Scan(watch, 3);
        Assert.Single(watch.Items);
    }

    [Fact]
    public async Task Broken_file_is_reported_once_and_does_not_stop_the_next_one()
    {
        var (host, watch, folder) = await CreateAsync();
        using var _ = host;
        await File.WriteAllBytesAsync(Path.Combine(folder.Folder, "a.pdf"), SamplePdfFactory.NotAPdf());
        await File.WriteAllBytesAsync(Path.Combine(folder.Folder, "b.pdf"), SamplePdfFactory.Text(1));
        await Scan(watch, 5);
        Assert.Equal(new[] { WatchState.Failed, WatchState.Done }, watch.Items.Select(i => i.State));
        Assert.NotEmpty(watch.Items[0].Note!);
    }

    [Fact]
    public async Task Loops_and_interactive_actions_are_rejected()
    {
        var (host, watch, a) = await CreateAsync();
        using var _ = host;
        var action = (await host.Get<IActionWizard>().GetActionsAsync()).Single(x => x.Id == "user.meta");
        Assert.Null(FolderWatchService.Validate(a, watch.Folders, action));
        Assert.Equal("Security.Watch.Error.Loop", FolderWatchService.Validate(a with { OutputFolder = a.Folder + "\\" }, watch.Folders, action));
        Directory.CreateDirectory(a.OutputFolder);
        var back = new WatchedFolder { Folder = a.OutputFolder, OutputFolder = a.Folder.ToUpperInvariant() };
        Assert.Equal("Security.Watch.Error.Loop", FolderWatchService.Validate(back, watch.Folders, action));
        var secret = action with { Steps = new[] { ActionWizard.Step(ActionStepTypes.Encrypt, new EncryptStepOptions()) } };
        Assert.Equal("Security.Watch.Error.Interactive", FolderWatchService.Validate(a, watch.Folders, secret));
    }

    [Fact]
    public async Task Second_copy_of_the_program_leaves_folders_to_the_first()
    {
        var (host, watch, folder) = await CreateAsync();
        using var _ = host;
        await File.WriteAllBytesAsync(Path.Combine(folder.Folder, "x.pdf"), SamplePdfFactory.Text(1));
        await Scan(watch, 1);
        using var other = new FolderWatchService(host.Get<ISettingsService>(), host.Get<IActionWizard>(), host.Get<ILocalizationService>(), host.Get<IAppPaths>(), new Core.Services.BackgroundWork(), TimeSpan.FromSeconds(1));
        await Scan(other, 3);
        Assert.Empty(other.Items);
        await Scan(watch, 1);
        Assert.Single(watch.Items);
    }
}
