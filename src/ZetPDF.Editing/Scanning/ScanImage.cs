using ZetPDF.Core.Contracts;

namespace ZetPDF.Editing.Scanning;

/// <summary>Operacje na obrazie skanu (BGRA). Każda zwraca nową bitmapę albo wejście, gdy nie ma czego poprawić.</summary>
internal static class ScanImage
{
    private const int DarkEdge = 90;

    public static RenderedBitmap RotateQuarter(RenderedBitmap b, int degrees)
    {
        degrees = ((degrees % 360) + 360) % 360;
        if (degrees == 0) return b;
        bool swap = degrees != 180;
        int w = swap ? b.Height : b.Width, h = swap ? b.Width : b.Height, stride = w * 4;
        var d = new byte[stride * h];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
            {
                var (sx, sy) = degrees switch { 90 => (y, b.Height - 1 - x), 180 => (b.Width - 1 - x, b.Height - 1 - y), _ => (b.Width - 1 - y, x) };
                int s = sy * b.Stride + sx * 4, o = y * stride + x * 4;
                d[o] = b.Bgra[s]; d[o + 1] = b.Bgra[s + 1]; d[o + 2] = b.Bgra[s + 2]; d[o + 3] = 255;
            }
        });
        return new RenderedBitmap(w, h, stride, d, b.Scale);
    }

    /// <summary>
    /// Zamalowuje na biało ciemne pola stykające się z krawędzią (cień skanera, tło pod kartką), najwyżej w pasie 10% od brzegu.
    /// Cienkie linie dochodzące do krawędzi zostają: liczą się tylko pola grubsze niż kilka pikseli.
    /// </summary>
    public static RenderedBitmap RemoveEdges(RenderedBitmap b)
    {
        int w = b.Width, h = b.Height, r = Math.Max(2, Math.Min(w, h) / 300);
        if (w < 50 || h < 50) return b;
        var sums = new int[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            int row = 0;
            for (int x = 0; x < w; x++)
            {
                if (Luma(b.Bgra, y * b.Stride + x * 4) < DarkEdge) row++;
                sums[(y + 1) * (w + 1) + x + 1] = sums[y * (w + 1) + x + 1] + row;
            }
        }
        int bandX = w / 10, bandY = h / 10;
        bool Thick(int x, int y)
        {
            int x0 = Math.Max(0, x - r), y0 = Math.Max(0, y - r), x1 = Math.Min(w, x + r + 1), y1 = Math.Min(h, y + r + 1);
            int dark = sums[y1 * (w + 1) + x1] - sums[y0 * (w + 1) + x1] - sums[y1 * (w + 1) + x0] + sums[y0 * (w + 1) + x0];
            return dark >= (x1 - x0) * (y1 - y0) * 9 / 10;
        }
        var marked = new bool[w * h];
        var queue = new Queue<int>();
        void Visit(int x, int y)
        {
            if ((uint)x >= (uint)w || (uint)y >= (uint)h || marked[y * w + x]) return;
            if (x >= bandX && x < w - bandX && y >= bandY && y < h - bandY) return;
            if (!Thick(x, y)) return;
            marked[y * w + x] = true;
            queue.Enqueue(y * w + x);
        }
        for (int x = 0; x < w; x++) { Visit(x, 0); Visit(x, h - 1); }
        for (int y = 0; y < h; y++) { Visit(0, y); Visit(w - 1, y); }
        if (queue.Count == 0) return b;
        var filled = new List<int>();
        while (queue.TryDequeue(out int i))
        {
            filled.Add(i);
            int x = i % w, y = i / w;
            Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
        }
        var d = (byte[])b.Bgra.Clone();
        int grow = r + 2; // rozmyta granica cienia
        var done = new bool[w * h];
        foreach (int i in filled)
        {
            int x = i % w, y = i / w;
            bool inner = x > 0 && y > 0 && x < w - 1 && y < h - 1 && marked[i - 1] && marked[i + 1] && marked[i - w] && marked[i + w];
            int g = inner ? 0 : grow;
            for (int yy = Math.Max(0, y - g); yy <= Math.Min(h - 1, y + g); yy++)
                for (int xx = Math.Max(0, x - g); xx <= Math.Min(w - 1, x + g); xx++)
                {
                    if (done[yy * w + xx]) continue;
                    done[yy * w + xx] = true;
                    int o = yy * b.Stride + xx * 4;
                    d[o] = d[o + 1] = d[o + 2] = 255;
                }
        }
        return b with { Bgra = d };
    }

    /// <summary>Dzieli obraz przez jasność papieru szacowaną w kaflach; ciemne kafle (zdjęcia) biorą jasność papieru z całej strony.</summary>
    public static RenderedBitmap CleanBackground(RenderedBitmap b)
    {
        int tile = Math.Max(16, Math.Min(b.Width, b.Height) / 40);
        int tx = (b.Width + tile - 1) / tile, ty = (b.Height + tile - 1) / tile;
        var paper = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            var levels = new double[tx * ty];
            int channel = c;
            var all = new int[256];
            for (int y = 0; y < b.Height; y += 4)
                for (int x = 0; x < b.Width; x += 4) all[b.Bgra[y * b.Stride + x * 4 + channel]]++;
            double page = Math.Max(140, Percentile(all, 0.75));
            Parallel.For(0, ty, j =>
            {
                var hist = new int[256];
                for (int i = 0; i < tx; i++)
                {
                    Array.Clear(hist);
                    for (int y = j * tile; y < Math.Min(b.Height, (j + 1) * tile); y += 2)
                        for (int x = i * tile; x < Math.Min(b.Width, (i + 1) * tile); x += 2) hist[b.Bgra[y * b.Stride + x * 4 + channel]]++;
                    double v = Percentile(hist, 0.85);
                    levels[j * tx + i] = v < page * 0.72 ? page : v;
                }
            });
            paper[c] = levels;
        }
        var d = new byte[b.Bgra.Length];
        Parallel.For(0, b.Height, y =>
        {
            double fy = Math.Clamp((y + 0.5) / tile - 0.5, 0, ty - 1);
            int y0 = (int)fy, y1 = Math.Min(ty - 1, y0 + 1);
            fy -= y0;
            for (int x = 0; x < b.Width; x++)
            {
                double fx = Math.Clamp((x + 0.5) / tile - 0.5, 0, tx - 1);
                int x0 = (int)fx, x1 = Math.Min(tx - 1, x0 + 1);
                fx -= x0;
                int o = y * b.Stride + x * 4;
                for (int c = 0; c < 3; c++)
                {
                    var p = paper[c];
                    double level = (p[y0 * tx + x0] * (1 - fx) + p[y0 * tx + x1] * fx) * (1 - fy) + (p[y1 * tx + x0] * (1 - fx) + p[y1 * tx + x1] * fx) * fy;
                    d[o + c] = (byte)Math.Min(255, b.Bgra[o + c] * 262 / Math.Max(1, level));
                }
                if (Math.Min(d[o], Math.Min(d[o + 1], d[o + 2])) >= 235) d[o] = d[o + 1] = d[o + 2] = 255; // ziarno papieru
                d[o + 3] = 255;
            }
        });
        return b with { Bgra = d };
    }

    public static RenderedBitmap Contrast(RenderedBitmap b, int amount)
    {
        amount = Math.Clamp(amount, 0, 100);
        if (amount == 0) return b;
        double black = amount * 0.7, white = 255 - amount * 0.4;
        var map = new byte[256];
        for (int v = 0; v < 256; v++) map[v] = (byte)Math.Clamp((v - black) * 255 / (white - black), 0, 255);
        var d = new byte[b.Bgra.Length];
        for (int i = 0; i + 3 < d.Length; i += 4) { d[i] = map[b.Bgra[i]]; d[i + 1] = map[b.Bgra[i + 1]]; d[i + 2] = map[b.Bgra[i + 2]]; d[i + 3] = 255; }
        return b with { Bgra = d };
    }

    /// <summary>Bez wyraźnych kolorów (czarno-biały skan zapisany w odcieniach szarości jest mniejszy).</summary>
    public static bool IsGray(RenderedBitmap b)
    {
        int colored = 0, total = 0;
        for (int y = 0; y < b.Height; y += 3)
            for (int x = 0; x < b.Width; x += 3)
            {
                int o = y * b.Stride + x * 4;
                int max = Math.Max(b.Bgra[o], Math.Max(b.Bgra[o + 1], b.Bgra[o + 2])), min = Math.Min(b.Bgra[o], Math.Min(b.Bgra[o + 1], b.Bgra[o + 2]));
                if (max - min > 40) colored++;
                total++;
            }
        return colored <= total / 2000;
    }

    private static int Luma(byte[] d, int i) => (d[i + 2] * 299 + d[i + 1] * 587 + d[i] * 114) / 1000;

    private static int Percentile(int[] histogram, double p)
    {
        long total = 0, sum = 0;
        foreach (int n in histogram) total += n;
        for (int v = 0; v < 256; v++) if ((sum += histogram[v]) >= total * p) return v;
        return 255;
    }
}
