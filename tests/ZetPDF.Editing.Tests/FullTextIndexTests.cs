using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ZetPDF.Core.Documents;
using ZetPDF.Editing.Indexing;
using ZetPDF.TestData;

namespace ZetPDF.Editing.Tests;

public class FullTextIndexTests
{
    private static byte[] Pdf(params string[] pageTexts)
    {
        PdfSharpEdit.EnsureInitialized();
        using var doc = new PdfDocument();
        var font = new XFont("Arial", 12, XFontStyleEx.Regular, new XPdfFontOptions(PdfFontEncoding.Unicode));
        foreach (var t in pageTexts)
        {
            var page = doc.AddPage();
            using var g = XGraphics.FromPdfPage(page);
            g.DrawString(t, font, XBrushes.Black, new XPoint(56, 100));
        }
        return PdfSharpEdit.Save(doc);
    }

    private static (string Folder, FullTextIndex Index) Setup()
    {
        var root = TestPaths.NewDirectory();
        var folder = Path.Combine(root, "Próbny folder – zażółć");
        Directory.CreateDirectory(Path.Combine(folder, "podfolder"));
        File.WriteAllBytes(Path.Combine(folder, "raport roczny.pdf"), Pdf("Raport roczny", "Budżet na rok"));
        File.WriteAllBytes(Path.Combine(folder, "pangram ćma.pdf"), Pdf("Pierwsza strona", "Zażółć gęślą jaźń – drugi wiersz", "Koniec dokumentu"));
        File.WriteAllBytes(Path.Combine(folder, "umowa.pdf"), Pdf("Umowa najmu lokalu", "Strona druga umowy"));
        File.WriteAllBytes(Path.Combine(folder, "tajne.pdf"), SamplePdfFactory.EncryptedAes256());
        File.WriteAllBytes(Path.Combine(folder, "podfolder", "głęboko.pdf"), Pdf("Gęślą w podfolderze"));
        File.WriteAllBytes(Path.Combine(folder, "nie pdf.pdf"), SamplePdfFactory.NotAPdf());
        return (folder, new FullTextIndex(Path.Combine(root, "index")));
    }

    [Fact]
    public async Task Index_of_polish_folder_finds_word_with_diacritics_in_right_file_and_page()
    {
        var (folder, index) = Setup();
        var progress = new List<double?>();
        var result = await index.BuildAsync(folder, recursive: false, new SyncProgress(p => progress.Add(p.Fraction)));
        Assert.Equal(5, result.Index.Files.Count);
        Assert.Equal(new[] { "tajne.pdf" }, result.Encrypted);
        Assert.Equal(new[] { "nie pdf.pdf" }, result.Failed);
        Assert.Equal(1.0, progress[^1]);
        Assert.StartsWith(Path.Combine(Path.GetDirectoryName(index.IndexDirectory)!, "index"), index.IndexFileFor(folder));
        Assert.True(File.Exists(index.IndexFileFor(folder)));

        var loaded = index.Load(folder)!;
        var hit = Assert.Single(FullTextIndex.Search(loaded, "gęślą", new TextSearchOptionsEx()));
        Assert.Equal("pangram ćma.pdf", hit.DisplayName);
        Assert.Equal(Path.Combine(folder, "pangram ćma.pdf"), hit.Source);
        Assert.Equal(1, hit.PageIndex);
        Assert.Equal("gęślą", hit.Match);
        Assert.Contains("Zażółć gęślą jaźń", hit.Context);

        // bez rozróżniania wielkości liter; bez diakrytyków tylko na żądanie
        Assert.Single(FullTextIndex.Search(loaded, "GĘŚLĄ JAŹŃ", new TextSearchOptionsEx()));
        Assert.Empty(FullTextIndex.Search(loaded, "gesla", new TextSearchOptionsEx()));
        Assert.Single(FullTextIndex.Search(loaded, "gesla jazn", new TextSearchOptionsEx { IgnoreDiacritics = true }));
        Assert.Single(FullTextIndex.Search(loaded, "zazolc", new TextSearchOptionsEx { IgnoreDiacritics = true }));
        Assert.Empty(FullTextIndex.Search(loaded, "GĘŚLĄ", new TextSearchOptionsEx { MatchCase = true }));
        Assert.Empty(FullTextIndex.Search(loaded, "gęśl", new TextSearchOptionsEx { WholeWords = true }));
        Assert.Single(FullTextIndex.Search(loaded, "gęśl", new TextSearchOptionsEx()));
        Assert.Contains(index.ListIndexes(), i => i.Root == FullTextIndex.NormalizeFolder(folder) && !i.Recursive);

        // rekursywnie: także podfolder
        var rec = await index.BuildAsync(folder, recursive: true);
        Assert.Equal(6, rec.Index.Files.Count);
        Assert.Equal(2, FullTextIndex.Search(rec.Index, "gęślą", new TextSearchOptionsEx()).Count);
    }

    [Fact]
    public async Task Incremental_update_reuses_unchanged_files_and_reindexes_changed_and_removed()
    {
        var (folder, index) = Setup();
        await index.BuildAsync(folder, false);
        var again = await index.BuildAsync(folder, false);
        Assert.Equal(0, again.Indexed);
        Assert.Equal(5, again.Reused);

        var umowa = Path.Combine(folder, "umowa.pdf");
        File.WriteAllBytes(umowa, Pdf("Aneks do umowy – nowa treść"));
        File.SetLastWriteTimeUtc(umowa, DateTime.UtcNow.AddMinutes(5));
        File.Delete(Path.Combine(folder, "raport roczny.pdf"));
        var third = await index.BuildAsync(folder, false);
        Assert.Equal(1, third.Indexed);
        Assert.Equal(3, third.Reused);
        Assert.Equal(1, third.Removed);
        Assert.Single(FullTextIndex.Search(third.Index, "aneks", new TextSearchOptionsEx()));
        Assert.Empty(FullTextIndex.Search(third.Index, "najmu", new TextSearchOptionsEx()));
    }

    [Fact]
    public async Task Cancelled_build_keeps_partial_index_and_corrupt_index_file_is_ignored()
    {
        var (folder, index) = Setup();
        using var cts = new CancellationTokenSource();
        int n = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => index.BuildAsync(folder, false, new SyncProgress(_ => { if (++n == 3) cts.Cancel(); }), cts.Token));
        var partial = index.Load(folder);
        Assert.NotNull(partial);
        Assert.InRange(partial!.Files.Count, 1, 4);
        File.WriteAllBytes(index.IndexFileFor(folder), new byte[] { 1, 2, 3 });
        Assert.Null(index.Load(folder));
        var rebuilt = await index.BuildAsync(folder, false);
        Assert.Equal(5, rebuilt.Indexed);
    }

    [Theory]
    [InlineData(-1, 0L)]                 // ujemna liczba plików
    [InlineData(int.MaxValue, 0L)]       // ogromna liczba plików (bez danych)
    [InlineData(1, long.MaxValue)]       // nieprawidłowa data
    public async Task Index_file_with_valid_gzip_but_corrupt_values_is_ignored(int count, long builtTicks)
    {
        var (folder, index) = Setup();
        await index.BuildAsync(folder, false);
        using (var fs = File.Create(index.IndexFileFor(folder)))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        using (var w = new BinaryWriter(gz, System.Text.Encoding.UTF8))
        {
            w.Write("ZIDX"); w.Write(1); w.Write(FullTextIndex.NormalizeFolder(folder)); w.Write(false); w.Write(builtTicks); w.Write(count);
            w.Write("a.pdf"); w.Write(1L); w.Write(1L); w.Write((byte)0); w.Write(""); w.Write(int.MaxValue);
        }
        Assert.Null(index.Load(folder));
        Assert.DoesNotContain(index.ListIndexes(), i => i.Root == FullTextIndex.NormalizeFolder(folder) && builtTicks == long.MaxValue);
        var rebuilt = await index.BuildAsync(folder, false);
        Assert.Equal(5, rebuilt.Indexed);
        Assert.NotNull(index.Load(folder));
    }

    [Fact]
    public void Csv_export_quotes_fields_and_neutralizes_formulas()
    {
        Assert.Equal("\"'=SUM(A1:A2)\"", FullTextIndex.CsvField("=SUM(A1:A2)"));
        Assert.Equal("\"'+48 123\"", FullTextIndex.CsvField("+48 123"));
        Assert.Equal("\"'-1\"", FullTextIndex.CsvField("-1"));
        Assert.Equal("\"'@cmd\"", FullTextIndex.CsvField("@cmd"));
        Assert.Equal("\"'\tx\"", FullTextIndex.CsvField("\tx"));
        Assert.Equal("\"'\rx\"", FullTextIndex.CsvField("\rx"));
        Assert.Equal("\"a \"\"b\"\" c\"", FullTextIndex.CsvField("a \"b\" c"));
        Assert.Equal("\"zażółć\"", FullTextIndex.CsvField("zażółć"));
        var hits = new[] { new FullTextHit(@"C:\x\=evil.pdf", "=evil.pdf", 0, 0, 3, 0, "", "=1+1", " tekst") };
        var csv = FullTextIndex.ToCsv(hits, new[] { "Plik", "Ścieżka", "Strona", "Kontekst" }, ";");
        var lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("\"Plik\";\"Ścieżka\";\"Strona\";\"Kontekst\"", lines[0]);
        Assert.Equal("\"'=evil.pdf\";\"C:\\x\\=evil.pdf\";\"1\";\"'=1+1 tekst\"", lines[1]);
    }

    [Fact]
    public void Text_folding_keeps_length_and_maps_polish_letters()
    {
        Assert.Equal("zazolc gesla jazn", TextFolding.Fold("Zażółć gęślą jaźń", true, true));
        Assert.Equal("zażółć", TextFolding.Fold("ZAŻÓŁĆ", true, false));
        Assert.Equal("Lodz", TextFolding.Fold("Łódź", false, true));
        Assert.Equal(new[] { 4, 20 }, FullTextIndex.FindAll("Ala gęślą ma kota.\r\nGĘŚLĄ", "gęślą", new TextSearchOptionsEx()));
    }

    [Fact]
    public async Task Search_in_open_documents_and_hit_rectangles_from_pdfium_text()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Core.Services.CoreServiceCollectionExtensions.AddZetPdfCore(services, new Core.Services.AppPaths(TestPaths.NewDirectory()));
        new Rendering.RenderingModule().ConfigureServices(services);
        new EditingModule().ConfigureServices(services);
        using var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var docs = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Core.Contracts.IDocumentManager>(sp);
        var a = await docs.CreateNewAsync(Pdf("Pierwszy gęślą", "Drugi GĘŚLĄ i gęślą"), "a.pdf");
        var b = await docs.CreateNewAsync(Pdf("Nic tu nie ma", "Ostatnia gęślą"), "b.pdf");
        docs.ActiveDocument = a;
        var index = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<FullTextIndex>(sp);
        Assert.EndsWith("index", index.IndexDirectory);
        var controller = new Ui.Indexing.IndexController(new Ui.EditingContext(sp), index);
        var (all, skipped) = await controller.SearchAsync(Ui.Indexing.SearchScope.OpenDocuments, null, "gęślą", new TextSearchOptionsEx(), CancellationToken.None);
        Assert.Equal(0, skipped);
        Assert.Equal(4, all.Count);
        Assert.Equal(new[] { "a.pdf", "a.pdf", "a.pdf", "b.pdf" }, all.Select(h => h.DisplayName));
        var second = all[2];
        Assert.Equal(1, second.PageIndex);
        Assert.Equal(1, second.OccurrenceOnPage);
        var (current, _) = await controller.SearchAsync(Ui.Indexing.SearchScope.CurrentDocument, null, "gęślą", new TextSearchOptionsEx(), CancellationToken.None);
        Assert.Equal(3, current.Count);

        using var doc = await TestEnv.Renderer.OpenAsync(a.Current.GetBytes());
        var text = await doc.GetPageTextAsync(1);
        var first = Ui.Indexing.IndexController.HitRects(text, "gęślą", new TextSearchOptionsEx(), 0);
        var other = Ui.Indexing.IndexController.HitRects(text, "gęślą", new TextSearchOptionsEx(), 1);
        var r1 = Assert.Single(first);
        var r2 = Assert.Single(other);
        Assert.True(r2.Left > r1.Right, $"{r1} {r2}");
        Assert.InRange(r1.Width, 15, 60);
    }

    [Fact]
    public async Task Search_in_folder_index_first_picks_up_new_changed_and_deleted_files()
    {
        var folder = TestPaths.NewDirectory();
        File.WriteAllBytes(Path.Combine(folder, "stary.pdf"), Pdf("jaskółka"));
        File.WriteAllBytes(Path.Combine(folder, "zmieniony.pdf"), Pdf("bocian"));
        var index = new FullTextIndex(TestPaths.NewDirectory());
        await index.BuildAsync(folder, true);
        File.Delete(Path.Combine(folder, "stary.pdf"));
        File.WriteAllBytes(Path.Combine(folder, "zmieniony.pdf"), Pdf("teraz jaskółka i bocian"));
        File.WriteAllBytes(Path.Combine(folder, "nowy.pdf"), Pdf("jaskółka"));

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Core.Services.CoreServiceCollectionExtensions.AddZetPdfCore(services, new Core.Services.AppPaths(TestPaths.NewDirectory()));
        using var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var controller = new Ui.Indexing.IndexController(new Ui.EditingContext(sp), index) { RefreshWait = TimeSpan.FromSeconds(60) };
        var (hits, _) = await controller.SearchAsync(Ui.Indexing.SearchScope.FolderIndex, folder, "jaskółka", new TextSearchOptionsEx(), CancellationToken.None);
        Assert.Equal(new[] { "nowy.pdf", "zmieniony.pdf" }, hits.Select(h => Path.GetFileName(h.Source)).Order());
        Assert.False(controller.IsRefreshing(folder));
    }

    [Fact]
    public async Task Refresh_keeps_index_when_folder_is_gone_and_does_not_rewrite_unchanged_one()
    {
        var folder = TestPaths.NewDirectory();
        File.WriteAllBytes(Path.Combine(folder, "a.pdf"), Pdf("jaskółka"));
        var index = new FullTextIndex(TestPaths.NewDirectory());
        Assert.Null(await index.RefreshAsync(folder)); // brak indeksu: nic nie powstaje samo
        Assert.False(File.Exists(index.IndexFileFor(folder)));
        await index.BuildAsync(folder, true);
        var saved = File.ReadAllBytes(index.IndexFileFor(folder));
        Assert.Equal(1, (await index.RefreshAsync(folder))!.Reused);
        Assert.Equal(saved, File.ReadAllBytes(index.IndexFileFor(folder)));
        var moved = folder + "-przeniesiony";
        Directory.Move(folder, moved);
        Assert.Null(await index.RefreshAsync(folder));
        Assert.Single(index.Load(folder)!.Files);
    }

    private sealed class SyncProgress : IProgress<Core.Contracts.OperationProgress>
    {
        private readonly Action<Core.Contracts.OperationProgress> _a;
        public SyncProgress(Action<Core.Contracts.OperationProgress> a) => _a = a;
        public void Report(Core.Contracts.OperationProgress value) => _a(value);
    }

    [Fact]
    public void Hyphenated_word_is_found_in_index_pages_and_highlight_span_covers_both_lines()
    {
        var pages = new[] { "Pierwsza linia z wyrazem przeno-\r\nszonym do drugiej." };
        var hits = new List<FullTextHit>();
        FullTextIndex.SearchPages("a.pdf", "a.pdf", pages, "przeniesionym", new TextSearchOptionsEx(), hits);
        Assert.Empty(hits);
        FullTextIndex.SearchPages("a.pdf", "a.pdf", pages, "przenoszonym", new TextSearchOptionsEx(), hits);
        var hit = Assert.Single(hits);
        Assert.Equal("przeno-\r\nszonym", pages[0].Substring(hit.CharIndex, hit.Length));

        var span = Assert.Single(FullTextIndex.FindSpans(pages[0], "PRZENOSZONYM", new TextSearchOptionsEx()));
        Assert.Equal((hit.CharIndex, hit.Length), span);
        Assert.Equal(new[] { hit.CharIndex }, FullTextIndex.FindAll(pages[0], "przenoszonym", new TextSearchOptionsEx { WholeWords = true }));
    }
}
