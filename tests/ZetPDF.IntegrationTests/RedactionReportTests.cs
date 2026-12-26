using PdfSharp.Pdf;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Services;
using ZetPDF.Editing.Redaction;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security;
using ZetPDF.Security.Actions;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

/// <summary>Raport po redakcji, wykrywanie stron bez tekstu przed redakcją, REGON i numer dowodu osobistego.</summary>
public class RedactionReportTests
{
    private static async Task<(byte[] Marked, byte[] Applied)> RedactPhrase(TestHost host, byte[] pdf, string phrase, int? onlyPage = null)
    {
        var service = host.Get<IRedactionService>();
        var found = await service.FindAsync(pdf, new RedactionSearch { Phrases = new[] { phrase } });
        var marked = await service.MarkAsync(pdf, found.Where(f => onlyPage is null || f.PageIndex == onlyPage).Select(f => new RedactionMark(f.PageIndex, f.Quads)).ToList());
        return (marked, await service.ApplyAsync(marked, new RedactionApplyOptions()));
    }

    [Fact]
    public async Task Report_is_clean_when_all_occurrences_were_redacted()
    {
        using var host = new TestHost();
        var (marked, applied) = await RedactPhrase(host, SamplePdfFactory.Text(2, "Kowalski"), "Kowalski");
        var report = await host.Get<IRedactionVerifier>().VerifyAsync(marked, applied);
        Assert.Equal((2, 2, 1), (report.Pages, report.Areas, report.Fragments));
        Assert.True(report.IsClean);
        Assert.Empty(report.Leftovers);
    }

    [Fact]
    public async Task Report_lists_same_text_left_on_other_page_and_in_comment_and_attachments()
    {
        using var host = new TestHost();
        var (marked, applied) = await RedactPhrase(host, SamplePdfFactory.Text(2, "Kowalski"), "Kowalski", onlyPage: 0);
        applied = PdfSharpEdit.Modify(applied, d =>
        {
            var note = new PdfDictionary(d);
            note.Elements["/Type"] = new PdfName("/Annot");
            note.Elements["/Subtype"] = new PdfName("/Text");
            note.Elements["/Rect"] = new PdfArray(d, new PdfInteger(1), new PdfInteger(1), new PdfInteger(20), new PdfInteger(20));
            note.Elements["/Contents"] = new PdfString("umowa: kowalski");
            d.Internals.AddObject(note);
            d.Pages[1].Elements["/Annots"] = new PdfArray(d, note.Reference!);
            var spec = new PdfDictionary(d);
            spec.Elements["/EF"] = new PdfDictionary(d);
            d.Internals.AddObject(spec);
            d.Internals.Catalog.Elements["/AF"] = new PdfArray(d, spec.Reference!);
        });
        var report = await host.Get<IRedactionVerifier>().VerifyAsync(marked, applied);
        Assert.False(report.IsClean);
        Assert.Contains(new RedactionLeftover("Kowalski", RedactionLeftoverPlace.PageText, 1), report.Leftovers);
        Assert.Contains(new RedactionLeftover("Kowalski", RedactionLeftoverPlace.Comment, 1), report.Leftovers);
        Assert.Equal(1, report.AttachmentsNotChecked);
    }

    [Fact]
    public async Task Report_finds_text_in_indirect_strings_and_arrays_and_counts_unreadable_data()
    {
        using var host = new TestHost();
        var (marked, applied) = await RedactPhrase(host, SamplePdfFactory.Text(1, "Kowalski"), "Kowalski");
        async Task<RedactionReport> Verify(Action<PdfDocument> change) =>
            await host.Get<IRedactionVerifier>().VerifyAsync(marked, PdfSharpEdit.Modify(applied, change));

        var text = await Verify(d =>
        {
            var s = new PdfStringObject(d, "umowa: Kowalski");
            d.Internals.AddObject(s);
            d.Internals.Catalog.Elements["/ZetA"] = s.Reference!;
        });
        Assert.Contains(new RedactionLeftover("Kowalski", RedactionLeftoverPlace.Other, -1), text.Leftovers);

        var array = await Verify(d =>
        {
            var a = new PdfArray(d, new PdfString("Kowalski"));
            d.Internals.AddObject(a);
            d.Internals.Catalog.Elements["/ZetB"] = a.Reference!;
        });
        Assert.Contains(new RedactionLeftover("Kowalski", RedactionLeftoverPlace.Other, -1), array.Leftovers);

        var broken = await Verify(d =>
        {
            var m = new PdfDictionary(d);
            m.Elements["/Type"] = new PdfName("/Metadata");
            m.Elements["/Filter"] = new PdfName("/FlateDecode");
            m.CreateStream(new byte[] { 1, 2, 3, 4, 5 });
            d.Internals.AddObject(m);
            d.Internals.Catalog.Elements["/ZetC"] = m.Reference!;
        });
        Assert.Equal(1, broken.DataNotChecked);
        Assert.False(broken.IsClean);

        var deep = await Verify(d =>
        {
            PdfItem inner = new PdfString("Kowalski");
            for (int i = 0; i < 12; i++) inner = new PdfArray(d, inner);
            d.Internals.Catalog.Elements["/ZetD"] = inner;
        });
        Assert.NotEmpty(deep.Leftovers);
    }

    [Fact]
    public async Task Pages_without_text_are_scans_but_not_empty_pages()
    {
        using var host = new TestHost();
        var verifier = host.Get<IRedactionVerifier>();
        Assert.Equal(new[] { 0 }, await verifier.FindPagesWithoutTextAsync(SamplePdfFactory.Scanned()));
        Assert.Empty(await verifier.FindPagesWithoutTextAsync(SamplePdfFactory.Text(2)));
        Assert.Empty(await verifier.FindPagesWithoutTextAsync(PdfSharpEdit.Modify(SamplePdfFactory.Text(1), d => { d.AddPage(); d.Pages.RemoveAt(0); })));
    }

    private static async Task<ActionFileResult> RunWizard(TestHost host, byte[] pdf, bool ocr, string phrase)
    {
        host.Get<RedactionProfileStore>().Save(new RedactionProfile { Name = "P", Phrases = new[] { phrase } });
        var action = new ActionDefinition { Id = ActionWizard.NewId(), Name = "R", Steps = new[] { ActionWizard.Step(ActionStepTypes.Redact, new RedactStepOptions { Profile = "P", OcrPagesWithoutText = ocr }) } };
        var report = await host.Get<IActionWizard>().RunAsync(action, new[] { TestPaths.WriteSample(pdf) }, new ActionRunOptions { OutputDirectory = TestPaths.NewDirectory() });
        var file = Assert.Single(report.Files);
        Assert.True(file.Success, file.Error);
        return file;
    }

    [Fact]
    public async Task Wizard_recognizes_scan_before_redaction()
    {
        using var host = new TestHost();
        var file = await RunWizard(host, SamplePdfFactory.Scanned("Umowa Kowalski"), ocr: true, "Kowalski");
        Assert.Null(file.Warning);
        Assert.DoesNotContain("Kowalski", await Inspect.PdfiumText(File.ReadAllBytes(file.OutputPath!)));
        Assert.Contains("Umowa", await Inspect.PdfiumText(File.ReadAllBytes(file.OutputPath!)));
    }

    [Fact]
    public async Task Wizard_warns_about_scan_without_ocr_and_about_no_matches()
    {
        using var host = new TestHost();
        Assert.False(string.IsNullOrEmpty((await RunWizard(host, SamplePdfFactory.Scanned(), ocr: false, "Kowalski")).Warning));
        Assert.False(string.IsNullOrEmpty((await RunWizard(host, SamplePdfFactory.Text(1), ocr: true, "Kowalski")).Warning));
    }

    [Theory]
    [InlineData(SensitiveDataPattern.Regon, "123456785", true)]
    [InlineData(SensitiveDataPattern.Regon, "123456786", false)]
    [InlineData(SensitiveDataPattern.Regon, "12345678512347", true)]
    [InlineData(SensitiveDataPattern.Regon, "12345678512348", false)]
    [InlineData(SensitiveDataPattern.IdCardPl, "ABA300000", true)]
    [InlineData(SensitiveDataPattern.IdCardPl, "aba 300000", true)]
    [InlineData(SensitiveDataPattern.IdCardPl, "ABA400000", false)]
    public void Regon_and_identity_card_numbers_are_validated_and_found(SensitiveDataPattern pattern, string value, bool valid)
    {
        Assert.Equal(valid, SensitivePatterns.Validate(pattern, value));
        var hits = SensitivePatterns.Find($"Numer {value}, koniec", pattern);
        if (valid) Assert.Equal((6, value.Length, pattern), Assert.Single(hits));
        else Assert.Empty(hits);
    }
}
