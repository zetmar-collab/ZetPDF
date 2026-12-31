using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security;
using ZetPDF.Security.Actions;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class BatchPasswordTests
{
    [Fact]
    public async Task Encrypted_file_is_processed_with_its_password_and_stays_protected()
    {
        using var host = new TestHost();
        host.Get<ILocalizationService>().RegisterResources(SecurityModule.Strings);
        var wizard = host.Get<IActionWizard>();
        var action = new ActionDefinition { Id = "user.p", Name = "P", Steps = new[] { ActionWizard.Step(ActionStepTypes.Metadata, new MetadataStepOptions { Subject = "po haśle" }) } };
        var secret = PdfSecurityHelper.Encrypt(SamplePdfFactory.Text(1), new PdfEncryptionSettings("tajne", "szef", PdfEncryptionMethod.Aes256, DocumentPermissions.All));
        var file = TestPaths.WriteSample(secret);
        var target = Path.Combine(host.Home, "wynik");

        var without = await wizard.RunAsync(action, new[] { file }, new ActionRunOptions { OutputDirectory = target });
        Assert.Equal(1, without.Failed);
        var wrong = await wizard.RunAsync(action, new[] { file }, new ActionRunOptions { OutputDirectory = target, Passwords = new Dictionary<string, string> { [file] = "zle" } });
        Assert.Equal(1, wrong.Failed);

        var ok = await wizard.RunAsync(action, new[] { file }, new ActionRunOptions { OutputDirectory = target, Passwords = new Dictionary<string, string> { [file] = "tajne" } });
        Assert.True(ok.Succeeded == 1, ok.Files[0].Error);
        var output = File.ReadAllBytes(ok.Files[0].OutputPath!);
        Assert.True(PdfSecurityHelper.IsEncrypted(output));
        var info = PdfSecurityHelper.Analyze(output, "tajne");
        Assert.True(info.IsEncrypted);
    }

    [Fact]
    public async Task User_password_does_not_lift_restrictions_set_by_the_owner()
    {
        using var host = new TestHost();
        host.Get<ILocalizationService>().RegisterResources(SecurityModule.Strings);
        var action = new ActionDefinition { Id = "user.r", Name = "R", Steps = new[] { ActionWizard.Step(ActionStepTypes.Metadata, new MetadataStepOptions { Subject = "x" }) } };
        var locked = PdfSecurityHelper.Encrypt(SamplePdfFactory.Text(1), new PdfEncryptionSettings("tajne", "szef", PdfEncryptionMethod.Aes256, DocumentPermissions.Print));
        var file = TestPaths.WriteSample(locked);
        var run = (string pwd) => host.Get<IActionWizard>().RunAsync(action, new[] { file },
            new ActionRunOptions { OutputDirectory = Path.Combine(host.Home, "w"), Passwords = new Dictionary<string, string> { [file] = pwd } });
        Assert.Equal(1, (await run("tajne")).Failed);
        Assert.Equal(1, (await run("szef")).Succeeded);
    }
}
