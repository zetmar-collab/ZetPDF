using ZetPDF.App.Dialogs;
using ZetPDF.App.Shell;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Services;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class VersionHistoryTests
{
    private static async Task<IReadOnlyList<DocumentVersion>> Wait(VersionHistory h, string path, int count)
    {
        await Sta.WaitFor(() => h.List(path).Count >= count, 20000, "versions");
        return h.List(path);
    }

    private static DelegateDocumentCommand Change(string key, byte[] result, DocumentChangeKind kind) => new(key, (_, _, _) => Task.FromResult(result), kind);

    [Fact]
    public async Task State_before_first_change_and_before_important_operations_is_kept_and_can_be_restored()
    {
        using var host = new TestHost();
        var original = SamplePdfFactory.Text(2);
        var path = TestPaths.WriteSample(original);
        var history = host.Get<VersionHistory>();
        var s = (await host.Documents.OpenAsync(path))!;
        var second = SamplePdfFactory.Text(3);
        await s.ExecuteAsync(Change("A", second, DocumentChangeKind.Annotations));      // pierwsza zmiana po otwarciu
        await Wait(history, path, 1);
        await s.ExecuteAsync(Change("B", SamplePdfFactory.Text(4), DocumentChangeKind.Annotations)); // zwykła zmiana: bez wersji
        await s.ExecuteAsync(Change("C", SamplePdfFactory.Text(1), DocumentChangeKind.PageStructure));
        var versions = await Wait(history, path, 2);
        Assert.Equal(new[] { "C", "A" }, versions.Select(v => v.ReasonKey));
        Assert.Equal(original, history.Read(versions[1]));

        Assert.True(await ShellCommands.RestoreVersionAsync(s, versions[1], history.Read(versions[1]), () => throw new InvalidOperationException("Zwykła wersja: bez pytania.")));
        Assert.Equal(original, s.Current.GetSharedBytes());
        await s.History.UndoAsync();
        Assert.NotEqual(original, s.Current.GetSharedBytes());
        Assert.Equal(original, File.ReadAllBytes(path)); // plik bez zapisu się nie zmienia
    }

    [Fact]
    public async Task Versions_are_encrypted_limited_and_deletable()
    {
        using var host = new TestHost();
        var history = host.Get<VersionHistory>();
        var path = Path.Combine(host.Home, "tajne.pdf");
        history.Settings = new VersionHistorySettings { MaxPerDocument = 3 };
        for (int i = 1; i <= 5; i++) await history.Record(path, SamplePdfFactory.Text(i), "K" + i);
        Assert.Equal(new[] { "K5", "K4", "K3" }, history.List(path).Select(v => v.ReasonKey));
        var files = Directory.GetFiles(host.Home, "*.version", SearchOption.AllDirectories);
        Assert.Equal(3, files.Length);
        Assert.All(files, f => Assert.DoesNotContain("%PDF", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f))));
        Assert.DoesNotContain(files, f => f.Contains("tajne"));

        await history.Record(path, SamplePdfFactory.Text(5), "duplikat"); // ten sam stan nie tworzy nowej wersji
        Assert.Equal(3, history.List(path).Count);
        history.Delete(path);
        Assert.Empty(history.List(path));
        history.Settings = new VersionHistorySettings { Enabled = false };
        await history.Record(path, SamplePdfFactory.Text(1), "x");
        Assert.Empty(history.List(path));
    }

    [Fact]
    public async Task Purge_offer_waits_for_pending_versions_and_deletes_only_after_consent()
    {
        using var host = new TestHost();
        var history = host.Get<VersionHistory>();
        var path = Path.Combine(host.Home, "umowa.pdf");
        var pending = history.Record(path, SamplePdfFactory.Text(2), "przed redakcją"); // zapis w tle jeszcze trwa

        int asked = 0;
        await history.OfferPurgeAsync(path, count => { asked = count; return false; });
        Assert.Equal(1, asked);
        Assert.Single(history.List(path));

        await history.OfferPurgeAsync(path, _ => true);
        Assert.Empty(history.List(path));
        await history.OfferPurgeAsync(path, _ => throw new InvalidOperationException("nie ma o co pytać"));
        await pending;
    }

    [Fact]
    public async Task Disk_limit_removes_the_oldest_versions_of_all_documents()
    {
        using var host = new TestHost();
        var history = host.Get<VersionHistory>();
        history.Settings = new VersionHistorySettings { MaxMegabytes = 1 };
        var rnd = new Random(1);
        for (int i = 0; i < 6; i++)
        {
            var data = new byte[300_000];
            rnd.NextBytes(data);
            await history.Record(Path.Combine(host.Home, $"d{i % 2}.pdf"), data, "K" + i);
        }
        Assert.True(history.UsedBytes <= 1024 * 1024, history.UsedBytes.ToString());
        Assert.Equal(new[] { "K5", "K3" }, history.List(Path.Combine(host.Home, "d1.pdf")).Select(v => v.ReasonKey));
        Assert.Equal(new[] { "K4" }, history.List(Path.Combine(host.Home, "d0.pdf")).Select(v => v.ReasonKey));
    }

    [Theory]
    [InlineData(DocumentPermissions.Print | DocumentPermissions.Annotate, false)]
    [InlineData(DocumentPermissions.ModifyContent, false)]
    [InlineData(DocumentPermissions.All, true)]
    public async Task Unprotected_copy_of_a_version_needs_rights_and_consent(DocumentPermissions permissions, bool allowed)
    {
        using var host = new TestHost();
        var enc = await host.Get<ISecurityService>().EncryptAsync(SamplePdfFactory.Text(1), new PdfEncryptionSettings(null, "właściciel-ą", PdfEncryptionMethod.Aes256, permissions));
        var s = (await host.Documents.OpenAsync(TestPaths.WriteSample(enc)))!;
        int asked = 0;
        var version = new DocumentVersion("", "", default, "", 0, "") { Permissions = DocumentPermissions.All, WasEncrypted = false };
        bool Copy(bool answer) => ShellCommands.AllowVersionCopy(s, version, () => { asked++; return answer; });
        if (!allowed)
        {
            Assert.Throws<DocumentPermissionException>(() => Copy(true));
            Assert.False(s.Can(ZetPDF.Editing.Profiles.ExportProfileService.PermissionFor(new ZetPDF.Editing.Profiles.ExportProfile()))); // ten sam wymóg dla profilu PDF
            Assert.Equal(0, asked);
            return;
        }
        Assert.False(Copy(false));
        Assert.True(Copy(true));
        Assert.Equal(2, asked);
        var open = (await host.Documents.OpenAsync(TestPaths.WriteSample(SamplePdfFactory.Text(1))))!;
        Assert.True(ShellCommands.AllowVersionCopy(open, version, () => throw new InvalidOperationException("Bez hasła nie ma o co pytać.")));
    }

    /// <summary>Historia należy do ścieżki: podmiana pliku na niechroniony nie może otworzyć wersji chronionego dokumentu.</summary>
    [Fact]
    public async Task Replacing_the_file_does_not_unlock_versions_of_the_protected_document()
    {
        using var host = new TestHost();
        var history = host.Get<VersionHistory>();
        var enc = await host.Get<ISecurityService>().EncryptAsync(SamplePdfFactory.Text(2),
            new PdfEncryptionSettings(null, "właściciel-ą", PdfEncryptionMethod.Aes256, DocumentPermissions.Print | DocumentPermissions.Annotate));
        var path = TestPaths.WriteSample(enc);
        var restricted = (await host.Documents.OpenAsync(path))!;
        await restricted.ExecuteAsync(new DelegateDocumentCommand("A", (_, _, _) => Task.FromResult(SamplePdfFactory.Text(3)), DocumentChangeKind.Annotations, DocumentPermissions.Annotate));
        var version = Assert.Single(await Wait(history, path, 1));
        Assert.True(version.WasEncrypted);

        var own = TestPaths.WriteSample(SamplePdfFactory.Text(1)); // sesja z pełnymi prawami, jak po podmianie pliku
        var open = (await host.Documents.OpenAsync(own))!;
        Assert.True(open.Can(DocumentPermissions.All));
        Assert.Throws<DocumentPermissionException>(() => ShellCommands.AllowVersionCopy(open, version, () => true));
        await Assert.ThrowsAsync<DocumentPermissionException>(() => ShellCommands.RestoreVersionAsync(open, version, history.Read(version), () => true));

        // Wpis bez zapisanych uprawnień (wydania 0.7.0 i 0.7.1): zawsze pytanie.
        int asked = 0;
        Assert.False(ShellCommands.AllowVersionCopy(open, version with { Permissions = null, WasEncrypted = null }, () => { asked++; return false; }));
        Assert.Equal(1, asked);

        // Przywrócenie takiego wpisu albo wersji z dokumentu z hasłem w dokumencie bez hasła też wymaga zgody.
        var before = open.Current.GetSharedBytes();
        foreach (var v in new[] { version with { Permissions = null, WasEncrypted = null }, version with { Permissions = DocumentPermissions.All, WasEncrypted = true } })
        {
            asked = 0;
            Assert.False(await ShellCommands.RestoreVersionAsync(open, v, history.Read(version), () => { asked++; return false; }));
            Assert.Equal(1, asked);
            Assert.Equal(before, open.Current.GetSharedBytes());
        }
        Assert.True(await ShellCommands.RestoreVersionAsync(open, version with { Permissions = null, WasEncrypted = null }, history.Read(version), () => true));
        Assert.Equal(history.Read(version), open.Current.GetSharedBytes());
    }

    [Fact]
    public void Window_lists_versions_and_tools_centre_pins_and_filters_files() => Sta.Run(async () =>
    {
        using var host = new TestHost(withShellFakes: true);
        var history = host.Get<VersionHistory>();
        var loc = host.Get<ILocalizationService>();
        loc.RegisterResources(ZetPDF.App.App.Strings);
        var path = Path.Combine(host.Home, "a.pdf");
        await history.Record(path, SamplePdfFactory.Text(2), "Shell.Undo.RestoreVersion");
        byte[]? restored = null;
        var w = new VersionHistoryWindow(loc, host.Dialogs, history, host.Get<IPdfRenderer>(), path, (_, b) => { restored = b; return Task.FromResult(true); }, _ => true);
        Sta.Layout((System.Windows.FrameworkElement)w.Content);
        w.Close();
        Assert.True(history.Settings.Enabled);

        var pdf = TestPaths.WriteSample(SamplePdfFactory.Text(1));
        var png = Path.Combine(host.Home, "x.png");
        File.WriteAllBytes(png, ExtraSamples.Png());
        var centre = new ToolsCenter(loc, host.Get<ISettingsService>(), (_, _) => Task.CompletedTask);
        Assert.Equal(12, ToolsCenter.Tools.Count);
        centre.TogglePin("Protect");
        Assert.Equal("Protect", centre.Order[0].Id);
        Assert.Equal("Protect", new ToolsCenter(loc, host.Get<ISettingsService>(), (_, _) => Task.CompletedTask).Order[0].Id);
        centre.TogglePin("Protect");
        Assert.Equal("Merge", centre.Order[0].Id);
        Assert.Equal(new[] { png }, ToolsCenter.Accepted(ToolsCenter.Tools.Single(t => t.Images), new[] { pdf, png }));
        Assert.Equal(new[] { pdf }, ToolsCenter.Accepted(ToolsCenter.Tools[0], new[] { pdf, png, "brak.pdf" }));
    });
}
