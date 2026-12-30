using System.Windows;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Profiles;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.TestData;

namespace ZetPDF.IntegrationTests;

public class ExportProfileTests
{
    [Fact]
    public async Task Built_in_profiles_create_email_gray_archive_and_web_results()
    {
        using var host = new TestHost();
        var service = host.Get<ExportProfileService>();
        ExportProfile P(string id) => service.Profiles.Single(p => p.Id == "builtin." + id);
        var pdf = SamplePdfFactory.Text(2);

        Assert.InRange((await service.CreatePdfAsync(pdf, P("email"))).Pdf!.Length, 1, 5 * 1024 * 1024);
        Assert.Equal(2, Inspect.PageCount((await service.CreatePdfAsync(pdf, P("gray"))).Pdf!));

        var archive = await service.CreatePdfAsync(pdf, P("archive"));
        Assert.NotNull(archive.Pdf);
        Assert.Equal(0, (await host.Get<IPdfAService>().CheckAsync(archive.Pdf!)).Failed);

        var dir = Path.Combine(host.Home, "obrazy żółte");
        var files = await service.CreateImagesAsync(pdf, P("web"), "2", dir, "umowa", null);
        Assert.EndsWith(".jpg", Assert.Single(files));
    }

    [Fact]
    public async Task Size_limit_from_a_profile_is_respected_or_reported()
    {
        using var host = new TestHost();
        var service = host.Get<ExportProfileService>();
        var pdf = SamplePdfFactory.Scanned();
        double mb = pdf.Length / 1024.0 / 1024 / 2;
        var result = await service.CreatePdfAsync(pdf, new ExportProfile { Name = "x", TargetMegabytes = mb });
        Assert.True(result.Pdf!.Length <= mb * 1024 * 1024 || result.WarningKey == "Edit.Profile.TargetMissed");
        var impossible = await service.CreatePdfAsync(pdf, new ExportProfile { Name = "x", TargetMegabytes = 0.0001 });
        Assert.Equal("Edit.Profile.TargetMissed", impossible.WarningKey);
    }

    [Fact]
    public void User_profiles_survive_restart_and_bad_values_are_corrected()
    {
        using var host = new TestHost();
        var service = host.Get<ExportProfileService>();
        service.Save(new ExportProfile { Id = "a", Name = "Do druku żółty", Kind = ExportProfileKind.Print, Copies = 3, PagesPerSheet = 2 });
        service.Save(new ExportProfile { Id = "b", Name = "Zły", Kind = ExportProfileKind.Images, Dpi = 99999, JpegQuality = -4, PagesPerSheet = 5, Copies = 0 });
        var again = new ExportProfileService(host.Get<ISettingsService>(), null!);
        var a = again.Profiles.Single(p => p.Id == "a");
        var o = ExportProfileService.PrintOptions(a, "1-2");
        Assert.Equal((3, 2, "1-2", false), (o.Copies, o.PagesPerSheet, o.PageRange, o.HighQuality));
        var b = again.Profiles.Single(p => p.Id == "b");
        Assert.Equal((1200, 1, 1, 1), (b.Dpi, b.JpegQuality, b.PagesPerSheet, b.Copies));
        again.Delete("a");
        Assert.DoesNotContain(again.Profiles, p => p.Id == "a");
        Assert.Equal(5, again.Profiles.Count(p => p.IsBuiltIn));
        Assert.Throws<ArgumentException>(() => again.Save(ExportProfileService.BuiltIn[0]));
    }
}
