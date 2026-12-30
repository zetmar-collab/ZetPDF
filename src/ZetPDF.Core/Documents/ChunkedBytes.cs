using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ZetPDF.Core.Documents;

/// <summary>
/// Bajty podzielone na fragmenty współdzielone z innymi zrzutami tego samego dokumentu. Granice fragmentów wynikają z treści
/// (toczący się skrót), a nie z pozycji: gdy zapis przesunie w pliku niezmieniony obraz lub czcionkę, fragmenty nadal się
/// zgadzają i w pamięci jest ich jedna kopia.
/// </summary>
internal sealed class ChunkedBytes
{
    private const int MinChunk = 16 * 1024, MaxChunk = 256 * 1024;
    /// <summary>16 bitów zer: fragment ma średnio około 80 kB.</summary>
    private const ulong BoundaryMask = 0xFFFF_0000_0000_0000;
    private static readonly ulong[] Gear = CreateGear();

    private readonly byte[][] _chunks;

    private ChunkedBytes(byte[][] chunks, long length)
    {
        _chunks = chunks;
        Length = length;
    }

    public long Length { get; }

    /// <summary>Tablice fragmentów: ta sama referencja w dwóch zrzutach = wspólna pamięć.</summary>
    public IReadOnlyList<byte[]> Chunks => _chunks;

    public static ChunkedBytes Create(byte[] data, ChunkPool pool)
    {
        var chunks = new List<byte[]>();
        int start = 0;
        while (start < data.Length)
        {
            int length = NextLength(data.AsSpan(start));
            chunks.Add(pool.Share(data.AsSpan(start, length)));
            start += length;
        }
        return new ChunkedBytes(chunks.ToArray(), data.LongLength);
    }

    private static int NextLength(ReadOnlySpan<byte> data)
    {
        if (data.Length <= MinChunk) return data.Length;
        int end = Math.Min(data.Length, MaxChunk);
        ulong hash = 0;
        for (int i = MinChunk - 64; i < end; i++)
        {
            hash = (hash << 1) + Gear[data[i]];
            if (i >= MinChunk && (hash & BoundaryMask) == 0) return i + 1;
        }
        return end;
    }

    public byte[] ToArray()
    {
        var result = GC.AllocateUninitializedArray<byte>(checked((int)Length));
        int at = 0;
        foreach (var c in _chunks)
        {
            c.CopyTo(result, at);
            at += c.Length;
        }
        return result;
    }

    private static ulong[] CreateGear()
    {
        var table = new ulong[256];
        ulong x = 0x9E3779B97F4A7C15; // splitmix64: stałe wartości, więc te same dane dają zawsze te same granice
        for (int i = 0; i < table.Length; i++)
        {
            x += 0x9E3779B97F4A7C15;
            ulong z = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            table[i] = z ^ (z >> 31);
        }
        return table;
    }
}

/// <summary>Fragmenty jednego dokumentu według skrótu treści. Trzyma je słabo: fragment znika, gdy nie używa go żaden zrzut.</summary>
internal sealed class ChunkPool
{
    private readonly Dictionary<UInt128, WeakReference<byte[]>> _chunks = new();
    private readonly object _gate = new();

    public byte[] Share(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        var key = MemoryMarshal.Read<UInt128>(hash);
        lock (_gate)
        {
            if (_chunks.TryGetValue(key, out var known) && known.TryGetTarget(out var chunk) && data.SequenceEqual(chunk)) return chunk;
            var created = data.ToArray();
            _chunks[key] = new WeakReference<byte[]>(created);
            if (_chunks.Count > 4096 && _chunks.Count % 1024 == 0)
                foreach (var dead in _chunks.Where(c => !c.Value.TryGetTarget(out _)).Select(c => c.Key).ToList()) _chunks.Remove(dead);
            return created;
        }
    }
}
