using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Services;
using ZetPDF.TestData;

namespace ZetPDF.Core.Tests;

/// <summary>Wspólny zapis plików: stara albo nowa kompletna treść i żadnych śmieci po błędzie.</summary>
public class SafeFileTests
{
    private const int DiskFull = unchecked((int)0x80070070);

    [Fact]
    public void Full_disk_keeps_the_old_file_removes_the_temporary_one_and_is_explained()
    {
        var dir = TestPaths.NewDirectory();
        var path = Path.Combine(dir, "wynik ąę.pdf");
        File.WriteAllText(path, "stare");

        var ex = Assert.Throws<IOException>(() => SafeFile.Write(path, s =>
        {
            s.Write(new byte[1000]);
            throw new IOException("There is not enough space on the disk.", DiskFull);
        }));

        Assert.Equal("stare", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(dir));
        using var services = new ServiceCollection().AddZetPdfCore(new AppPaths(TestPaths.NewDirectory())).BuildServiceProvider();
        var loc = services.GetRequiredService<ILocalizationService>();
        loc.SetCulture(CultureInfo.GetCultureInfo("pl"));
        Assert.Contains("miejsca na dysku", loc.Describe(ex));
    }

    [Fact]
    public async Task Cancelled_write_leaves_nothing_behind()
    {
        var dir = TestPaths.NewDirectory();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SafeFile.WriteAsync(Path.Combine(dir, "a.pdf"), new byte[10], ct: new CancellationToken(true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SafeFile.WriteViaTempAsync(Path.Combine(dir, "b.docx"), t => { File.WriteAllText(t, "x"); throw new InvalidOperationException(); }));
        Assert.Empty(Directory.GetFiles(dir));
    }

    [Fact]
    public async Task Existing_bak_file_of_the_user_is_not_touched()
    {
        var path = Path.Combine(TestPaths.NewDirectory(), "a.pdf");
        File.WriteAllText(path, "stare");
        File.WriteAllText(path + ".bak", "cudze");
        await SafeFile.WriteAsync(path, "nowe"u8.ToArray());
        Assert.Equal("nowe", File.ReadAllText(path));
        Assert.Equal("cudze", File.ReadAllText(path + ".bak"));
    }
}
