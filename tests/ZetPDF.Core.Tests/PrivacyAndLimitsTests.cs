using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Services;
using ZetPDF.TestData;

namespace ZetPDF.Core.Tests;

/// <summary>Audyt S01–S03: ścieżki w dzienniku, limit wielkości plików i wydawca aktualizacji.</summary>
public class PrivacyAndLimitsTests
{
    private const string Secret = @"C:\Users\Jan Kowalski\Umowy (tajne)\umowa z Jan's Firmą.pdf";

    private static string LogOf(Action<ILogger> write, bool diagnostic = false)
    {
        var dir = TestPaths.NewDirectory();
        using var provider = new FileLoggerProvider(dir) { IncludePaths = diagnostic };
        write(provider.CreateLogger("Test"));
        return File.ReadAllText(provider.CurrentFile);
    }

    public static TheoryData<string> Entries => new() { "path", "message", "exception", "name", "unc", "missing" };

    [Theory]
    [MemberData(nameof(Entries))]
    public void Log_contains_no_document_paths_or_names(string kind)
    {
        var log = LogOf(l =>
        {
            switch (kind)
            {
                case "path": l.LogWarning("Open failed: {Path}", Secret); break;
                case "message": l.LogInformation("Old installer not removed: {Message}", $"Access to the path '{Secret}' is denied."); break;
                case "exception": l.LogError(new IOException($"The process cannot access the file '{Secret}' because it is being used."), "Failed"); break;
                case "name": l.LogError(new IOException("x"), "Error shown to user: {Context}", Path.GetFileName(Secret)); break;
                case "unc": l.LogInformation("Saved {File} ({Bytes} B)", @"\\serwer\Kowalski\umowa.pdf", 12); break;
                case "missing": l.LogError(new FileNotFoundException("Nie ma umowa z Jan's Firmą.pdf", Secret), "Failed"); break;
            }
        });
        Assert.DoesNotContain("Kowalski", log);
        Assert.DoesNotContain("mow", log);
        Assert.DoesNotContain("Firm", log);
        if (kind is not "message") Assert.Contains(kind is "exception" or "missing" ? "Failed" : "dok-", log);
    }

    [Fact]
    public void Same_document_has_the_same_identifier_and_other_text_stays()
    {
        var log = LogOf(l =>
        {
            l.LogInformation("Opened {File} ({Bytes} B)", Secret, 123);
            l.LogInformation("Saved {File} ({Bytes} B)", Secret.ToUpperInvariant(), 456);
            l.LogInformation("Module {Module} ok", "Pages");
        });
        var ids = System.Text.RegularExpressions.Regex.Matches(log, @"dok-[0-9a-f]{8}\.pdf").Select(m => m.Value).ToList();
        Assert.Equal(2, ids.Count);
        Assert.Equal(ids[0], ids[1]);
        Assert.Contains("(123 B)", log);
        Assert.Contains("Module Pages ok", log);
    }

    [Fact]
    public void Diagnostic_mode_writes_full_paths_and_follows_the_setting()
    {
        Assert.Contains(Secret, LogOf(l => l.LogWarning("Open failed: {Path}", Secret), diagnostic: true));

        var paths = new AppPaths(TestPaths.NewDirectory());
        using var services = new ServiceCollection().AddZetPdfCore(paths).BuildServiceProvider();
        var settings = services.GetRequiredService<ISettingsService>();
        var log = services.GetRequiredService<ILogger<PrivacyAndLimitsTests>>();
        log.LogWarning("A {Path}", Secret);
        settings.Update(s => s.LogFullPaths = true);
        log.LogWarning("B {Path}", Secret);
        var text = File.ReadAllText(Directory.GetFiles(paths.LogDirectory).Single());
        Assert.Matches("A dok-", text);
        Assert.Contains("B " + Secret, text);
    }

    [Fact]
    public async Task Every_file_over_the_limit_is_refused_before_reading()
    {
        var path = Path.Combine(TestPaths.NewDirectory(), "duży.pdf");
        File.WriteAllBytes(path, new byte[2000]);
        Assert.Equal(2000, DocumentFile.ReadAllBytes(path, 2000).Length);
        Assert.Equal(2000, (await DocumentFile.ReadAllBytesAsync(path)).Length);
        foreach (var ex in new Exception[] { Assert.Throws<IOException>(() => DocumentFile.ReadAllBytes(path, 1999)), await Assert.ThrowsAsync<IOException>(() => DocumentFile.ReadAllBytesAsync(path, maxBytes: 1999)) })
        {
            Assert.True(LocalizedError.TryGetMessageKey(ex, out var key, out _));
            Assert.Equal("Core.Error.FileTooLarge", key);
        }
    }

    /// <summary>Nowy kod nie może wrócić do odczytu bez limitu.</summary>
    [Fact]
    public void Modules_do_not_read_whole_files_without_the_limit()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "ZetPDF.sln"))) root = Path.GetDirectoryName(root)!;
        // Własne pliki programu (zrzuty, kopie odzyskiwania), systemowy profil kolorów i SheetReader z niższym limitem.
        var allowed = new[] { "DocumentSnapshot.cs", "RecoveryStore.cs", "PdfAInspector.cs", "SheetReader.cs" };
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\", StringComparison.Ordinal) && !allowed.Contains(Path.GetFileName(f)))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"(?<!Document)File\.ReadAllBytes"));
        Assert.Empty(found);
    }

    [Fact]
    public void Signed_program_accepts_only_installers_of_the_same_publisher()
    {
        static void Check(CodeSignatureStatus s, string? p, string? own) => UpdateService.CheckPublisher(new CodeSignature(s, p), new CodeSignature(own is null ? CodeSignatureStatus.None : CodeSignatureStatus.Valid, own));
        Check(CodeSignatureStatus.None, null, null); // dzisiejsze, niepodpisane wydania
        Check(CodeSignatureStatus.Valid, "CN=A", "CN=A");
        Assert.Throws<InvalidDataException>(() => Check(CodeSignatureStatus.Invalid, null, null));
        Assert.Throws<InvalidDataException>(() => Check(CodeSignatureStatus.None, null, "CN=A"));
        Assert.Throws<InvalidDataException>(() => Check(CodeSignatureStatus.Valid, "CN=B", "CN=A"));

        // Podpis programu jest, ale nie da się go potwierdzić: to nie to samo co brak podpisu.
        var broken = new CodeSignature(CodeSignatureStatus.Invalid, null);
        Assert.Throws<InvalidDataException>(() => UpdateService.CheckPublisher(new CodeSignature(CodeSignatureStatus.None, null), broken));
        Assert.Throws<InvalidDataException>(() => UpdateService.CheckPublisher(new CodeSignature(CodeSignatureStatus.Valid, "CN=B"), broken));
    }

    [Fact]
    public void Windows_signature_check_tells_signed_changed_and_unsigned_files_apart()
    {
        var signed = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Private.CoreLib.dll");
        var original = Authenticode.Read(signed);
        Assert.Equal(CodeSignatureStatus.Valid, original.Status);
        Assert.Contains("Microsoft", original.Publisher);

        var dir = TestPaths.NewDirectory();
        var changed = Path.Combine(dir, "zmieniony.dll");
        var bytes = File.ReadAllBytes(signed);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(changed, bytes);
        Assert.Equal(CodeSignatureStatus.Invalid, Authenticode.Read(changed).Status);
        Assert.Equal(CodeSignatureStatus.None, Authenticode.Read(typeof(PrivacyAndLimitsTests).Assembly.Location).Status);
    }
}
