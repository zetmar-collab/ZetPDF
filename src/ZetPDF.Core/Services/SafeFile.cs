using ZetPDF.Core.Contracts;

namespace ZetPDF.Core.Services;

/// <summary>
/// Jedyny zapis plików wynikowych w programie: plik tymczasowy w tym samym folderze, potem podmiana. Plik docelowy ma zawsze
/// starą albo nową kompletną treść, a plik tymczasowy znika także po błędzie (brak miejsca, anulowanie, brak dostępu).
/// </summary>
public static class SafeFile
{
    public static void Write(string path, Action<Stream> write)
    {
        var (full, temp) = Prepare(path);
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.WriteThrough)) write(fs);
            Publish(temp, full, keepBackup: false);
        }
        finally { TryDelete(temp); }
    }

    public static void Write(string path, byte[] data) => Write(path, s => s.Write(data));

    public static async Task WriteAsync(string path, ReadOnlyMemory<byte> data, bool keepBackup = false, CancellationToken ct = default)
    {
        var (full, temp) = Prepare(path);
        try
        {
            await using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await fs.WriteAsync(data, ct).ConfigureAwait(false);
                await fs.FlushAsync(ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            Publish(temp, full, keepBackup);
        }
        finally { TryDelete(temp); }
    }

    /// <summary>Dla bibliotek, które same tworzą plik pod podaną ścieżką (DOCX, XLSX, WAV).</summary>
    public static async Task WriteViaTempAsync(string path, Func<string, Task> writeTemp)
    {
        var (full, temp) = Prepare(path);
        try
        {
            await writeTemp(temp).ConfigureAwait(false);
            Publish(temp, full, keepBackup: false);
        }
        finally { TryDelete(temp); }
    }

    private static (string Full, string Temp) Prepare(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? throw new ArgumentException("Invalid path.", nameof(path));
        Directory.CreateDirectory(dir);
        return (full, Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid().ToString("N")[..8]}.tmp"));
    }

    private static void Publish(string temp, string full, bool keepBackup)
    {
        // Bez keepBackup nie ruszamy cudzego pliku <nazwa>.bak – File.Replace nadpisałby go.
        if (File.Exists(full)) File.Replace(temp, full, keepBackup ? full + ".bak" : null, ignoreMetadataErrors: true);
        else File.Move(temp, full);
    }

    /// <summary>Pierwsza wolna nazwa: „plik.png”, „plik (2).png”, „plik (3).png”…</summary>
    public static string UniquePath(string path, Func<string, bool>? alsoTaken = null)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var candidate = path;
        for (int i = 2; File.Exists(candidate) || alsoTaken?.Invoke(candidate) == true; i++) candidate = Path.Combine(dir, $"{name} ({i}){ext}");
        return candidate;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Konflikty nazw w jednym eksporcie wielu plików. Pyta najwyżej raz na plik, a po „zastosuj do wszystkich” już nie pyta.
/// Bez pytającego (tryb wsadowy) zachowuje oba pliki: niczego nie zastępuje po cichu.
/// </summary>
public sealed class FileConflictResolver(Func<string, FileConflictDecision>? ask = null)
{
    private readonly HashSet<string> _produced = new(StringComparer.OrdinalIgnoreCase);
    private FileConflictAction? _forAll;

    /// <summary>Ścieżka do zapisu albo null (pominąć). Anulowanie = <see cref="OperationCanceledException"/>.</summary>
    public string? Resolve(string path)
    {
        path = Path.GetFullPath(path);
        if (!_produced.Contains(path) && !File.Exists(path)) return Take(path);
        // Plik z tego samego eksportu nigdy nie jest zastępowany, niezależnie od odpowiedzi.
        var action = _produced.Contains(path) ? FileConflictAction.KeepBoth : Decide(path);
        return action switch
        {
            FileConflictAction.Replace => Take(path),
            FileConflictAction.Skip => null,
            FileConflictAction.KeepBoth => Take(SafeFile.UniquePath(path, _produced.Contains)),
            _ => throw new OperationCanceledException(),
        };
    }

    private FileConflictAction Decide(string path)
    {
        if (_forAll is { } known) return known;
        if (ask is null) return FileConflictAction.KeepBoth;
        var decision = ask(path);
        if (decision.ApplyToAll) _forAll = decision.Action;
        return decision.Action;
    }

    private string Take(string path)
    {
        _produced.Add(path);
        return path;
    }
}
