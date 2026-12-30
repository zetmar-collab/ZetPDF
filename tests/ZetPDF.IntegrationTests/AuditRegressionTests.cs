using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PdfSharp.Pdf;
using ZetPDF.App.Services;
using ZetPDF.App.Shell;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Services;
using ZetPDF.Editing.Indexing;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

/// <summary>Błędy znalezione w audycie 0.3.0-test: utrata treści, dane zostające w pliku, kopie odzyskiwania, indeks, uszkodzone strony.</summary>
public class AuditRegressionTests
{
    private const string Pages2 = "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2>>";
    private const string Pages1 = "<</Type/Pages/Kids[3 0 R]/Count 1>>";
    private const string Helvetica = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>";
    private const string Box = "0 g 20 20 200 200 re f";
    private static readonly string Padding = new(' ', 4000); // żeby wynik optymalizacji był mniejszy od wejścia

    /// <summary>Surowy PDF z treści kolejnych obiektów (1 = katalog).</summary>
    private static byte[] Pdf(params string[] objects)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string Stream(string data, string dict = "") => $"<<{dict}/Length {data.Length}>>\nstream\n{data}\nendstream";

    private static string Page(string rest) => $"<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]{rest}>>";

    private static string Form(string data, string dict = "") => Stream(data, "/Type/XObject/Subtype/Form/BBox[0 0 300 300]" + dict);

    private static async Task<double> Dark(byte[] pdf, int page) => (await Inspect.RenderStats(pdf, page)).DarkFraction;

    private static async Task<byte[]> Optimize(byte[] pdf)
    {
        using var host = new TestHost();
        var result = await host.Get<IOptimizerService>().OptimizeAsync(pdf, new OptimizeOptions());
        Assert.True(result.SizeAfter < result.SizeBefore); // inaczej usługa oddaje oryginał i test nic nie sprawdza
        return result.Pdf;
    }

    // ------------------------------------------------------------------ optymalizator

    [Fact]
    public async Task Optimizer_keeps_objects_used_by_other_pages_sharing_the_dictionary()
    {
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R>>", Pages2,
            Page("/Resources<</XObject 7 0 R>>/Contents 5 0 R"), Page("/Resources<</XObject 7 0 R>>/Contents 6 0 R"),
            Stream("/X1 Do" + Padding), Stream("/X2 Do" + Padding), "<</X1 8 0 R/X2 9 0 R/Unused 10 0 R>>", Form(Box), Form(Box), Form(Box + " 1 w"));
        var result = await Optimize(pdf);
        for (int i = 0; i < 2; i++) Assert.Equal(await Dark(pdf, i), await Dark(result, i), 3);
        Assert.True(await Dark(result, 0) > 0.3);
        var names = Inspect.Read(result, d => d.Pages[0].Elements.GetDictionary("/Resources")!.Elements.GetDictionary("/XObject")!.Elements.Keys.ToList());
        Assert.Equal(new[] { "/X1", "/X2" }, names.Order()); // nieużywany obiekt nadal znika
    }

    [Fact]
    public async Task Optimizer_keeps_page_resources_used_only_inside_form_without_own_resources()
    {
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R>>", Pages1, Page("/Resources<</XObject<</Outer 5 0 R/Inner 6 0 R>>>>/Contents 4 0 R"),
            Stream("/Outer Do" + Padding), Form("/Inner Do"), Form(Box));
        Assert.True(await Dark(pdf, 0) > 0.3);
        Assert.Equal(await Dark(pdf, 0), await Dark(await Optimize(pdf), 0), 3);
    }

    [Fact]
    public async Task Optimizer_keeps_resources_of_form_sharing_the_dictionary_with_page()
    {
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R>>", Pages1, Page("/Resources 7 0 R/Contents 4 0 R"),
            Stream("/Outer Do" + Padding), Form("/Inner Do", "/Resources 7 0 R"), Form(Box), "<</XObject<</Outer 5 0 R/Inner 6 0 R>>>>");
        Assert.True(await Dark(pdf, 0) > 0.3);
        Assert.Equal(await Dark(pdf, 0), await Dark(await Optimize(pdf), 0), 3);
    }

    [Fact]
    public async Task Optimizer_keeps_form_default_fonts_shared_with_page()
    {
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[]/DR<</Font 5 0 R>>/DA(/Helv 0 Tf 0 g)>>>>", Pages1,
            Page("/Resources<</Font 5 0 R>>/Contents 4 0 R"), Stream(Box + Padding), "<</Helv 6 0 R>>", Helvetica);
        var fonts = Inspect.Read(await Optimize(pdf), d => d.Internals.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetDictionary("/DR")!.Elements.GetDictionary("/Font")!.Elements.Keys.ToList());
        Assert.Contains("/Helv", fonts);
    }

    // ------------------------------------------------------------------ oczyszczanie

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sanitize_removes_hidden_layer_also_when_it_spans_content_streams(bool split)
    {
        const string start = "/OC /L1 BDC BT /F1 20 Tf 20 200 Td (TAJNE) Tj ET ", end = " EMC BT /F1 20 Tf 20 100 Td (JAWNE) Tj ET";
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R/OCProperties<</OCGs[7 0 R]/D<</OFF[7 0 R]/Order[7 0 R]>>>>>>", Pages1,
            Page("/Resources<</Font<</F1 6 0 R>>/Properties<</L1 7 0 R>>>>/Contents[4 0 R 5 0 R]"),
            Stream(split ? start : start + end), Stream(split ? end : " "), Helvetica, "<</Type/OCG/Name(Ukryta)>>");
        using var host = new TestHost();
        var result = await host.Get<ISanitizeService>().SanitizeAsync(pdf, new SanitizeOptions());
        Assert.Equal(1, result.LayersRemoved);
        Assert.False(Inspect.ContainsAnywhere(result.Pdf, "TAJNE"));
        Assert.Contains("JAWNE", await Inspect.PdfiumText(result.Pdf));
        Assert.Equal(await Dark(pdf, 0), await Dark(result.Pdf, 0), 3);
    }

    [Fact]
    public async Task Sanitize_hidden_layer_does_not_damage_page_sharing_one_of_the_streams()
    {
        // strona 1: początek warstwy w 5, koniec w 7; strona 2: własny początek (zwykły znacznik) i ten sam strumień 7
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R/OCProperties<</OCGs[9 0 R]/D<</OFF[9 0 R]>>>>>>", Pages2,
            Page("/Resources<</Font<</F1 8 0 R>>/Properties<</L1 9 0 R>>>>/Contents[5 0 R 7 0 R]"), Page("/Resources<</Font<</F1 8 0 R>>>>/Contents[6 0 R 7 0 R]"),
            Stream("/OC /L1 BDC BT /F1 20 Tf 20 200 Td (TAJNE) Tj ET"), Stream("/Span BMC BT /F1 20 Tf 20 200 Td (DRUGA) Tj ET"),
            Stream("BT /F1 20 Tf 20 150 Td (WSPOLNA) Tj ET EMC BT /F1 20 Tf 20 100 Td (JAWNE) Tj ET"), Helvetica, "<</Type/OCG/Name(Ukryta)>>");
        using var host = new TestHost();
        var result = (await host.Get<ISanitizeService>().SanitizeAsync(pdf, new SanitizeOptions())).Pdf;
        Assert.DoesNotContain("TAJNE", Inspect.PigPageText(result, 0));
        Assert.DoesNotContain("WSPOLNA", Inspect.PigPageText(result, 0));
        Assert.Equal(await Dark(pdf, 1), await Dark(result, 1), 3);
        Assert.Contains("WSPOLNA", Inspect.PigPageText(result, 1));
    }

    [Fact]
    public async Task Sanitize_form_data_removes_default_rich_and_selected_values()
    {
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R 5 0 R]/DA(/Helv 0 Tf 0 g)>>>>", Pages1, Page("/Annots[4 0 R 5 0 R]"),
            "<</Type/Annot/Subtype/Widget/FT/Tx/T(nazwisko)/Rect[10 10 200 40]/P 3 0 R/V(SEKRETV)/DV(SEKRETDV)/RV(<body>SEKRETRV</body>)>>",
            "<</Type/Annot/Subtype/Widget/FT/Ch/T(lista)/Rect[10 50 200 80]/P 3 0 R/Opt[(A)(B)]/V(B)/I[1]>>");
        using var host = new TestHost();
        var result = (await host.Get<ISanitizeService>().SanitizeAsync(pdf, new SanitizeOptions { FormData = true })).Pdf;
        foreach (var secret in new[] { "SEKRETV", "SEKRETDV", "SEKRETRV" }) Assert.False(Inspect.ContainsAnywhere(result, secret), secret);
        Assert.False(Inspect.Read(result, d => d.Pages[0].Elements.GetArray("/Annots")!.Elements.GetDictionary(1)!.Elements.ContainsKey("/I")));
    }

    // ------------------------------------------------------------------ redakcja pól formularza

    private const string Pesel = "44051401458";

    private static async Task<byte[]> Redact(byte[] pdf)
    {
        using var host = new TestHost();
        var service = host.Get<IRedactionService>();
        var marked = await service.MarkAsync(pdf, new[] { new RedactionMark(0, new[] { PdfQuad.FromRect(new PdfRect(20, 20, 120, 40)) }) });
        return await service.ApplyAsync(marked, new RedactionApplyOptions());
    }

    private static byte[] GroupedFields(bool separateWidget) => Pdf(
        "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R]/CO[5 0 R]/DA(/Helv 0 Tf 0 g)>>>>", Pages1,
        Page($"/Annots[{(separateWidget ? 6 : 5)} 0 R 7 0 R]"), "<</T(osoba)/Kids[5 0 R 7 0 R]>>",
        $"<</T(pesel)/FT/Tx/Parent 4 0 R/V({Pesel})" + (separateWidget ? "/Kids[6 0 R]>>" : "/Type/Annot/Subtype/Widget/Rect[20 20 120 40]/P 3 0 R>>"),
        separateWidget ? "<</Type/Annot/Subtype/Widget/Parent 5 0 R/Rect[20 20 120 40]/P 3 0 R>>" : "null",
        "<</T(miasto)/FT/Tx/Parent 4 0 R/V(KRAKOW)/Type/Annot/Subtype/Widget/Rect[20 200 120 220]/P 3 0 R>>");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redacting_field_in_group_removes_its_value_from_file(bool separateWidget)
    {
        var result = await Redact(GroupedFields(separateWidget));
        Assert.False(Inspect.ContainsAnywhere(result, Pesel));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redacting_field_in_group_keeps_other_fields_of_the_group(bool separateWidget)
    {
        var result = await Redact(GroupedFields(separateWidget));
        Assert.Single(Inspect.Annotations(result), a => a.Subtype == "/Widget");
        using var host = new TestHost();
        var field = Assert.Single(await host.Get<IFormService>().GetFieldsAsync(result));
        Assert.Equal("KRAKOW", field.Value);
    }

    [Fact]
    public async Task Redacting_one_widget_removes_all_widgets_sharing_the_value()
    {
        // wartość na polu nadrzędnym, widżety z własnym /T dziedziczą ją – żaden nie może zostać
        var pdf = Pdf("<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R]>>>>", Pages1, Page("/Annots[5 0 R 6 0 R]"),
            $"<</T(pesel)/FT/Tx/V({Pesel})/Kids[5 0 R 6 0 R]>>",
            "<</T(a)/Type/Annot/Subtype/Widget/Parent 4 0 R/Rect[20 20 120 40]/P 3 0 R>>", "<</T(b)/Type/Annot/Subtype/Widget/Parent 4 0 R/Rect[20 200 120 220]/P 3 0 R>>");
        Assert.False(Inspect.ContainsAnywhere(await Redact(pdf), Pesel));
    }

    // ------------------------------------------------------------------ odzyskiwanie po awarii

    private static async Task RecoverScenario(bool autoSave, Func<DocumentManager, AutoSaveService, IPdfDocumentSession, RecoveryInfo, string, Task> check)
    {
        using var host = new TestHost(withShellFakes: true);
        var manager = (DocumentManager)host.Documents;
        var auto = host.Get<AutoSaveService>();
        var loc = host.Get<ILocalizationService>();
        var path = TestPaths.WriteSample(SamplePdfFactory.Text(1));
        var info = new RecoveryInfo
        {
            Id = RecoveryStore.NewId(), OriginalPath = path, DisplayName = "a.pdf", Permissions = DocumentPermissions.All, SavedUtc = DateTime.UtcNow,
            SourceLength = new FileInfo(path).Length, SourceModifiedUtcTicks = new FileInfo(path).LastWriteTimeUtc.Ticks,
        };
        auto.Store.Write(info, SamplePdfFactory.Text(2));
        host.Get<ISettingsService>().Update(s => s.AutoSaveEnabled = autoSave);
        auto.Start();
        var flow = new RecoveryFlow(auto, manager, new DialogService(loc, host.Get<IAppPaths>(), NullLogger<DialogService>.Instance), loc, host.Shell, NullLogger<RecoveryFlow>.Instance);
        Assert.True(await flow.RecoverAsync(info));
        var session = Assert.Single(manager.Documents);
        Assert.True(session.IsModified);
        await check(manager, auto, session, info, host.Get<IAppPaths>().RecoveryDirectory);
        auto.Stop(deleteFiles: true);
    }

    private static bool HasCopy(string directory, string id) => Directory.GetFiles(directory, id + ".*").Length > 0;

    [Fact]
    public void Recovery_copy_stays_until_document_is_saved_when_autosave_is_off() => Sta.Run(() => RecoverScenario(false, async (manager, auto, session, info, dir) =>
    {
        Assert.True(HasCopy(dir, info.Id));
        Assert.NotEmpty(auto.Store.ReadPdf(info.Id));
        await manager.SaveAsync(session);
        Assert.False(HasCopy(dir, info.Id));
    }));

    [Fact]
    public void Recovery_copy_is_removed_when_recovered_document_is_closed() => Sta.Run(() => RecoverScenario(false, (manager, _, session, info, dir) =>
    {
        manager.Close(session);
        Assert.False(HasCopy(dir, info.Id));
        return Task.CompletedTask;
    }));

    [Fact]
    public void Recovery_copy_is_replaced_by_new_copy_when_autosave_is_on() => Sta.Run(() => RecoverScenario(true, (_, _, _, info, dir) =>
    {
        Assert.False(HasCopy(dir, info.Id));
        Assert.Single(Directory.GetFiles(dir, "*.recovery"));
        return Task.CompletedTask;
    }));

    // ------------------------------------------------------------------ numer konta bez „PL”

    [Theory]
    [InlineData("61 1090 1014 0000 0712 1981 2874")]
    [InlineData("61109010140000071219812874")]
    [InlineData("61-1090-1014-0000-0712-1981-2874")]
    [InlineData("PL61 1090 1014 0000 0712 1981 2874")]
    public void Polish_account_number_is_found_with_and_without_country_code(string number)
    {
        var hit = Assert.Single(ZetPDF.Editing.Redaction.SensitivePatterns.Find($"Konto: {number} koniec", SensitiveDataPattern.All));
        Assert.Equal((7, number.Length, SensitiveDataPattern.IbanPl), hit);
    }

    [Fact]
    public void Twenty_six_digits_with_wrong_checksum_are_not_an_account_number() =>
        Assert.Empty(ZetPDF.Editing.Redaction.SensitivePatterns.Find("Nr 62109010140000071219812874.", SensitiveDataPattern.All));

    // ------------------------------------------------------------------ indeks folderu

    [Fact]
    public async Task Index_update_retries_file_that_was_locked()
    {
        var dir = TestPaths.NewDirectory();
        var path = Path.Combine(dir, "a.pdf");
        await File.WriteAllBytesAsync(path, SamplePdfFactory.Text(1));
        var index = new FullTextIndex(TestPaths.NewDirectory());
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Single((await index.BuildAsync(dir, true)).Failed);
        var second = await index.BuildAsync(dir, true);
        Assert.Empty(second.Failed);
        Assert.Equal((1, 0), (second.Indexed, second.Reused));
        Assert.Equal((0, 1), ((await index.BuildAsync(dir, true)) is var third ? (third.Indexed, third.Reused) : default)); // poprawny plik nadal bez ponownego czytania
    }

    // ------------------------------------------------------------------ uszkodzona strona

    private static byte[] WithBrokenPage() => Pdf("<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R 99 0 R 4 0 R]/Count 3>>",
        Page("/Contents 5 0 R"), Page("/Resources<</Font<</F1 6 0 R>>>>/Contents 7 0 R"), Stream(Box), Helvetica, Stream("BT /F1 20 Tf 20 200 Td (OSTATNIA) Tj ET"));

    [Fact]
    public async Task Document_with_one_broken_page_opens_with_placeholder()
    {
        using var doc = await Inspect.Renderer.OpenAsync(WithBrokenPage());
        Assert.Equal(3, doc.PageCount);
        Assert.True(doc.Pages[1].Size.Width > 0 && doc.Pages[1].Size.Height > 0);
        Assert.Contains("OSTATNIA", (await doc.GetPageTextAsync(2)).Text);
        Assert.Empty((await doc.GetPageTextAsync(1)).Text);
        Assert.Empty(await doc.GetLinksAsync(1));
        var hits = new List<TextSearchHit>();
        await foreach (var h in doc.SearchAsync("OSTATNIA", TextSearchOptions.None)) hits.Add(h);
        Assert.Equal(2, Assert.Single(hits).PageIndex);
    }

    [Fact]
    public async Task Placeholder_of_broken_page_is_visibly_different_from_empty_page()
    {
        using var doc = await Inspect.Renderer.OpenAsync(WithBrokenPage());
        var whole = await doc.RenderPageAsync(1, new RenderRequest(0.5));
        Assert.True(whole.Bgra.Where((_, i) => i % 4 == 0).Distinct().Count() > 1);
        // fragment (kafelek przy powiększeniu) pasuje do całości
        var clip = await doc.RenderPageAsync(1, new RenderRequest(0.5, Clip: new PixelRect(10, 20, 30, 40)));
        for (int y = 0; y < 40; y++)
            Assert.Equal(whole.Bgra.AsSpan((y + 20) * whole.Stride + 40, 120).ToArray(), clip.Bgra.AsSpan(y * clip.Stride, 120).ToArray());
    }

    [Fact]
    public async Task Document_without_any_readable_page_is_still_rejected() =>
        await Assert.ThrowsAsync<PdfCorruptException>(() => Inspect.Renderer.OpenAsync(Pdf("<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[98 0 R 99 0 R]/Count 2>>")));
}
