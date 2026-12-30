using System.Buffers.Binary;

namespace ZetPDF.Editing.Imaging;

/// <summary>
/// Dopisuje strony do pliku TIFF po jednej. Koder WIC trzyma w pamięci wszystkie klatki aż do zapisu; tutaj każda strona jest
/// osobno zakodowanym jednostronicowym TIFF-em, który trafia do pliku od razu, z przesuniętymi adresami i dołączony do łańcucha stron.
/// </summary>
internal sealed class TiffAppender(Stream output)
{
    private const ushort Long = 4, StripOffsets = 273, TileOffsets = 324;
    private static readonly int[] TypeSize = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8 };

    /// <summary>Miejsce w pliku na adres następnej strony.</summary>
    private long _link;

    public void Append(byte[] page)
    {
        if (page.Length < 8 || page[0] != 'I' || page[1] != 'I' || BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(2)) != 42)
            throw new InvalidDataException("Unexpected TIFF page.");
        int ifd = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(4)));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(ifd));
        if (output.Length % 2 != 0) { output.Seek(0, SeekOrigin.End); output.WriteByte(0); }
        long start = output.Length;
        // Adresy w TIFF mają 32 bity.
        if (start + page.Length * 2L > uint.MaxValue) throw new IOException("TIFF file would exceed 4 GB.");
        var extra = new MemoryStream();
        for (int i = 0; i < count; i++)
        {
            var entry = page.AsSpan(ifd + 2 + i * 12, 12);
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(entry), type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
            uint n = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            long bytes = type < TypeSize.Length ? TypeSize[type] * (long)n : 0;
            var value = entry[8..];
            if (tag is StripOffsets or TileOffsets)
            {
                // Krótkie (16-bitowe) adresy nie pomieściłyby przesunięcia: tablica jest zawsze pisana od nowa jako 32-bitowa.
                var source = bytes <= 4 ? value.ToArray() : page.AsSpan((int)BinaryPrimitives.ReadUInt32LittleEndian(value), (int)bytes).ToArray();
                var moved = new byte[n * 4];
                for (int k = 0; k < n; k++)
                {
                    uint at = type == Long ? BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(k * 4)) : BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(k * 2));
                    BinaryPrimitives.WriteUInt32LittleEndian(moved.AsSpan(k * 4), checked((uint)(at + start)));
                }
                BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], Long);
                if (n == 1) moved.CopyTo(value);
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(value, checked((uint)(start + page.Length + page.Length % 2 + extra.Length)));
                    extra.Write(moved);
                }
            }
            else if (bytes > 4) BinaryPrimitives.WriteUInt32LittleEndian(value, checked((uint)(BinaryPrimitives.ReadUInt32LittleEndian(value) + start)));
        }
        int next = ifd + 2 + count * 12;
        page.AsSpan(next, 4).Clear();

        output.Seek(0, SeekOrigin.End);
        // Pierwsza strona wnosi nagłówek całego pliku; w dalszych te 8 bajtów jest nieużywane i utrzymuje proste przesunięcie adresów.
        output.Write(page);
        if (page.Length % 2 != 0) output.WriteByte(0);
        extra.WriteTo(output);
        if (start > 0)
        {
            Span<byte> address = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(address, checked((uint)(start + ifd)));
            output.Seek(_link, SeekOrigin.Begin);
            output.Write(address);
        }
        _link = start + next;
    }
}
