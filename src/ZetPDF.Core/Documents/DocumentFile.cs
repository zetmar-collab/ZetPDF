using ZetPDF.Core.Localization;

namespace ZetPDF.Core.Documents;

/// <summary>
/// Jedyny odczyt całych plików wskazanych przez użytkownika. Rozmiar jest sprawdzany na otwartym pliku przed przydzieleniem
/// pamięci, a odczyt nie przekroczy limitu, nawet gdy plik w tym czasie rośnie.
/// </summary>
public static class DocumentFile
{
    /// <summary>Największy wczytywany plik: cały dokument i jego zrzuty są w pamięci (OGRANICZENIA, rozdz. 0).</summary>
    public const long MaxBytes = 1024L * 1024 * 1024;

    public static byte[] ReadAllBytes(string path, long maxBytes = MaxBytes)
    {
        using var file = Open(path, maxBytes, FileOptions.SequentialScan);
        var data = GC.AllocateUninitializedArray<byte>((int)file.Length);
        int read = file.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
        return read == data.Length ? data : data[..read];
    }

    public static async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default, long maxBytes = MaxBytes)
    {
        await using var file = Open(path, maxBytes, FileOptions.SequentialScan | FileOptions.Asynchronous);
        var data = GC.AllocateUninitializedArray<byte>((int)file.Length);
        int read = await file.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return read == data.Length ? data : data[..read];
    }

    private static FileStream Open(string path, long maxBytes, FileOptions options)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, options);
        if (file.Length <= maxBytes) return file;
        long size = file.Length;
        file.Dispose();
        throw new IOException("File is too large.").WithMessageKey("Core.Error.FileTooLarge", Path.GetFileName(path), size / (1024 * 1024), maxBytes / (1024 * 1024));
    }
}
