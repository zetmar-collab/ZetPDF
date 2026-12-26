using System.Security.Cryptography.X509Certificates;
using ZetPDF.App.Shell;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security;
using ZetPDF.Security.Actions;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

/// <summary>Kontrola po optymalizacji, krok „Podpisz” w Kreatorze działań i eksport stron z uszkodzonego pliku.</summary>
public class NewFeaturesTests
{
    // ------------------------------------------------------------------ porównanie stron

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Comparison_finds_page_without_one_line_of_text(bool lossy)
    {
        var before = ExtraSamples.WithLiteralText(new[] { "Pierwszy wiersz", "Drugi wiersz dokumentu", "Trzeci" });
        var after = ExtraSamples.WithLiteralText(new[] { "Pierwszy wiersz", " ", "Trzeci" });
        Assert.Equal(new[] { 0 }, await PageComparison.FindDifferentPagesAsync(Inspect.Renderer, before, after, lossy));
        Assert.Empty(await PageComparison.FindDifferentPagesAsync(Inspect.Renderer, before, before, lossy));
    }

    [Fact]
    public async Task Strong_recompression_of_scan_is_not_reported_as_damage()
    {
        using var host = new TestHost();
        var scan = SamplePdfFactory.Scanned();
        var result = await host.Get<IOptimizerService>().OptimizeAsync(scan, new OptimizeOptions { MaxImageDpi = 72, JpegQuality = 30 });
        Assert.Empty(result.DamagedPages);
        Assert.True(result.SizeAfter < result.SizeBefore);
        Assert.True(result.ImagesRecompressed > 0);
    }

    // ------------------------------------------------------------------ podpis wielu plików

    private static async Task<(ActionRunReport Report, string Output)> RunAsync(TestHost host, bool withCertificate, params ActionStep[] steps)
    {
        var sig = host.Get<ISignatureService>();
        var pfx = await sig.CreateSelfSignedIdAsync(new DigitalIdRequest("Seryjny Podpis", "F", "p@example.com", 1, "p"));
        using var cert = new X509Certificate2(pfx, "p", X509KeyStorageFlags.EphemeralKeySet);
        var output = TestPaths.NewDirectory();
        var files = new[] { TestPaths.WriteSample(SamplePdfFactory.Text(1), "a.pdf"), TestPaths.WriteSample(SamplePdfFactory.Text(2), "b ą.pdf") };
        var options = new ActionRunOptions
        {
            OutputDirectory = output, FileNameSuffix = "_podpisany",
            Signature = withCertificate ? new SignRequest { Certificate = new SigningCertificate(CertificateSource.PfxFile, cert), Reason = "Zatwierdzam" } : null,
        };
        var action = new ActionDefinition { Id = ActionWizard.NewId(), Name = "Podpis", Steps = steps };
        return (await host.Get<IActionWizard>().RunAsync(action, files, options), output);
    }

    private static ActionStep Sign() => ActionWizard.Step(ActionStepTypes.Sign, new SignStepOptions());

    [Fact]
    public async Task Sign_step_signs_every_file()
    {
        using var host = new TestHost();
        var (report, _) = await RunAsync(host, true, ActionWizard.Step(ActionStepTypes.Metadata, new MetadataStepOptions { Author = "Autor" }), Sign());
        Assert.Equal(2, report.Succeeded);
        foreach (var file in report.Files)
        {
            var r = Assert.Single(await host.Get<ISignatureService>().ValidateAsync(await File.ReadAllBytesAsync(file.OutputPath!), null));
            Assert.True(r.IntegrityOk);
            Assert.True(r.CoversWholeDocument);
        }
    }

    [Fact]
    public async Task Sign_step_works_after_password_step()
    {
        using var host = new TestHost();
        var (report, _) = await RunAsync(host, true, ActionWizard.Step(ActionStepTypes.Encrypt, new EncryptStepOptions { UserPassword = "ą", OwnerPassword = "ę" }), Sign());
        Assert.Equal(2, report.Succeeded);
        Assert.True(Assert.Single(await host.Get<ISignatureService>().ValidateAsync(await File.ReadAllBytesAsync(report.Files[0].OutputPath!), "ą")).IntegrityOk);
    }

    [Fact]
    public async Task Sign_step_without_certificate_or_before_other_step_saves_nothing()
    {
        using var host = new TestHost();
        var (noCertificate, first) = await RunAsync(host, false, Sign());
        Assert.Equal(2, noCertificate.Failed);
        Assert.Empty(Directory.GetFiles(first));
        var (notLast, second) = await RunAsync(host, true, Sign(), ActionWizard.Step(ActionStepTypes.Metadata, new MetadataStepOptions()));
        Assert.Equal(2, notLast.Failed); // kolejny krok unieważniłby podpis
        Assert.Empty(Directory.GetFiles(second));
    }

    // ------------------------------------------------------------------ uszkodzone strony

    internal static byte[] WithBrokenPage()
    {
        var objects = new[]
        {
            "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R 99 0 R 4 0 R]/Count 3>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<</Font<</F1 5 0 R>>>>/Contents 6 0 R>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Resources<</Font<</F1 5 0 R>>>>/Contents 7 0 R>>",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            "<</Length 39>>\nstream\nBT /F1 20 Tf 20 200 Td (PIERWSZA) Tj ET\nendstream",
            "<</Length 39>>\nstream\nBT /F1 20 Tf 20 200 Td (OSTATNIA) Tj ET\nendstream",
        };
        var sb = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++) { offsets.Add(sb.Length); sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        int xref = sb.Length;
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f\r\n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n\r\n");
        sb.Append($"trailer\n<</Root 1 0 R/Size {objects.Length + 1}>>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Fact]
    public async Task Renderer_lists_damaged_pages()
    {
        using var broken = await Inspect.Renderer.OpenAsync(WithBrokenPage());
        Assert.Equal(new[] { 1 }, broken.DamagedPages);
        using var healthy = await Inspect.Renderer.OpenAsync(SamplePdfFactory.Text(2));
        Assert.Empty(healthy.DamagedPages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Healthy_pages_can_be_exported_to_new_document(bool accept)
    {
        using var host = new TestHost(withShellFakes: true);
        var path = TestPaths.WriteSample(WithBrokenPage(), "uszkodzony.pdf");
        host.Get<ILocalizationService>().RegisterResources(ZetPDF.App.App.Strings);
        var session = (await host.Documents.OpenAsync(path))!;
        host.Dialogs.ConfirmResult = accept;
        await new DamagedPagesFlow(host.Documents, Inspect.Renderer, host.Dialogs, host.Get<ILocalizationService>()).OfferAsync(session, new[] { 1 }, 3);

        Assert.Contains("2", Assert.Single(host.Dialogs.Confirmations));
        Assert.Empty(host.Dialogs.Errors);
        Assert.Equal(accept ? 2 : 1, host.Documents.Documents.Count);
        Assert.Equal(WithBrokenPage(), await File.ReadAllBytesAsync(path));
        if (!accept) return;
        var created = host.Documents.Documents.Single(d => !ReferenceEquals(d, session));
        Assert.True(created.IsModified);
        using var doc = await Inspect.Renderer.OpenAsync(created.Current.GetBytes());
        Assert.Equal(2, doc.PageCount);
        Assert.Contains("PIERWSZA", (await doc.GetPageTextAsync(0)).Text);
        Assert.Contains("OSTATNIA", (await doc.GetPageTextAsync(1)).Text);
    }
}
