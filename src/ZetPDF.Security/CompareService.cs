using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;
using ZetPDF.Core.Contracts;
using ZetPDF.Security.Compare;
using CompareOptions = ZetPDF.Core.Contracts.CompareOptions;

namespace ZetPDF.Security;

/// <summary>
/// Porównanie dwóch PDF: słowa z pozycjami (PdfPig) z całych dokumentów → różnice słowo po słowie (Myers,
/// własna implementacja) → zmiany (wstawione/usunięte/zmienione) z prostokątami po obu stronach, dopasowanie
/// stron (wg liczby wspólnych słów). Opcjonalnie różnice graficzne z porównania renderów (IPdfRenderer).
/// </summary>
public sealed class CompareService : ICompareService
{
    private readonly IServiceProvider? _services;

    public CompareService() { }

    public CompareService(IServiceProvider services) => _services = services;

    internal IPdfRenderer? Renderer { get; set; }

    private IPdfRenderer? ResolveRenderer() => Renderer ?? _services?.GetService<IPdfRenderer>();

    internal sealed record Word(string Text, string Key, int Page, PdfRect Box);

    public async Task<CompareResult> CompareAsync(byte[] pdfA, string nameA, byte[] pdfB, string nameB, CompareOptions options,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pdfA);
        ArgumentNullException.ThrowIfNull(pdfB);
        options ??= new CompareOptions();
        var (wordsA, countA, sizesA) = await Task.Run(() => ExtractWords(pdfA, options, ct), ct).ConfigureAwait(false);
        progress?.Report(new OperationProgress(0.25));
        var (wordsB, countB, sizesB) = await Task.Run(() => ExtractWords(pdfB, options, ct), ct).ConfigureAwait(false);
        progress?.Report(new OperationProgress(0.5));

        var manual = options.PagePairs.Where(p => p.PageA >= 0 && p.PageA < countA && p.PageB >= 0 && p.PageB < countB).ToList();
        var fixedA = manual.Select(p => p.PageA).ToHashSet();
        var fixedB = manual.Select(p => p.PageB).ToHashSet();
        var (changes, pairCounts) = await Task.Run(() => ComputeChanges(wordsA.Where(w => !fixedA.Contains(w.Page)).ToList(), wordsB.Where(w => !fixedB.Contains(w.Page)).ToList(), ct), ct).ConfigureAwait(false);
        var pageMap = BuildPageMap(countA, countB, pairCounts);
        if (manual.Count > 0)
        {
            pageMap = ApplyManualPairs(pageMap, manual);
            foreach (var (pa, pb) in manual)
            {
                var own = await Task.Run(() => ComputeChanges(wordsA.Where(w => w.Page == pa).ToList(), wordsB.Where(w => w.Page == pb).ToList(), ct), ct).ConfigureAwait(false);
                changes.AddRange(own.Changes.Select(c => c with { PageA = pa, PageB = pb }));
            }
        }
        progress?.Report(new OperationProgress(0.7));

        var skipped = new List<(int, int)>();
        if (options.CompareGraphics && ResolveRenderer() is { } renderer)
        {
            var graphic = await CompareGraphicsAsync(renderer, pdfA, pdfB, pageMap, sizesA, sizesB, changes, skipped, progress, ct).ConfigureAwait(false);
            changes.AddRange(graphic);
            changes.Sort((x, y) => Order(x).CompareTo(Order(y)));
        }
        // Strony bez tekstu i bez pary: porównanie słów ich nie widzi, a to też jest różnica.
        var withTextA = wordsA.Select(w => w.Page).ToHashSet();
        var withTextB = wordsB.Select(w => w.Page).ToHashSet();
        foreach (var (pa, pb) in pageMap)
        {
            if (pa >= 0 && pb >= 0) continue;
            if (pa >= 0 && !withTextA.Contains(pa))
                changes.Add(new CompareChange(0, CompareChangeKind.Deleted, pa, -1, string.Empty, string.Empty, new[] { new PdfRect(0, 0, sizesA[pa].Width, sizesA[pa].Height) }, Array.Empty<PdfRect>()));
            if (pb >= 0 && !withTextB.Contains(pb))
                changes.Add(new CompareChange(0, CompareChangeKind.Inserted, -1, pb, string.Empty, string.Empty, Array.Empty<PdfRect>(), new[] { new PdfRect(0, 0, sizesB[pb].Width, sizesB[pb].Height) }));
        }
        changes.Sort((x, y) => Order(x).CompareTo(Order(y)));
        bool graphics = options.CompareGraphics && ResolveRenderer() is not null;
        var coverage = pageMap.Select(m => new PageCoverage(m.PageA, m.PageB, withTextA.Contains(m.PageA) || withTextB.Contains(m.PageB),
            m.PageA < 0 || m.PageB < 0 ? GraphicsCoverage.NoPair : !graphics ? GraphicsCoverage.NotRequested
            : skipped.Contains((m.PageA, m.PageB)) ? GraphicsCoverage.DifferentSize : GraphicsCoverage.Compared)).ToList();
        var numbered = changes.Select((c, i) => c with { Index = i }).ToList();
        progress?.Report(new OperationProgress(1));
        return new CompareResult(nameA, nameB, countA, countB, pageMap, numbered) { NotCompared = skipped, Coverage = coverage };
    }

    private static (int, double, int, double) Order(CompareChange c)
    {
        int page = c.PageA >= 0 ? c.PageA : c.PageB;
        var r = c.RectsA.Count > 0 ? c.RectsA[0] : c.RectsB.Count > 0 ? c.RectsB[0] : default;
        return (page, -r.Top, c.PageB, r.Left);
    }

    internal static (List<Word> Words, int PageCount, List<PdfSize> Sizes) ExtractWords(byte[] pdf, CompareOptions options, CancellationToken ct)
    {
        var words = new List<Word>();
        var sizes = new List<PdfSize>();
        using var doc = PdfDocument.Open(pdf);
        for (int p = 1; p <= doc.NumberOfPages; p++)
        {
            ct.ThrowIfCancellationRequested();
            var page = doc.GetPage(p);
            sizes.Add(new PdfSize(page.Width, page.Height));
            foreach (var w in page.GetWords())
            {
                var text = w.Text;
                if (options.IgnoreWhitespace) text = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
                if (string.IsNullOrEmpty(text)) continue;
                var key = options.IgnoreCase ? text.ToLower(CultureInfo.InvariantCulture) : text;
                var b = w.BoundingBox;
                words.Add(new Word(text, key, p - 1, new PdfRect(b.Left, b.Bottom, b.Right, b.Top)));
            }
        }
        return (words, doc.NumberOfPages, sizes);
    }

    internal static (List<CompareChange> Changes, Dictionary<(int, int), int> PairCounts) ComputeChanges(IReadOnlyList<Word> a, IReadOnlyList<Word> b, CancellationToken ct)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string k) { if (!ids.TryGetValue(k, out var v)) { v = ids.Count; ids[k] = v; } return v; }
        var ia = a.Select(w => Id(w.Key)).ToArray();
        var ib = b.Select(w => Id(w.Key)).ToArray();
        var edits = MyersDiff.Diff(ia, ib, ct);

        var pairs = new Dictionary<(int, int), int>();
        var changes = new List<CompareChange>();
        var del = new List<int>();
        var ins = new List<int>();
        int lastA = -1, lastB = -1;

        void Flush()
        {
            if (del.Count == 0 && ins.Count == 0) return;
            var kind = del.Count > 0 && ins.Count > 0 ? CompareChangeKind.Changed : del.Count > 0 ? CompareChangeKind.Deleted : CompareChangeKind.Inserted;
            int pageA = del.Count > 0 ? a[del[0]].Page : lastA >= 0 ? a[lastA].Page : (a.Count > 0 ? a[0].Page : -1);
            int pageB = ins.Count > 0 ? b[ins[0]].Page : lastB >= 0 ? b[lastB].Page : (b.Count > 0 ? b[0].Page : -1);
            var rectsA = MergeLines(del.Select(i => a[i]));
            var rectsB = MergeLines(ins.Select(i => b[i]));
            // wstawienie/usunięcie: po drugiej stronie wskazujemy miejsce (słowo przed zmianą), żeby widok obok siebie miał punkt odniesienia
            if (rectsA.Count == 0 && lastA >= 0) rectsA = new List<PdfRect> { Caret(a[lastA].Box) };
            if (rectsB.Count == 0 && lastB >= 0) rectsB = new List<PdfRect> { Caret(b[lastB].Box) };
            changes.Add(new CompareChange(changes.Count, kind, pageA, pageB,
                string.Join(" ", del.Select(i => a[i].Text)), string.Join(" ", ins.Select(i => b[i].Text)), rectsA, rectsB));
            del.Clear();
            ins.Clear();
        }

        foreach (var e in edits)
        {
            switch (e.Op)
            {
                case DiffOp.Equal:
                    Flush();
                    lastA = e.IndexA; lastB = e.IndexB;
                    var key = (a[e.IndexA].Page, b[e.IndexB].Page);
                    pairs[key] = pairs.TryGetValue(key, out var n) ? n + 1 : 1;
                    break;
                case DiffOp.Delete:
                    // zmiana strony w środku bloku → osobne zmiany na każdej stronie
                    if (del.Count > 0 && a[del[^1]].Page != a[e.IndexA].Page) Flush();
                    del.Add(e.IndexA);
                    break;
                case DiffOp.Insert:
                    if (ins.Count > 0 && b[ins[^1]].Page != b[e.IndexB].Page) Flush();
                    ins.Add(e.IndexB);
                    break;
            }
        }
        Flush();
        return (changes, pairs);
    }

    private static PdfRect Caret(PdfRect r) => new(r.Right, r.Bottom, r.Right + 2, r.Top);

    /// <summary>Prostokąty słów scalone w wiersze.</summary>
    internal static List<PdfRect> MergeLines(IEnumerable<Word> words)
    {
        var result = new List<PdfRect>();
        foreach (var w in words)
        {
            if (result.Count > 0)
            {
                var last = result[^1];
                double overlap = Math.Min(last.Top, w.Box.Top) - Math.Max(last.Bottom, w.Box.Bottom);
                if (overlap > 0.5 * Math.Min(last.Height, w.Box.Height) && w.Box.Left >= last.Left - 1)
                {
                    result[^1] = last.Union(w.Box);
                    continue;
                }
            }
            result.Add(w.Box);
        }
        return result;
    }

    internal static IReadOnlyList<(int PageA, int PageB)> BuildPageMap(int countA, int countB, Dictionary<(int, int), int> pairs)
    {
        var map = new List<(int, int)>();
        var usedB = new HashSet<int>();
        int lastB = -1;
        for (int pa = 0; pa < countA; pa++)
        {
            var best = pairs.Where(p => p.Key.Item1 == pa && p.Key.Item2 > lastB && !usedB.Contains(p.Key.Item2))
                .OrderByDescending(p => p.Value).ThenBy(p => p.Key.Item2).Select(p => (int?)p.Key.Item2).FirstOrDefault();
            if (best is { } pb)
            {
                map.Add((pa, pb));
                usedB.Add(pb);
                lastB = pb;
            }
            else map.Add((pa, -1));
        }
        for (int pb = 0; pb < countB; pb++)
            if (!usedB.Contains(pb)) map.Add((-1, pb));
        // Strony bez wspólnych słów (skany, puste) parujemy po kolei w lukach między stronami już dopasowanymi.
        int previousB = -1;
        for (int i = 0; i < map.Count && map[i].Item1 >= 0; i++)
        {
            if (map[i].Item2 >= 0) { previousB = map[i].Item2; continue; }
            int nextB = map.Skip(i + 1).Where(m => m.Item1 >= 0 && m.Item2 >= 0).Select(m => m.Item2).DefaultIfEmpty(countB).First();
            int candidate = previousB + 1;
            while (candidate < nextB && usedB.Contains(candidate)) candidate++;
            if (candidate >= nextB) continue;
            map[i] = (map[i].Item1, candidate);
            usedB.Add(candidate);
            map.Remove((-1, candidate));
            previousB = candidate;
        }
        return map;
    }

    private static IReadOnlyList<(int PageA, int PageB)> ApplyManualPairs(IReadOnlyList<(int PageA, int PageB)> map, List<(int PageA, int PageB)> manual)
    {
        var fixedA = manual.Select(p => p.PageA).ToHashSet();
        var fixedB = manual.Select(p => p.PageB).ToHashSet();
        var result = new List<(int PageA, int PageB)>(manual);
        foreach (var (a, b) in map)
        {
            int pa = fixedA.Contains(a) ? -1 : a, pb = fixedB.Contains(b) ? -1 : b;
            if (pa >= 0 || pb >= 0) result.Add((pa, pb));
        }
        return result.OrderBy(m => m.PageA < 0).ThenBy(m => m.PageA).ThenBy(m => m.PageB).ToList();
    }

    /// <summary>Pary „stara=nowa” z numerami od 1, rozdzielone przecinkami; każda strona najwyżej raz.</summary>
    internal static bool TryParsePairs(string? text, int countA, int countB, out IReadOnlyList<(int PageA, int PageB)> pairs)
    {
        var result = new List<(int PageA, int PageB)>();
        pairs = Array.Empty<(int, int)>();
        foreach (var part in (text ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var sides = part.Split('=', StringSplitOptions.TrimEntries);
            if (sides.Length != 2 || !int.TryParse(sides[0], out var a) || !int.TryParse(sides[1], out var b)) return false;
            if (a < 1 || a > countA || b < 1 || b > countB || result.Any(p => p.PageA == a - 1 || p.PageB == b - 1)) return false;
            result.Add((a - 1, b - 1));
        }
        pairs = result;
        return true;
    }

    /// <summary>Ile par porównano w pełni i które strony tylko częściowo albo wcale.</summary>
    internal static IReadOnlyList<string> CompletenessLines(CompareResult r, CultureInfo c)
    {
        if (r.Coverage.Count == 0) return Array.Empty<string>();
        static string? Reason(PageCoverage p) => p.Graphics switch
        {
            GraphicsCoverage.NoPair => "Unpaired",
            GraphicsCoverage.Compared => p.HasText ? null : "GraphicsOnly",
            _ when !p.HasText => "None",
            GraphicsCoverage.DifferentSize => "TextOnlySize",
            _ => "TextOnly",
        };
        var lines = new List<string> { string.Format(c, S(c, "Security.Compare.Coverage.Summary"), r.Coverage.Count(p => Reason(p) is null), r.Coverage.Count) };
        foreach (var group in r.Coverage.GroupBy(Reason).Where(g => g.Key is not null))
            lines.Add(S(c, "Security.Compare.Coverage." + group.Key) + ": " + string.Join(", ", group.Select(p => PageText(p.PageA) + "/" + PageText(p.PageB))));
        return lines;
    }

    private static async Task<List<CompareChange>> CompareGraphicsAsync(IPdfRenderer renderer, byte[] pdfA, byte[] pdfB,
        IReadOnlyList<(int PageA, int PageB)> map, List<PdfSize> sizesA, List<PdfSize> sizesB, List<CompareChange> textChanges, List<(int, int)> skipped,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        const double scale = 0.5; // 36 DPI – wystarcza do wykrycia zmian grafiki
        const int cell = 6;
        var result = new List<CompareChange>();
        using var docA = await renderer.OpenAsync(pdfA, null, ct).ConfigureAwait(false);
        using var docB = await renderer.OpenAsync(pdfB, null, ct).ConfigureAwait(false);
        var pairs = map.Where(m => m.PageA >= 0 && m.PageB >= 0).ToList();
        int done = 0;
        foreach (var (pa, pb) in pairs)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new OperationProgress(0.7 + 0.3 * done++ / Math.Max(1, pairs.Count)));
            var infoA = docA.Pages[pa];
            var infoB = docB.Pages[pb];
            // przeliczenie współrzędnych tylko dla stron bez /Rotate i o tym samym rozmiarze
            if (infoA.Rotation != 0 || infoB.Rotation != 0 || Math.Abs(infoA.Size.Width - infoB.Size.Width) > 1 || Math.Abs(infoA.Size.Height - infoB.Size.Height) > 1)
            {
                skipped.Add((pa, pb));
                continue;
            }
            var bmpA = await docA.RenderPageAsync(pa, new RenderRequest(scale, Flags: RenderFlags.Annotations), ct).ConfigureAwait(false);
            var bmpB = await docB.RenderPageAsync(pb, new RenderRequest(scale, Flags: RenderFlags.Annotations), ct).ConfigureAwait(false);
            if (bmpA.Width != bmpB.Width || bmpA.Height != bmpB.Height) { skipped.Add((pa, pb)); continue; }
            var cells = new List<PdfRect>();
            for (int cy = 0; cy < bmpA.Height; cy += cell)
            {
                for (int cx = 0; cx < bmpA.Width; cx += cell)
                {
                    long diff = 0; int n = 0;
                    for (int y = cy; y < Math.Min(cy + cell, bmpA.Height); y++)
                    {
                        int row = y * bmpA.Stride;
                        for (int x = cx; x < Math.Min(cx + cell, bmpA.Width); x++)
                        {
                            int i = row + x * 4;
                            diff += Math.Abs(bmpA.Bgra[i] - bmpB.Bgra[i]) + Math.Abs(bmpA.Bgra[i + 1] - bmpB.Bgra[i + 1]) + Math.Abs(bmpA.Bgra[i + 2] - bmpB.Bgra[i + 2]);
                            n++;
                        }
                    }
                    if (n > 0 && diff / (3.0 * n) > 20)
                    {
                        double left = infoA.CropOrigin.X + cx / scale, right = infoA.CropOrigin.X + Math.Min(cx + cell, bmpA.Width) / scale;
                        double top = infoA.CropOrigin.Y + infoA.Size.Height - cy / scale, bottom = infoA.CropOrigin.Y + infoA.Size.Height - Math.Min(cy + cell, bmpA.Height) / scale;
                        cells.Add(new PdfRect(left, bottom, right, top));
                    }
                }
            }
            foreach (var region in Cluster(cells))
            {
                bool coveredByText = textChanges.Any(t =>
                    (t.PageA == pa && t.RectsA.Any(r => r.Inflate(4).IntersectsWith(region))) ||
                    (t.PageB == pb && t.RectsB.Any(r => r.Inflate(4).IntersectsWith(region))));
                if (coveredByText) continue;
                result.Add(new CompareChange(0, CompareChangeKind.Changed, pa, pb, string.Empty, string.Empty, new[] { region }, new[] { region }));
            }
        }
        return result;
    }

    private static List<PdfRect> Cluster(List<PdfRect> cells)
    {
        var regions = new List<PdfRect>();
        foreach (var c in cells)
        {
            var merged = c;
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = regions.Count - 1; i >= 0; i--)
                {
                    if (regions[i].Inflate(1).IntersectsWith(merged))
                    {
                        merged = merged.Union(regions[i]);
                        regions.RemoveAt(i);
                        changed = true;
                    }
                }
            }
            regions.Add(merged);
        }
        return regions;
    }

    // ------------------------------------------------------------------ raport

    public Task ExportReportAsync(CompareResult result, string path, CompareReportFormat format, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        var culture = _services?.GetService<ILocalizationService>()?.CurrentCulture ?? CultureInfo.CurrentUICulture;
        if (format == CompareReportFormat.Pdf) return Core.Services.SafeFile.WriteAsync(path, ComparePdfReport.Build(result, culture), ct: ct);
        var text = format == CompareReportFormat.Html ? BuildHtml(result, culture) : BuildText(result, culture);
        return WriteAsync(path, text, ct);
    }

    private static Task WriteAsync(string path, string text, CancellationToken ct)
    {
        var encoding = new UTF8Encoding(true);
        return Core.Services.SafeFile.WriteAsync(path, encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray(), ct: ct);
    }

    private static string S(CultureInfo c, string key) => SecurityModule.Strings.GetString(key, c) ?? key;

    internal static string KindText(CompareChangeKind kind, CultureInfo c) => S(c, kind switch
    {
        CompareChangeKind.Inserted => "Security.Compare.Kind.Inserted",
        CompareChangeKind.Deleted => "Security.Compare.Kind.Deleted",
        _ => "Security.Compare.Kind.Changed",
    });

    internal static string PageText(int page) => page >= 0 ? (page + 1).ToString(CultureInfo.InvariantCulture) : "–";

    internal static string NotComparedText(CompareResult r, CultureInfo c) =>
        string.Format(c, S(c, "Security.Compare.Report.NotCompared"), string.Join(", ", r.NotCompared.Select(x => PageText(x.PageA) + "/" + PageText(x.PageB))));

    internal static string BuildText(CompareResult r, CultureInfo c)
    {
        var sb = new StringBuilder();
        sb.AppendLine(S(c, "Security.Compare.Report.Title"));
        sb.AppendLine(string.Format(c, S(c, "Security.Compare.Report.DocA"), r.NameA, r.PageCountA));
        sb.AppendLine(string.Format(c, S(c, "Security.Compare.Report.DocB"), r.NameB, r.PageCountB));
        sb.AppendLine(string.Format(c, S(c, "Security.Compare.Report.Summary"), r.Changes.Count,
            r.Changes.Count(x => x.Kind == CompareChangeKind.Inserted), r.Changes.Count(x => x.Kind == CompareChangeKind.Deleted), r.Changes.Count(x => x.Kind == CompareChangeKind.Changed)));
        if (r.NotCompared.Count > 0) sb.AppendLine(NotComparedText(r, c));
        foreach (var line in CompletenessLines(r, c)) sb.AppendLine(line);
        sb.AppendLine(new string('-', 60));
        foreach (var ch in r.Changes)
        {
            sb.AppendLine(string.Format(c, S(c, "Security.Compare.Report.Item"), ch.Index + 1, KindText(ch.Kind, c), PageText(ch.PageA), PageText(ch.PageB)));
            if (ch.TextA.Length == 0 && ch.TextB.Length == 0) sb.AppendLine("    " + S(c, "Security.Compare.Graphic"));
            if (ch.TextA.Length > 0) sb.AppendLine("    - " + ch.TextA);
            if (ch.TextB.Length > 0) sb.AppendLine("    + " + ch.TextB);
        }
        return sb.ToString();
    }

    internal static string BuildHtml(CompareResult r, CultureInfo c)
    {
        static string E(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"").Append(c.TwoLetterISOLanguageName).Append("\"><head><meta charset=\"utf-8\"><title>")
          .Append(E(S(c, "Security.Compare.Report.Title"))).Append("</title>\n<style>")
          // kolory raportu (dokument wyjściowy, nie interfejs programu)
          .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px}table{border-collapse:collapse;width:100%}td,th{border:1px solid #bbb;padding:4px 8px;vertical-align:top}")
          .Append("del{background:#fdd;text-decoration:line-through}ins{background:#dfd;text-decoration:none}.k{white-space:nowrap}")
          .Append("</style></head><body>\n<h1>").Append(E(S(c, "Security.Compare.Report.Title"))).Append("</h1>\n<p>")
          .Append(E(string.Format(c, S(c, "Security.Compare.Report.DocA"), r.NameA, r.PageCountA))).Append("<br>")
          .Append(E(string.Format(c, S(c, "Security.Compare.Report.DocB"), r.NameB, r.PageCountB))).Append("<br>")
          .Append(E(string.Format(c, S(c, "Security.Compare.Report.Summary"), r.Changes.Count,
              r.Changes.Count(x => x.Kind == CompareChangeKind.Inserted), r.Changes.Count(x => x.Kind == CompareChangeKind.Deleted), r.Changes.Count(x => x.Kind == CompareChangeKind.Changed))))
          .Append(r.NotCompared.Count > 0 ? "<br><strong>" + E(NotComparedText(r, c)) + "</strong>" : string.Empty)
          .Append(string.Concat(CompletenessLines(r, c).Select(x => "<br>" + E(x))))
          .Append("</p>\n<table><tr><th>#</th><th>").Append(E(S(c, "Security.Compare.Column.Kind"))).Append("</th><th>")
          .Append(E(S(c, "Security.Compare.Column.PageA"))).Append("</th><th>").Append(E(S(c, "Security.Compare.Column.PageB"))).Append("</th><th>")
          .Append(E(S(c, "Security.Compare.Column.Text"))).Append("</th></tr>\n");
        foreach (var ch in r.Changes)
        {
            sb.Append("<tr><td>").Append(ch.Index + 1).Append("</td><td class=\"k\">").Append(E(KindText(ch.Kind, c))).Append("</td><td>")
              .Append(PageText(ch.PageA)).Append("</td><td>").Append(PageText(ch.PageB)).Append("</td><td>");
            if (ch.TextA.Length == 0 && ch.TextB.Length == 0) sb.Append(E(S(c, "Security.Compare.Graphic")));
            if (ch.TextA.Length > 0) sb.Append("<del>").Append(E(ch.TextA)).Append("</del> ");
            if (ch.TextB.Length > 0) sb.Append("<ins>").Append(E(ch.TextB)).Append("</ins>");
            sb.Append("</td></tr>\n");
        }
        sb.Append("</table></body></html>\n");
        return sb.ToString();
    }
}
