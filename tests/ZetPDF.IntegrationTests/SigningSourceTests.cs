using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using ZetPDF.App.Shell;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security.Signatures;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

/// <summary>Co trafia do podpisu i co zapis robi z istniejącymi podpisami.</summary>
public class SigningSourceTests
{
    private static async Task<byte[]> SignAsync(TestHost host, byte[] pdf, string? password = null)
    {
        var sig = host.Get<ISignatureService>();
        var pfx = await sig.CreateSelfSignedIdAsync(new DigitalIdRequest("Podpisujący", "F", "p@example.com", 1, "p"));
        using var cert = new X509Certificate2(pfx, "p", X509KeyStorageFlags.EphemeralKeySet);
        return await sig.SignAsync(pdf, new SignRequest { Certificate = new SigningCertificate(CertificateSource.PfxFile, cert) }, password);
    }

    private sealed class Owner(Func<IPdfDocumentSession, bool> answer) : IOwnerProtection
    {
        public int Calls;
        public Task<bool> EnsureAsync(IPdfDocumentSession session) { Calls++; return Task.FromResult(answer(session)); }
    }

    private sealed class Prompts : IOwnerProtectionPrompts
    {
        public OwnerProtectionChoice AskOwnerProtectionChoice(string documentName, bool canEnterOwnerPassword) => OwnerProtectionChoice.Cancel;
        public string? AskOwnerPassword(string documentName, bool isRetry) => null;
        public string? AskNewPermissionsPassword(string documentName) => null;
    }

    private static SigningSource Source(TestHost host, IOwnerProtection? owner = null) => new(host.Documents, host.Dialogs, host.Get<ILocalizationService>(), owner);
    private static DocumentActions Actions(TestHost host) => new(host.Documents, host.Dialogs, host.Get<ILocalizationService>(),
        host.Get<IRecentFilesService>(), host.Shell, NullLogger<DocumentActions>.Instance, new OwnerProtectionGuard(host.Documents, new Prompts()));

    private static Task AddPageAsync(IPdfDocumentSession s) => s.ExecuteAsync(new DelegateDocumentCommand("Test",
        (pdf, _, _) => Task.FromResult(PdfSharpEdit.Modify(pdf, d => d.AddPage())), DocumentChangeKind.PageStructure, DocumentPermissions.None));

    private static string Text(TestHost host, string key, params object[] args) => host.Get<ILocalizationService>().Format(key, args);

    [Fact]
    public async Task Unmodified_file_is_signed_as_it_is()
    {
        using var host = new TestHost(withShellFakes: true);
        var signed = await SignAsync(host, SamplePdfFactory.Text(1));
        var s = (await host.Documents.OpenAsync(TestPaths.WriteSample(signed, "a.pdf")))!;
        Assert.Equal(signed, (await Source(host).PrepareAsync(s))!.Pdf);
        Assert.Empty(host.Dialogs.Confirmations);
    }

    [Fact]
    public async Task File_changed_on_disk_is_not_signed_instead_of_visible_content()
    {
        using var host = new TestHost(withShellFakes: true);
        var path = TestPaths.WriteSample(SamplePdfFactory.Text(1), "a.pdf");
        var s = (await host.Documents.OpenAsync(path))!;
        await File.WriteAllBytesAsync(path, SamplePdfFactory.Text(3));
        Assert.Null(await Source(host).PrepareAsync(s));
        Assert.Equal(Text(host, "Security.Sign.ChangedOnDisk", "a.pdf"), Assert.Single(host.Dialogs.Messages));
        await host.Documents.RevertAsync(s);
        Assert.Equal(await File.ReadAllBytesAsync(path), (await Source(host).PrepareAsync(s))!.Pdf);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Change_that_breaks_earlier_signatures_asks_first(bool accept)
    {
        using var host = new TestHost(withShellFakes: true);
        var s = (await host.Documents.OpenAsync(TestPaths.WriteSample(await SignAsync(host, SamplePdfFactory.Text(1)), "a.pdf")))!;
        await AddPageAsync(s);
        host.Dialogs.ConfirmResult = accept;
        Assert.Equal(accept, await Source(host).PrepareAsync(s) is not null);
        Assert.Equal(Text(host, "Security.Sign.BreaksSignatures", "a.pdf"), Assert.Single(host.Dialogs.Confirmations));
    }

    [Fact]
    public async Task Filled_form_is_signed_again_without_breaking_first_signature()
    {
        using var host = new TestHost(withShellFakes: true);
        var signed = await SignAsync(host, SamplePdfFactory.WithForm());
        var s = (await host.Documents.OpenAsync(TestPaths.WriteSample(signed, "a.pdf")))!;
        await s.ExecuteAsync(new DelegateDocumentCommand("Test", (pdf, _, ct) => host.Get<IFormService>().SetValuesAsync(pdf, new Dictionary<string, string> { ["imie"] = "Jan" }, ct),
            DocumentChangeKind.FormFields, DocumentPermissions.FillForms));
        var source = (await Source(host).PrepareAsync(s))!;
        Assert.Empty(host.Dialogs.Confirmations);
        var twice = await SignAsync(host, source.Pdf, source.Password);
        var results = await host.Get<ISignatureService>().ValidateAsync(twice, null);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.IntegrityOk));
    }

    [Fact]
    public async Task Owner_protection_choice_applies_to_signed_file()
    {
        using var host = new TestHost(withShellFakes: true);
        var dm = (DocumentManager)host.Documents;
        var pdf = PdfSecurityHelper.Encrypt(SamplePdfFactory.Text(1), new PdfEncryptionSettings(null, "wlasciciel", PdfEncryptionMethod.Aes256, DocumentPermissions.All & ~DocumentPermissions.Print));
        var s = (await dm.OpenAsync(TestPaths.WriteSample(pdf, "a.pdf")))!;
        await AddPageAsync(s);
        Assert.True(dm.RequiresOwnerPasswordDecision(s));

        var cancel = new Owner(_ => false);
        Assert.Null(await Source(host, cancel).PrepareAsync(s));
        Assert.Equal(1, cancel.Calls);

        var unprotected = (await Source(host, new Owner(x => { dm.SetSaveEncryptionOverride(x, null); return true; })).PrepareAsync(s))!;
        Assert.False(PdfSecurityHelper.IsEncrypted(unprotected.Pdf));
        Assert.Null(unprotected.Password);
        Assert.Null(unprotected.ReopenPassword);

        var chosen = new PdfEncryptionSettings(null, "nowe", PdfEncryptionMethod.Aes256, s.Current.Encryption!.Permissions);
        var renewed = (await Source(host, new Owner(x => { dm.SetSaveEncryptionOverride(x, chosen); return true; })).PrepareAsync(s))!;
        Assert.Equal("nowe", renewed.Password);
        Assert.Single(await host.Get<ISignatureService>().ValidateAsync(await SignAsync(host, renewed.Pdf, renewed.Password), renewed.Password));
    }

    [Fact]
    public async Task Signed_copy_is_not_written_over_file_open_in_another_tab()
    {
        using var host = new TestHost(withShellFakes: true);
        var a = (await host.Documents.OpenAsync(TestPaths.WriteSample(SamplePdfFactory.Text(1), "a.pdf")))!;
        var b = (await host.Documents.OpenAsync(TestPaths.WriteSample(SamplePdfFactory.Text(2), "b.pdf")))!;
        Assert.False(Source(host).ConfirmTarget(a, b.FilePath!.ToUpperInvariant()));
        Assert.Single(host.Dialogs.Messages);
        Assert.True(Source(host).ConfirmTarget(a, a.FilePath!));
        await File.WriteAllBytesAsync(a.FilePath!, SamplePdfFactory.Text(3));
        host.Dialogs.ConfirmResult = false;
        Assert.False(Source(host).ConfirmTarget(a, a.FilePath!)); // nadpisałoby cudze zmiany
        Assert.Single(host.Dialogs.Confirmations);
    }

    [Fact]
    public async Task Flatten_on_save_of_unmodified_signed_file_warns()
    {
        using var host = new TestHost(withShellFakes: true);
        var signed = await SignAsync(host, SamplePdfFactory.WithForm());
        var path = TestPaths.WriteSample(signed, "a.pdf");
        var s = (await host.Documents.OpenAsync(path))!;
        using var hook = host.Documents.AddSaveTransform((_, pdf, _) => Task.FromResult(PdfSharpEdit.Modify(pdf, d => d.AddPage())));
        host.Dialogs.YesNoCancelResult = YesNoCancel.Cancel;
        Assert.False(await Actions(host).SaveAsync(s));
        Assert.Equal(Text(host, "Shell.Save.Signed", "a.pdf"), Assert.Single(host.Dialogs.Questions));
        Assert.Equal(signed, await File.ReadAllBytesAsync(path));
        host.Dialogs.ConfirmResult = false;
        Assert.Null(await Source(host).PrepareAsync(s)); // podpisanie też pyta
        Assert.Single(host.Dialogs.Confirmations);
    }

    [Fact]
    public async Task Saving_unmodified_encrypted_signed_file_keeps_signature()
    {
        using var host = new TestHost(withShellFakes: true);
        var pdf = PdfSecurityHelper.Encrypt(SamplePdfFactory.Text(1), new PdfEncryptionSettings("otwarcie", "wlasciciel", PdfEncryptionMethod.Aes256, DocumentPermissions.All));
        var signed = await SignAsync(host, pdf, "wlasciciel");
        var path = TestPaths.WriteSample(signed, "a.pdf");
        var s = (await host.Documents.OpenAsync(path, "wlasciciel"))!;
        Assert.True(await Actions(host).SaveAsync(s));
        Assert.Equal(signed, await File.ReadAllBytesAsync(path));
        Assert.Empty(host.Dialogs.Questions);
        host.Dialogs.FileToSave = Path.Combine(Path.GetDirectoryName(path)!, "kopia.pdf");
        Assert.True(await Actions(host).SaveAsAsync(s));
        Assert.Equal(signed, await File.ReadAllBytesAsync(host.Dialogs.FileToSave));
        Assert.True(((DocumentManager)host.Documents).HasSignatures(s));
    }
}
