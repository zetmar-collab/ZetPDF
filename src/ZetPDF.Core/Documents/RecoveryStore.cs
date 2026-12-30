using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Core.Documents;

public enum RecoveryDocumentState
{
    /// <summary>Plik na dysku z niezapisanymi zmianami.</summary>
    Modified,
    /// <summary>Dokument jeszcze nigdy niezapisany (wynik konwersji, scalania, pusty).</summary>
    NeverSaved,
}

/// <summary>
/// Opis kopii odzyskiwania. NIE zawiera haseł: dla dokumentu chronionego zapamiętuje tylko, że ochrona była
/// (<see cref="IsProtected"/>), a hasła użytkownik podaje przy odzyskiwaniu (DECYZJE D-27).
/// </summary>
public sealed record RecoveryInfo
{
    public string Id { get; init; } = string.Empty;
    public int ProcessId { get; init; }
    /// <summary>Start procesu-właściciela (odróżnia go od innego procesu z tym samym numerem).</summary>
    public long ProcessStartUtcTicks { get; init; }
    public string? OriginalPath { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public DateTime SavedUtc { get; init; }
    public RecoveryDocumentState State { get; init; }
    public bool IsProtected { get; init; }
    public DocumentPermissions Permissions { get; init; } = DocumentPermissions.All;
    /// <summary>Stan pliku oryginalnego z chwili otwarcia lub ostatniego zapisu – po odzyskaniu działa ostrzeżenie o zmianie na dysku.</summary>
    public long SourceLength { get; init; }
    public long SourceModifiedUtcTicks { get; init; }
    public bool SourceSigned { get; init; }
}

/// <summary>
/// Folder odzyskiwania: jeden plik na dokument, <c>&lt;pid&gt;-&lt;guid&gt;.recovery</c>, z opisem (JSON) i bajtami PDF, obie części
/// chronione DPAPI (bieżący użytkownik). Jedna podmiana publikuje treść razem z opisem, więc po awarii nie mogą pochodzić
/// z różnych wersji. Na czas podmiany poprzednia kompletna kopia zostaje jako <c>.recovery.previous</c>. Czyta też pary
/// <c>.recovery</c> + <c>.info</c> z wersji do 0.6.0. Klasa jest bezpieczna wątkowo; zapis może trwać w tle.
/// </summary>
public sealed class RecoveryStore
{
    private const string PdfExtension = ".recovery";
    private const string PreviousExtension = ".recovery.previous";
    /// <summary>Opis z pary plików starszej wersji programu.</summary>
    private const string InfoExtension = ".info";
    private const string TempExtension = ".tmp";
    private const long MaxInfoBytes = 1024 * 1024;

    private static readonly byte[] Magic = "ZPDFREC2"u8.ToArray();

    private static readonly byte[] PdfEntropy = "ZetPDF.Recovery.Pdf.1"u8.ToArray();
    private static readonly byte[] InfoEntropy = "ZetPDF.Recovery.Info.1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly object _gate = new();

    public RecoveryStore(string directory) => Directory_ = directory;

    private string Directory_ { get; }

    public string DirectoryPath => Directory_;

    /// <summary>Identyfikator nowej kopii bieżącego procesu.</summary>
    public static string NewId() => $"{Environment.ProcessId}-{Guid.NewGuid():N}";

    /// <summary>Znacznik startu bieżącego procesu (do <see cref="RecoveryInfo.ProcessStartUtcTicks"/>).</summary>
    public static long CurrentProcessStartUtcTicks()
    {
        using var p = Process.GetCurrentProcess();
        return p.StartTime.ToUniversalTime().Ticks;
    }

    /// <summary>
    /// Zapisuje kopię. <paramref name="stillWanted"/> jest sprawdzane tuż przed podmianą (pod blokadą wspólną z <see cref="Delete"/>):
    /// false = dokument zapisano lub zamknięto w trakcie, więc kopii nie publikujemy. Zwraca, czy kopia została opublikowana.
    /// </summary>
    public bool Write(RecoveryInfo info, byte[] pdf, Func<bool>? stillWanted = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(pdf);
        if (!IsValidId(info.Id)) throw new ArgumentException("Invalid recovery id.", nameof(info));
        Directory.CreateDirectory(Directory_);

        var protectedInfo = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(info, Json), InfoEntropy, DataProtectionScope.CurrentUser);
        var protectedPdf = ProtectedData.Protect(pdf, PdfEntropy, DataProtectionScope.CurrentUser);
        ct.ThrowIfCancellationRequested();
        var temp = PathOf(info.Id, $".{Guid.NewGuid():N}{TempExtension}");
        try
        {
            ProtectedContainer.Write(temp, Magic, protectedInfo, protectedPdf);
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (stillWanted is not null && !stillWanted()) return false;
                var target = PathOf(info.Id, PdfExtension);
                var previous = PathOf(info.Id, PreviousExtension);
                if (File.Exists(target)) File.Replace(temp, target, previous, ignoreMetadataErrors: true);
                else File.Move(temp, target);
                TryDelete(PathOf(info.Id, InfoExtension));
                TryDelete(previous);
            }
            return true;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static byte[]? ReadPart(string file, bool pdf) => ProtectedContainer.Read(file, Magic, pdf);

    /// <summary>Odczyt bajtów PDF kopii (bez szyfrowania). Wyjątki: <see cref="IOException"/>, <see cref="CryptographicException"/>.</summary>
    public byte[] ReadPdf(string id)
    {
        if (!IsValidId(id)) throw new ArgumentException("Invalid recovery id.", nameof(id));
        // Ta sama kolejność co w FindAbandoned: kopia główna, a gdy jest urwana lub nieczytelna – poprzednia kompletna.
        foreach (var file in new[] { PathOf(id, PdfExtension), PathOf(id, PreviousExtension) })
        {
            if (TryReadContainerInfo(file, id) is not null && ReadPart(file, pdf: true) is { } data)
                return ProtectedData.Unprotect(data, PdfEntropy, DataProtectionScope.CurrentUser);
        }
        return ProtectedData.Unprotect(File.ReadAllBytes(PathOf(id, PdfExtension)), PdfEntropy, DataProtectionScope.CurrentUser);
    }

    /// <summary>Usuwa kopię i jej pliki tymczasowe (po zapisie, zamknięciu, odzyskaniu, odrzuceniu).</summary>
    public void Delete(string id)
    {
        if (!IsValidId(id)) return;
        lock (_gate)
        {
            TryDelete(PathOf(id, InfoExtension));
            TryDelete(PathOf(id, PdfExtension));
            TryDelete(PathOf(id, PreviousExtension));
        }
    }

    /// <summary>Usuwa wszystkie kopie bieżącego procesu (normalne wyjście).</summary>
    public void DeleteOwn()
    {
        var prefix = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-";
        foreach (var file in EnumerateFiles())
        {
            if (Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal))
                lock (_gate) TryDelete(file);
        }
    }

    /// <summary>
    /// Kopie porzucone przez procesy, które już nie działają (najnowsze pierwsze). Przy okazji sprząta to, czego nie da się
    /// odzyskać: pliki tymczasowe po awarii, dane bez opisu i opisy nieczytelne lub bez danych. Kopii działających procesów nie dotyka.
    /// </summary>
    public IReadOnlyList<RecoveryInfo> FindAbandoned()
    {
        var result = new List<RecoveryInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in EnumerateFiles())
        {
            var name = Path.GetFileName(file);
            var dash = name.IndexOf('-', StringComparison.Ordinal);
            var dot = name.IndexOf('.', StringComparison.Ordinal);
            if (dash <= 0 || dot < dash || !int.TryParse(name[..dash], out var pid)) continue;
            var id = name[..dot];
            if (!IsValidId(id)) continue;

            if (name.EndsWith(TempExtension, StringComparison.Ordinal))
            {
                if (!IsProcessAlive(pid, null)) TryDelete(file);
            }
            else if (name.EndsWith(PdfExtension, StringComparison.Ordinal) || name.EndsWith(PreviousExtension, StringComparison.Ordinal))
            {
                if (File.Exists(PathOf(id, InfoExtension)) || !seen.Add(id)) continue; // para ze starszej wersji – niżej
                var info = TryReadContainerInfo(PathOf(id, PdfExtension), id) ?? TryReadContainerInfo(PathOf(id, PreviousExtension), id);
                if (info is null)
                {
                    if (!IsProcessAlive(pid, null)) Delete(id);
                }
                else if (!IsProcessAlive(info.ProcessId, info.ProcessStartUtcTicks)) result.Add(info);
            }
            else if (name.EndsWith(InfoExtension, StringComparison.Ordinal))
            {
                var info = TryReadInfo(file, id);
                if (info is null || !File.Exists(PathOf(id, PdfExtension)))
                {
                    if (!IsProcessAlive(pid, null)) Delete(id);
                }
                else if (!IsProcessAlive(info.ProcessId, info.ProcessStartUtcTicks)) result.Add(info);
            }
        }
        result.Sort((a, b) => b.SavedUtc.CompareTo(a.SavedUtc));
        return result;
    }

    private static RecoveryInfo? TryReadInfo(string file, string id)
    {
        try
        {
            return new FileInfo(file).Length > MaxInfoBytes ? null : ParseInfo(File.ReadAllBytes(file), id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static RecoveryInfo? TryReadContainerInfo(string file, string id)
    {
        try
        {
            return ReadPart(file, pdf: false) is { } data ? ParseInfo(data, id) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static RecoveryInfo? ParseInfo(byte[] protectedInfo, string id)
    {
        try
        {
            var json = ProtectedData.Unprotect(protectedInfo, InfoEntropy, DataProtectionScope.CurrentUser);
            var info = JsonSerializer.Deserialize<RecoveryInfo>(json, Json);
            // Identyfikator z nazwy pliku musi zgadzać się z opisem; ścieżka oryginału – tylko pełna, bez strumieni i urządzeń.
            if (info is null || info.Id != id) return null;
            if (info.OriginalPath is not null && !IsAcceptablePath(info.OriginalPath)) return null;
            return info;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Pełna ścieżka pliku: bez ścieżek urządzeń i strumieni NTFS (dane z opisu kopii i z potoku są niezaufane).</summary>
    public static bool IsAcceptablePath(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal)
                && path.IndexOf(':', 2) < 0 && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Czy proces działa (przy znanym starcie – dokładnie ten; numer procesu system może przydzielić ponownie).</summary>
    internal static bool IsProcessAlive(int pid, long? startUtcTicks)
    {
        if (pid == Environment.ProcessId && startUtcTicks is null) return true;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            return startUtcTicks is null || p.StartTime.ToUniversalTime().Ticks == startUtcTicks.Value;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; } // proces innego użytkownika – nie nasz
    }

    private IEnumerable<string> EnumerateFiles()
    {
        try
        {
            return Directory.Exists(Directory_) ? Directory.GetFiles(Directory_) : Array.Empty<string>();
        }
        catch (IOException) { return Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static bool IsValidId(string id)
    {
        var dash = id.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 && int.TryParse(id.AsSpan(0, dash), out _) && id.Length == dash + 33
            && id.AsSpan(dash + 1).IndexOfAnyExcept("0123456789abcdef") < 0;
    }

    private string PathOf(string id, string suffix) => Path.Combine(Directory_, id + suffix);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
