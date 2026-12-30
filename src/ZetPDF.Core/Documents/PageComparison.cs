using ZetPDF.Core.Contracts;

namespace ZetPDF.Core.Documents;

/// <summary>Porównanie wyglądu stron dwóch wersji dokumentu (kontrola po optymalizacji i po dopisaniu zmian do podpisanego pliku).</summary>
public static class PageComparison
{
    private const double Scale = 48 / 72.0;
    private const int Tile = 8;
    /// <summary>Dopuszczalna średnia różnica kafelka 12×12 punktów. Ponowna kompresja obrazów mieści się dużo poniżej, brak wiersza tekstu powyżej.</summary>
    private const int LossyTolerance = 20;
    private const int ExactTolerance = 3;

    /// <summary>
    /// Strony (od 0), które wyglądają inaczej. <paramref name="lossy"/> dopuszcza straty kompresji obrazów. Inna liczba stron = wszystkie strony.
    /// </summary>
    public static async Task<IReadOnlyList<int>> FindDifferentPagesAsync(IPdfRenderer renderer, byte[] before, byte[] after, bool lossy,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        using var a = await renderer.OpenAsync(before, null, ct).ConfigureAwait(false);
        using var b = await renderer.OpenAsync(after, null, ct).ConfigureAwait(false);
        if (a.PageCount != b.PageCount) return Enumerable.Range(0, a.PageCount).ToList();
        var different = new List<int>();
        for (int i = 0; i < a.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(OperationProgress.Of(i, a.PageCount));
            var request = new RenderRequest(Scale);
            var x = await a.RenderPageAsync(i, request, ct).ConfigureAwait(false);
            var y = await b.RenderPageAsync(i, request, ct).ConfigureAwait(false);
            if (!LooksSame(x, y, lossy)) different.Add(i);
        }
        return different;
    }

    /// <summary>Czy dwa obrazy tej samej strony wyglądają tak samo (<paramref name="lossy"/>: z dokładnością do strat kompresji).</summary>
    public static bool LooksSame(RenderedBitmap a, RenderedBitmap b, bool lossy)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (int ty = 0; ty < a.Height; ty += Tile)
            for (int tx = 0; tx < a.Width; tx += Tile)
            {
                int h = Math.Min(Tile, a.Height - ty), w = Math.Min(Tile, a.Width - tx);
                for (int channel = 0; channel < 3; channel++)
                {
                    int sum = 0;
                    for (int y = ty; y < ty + h; y++)
                        for (int x = tx; x < tx + w; x++)
                        {
                            int d = a.Bgra[y * a.Stride + x * 4 + channel] - b.Bgra[y * b.Stride + x * 4 + channel];
                            if (!lossy && Math.Abs(d) > ExactTolerance) return false;
                            sum += d;
                        }
                    if (Math.Abs(sum) > LossyTolerance * w * h) return false;
                }
            }
        return true;
    }
}
