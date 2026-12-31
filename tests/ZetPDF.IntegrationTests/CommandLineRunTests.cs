using ZetPDF.App;
using ZetPDF.Core.Contracts;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security;
using ZetPDF.Security.Actions;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class CommandLineRunTests
{
    [Fact]
    public async Task Action_runs_on_a_folder_and_reports_each_file_with_an_exit_code()
    {
        using var host = new TestHost();
        var loc = host.Get<ILocalizationService>();
        loc.RegisterResources(SecurityModule.Strings);
        loc.RegisterResources(App.App.Strings);
        var wizard = host.Get<IActionWizard>();
        await wizard.SaveActionAsync(new ActionDefinition
        {
            Id = "user.cli", Name = "Temat z konsoli", Steps = new[] { ActionWizard.Step(ActionStepTypes.Metadata, new MetadataStepOptions { Subject = "cli" }) },
        });
        var source = Path.Combine(host.Home, "wejście");
        var target = Path.Combine(host.Home, "wynik");
        var report = Path.Combine(host.Home, "raport.txt");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "a.pdf"), SamplePdfFactory.Text(1));

        async Task<(int Code, string Text)> Run(params string[] args)
        {
            var console = new StringWriter();
            int code = await CommandLineRun.ExecuteAsync(wizard, loc, args, console);
            return (code, console.ToString());
        }

        var ok = await Run("--run-action", "temat z konsoli", "--out", target, "--suffix", "_ok", "--report", report, source);
        Assert.Equal(0, ok.Code);
        Assert.True(File.Exists(Path.Combine(target, "a_ok.pdf")), ok.Text);
        Assert.Contains("a_ok.pdf", File.ReadAllText(report));

        File.WriteAllBytes(Path.Combine(source, "b.pdf"), SamplePdfFactory.NotAPdf());
        var partly = await Run("--run-action", "user.cli", "--out", target, source);
        Assert.Equal(1, partly.Code);
        Assert.Contains("b.pdf", partly.Text);

        Assert.Equal(2, (await Run("--run-action", "nie ma takiego", "--out", target, source)).Code);
        Assert.Equal(2, (await Run("--run-action", "user.cli", source)).Code); // brak --out
        Assert.Equal(2, (await Run("--run-action", "user.cli", "--out", target, "--literówka", source)).Code);
    }
}
