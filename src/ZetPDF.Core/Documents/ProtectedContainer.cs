using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ZetPDF.Core.Documents;

/// <summary>
/// Plik z opisem i danymi PDF w jednym kontenerze, obie części chronione DPAPI (bieżący użytkownik Windows). Nagłówek: znacznik (8 B),
/// długość opisu (4 B), długość danych (8 B); niekompletny plik jest odrzucany. Używają go kopie odzyskiwania i historia wersji.
/// </summary>
internal static class ProtectedContainer
{
    private const int HeaderLength = 20;
    private const int MaxInfoBytes = 1024 * 1024;

    public static byte[] Protect(byte[] data, byte[] entropy) => ProtectedData.Protect(data, entropy, DataProtectionScope.CurrentUser);
    public static byte[] Unprotect(byte[] data, byte[] entropy) => ProtectedData.Unprotect(data, entropy, DataProtectionScope.CurrentUser);

    /// <summary>Zapisuje nowy plik z danymi już zaszyfrowanymi przez <see cref="Protect"/>.</summary>
    public static void Write(string path, byte[] magic, byte[] info, byte[] pdf)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough);
        Span<byte> header = stackalloc byte[HeaderLength];
        magic.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], info.Length);
        BinaryPrimitives.WriteInt64LittleEndian(header[12..], pdf.Length);
        fs.Write(header);
        fs.Write(info);
        fs.Write(pdf);
        fs.Flush(flushToDisk: true);
    }

    /// <summary>Zaszyfrowana część kompletnego kontenera; null dla innego formatu, pliku urwanego i brakującego.</summary>
    public static byte[]? Read(string file, byte[] magic, bool pdf)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> header = stackalloc byte[HeaderLength];
            if (fs.Length < HeaderLength || fs.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false) < HeaderLength) return null;
            if (!header[..8].SequenceEqual(magic)) return null;
            int infoLength = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
            long pdfLength = BinaryPrimitives.ReadInt64LittleEndian(header[12..]);
            if (infoLength is <= 0 or > MaxInfoBytes || pdfLength <= 0 || pdfLength > Array.MaxLength || fs.Length != HeaderLength + infoLength + pdfLength) return null;
            var data = new byte[pdf ? pdfLength : infoLength];
            if (pdf) fs.Position = HeaderLength + infoLength;
            fs.ReadExactly(data);
            return data;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
