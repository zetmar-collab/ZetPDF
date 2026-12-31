using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;

namespace ZetPDF.Core.Services;

/// <summary>Ustawienia historii wersji (moduł „VersionHistory”).</summary>
public sealed class VersionHistorySettings
{
    public const string Key = "VersionHistory";
    public bool Enabled { get; set; } = true;
    /// <summary>Limit miejsca na dysku dla wszystkich dokumentów razem; najstarsze wersje znikają pierwsze.</summary>
    public int MaxMegabytes { get; set; } = 500;
    public int MaxPerDocument { get; set; } = 30;
}

/// <summary>Zapamiętany stan dokumentu sprzed operacji. <paramref name="ReasonKey"/> = klucz nazwy operacji (jak w Cofnij).</summary>
public sealed record DocumentVersion(string File, string Path, DateTime CreatedUtc, string ReasonKey, long Size, string Hash)
{
    /// <summary>Uprawnienia, z jakimi dokument był otwarty, gdy powstała wersja; null we wpisach z wydań 0.7.0 i 0.7.1.</summary>
    public DocumentPermissions? Permissions { get; init; }
    public bool? WasEncrypted { get; init; }
}

/// <summary>
/// Historia wersji plików: stan dokumentu sprzed pierwszej zmiany po otwarciu lub zapisie i sprzed każdej ważnej operacji (układ stron,
/// zabezpieczenia, zmiana całego dokumentu). Zapis w tle, w profilu użytkownika, chroniony DPAPI, z limitem miejsca. Wersje dokumentu
/// chronionego hasłem są bez tego hasła, dlatego poza tym kontem Windows nie da się ich odczytać.
/// </summary>
public sealed class VersionHistory
{
    private static readonly byte[] Magic = "ZPDFVER1"u8.ToArray();
    private static readonly byte[] InfoEntropy = "ZetPDF.Version.Info.1"u8.ToArray(), PdfEntropy = "ZetPDF.Version.Pdf.1"u8.ToArray();
    private const string Extension = ".version", TempExtension = ".tmp";
    /// <summary>Tyle zapisów może czekać naraz (każdy trzyma dokument w pamięci); dalsze są pomijane.</summary>
    private const int MaxPending = 3;

    private readonly string _root;
    private readonly ISettingsService _settings;
    private readonly BackgroundWork _work;
    private readonly ILogger<VersionHistory>? _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private int _pending;

    private sealed record Info(string Path, DateTime CreatedUtc, string ReasonKey, long Size, string Hash, DocumentPermissions? Permissions = null, bool? WasEncrypted = null);

    public VersionHistory(IAppPaths paths, ISettingsService settings, BackgroundWork work, ILogger<VersionHistory>? log = null)
    {
        _root = Path.Combine(paths.LocalDataDirectory, "versions");
        _settings = settings;
        _work = work;
        _log = log;
    }

    public VersionHistorySettings Settings
    {
        get => _settings.GetModuleSettings<VersionHistorySettings>(VersionHistorySettings.Key);
        set => _settings.SetModuleSettings(VersionHistorySettings.Key, value);
    }

    /// <summary>Czy operacja jest na tyle ważna, że stan sprzed niej zawsze trafia do historii.</summary>
    internal static bool IsImportant(DocumentChangeKind kind) =>
        kind == DocumentChangeKind.All || (kind & (DocumentChangeKind.PageStructure | DocumentChangeKind.Security)) != 0;

    /// <summary>Zapisuje wersję w tle. Błąd (np. brak miejsca) trafia do dziennika i nie przerywa pracy z dokumentem.</summary>
    public Task Record(string path, byte[] pdf, string reasonKey, DocumentPermissions permissions = DocumentPermissions.All, bool encrypted = false)
    {
        if (!Settings.Enabled || pdf.LongLength > Limit / 2) return Task.CompletedTask;
        if (Interlocked.Increment(ref _pending) > MaxPending)
        {
            Interlocked.Decrement(ref _pending);
            return Task.CompletedTask;
        }
        var created = DateTime.UtcNow;
        return _work.Run(async ct =>
        {
            try
            {
                await _write.WaitAsync(ct).ConfigureAwait(false);
                try { Write(path, pdf, reasonKey, created, permissions, encrypted, ct); }
                finally { _write.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { _log?.LogWarning(ex, "Version not stored"); }
            finally { Interlocked.Decrement(ref _pending); }
        });
    }

    private long Limit => Math.Max(1, Settings.MaxMegabytes) * 1024L * 1024;

    private void Write(string path, byte[] pdf, string reasonKey, DateTime created, DocumentPermissions permissions, bool encrypted, CancellationToken ct)
    {
        var hash = Convert.ToHexString(SHA256.HashData(pdf));
        if (List(path).FirstOrDefault()?.Hash == hash) return; // ten sam stan jest już ostatnią wersją
        var directory = DirectoryOf(path);
        Directory.CreateDirectory(directory);
        var name = created.Ticks.ToString("x16", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
        var target = Path.Combine(directory, name + Extension);
        var temp = target + TempExtension;
        try
        {
            var info = JsonSerializer.SerializeToUtf8Bytes(new Info(path, created, reasonKey, pdf.LongLength, hash, permissions, encrypted));
            var data = ProtectedContainer.Protect(pdf, PdfEntropy);
            ct.ThrowIfCancellationRequested();
            ProtectedContainer.Write(temp, Magic, ProtectedContainer.Protect(info, InfoEntropy), data);
            File.Move(temp, target);
        }
        finally { TryDelete(temp); }
        Prune();
    }

    /// <summary>Wersje dokumentu, najnowsze pierwsze. Pliki nieczytelne (inne konto Windows, uszkodzone) są pomijane.</summary>
    public IReadOnlyList<DocumentVersion> List(string path)
    {
        var result = new List<DocumentVersion>();
        foreach (var file in Files(DirectoryOf(path)))
        {
            try
            {
                if (ProtectedContainer.Read(file.FullName, Magic, pdf: false) is not { } data) continue;
                if (JsonSerializer.Deserialize<Info>(ProtectedContainer.Unprotect(data, InfoEntropy)) is not { } i) continue;
                result.Add(new DocumentVersion(file.FullName, i.Path, i.CreatedUtc, i.ReasonKey, i.Size, i.Hash) { Permissions = i.Permissions, WasEncrypted = i.WasEncrypted });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { }
        }
        return result.OrderByDescending(v => v.CreatedUtc).ToList();
    }

    public byte[] Read(DocumentVersion version)
    {
        var pdf = ProtectedContainer.Unprotect(ProtectedContainer.Read(version.File, Magic, pdf: true) ?? throw new FileNotFoundException(null, version.File), PdfEntropy);
        if (Convert.ToHexString(SHA256.HashData(pdf)) != version.Hash) throw new InvalidDataException();
        return pdf;
    }

    /// <summary>Usuwa wszystkie wersje jednego dokumentu.</summary>
    public void Delete(string path)
    {
        foreach (var f in Files(DirectoryOf(path))) TryDelete(f.FullName);
    }

    /// <summary>
    /// Po trwałym usunięciu wrażliwych danych (redakcja, oczyszczanie): wersje sprzed operacji nadal je zawierają, więc za zgodą
    /// (<paramref name="confirm"/> dostaje ich liczbę) są kasowane. Czeka na zapisy w tle – także na ten sprzed właśnie wykonanej operacji.
    /// </summary>
    public async Task<bool> OfferPurgeAsync(string? path, Func<int, bool> confirm)
    {
        if (path is null) return false;
        while (Volatile.Read(ref _pending) > 0) await Task.Delay(50);
        int count = List(path).Count;
        if (count == 0 || !confirm(count)) return false;
        Delete(path);
        return true;
    }

    public long UsedBytes => AllFiles().Sum(f => f.Length);

    private void Prune()
    {
        var settings = Settings;
        long total = 0;
        var perDocument = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Nazwa pliku zaczyna się od czasu utworzenia, więc kolejność nie zależy od dat systemu plików.
        foreach (var file in AllFiles().OrderByDescending(f => f.Name, StringComparer.Ordinal))
        {
            int count = perDocument[file.DirectoryName!] = perDocument.GetValueOrDefault(file.DirectoryName!) + 1;
            total += file.Length;
            if (total > Limit || count > Math.Max(1, settings.MaxPerDocument)) { TryDelete(file.FullName); total -= file.Length; }
        }
        if (!Directory.Exists(_root)) return;
        foreach (var leftover in new DirectoryInfo(_root).EnumerateFiles("*" + TempExtension, SearchOption.AllDirectories).Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)).ToList())
            TryDelete(leftover.FullName);
    }

    private IEnumerable<FileInfo> AllFiles() =>
        Directory.Exists(_root) ? new DirectoryInfo(_root).EnumerateDirectories().SelectMany(d => Files(d.FullName)).ToList() : Enumerable.Empty<FileInfo>();

    private static IReadOnlyList<FileInfo> Files(string directory)
    {
        try { return Directory.Exists(directory) ? new DirectoryInfo(directory).GetFiles("*" + Extension) : Array.Empty<FileInfo>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
    }

    /// <summary>Folder dokumentu nazwany skrótem ścieżki: nazwy dokumentów nie są widoczne na dysku.</summary>
    private string DirectoryOf(string path) =>
        Path.Combine(_root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())), 0, 16).ToLowerInvariant());

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
