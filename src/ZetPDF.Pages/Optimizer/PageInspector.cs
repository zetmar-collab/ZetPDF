using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;

namespace ZetPDF.Pages.Optimizer;

/// <summary>
/// Szuka stron pustych i powtórzonych na podstawie wyglądu i tekstu. Niczego nie usuwa. Strona z widocznym lub ukrytym tekstem
/// (np. białym na białym) nie jest uznawana za pustą; wyjątkiem jest sam numer strony przy dużej tolerancji.
/// </summary>
public sealed class PageInspector : IPageInspector
{
    private const double Dpi = 48, CompareDpi = 24;
    /// <summary>Margines pomijany przy szukaniu treści: cień i czarna krawędź skanera.</summary>
    private const double Edge = 0.03;

    private readonly IPdfRenderer _renderer;

    public PageInspector(IPdfRenderer renderer) => _renderer = renderer;

    private sealed record Page(int Index, string Text, int Width, int Height, byte[] Gray, byte[] Signature);

    public Task<PageScanResult> FindAsync(byte[] pdf, PageScanOptions options, IProgress<OperationProgress>? progress = null, CancellationToken ct = default) => Task.Run(async () =>
    {
        using var doc = await _renderer.OpenAsync(pdf, null, ct).ConfigureAwait(false);
        var damaged = doc.DamagedPages.ToHashSet();
        var blank = new List<int>();
        var duplicates = new List<DuplicatePage>();
        var seen = new List<Page>();
        for (int i = 0; i < doc.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(OperationProgress.Of(i, doc.PageCount));
            if (damaged.Contains(i)) continue; // obraz zastępczy: nie wiadomo, co jest na stronie
            var text = string.Concat((await doc.GetPageTextAsync(i, ct).ConfigureAwait(false)).Text.Where(c => !char.IsWhiteSpace(c)));
            var image = await doc.RenderPageAsync(i, RenderRequest.ForDpi(Dpi), ct).ConfigureAwait(false);
            if (IsBlank(image, text, options.Tolerance))
            {
                if (options.FindBlank) blank.Add(i);
                continue;
            }
            if (!options.FindDuplicates) continue;
            var page = Describe(i, text, await doc.RenderPageAsync(i, RenderRequest.ForDpi(CompareDpi), ct).ConfigureAwait(false));
            int same = -1;
            foreach (var other in seen)
            {
                if (!CouldMatch(page, other, options.Tolerance)) continue;
                if (options.Tolerance != PageScanTolerance.High)
                {
                    var before = await doc.RenderPageAsync(other.Index, RenderRequest.ForDpi(Dpi), ct).ConfigureAwait(false);
                    if (!PageComparison.LooksSame(before, image, lossy: options.Tolerance == PageScanTolerance.Medium)) continue;
                }
                same = other.Index;
                break;
            }
            if (same >= 0) duplicates.Add(new DuplicatePage(i, same));
            else seen.Add(page);
        }
        progress?.Report(new OperationProgress(1));
        return new PageScanResult(blank, duplicates);
    }, ct);

    // ------------------------------------------------------------------ puste

    internal static bool IsBlank(RenderedBitmap b, string text, PageScanTolerance tolerance)
    {
        if (text.Length > 0 && !(tolerance == PageScanTolerance.High && text.Length <= 12 && text.All(c => char.IsDigit(c) || c is '-' or '–' or '/' or '.'))) return false;
        int mx = tolerance == PageScanTolerance.Low ? 0 : (int)(b.Width * Edge), my = tolerance == PageScanTolerance.Low ? 0 : (int)(b.Height * Edge);
        var histogram = new int[256];
        long total = 0;
        for (int y = my; y < b.Height - my; y++)
            for (int x = mx; x < b.Width - mx; x++) { histogram[Luma(b, x, y)]++; total++; }
        if (total == 0) return false;
        // Tło = najczęstsza jasność; ciemna strona (np. okładka) nie jest pustą kartką.
        int background = Array.IndexOf(histogram, histogram.Max());
        if (background < 128) return false;
        int difference = tolerance switch { PageScanTolerance.Low => 6, PageScanTolerance.Medium => 40, _ => 60 };
        long ink = 0;
        for (int v = 0; v < 256; v++) if (Math.Abs(v - background) > difference) ink += histogram[v];
        double limit = tolerance switch { PageScanTolerance.Low => 0, PageScanTolerance.Medium => 0.0002, _ => 0.001 };
        return ink <= total * limit;
    }

    private static int Luma(RenderedBitmap b, int x, int y)
    {
        int i = y * b.Stride + x * 4;
        return (b.Bgra[i + 2] * 299 + b.Bgra[i + 1] * 587 + b.Bgra[i] * 114) / 1000;
    }

    // ------------------------------------------------------------------ powtórzone

    private static Page Describe(int index, string text, RenderedBitmap b)
    {
        var gray = new byte[b.Width * b.Height];
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++) gray[y * b.Width + x] = (byte)Luma(b, x, y);
        const int n = 8;
        var signature = new byte[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                long sum = 0; int count = 0;
                for (int y = j * b.Height / n; y < (j + 1) * b.Height / n; y++)
                    for (int x = i * b.Width / n; x < (i + 1) * b.Width / n; x++) { sum += gray[y * b.Width + x]; count++; }
                signature[j * n + i] = (byte)(count == 0 ? 0 : sum / count);
            }
        return new Page(index, text, b.Width, b.Height, gray, signature);
    }

    /// <summary>Szybkie odrzucenie par, które na pewno się różnią; przy dużej tolerancji także ostateczna decyzja.</summary>
    private static bool CouldMatch(Page a, Page b, PageScanTolerance tolerance)
    {
        if (a.Width != b.Width || a.Height != b.Height || a.Text != b.Text) return false;
        int allowed = tolerance == PageScanTolerance.High ? 25 : 12;
        for (int i = 0; i < a.Signature.Length; i++) if (Math.Abs(a.Signature[i] - b.Signature[i]) > allowed) return false;
        return tolerance != PageScanTolerance.High || Correlation(a, b) >= 0.85;
    }

    /// <summary>Największa korelacja obrazów przy przesunięciu do ±3 pikseli (ta sama kartka zeskanowana dwa razy).</summary>
    private static double Correlation(Page a, Page b)
    {
        const int shift = 3;
        double best = 0;
        for (int dy = -shift; dy <= shift; dy++)
            for (int dx = -shift; dx <= shift; dx++)
            {
                double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0; int n = 0;
                for (int y = shift; y < a.Height - shift; y++)
                    for (int x = shift; x < a.Width - shift; x++)
                    {
                        double p = a.Gray[y * a.Width + x], q = b.Gray[(y + dy) * b.Width + x + dx];
                        sa += p; sb += q; saa += p * p; sbb += q * q; sab += p * q; n++;
                    }
                double va = saa - sa * sa / n, vb = sbb - sb * sb / n;
                if (va > 0 && vb > 0) best = Math.Max(best, (sab - sa * sb / n) / Math.Sqrt(va * vb));
            }
        return best;
    }
}
