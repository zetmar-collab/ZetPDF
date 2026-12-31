using ZetPDF.Editing.Text;

namespace ZetPDF.Editing.Conversion;

/// <summary>Poziomy pas strony: jedna kolumna albo kilka kolumn czytanych od lewej.</summary>
internal sealed record ColumnBand(double Top, double Bottom, IReadOnlyList<List<TextLine>> Columns);

/// <summary>
/// Kolumny tekstu z samego układu linii: pionowy pas pustego miejsca w środku strony, po obu stronach którego stoją co
/// najmniej trzy linie prozy. Linie przechodzące przez ten pas (tytuły, akapity na całą szerokość) dzielą stronę na pasy.
/// </summary>
internal static class ColumnLayout
{
    private const int MinLines = 3;
    private const double MinWordsPerLine = 3;

    public static List<ColumnBand> Bands(List<TextLine> lines)
    {
        var result = new List<ColumnBand>();
        if (lines.Count == 0) return result;
        var ordered = lines.OrderByDescending(l => l.Baseline.Y).ThenBy(l => l.Bounds.Left).ToList();
        if (Gutter(ordered) is not { } gutter)
        {
            result.Add(Single(ordered));
            return result;
        }
        var plain = new List<TextLine>();
        var split = new List<TextLine>();
        void Close()
        {
            if (split.Count == 0) return;
            var left = split.Where(l => l.Bounds.Right <= gutter).ToList();
            var right = split.Where(l => l.Bounds.Left >= gutter).ToList();
            if (IsColumn(left) && IsColumn(right))
            {
                if (plain.Count > 0) { result.Add(Single(plain.ToList())); plain.Clear(); }
                // po obu stronach mogą być kolejne kolumny (układ trójłamowy)
                var columns = Flatten(left).Concat(Flatten(right)).ToList();
                result.Add(new ColumnBand(split.Max(l => l.Bounds.Top), split.Min(l => l.Bounds.Bottom), columns));
            }
            else plain.AddRange(split);
            split.Clear();
        }
        foreach (var line in ordered)
        {
            if (line.Bounds.Left < gutter && line.Bounds.Right > gutter)
            {
                Close();
                plain.Add(line);
            }
            else split.Add(line);
        }
        Close();
        if (plain.Count > 0) result.Add(Single(plain));
        return result;
    }

    private static IEnumerable<List<TextLine>> Flatten(List<TextLine> column)
    {
        var inner = Bands(column);
        return inner.Count == 1 ? inner[0].Columns : new[] { column };
    }

    private static ColumnBand Single(List<TextLine> lines) =>
        new(lines.Max(l => l.Bounds.Top), lines.Min(l => l.Bounds.Bottom), new[] { lines });

    private static bool IsColumn(List<TextLine> lines) => lines.Count >= MinLines && lines.Average(l => l.Words.Count) >= MinWordsPerLine;

    /// <summary>Środek najszerszego pustego pasa wśród linii węższych niż 60% szerokości tekstu, w środkowej części strony.</summary>
    private static double? Gutter(List<TextLine> lines)
    {
        double min = lines.Min(l => l.Bounds.Left), max = lines.Max(l => l.Bounds.Right), width = max - min;
        var narrow = lines.Where(l => l.Bounds.Width < width * 0.6).OrderBy(l => l.Bounds.Left).ToList();
        if (narrow.Count < 2 * MinLines) return null;
        double reach = narrow[0].Bounds.Right, best = 0, found = 0;
        foreach (var line in narrow.Skip(1))
        {
            double gap = line.Bounds.Left - reach, middle = reach + gap / 2;
            if (gap > best && middle > min + width * 0.2 && middle < max - width * 0.2) (best, found) = (gap, middle);
            reach = Math.Max(reach, line.Bounds.Right);
        }
        return best >= narrow.Average(l => l.FontSize) ? found : null;
    }
}
