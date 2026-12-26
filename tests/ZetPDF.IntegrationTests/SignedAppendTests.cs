using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using ZetPDF.App.Shell;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

/// <summary>Dopisywanie wypełnionych pól i komentarzy do podpisanego pliku bez unieważniania podpisu.</summary>
public class SignedAppendTests
{
    private const DocumentChangeKind Forms = DocumentChangeKind.FormFields, Comments = DocumentChangeKind.Annotations;

    private static async Task<byte[]> SignAsync(TestHost host, byte[] pdf, string? password = null)
    {
        var sig = host.Get<ISignatureService>();
        var pfx = await sig.CreateSelfSignedIdAsync(new DigitalIdRequest("Podpisujący Ąę", "F", "p@example.com", 1, "p"));
        using var cert = new X509Certificate2(pfx, "p", X509KeyStorageFlags.EphemeralKeySet);
        return await sig.SignAsync(pdf, new SignRequest { Certificate = new SigningCertificate(CertificateSource.PfxFile, cert), Rect = new PdfRect(72, 100, 300, 160) }, password);
    }

    private static Task<byte[]> FillAsync(TestHost host, byte[] pdf) => host.Get<IFormService>().SetValuesAsync(pdf,
        new Dictionary<string, string> { ["imie"] = "Żaneta Łęcka", ["zgoda"] = "Yes", ["plec"] = "k", ["miasto"] = "Kraków" });

    private static AnnotationSpec Note(string text) => new() { Kind = AnnotationKind.Note, PageIndex = 0, Rect = new PdfRect(400, 700, 420, 720), Contents = text };

    private static async Task<byte[]?> AppendAsync(TestHost host, byte[] signed, byte[] edited, DocumentChangeKind kind, string? password = null) =>
        (await host.Get<ISignedAppendService>().TryAppendAsync(signed, password, edited, kind))?.Pdf;

    private static async Task AssertSignatureKept(TestHost host, byte[] signed, byte[]? result, string? password = null)
    {
        Assert.NotNull(result);
        Assert.True(result!.Length > signed.Length);
        Assert.True(result.AsSpan(0, signed.Length).SequenceEqual(signed));
        var r = Assert.Single(await host.Get<ISignatureService>().ValidateAsync(result, password));
        Assert.True(r.IntegrityOk);
        Assert.False(r.CoversWholeDocument);
    }

    [Fact]
    public async Task Filled_fields_are_appended_and_signature_stays_valid()
    {
        using var host = new TestHost();
        var signed = await SignAsync(host, SamplePdfFactory.WithForm());
        var result = await AppendAsync(host, signed, await FillAsync(host, signed), Forms);
        await AssertSignatureKept(host, signed, result);
        var values = (await host.Get<IFormService>().GetFieldsAsync(result!)).GroupBy(f => f.FullName).ToDictionary(g => g.Key, g => g.First().Value);
        Assert.Equal("Żaneta Łęcka", values["imie"]);
        Assert.Equal("k", values["plec"]);
        Assert.Equal("Kraków", values["miasto"]);
        Assert.NotEqual("Off", values["zgoda"]);
    }

    [Fact]
    public async Task Comments_can_be_added_changed_and_removed_in_following_appends()
    {
        using var host = new TestHost();
        var notes = host.Get<IAnnotationService>();
        var signed = await SignAsync(host, SamplePdfFactory.Text(2));
        var (edited, id) = await notes.AddAsync(signed, Note("Uwaga ą"));
        (edited, _) = await notes.AddReplyAsync(edited, id, "Odpowiedź", "Ktoś");
        var first = await AppendAsync(host, signed, edited, Comments);
        await AssertSignatureKept(host, signed, first);
        var all = await notes.GetAnnotationsAsync(first!);
        Assert.Contains(all, a => a.Contents == "Uwaga ą");
        Assert.Contains(all, a => a.Contents == "Odpowiedź");

        var target = all.Single(a => a.Contents == "Uwaga ą");
        var second = await AppendAsync(host, first!, await notes.UpdateAsync(first!, target.Id, new AnnotationUpdate { Contents = "Poprawione" }), Comments);
        await AssertSignatureKept(host, signed, second);
        Assert.Contains(await notes.GetAnnotationsAsync(second!), a => a.Contents == "Poprawione");
        Assert.DoesNotContain(await notes.GetAnnotationsAsync(second!), a => a.Contents == "Uwaga ą");

        var third = await AppendAsync(host, second!, await notes.DeleteAllAsync(second!), Comments);
        await AssertSignatureKept(host, signed, third);
        Assert.DoesNotContain(await notes.GetAnnotationsAsync(third!), a => a.Contents is "Poprawione" or "Odpowiedź");
    }

    [Fact]
    public async Task Append_reports_when_removed_or_replaced_content_stays_in_signed_part()
    {
        using var host = new TestHost();
        var service = host.Get<ISignedAppendService>();
        var forms = host.Get<IFormService>();
        Task<byte[]> Fill(byte[] pdf, string value) => forms.SetValuesAsync(pdf, new Dictionary<string, string> { ["imie"] = value });
        var filled = await SignAsync(host, await Fill(SamplePdfFactory.WithForm(), "Jan Tajny"));
        Assert.True((await service.TryAppendAsync(filled, null, await Fill(filled, "Ktoś"), Forms))!.OldContentRemains);
        Assert.True((await service.TryAppendAsync(filled, null, await Fill(filled, ""), Forms))!.OldContentRemains);
        var empty = await SignAsync(host, SamplePdfFactory.WithForm());
        Assert.False((await service.TryAppendAsync(empty, null, await Fill(empty, "Jan"), Forms))!.OldContentRemains);

        var notes = host.Get<IAnnotationService>();
        var (withNote, id) = await notes.AddAsync(SamplePdfFactory.Text(1), Note("Tajna uwaga"));
        var signed = await SignAsync(host, withNote);
        id = (await notes.GetAnnotationsAsync(signed)).Single(a => a.Contents == "Tajna uwaga").Id;
        Assert.True((await service.TryAppendAsync(signed, null, await notes.UpdateAsync(signed, id, new AnnotationUpdate { Contents = "x" }), Comments))!.OldContentRemains);
        Assert.True((await service.TryAppendAsync(signed, null, await notes.DeleteAllAsync(signed), Comments))!.OldContentRemains);
        Assert.False((await service.TryAppendAsync(signed, null, (await notes.AddAsync(signed, Note("Nowa"))).Item1, Comments))!.OldContentRemains);
    }

    /// <summary>Wartość bywa zapisana w polu nadrzędnym albo tylko w wyglądzie pola: też zostaje w podpisanej części.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Append_reports_old_value_kept_in_parent_field_or_only_in_appearance(bool inParent)
    {
        using var host = new TestHost();
        var forms = host.Get<IFormService>();
        var pdf = await forms.SetValuesAsync(SamplePdfFactory.WithForm(), new Dictionary<string, string> { ["imie"] = "Jan Tajny" });
        pdf = PdfSharpEdit.Modify(pdf, d =>
        {
            var fields = d.Internals.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetArray("/Fields")!;
            int i = Enumerable.Range(0, fields.Elements.Count).First(k => fields.Elements.GetDictionary(k)!.Elements.GetString("/T") == "imie");
            var field = fields.Elements.GetDictionary(i)!;
            field.Elements.Remove("/V");
            if (!inParent) return;
            field.Elements.Remove("/AP");
            var parent = new PdfSharp.Pdf.PdfDictionary(d);
            parent.Elements["/T"] = new PdfSharp.Pdf.PdfString("grupa");
            parent.Elements["/V"] = new PdfSharp.Pdf.PdfString("Jan Tajny");
            parent.Elements["/Kids"] = new PdfSharp.Pdf.PdfArray(d, field.Reference!);
            d.Internals.AddObject(parent);
            field.Elements["/Parent"] = parent.Reference!;
            fields.Elements[i] = parent.Reference!;
        });
        var signed = await SignAsync(host, pdf);
        var name = inParent ? "grupa.imie" : "imie";
        var edited = await forms.SetValuesAsync(signed, new Dictionary<string, string> { [name] = "Ktoś" });
        var result = await host.Get<ISignedAppendService>().TryAppendAsync(signed, null, edited, Forms);
        Assert.NotNull(result);
        Assert.True(result.OldContentRemains);
    }

    [Fact]
    public async Task Save_question_warns_that_replaced_value_can_be_recovered()
    {
        using var host = new TestHost(withShellFakes: true);
        var forms = host.Get<IFormService>();
        Task<byte[]> Fill(byte[] pdf, string value) => forms.SetValuesAsync(pdf, new Dictionary<string, string> { ["imie"] = value });
        var path = TestPaths.WriteSample(await SignAsync(host, await Fill(SamplePdfFactory.WithForm(), "Jan Tajny")), "a.pdf");
        var session = (await host.Documents.OpenAsync(path))!;
        await session.ExecuteAsync(Command(pdf => Fill(pdf, "Ktoś"), Forms));
        host.Dialogs.YesNoCancelResult = YesNoCancel.Cancel;
        Assert.False(await Actions(host).SaveAsync(session));
        Assert.EndsWith(host.Get<ILocalizationService>()["Shell.Save.SignedAppendOld"], Assert.Single(host.Dialogs.Questions));
    }

    [Fact]
    public async Task Encrypted_signed_file_stays_encrypted()
    {
        using var host = new TestHost();
        var encrypted = await host.Get<ISecurityService>().EncryptAsync(SamplePdfFactory.WithForm(), new PdfEncryptionSettings("ą", "ę"));
        var signed = await SignAsync(host, encrypted, "ę");
        var plain = await Inspect.Renderer.RemoveSecurityAsync(signed, "ę");
        var result = await AppendAsync(host, signed, await FillAsync(host, plain), Forms, "ę");
        await AssertSignatureKept(host, signed, result, "ę");
        Assert.True(PdfSecurityHelper.IsEncrypted(result!));
        Assert.DoesNotContain("Żaneta", System.Text.Encoding.BigEndianUnicode.GetString(result!));
    }

    [Fact]
    public async Task Changes_beyond_filling_and_comments_are_refused()
    {
        using var host = new TestHost();
        var signed = await SignAsync(host, SamplePdfFactory.WithForm());
        var forms = host.Get<IFormService>();
        var withPage = PdfSharpEdit.Modify(signed, d => d.AddPage());
        Assert.Null(await AppendAsync(host, signed, withPage, DocumentChangeKind.PageStructure));
        Assert.Null(await AppendAsync(host, signed, withPage, Forms)); // rodzaj zmiany nie wystarcza, liczy się treść
        Assert.Null(await AppendAsync(host, signed, await forms.DeleteFieldsAsync(signed, new[] { "miasto" }), Forms));
        Assert.Null(await AppendAsync(host, signed, await forms.CreateFieldAsync(signed, new FormFieldSpec { Kind = FormFieldKind.Text, Name = "nowe", PageIndex = 0, Rect = new PdfRect(50, 50, 90, 70) }), Forms));
        Assert.Null(await AppendAsync(host, signed, await forms.SetTabOrderAsync(signed, 0, new[] { "miasto", "imie" }), Forms));
        var drawn = await host.Get<IStampingService>().AddWatermarkAsync(signed, new WatermarkOptions { Text = "ZMIANA" });
        Assert.Null(await AppendAsync(host, signed, drawn, Comments));
        Assert.Null(await AppendAsync(host, signed, PdfSharpEdit.Modify(signed, _ => { }), Forms)); // brak różnic
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(3, true, true)]
    public async Task Certification_level_of_signature_is_respected(int level, bool fill, bool comment)
    {
        using var host = new TestHost();
        var signed = WithDocMdp(await SignAsync(host, SamplePdfFactory.WithForm()), level);
        Assert.Equal(fill, await AppendAsync(host, signed, await FillAsync(host, signed), Forms) is not null);
        Assert.Equal(comment, await AppendAsync(host, signed, (await host.Get<IAnnotationService>().AddAsync(signed, Note("x"))).Pdf, Comments) is not null);
    }

    /// <summary>Dopisuje przyrostowo /Reference z DocMDP do słownika pola (/Lock z /P), tak jak robi to podpis certyfikujący.</summary>
    private static byte[] WithDocMdp(byte[] signed, int level)
    {
        var text = System.Text.Encoding.Latin1.GetString(signed);
        var field = System.Text.RegularExpressions.Regex.Matches(text, @"(\d+) 0 obj\s*<<(?:(?!endobj).)*?/FT\s*/Sig(?:(?!endobj).)*?endobj", System.Text.RegularExpressions.RegexOptions.Singleline).Last();
        var number = int.Parse(field.Groups[1].Value);
        var body = field.Value.Insert(field.Value.IndexOf("<<", StringComparison.Ordinal) + 2, $" /Lock << /Type /SigFieldLock /Action /Include /Fields [] /P {level} >>");
        var prev = System.Text.RegularExpressions.Regex.Matches(text, @"startxref\s+(\d+)").Last().Groups[1].Value;
        var trailers = System.Text.RegularExpressions.Regex.Matches(text, @"/Root\s+\d+ \d+ R");
        var size = System.Text.RegularExpressions.Regex.Matches(text, @"/Size\s+(\d+)").Max(m => int.Parse(m.Groups[1].Value));
        var update = body + "\n";
        var sb = text + update;
        return System.Text.Encoding.Latin1.GetBytes(sb + $"xref\n{number} 1\n{text.Length:D10} 00000 n\r\ntrailer\n<< {trailers.Last().Value} /Size {size} /Prev {prev} >>\nstartxref\n{sb.Length}\n%%EOF\n");
    }

    // ------------------------------------------------------------------ zapis w programie

    private sealed class NoPrompts : IOwnerProtectionPrompts
    {
        public OwnerProtectionChoice AskOwnerProtectionChoice(string documentName, bool canEnterOwnerPassword) => OwnerProtectionChoice.Cancel;
        public string? AskOwnerPassword(string documentName, bool isRetry) => null;
        public string? AskNewPermissionsPassword(string documentName) => null;
    }

    private static DocumentActions Actions(TestHost host) => new(host.Documents, host.Dialogs, host.Get<ILocalizationService>(),
        host.Get<IRecentFilesService>(), host.Shell, NullLogger<DocumentActions>.Instance, new OwnerProtectionGuard(host.Documents, new NoPrompts()));

    private static IDocumentCommand Command(Func<byte[], Task<byte[]>> change, DocumentChangeKind kind) =>
        new DelegateDocumentCommand("Test", (pdf, _, _) => change(pdf), kind, DocumentPermissions.FillForms);

    [Fact]
    public async Task Save_of_filled_signed_form_keeps_signature_twice_in_a_row()
    {
        using var host = new TestHost(withShellFakes: true);
        var signed = await SignAsync(host, SamplePdfFactory.WithForm());
        var path = TestPaths.WriteSample(signed, "umowa ą.pdf");
        var session = (await host.Documents.OpenAsync(path))!;
        host.Dialogs.YesNoCancelResult = YesNoCancel.Yes;
        await session.ExecuteAsync(Command(pdf => FillAsync(host, pdf), Forms));

        Assert.True(await Actions(host).SaveAsync(session));
        Assert.False(session.IsModified);
        await AssertSignatureKept(host, signed, await File.ReadAllBytesAsync(path));

        await session.ExecuteAsync(Command(pdf => host.Get<IFormService>().SetValuesAsync(pdf, new Dictionary<string, string> { ["imie"] = "Drugi zapis" }), Forms));
        Assert.True(await Actions(host).SaveAsync(session));
        var saved = await File.ReadAllBytesAsync(path);
        await AssertSignatureKept(host, signed, saved);
        Assert.Equal("Drugi zapis", (await host.Get<IFormService>().GetFieldsAsync(saved)).Single(f => f.FullName == "imie").Value);
        Assert.Equal(2, host.Dialogs.Questions.Count);
        Assert.Empty(host.Dialogs.Errors);
    }

    [Fact]
    public async Task Save_after_other_change_shows_old_warning_and_cancel_keeps_file()
    {
        using var host = new TestHost(withShellFakes: true);
        var signed = await SignAsync(host, SamplePdfFactory.WithForm());
        var path = TestPaths.WriteSample(signed, "b.pdf");
        var session = (await host.Documents.OpenAsync(path))!;
        await session.ExecuteAsync(Command(pdf => FillAsync(host, pdf), Forms));
        await session.ExecuteAsync(Command(pdf => Task.FromResult(PdfSharpEdit.Modify(pdf, d => d.AddPage())), DocumentChangeKind.PageStructure));
        host.Dialogs.YesNoCancelResult = YesNoCancel.Cancel;

        Assert.False(await Actions(host).SaveAsync(session));
        Assert.Equal(host.Get<ILocalizationService>().Format("Shell.Save.Signed", session.DisplayName), Assert.Single(host.Dialogs.Questions));
        Assert.Equal(signed, await File.ReadAllBytesAsync(path));
    }
}
