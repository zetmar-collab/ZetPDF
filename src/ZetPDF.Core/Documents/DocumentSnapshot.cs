using System.Security.Cryptography;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Core.Documents;

/// <summary>
/// Niezmienny zrzut dokumentu: bajty PDF BEZ szyfrowania + ustawienia szyfrowania stosowane przy zapisie.
/// Dane trzymane w pamięci; historia Cofnij/Ponów może przenieść starsze zrzuty do pliku tymczasowego
/// (dla dokumentów zaszyfrowanych plik jest chroniony DPAPI – bieżący użytkownik).
/// <see cref="GetBytes"/> zwraca KOPIĘ – można ją swobodnie modyfikować.
/// </summary>
public sealed class DocumentSnapshot
{
    private static long _nextVersion;
    private readonly SnapshotData _data;

    private DocumentSnapshot(SnapshotData data, PdfEncryptionSettings? encryption)
    {
        _data = data;
        Encryption = encryption;
        Version = Interlocked.Increment(ref _nextVersion);
    }

    /// <summary>Tworzy zrzut. Tablica przechodzi na własność zrzutu – nie modyfikuj jej później.</summary>
    public static DocumentSnapshot FromBytes(byte[] pdf, PdfEncryptionSettings? encryption = null)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return new DocumentSnapshot(new SnapshotData(pdf), encryption);
    }

    /// <summary>Unikalny, rosnący numer wersji (każdy zrzut ma inny).</summary>
    public long Version { get; }

    public long Length => _data.Length;

    /// <summary>Szyfrowanie do zastosowania przy zapisie (null = zapis bez szyfrowania).</summary>
    public PdfEncryptionSettings? Encryption { get; }

    /// <summary>Kopia bajtów PDF (bez szyfrowania).</summary>
    public byte[] GetBytes() => _data.Read();

    /// <summary>
    /// Bajty PDF bez kopiowania, gdy zrzut jest w pamięci – TYLKO DO ODCZYTU, zmiana tablicy zepsułaby historię Cofnij/Ponów.
    /// Do przekazywania usługom modułów, które czytają dokument i zwracają nową tablicę.
    /// </summary>
    public byte[] GetSharedBytes() => _data.ReadShared();

    public Stream OpenRead() => new MemoryStream(GetBytes(), writable: false);

    /// <summary>Nowy zrzut z innymi danymi i tym samym szyfrowaniem. Tablica przechodzi na własność zrzutu.</summary>
    public DocumentSnapshot WithData(byte[] pdf) => new(new SnapshotData(pdf), Encryption);

    /// <summary>Nowy zrzut z tymi samymi danymi (współdzielonymi) i innym szyfrowaniem.</summary>
    public DocumentSnapshot WithEncryption(PdfEncryptionSettings? encryption) => new(_data, encryption);

    internal bool IsInMemory => _data.IsInMemory;
    internal bool SharesDataWith(DocumentSnapshot other) => ReferenceEquals(_data, other._data);
    /// <summary>Zamienia bajty na fragmenty współdzielone z innymi zrzutami (dla zrzutu, który przestaje być bieżący).</summary>
    internal void ShareUnchanged(ChunkPool pool) => _data.Share(pool);
    /// <summary>Zajęta pamięć z pominięciem tablic już policzonych w <paramref name="counted"/>.</summary>
    internal long MemoryBytes(HashSet<object> counted) => _data.MemoryBytes(counted);
    internal void SpillToDisk(string directory, bool protect) => _data.Spill(directory, protect);
    internal void Release() => _data.Release();

    private sealed class SnapshotData
    {
        private readonly object _gate = new();
        /// <summary>Mniejszych danych nie opłaca się dzielić.</summary>
        private const int MinShared = 512 * 1024;

        private byte[]? _memory;
        private ChunkedBytes? _chunks;
        private string? _file;
        private bool _protected;

        public SnapshotData(byte[] memory)
        {
            _memory = memory;
            Length = memory.LongLength;
        }

        public long Length { get; }

        public bool IsInMemory { get { lock (_gate) return _memory is not null || _chunks is not null; } }

        public byte[] Read()
        {
            lock (_gate)
            {
                if (_memory is not null) return (byte[])_memory.Clone();
                if (_chunks is not null) return _chunks.ToArray();
                if (_file is null) throw new ObjectDisposedException(nameof(DocumentSnapshot), "Snapshot data was released.");
                var bytes = File.ReadAllBytes(_file);
                return _protected ? ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser) : bytes;
            }
        }

        public byte[] ReadShared()
        {
            lock (_gate)
            {
                if (_memory is not null) return _memory;
                if (_chunks is not null)
                {
                    // Zrzut znów bieżący (Cofnij): całość wraca do jednej tablicy, żeby kolejne odczyty jej nie składały.
                    _memory = _chunks.ToArray();
                    _chunks = null;
                    return _memory;
                }
                // Zrzut z dysku też wraca do pamięci: bieżący dokument nie może być czytany z pliku przy każdym rysowaniu.
                var bytes = Read();
                _memory = bytes;
                try { File.Delete(_file!); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                _file = null;
                return bytes;
            }
        }

        public void Share(ChunkPool pool)
        {
            byte[]? data;
            lock (_gate) data = _memory;
            if (data is null || data.Length < MinShared) return;
            var chunks = ChunkedBytes.Create(data, pool);
            lock (_gate)
            {
                if (!ReferenceEquals(_memory, data)) return;
                _chunks = chunks;
                _memory = null;
            }
        }

        public long MemoryBytes(HashSet<object> counted)
        {
            lock (_gate)
            {
                if (_memory is not null) return counted.Add(_memory) ? _memory.LongLength : 0;
                return _chunks?.Chunks.Sum(c => counted.Add(c) ? (long)c.Length : 0) ?? 0;
            }
        }

        public void Spill(string directory, bool protect)
        {
            lock (_gate)
            {
                if (_memory is null && _chunks is null) return;
                var data = _memory ?? _chunks!.ToArray();
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"snap-{Guid.NewGuid():N}.bin");
                var payload = protect ? ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser) : data;
                try { File.WriteAllBytes(path, payload); }
                catch
                {
                    try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    throw;
                }
                _file = path;
                _protected = protect;
                _memory = null;
                _chunks = null;
            }
        }

        public void Release()
        {
            lock (_gate)
            {
                if (_file is not null)
                {
                    try { File.Delete(_file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    _file = null;
                }
                // Pamięć zwalnia GC; po Release dane z pliku są niedostępne.
            }
        }
    }
}
