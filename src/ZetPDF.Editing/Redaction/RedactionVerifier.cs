using System.Text;
using PdfSharp.Pdf;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Editing.Pdf;

namespace ZetPDF.Editing.Redaction;

/// <summary>
/// Kontrola przed redakcją (strony bez tekstu, których wyszukiwanie nie obejmie) i po niej (czy zakryte teksty nie zostały w innym
/// miejscu pliku). Kontrola niczego nie zmienia: ten sam tekst w nieoznaczonym miejscu może być tam celowo – decyduje użytkownik.
/// </summary>
public sealed class RedactionVerifier : IRedactionVerifier
{
    /// <summary>Krótsze fragmenty (pojedyncze litery, „do”) dają same przypadkowe trafienia.</summary>
    public const int MinFragmentLength = 3;
    public const int MaxLeftovers = 200;
    private const double ProbeScale = 20 / 72.0;

    private readonly IPdfRenderer _renderer;

    public RedactionVerifier(IPdfRenderer renderer) => _renderer = renderer;

    public Task<IReadOnlyList<int>> FindPagesWithoutTextAsync(byte[] pdf, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<int>>(async () =>
        {
            using var doc = await _renderer.OpenAsync(pdf, null, ct).ConfigureAwait(false);
            return await PagesWithoutTextAsync(doc, ct).ConfigureAwait(false);
        }, ct);

    /// <summary>Strony bez tekstu, na których coś jednak widać (skan, obraz). Puste strony nie są zgłaszane.</summary>
    private static async Task<List<int>> PagesWithoutTextAsync(IRenderDocument doc, CancellationToken ct)
    {
        var result = new List<int>();
        for (int i = 0; i < doc.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var text = await doc.GetPageTextAsync(i, ct).ConfigureAwait(false);
            if (text.Text.Any(char.IsLetterOrDigit)) continue;
            var bmp = await doc.RenderPageAsync(i, new RenderRequest(ProbeScale), ct).ConfigureAwait(false);
            if (!IsBlank(bmp)) result.Add(i);
        }
        return result;
    }

    private static bool IsBlank(RenderedBitmap bmp)
    {
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0, o = y * bmp.Stride; x < bmp.Width; x++, o += 4)
                if (bmp.Bgra[o] < 0xF0 || bmp.Bgra[o + 1] < 0xF0 || bmp.Bgra[o + 2] < 0xF0) return false;
        return true;
    }

    public Task<RedactionReport> VerifyAsync(byte[] before, byte[] after, IProgress<OperationProgress>? progress = null, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            var marks = RedactionService.ReadMarks(before);
            var fragments = new List<string>();
            using (var doc = await _renderer.OpenAsync(before, null, ct).ConfigureAwait(false))
                foreach (var (page, areas) in marks.OrderBy(m => m.Key))
                    fragments.AddRange(Fragments(await doc.GetPageTextAsync(page, ct).ConfigureAwait(false), areas));
            fragments = fragments.Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

            var left = new List<RedactionLeftover>();
            void Check(string? text, RedactionLeftoverPlace place, int page)
            {
                if (string.IsNullOrEmpty(text)) return;
                foreach (var f in fragments)
                    if (left.Count < MaxLeftovers && ContainsWhole(text, f) && !left.Any(l => l.Place == place && l.PageIndex == page && l.Text == f))
                        left.Add(new RedactionLeftover(f, place, page));
            }

            List<int> withoutText;
            using (var doc = await _renderer.OpenAsync(after, null, ct).ConfigureAwait(false))
            {
                for (int i = 0; i < doc.PageCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(OperationProgress.Of(i, doc.PageCount));
                    Check((await doc.GetPageTextAsync(i, ct).ConfigureAwait(false)).Text, RedactionLeftoverPlace.PageText, i);
                }
                withoutText = await PagesWithoutTextAsync(doc, ct).ConfigureAwait(false);
            }
            var (attachments, unread) = PdfSharpEdit.Read(after, doc => CheckObjects(doc, Check, ct));
            // strony zredagowane są obrazem z definicji – brak tekstu na nich nie jest ostrzeżeniem
            return new RedactionReport(marks.Count, marks.Values.Sum(v => v.Count), fragments.Count, left, withoutText.Where(p => !marks.ContainsKey(p)).ToList(), attachments, unread);
        }, ct);

    private static bool ContainsWhole(string text, string fragment) =>
        RedactionService.FindPhrase(text, fragment, TextSearchOptions.None).Any(h =>
            (h.Index == 0 || !char.IsLetterOrDigit(text[h.Index - 1])) && (h.Index + h.Length >= text.Length || !char.IsLetterOrDigit(text[h.Index + h.Length])));

    /// <summary>Ciągi znaków, których środek leży w obszarze (tekst zakryty jednym oznaczeniem = jeden fragment).</summary>
    internal static IEnumerable<string> Fragments(PageText text, IReadOnlyList<PdfRect> areas)
    {
        foreach (var area in areas)
        {
            var sb = new StringBuilder();
            var parts = new List<string>();
            foreach (var c in text.Chars)
            {
                if (c.IsGenerated) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); continue; }
                if (area.Contains(new PdfPoint((c.Box.Left + c.Box.Right) / 2, (c.Box.Bottom + c.Box.Top) / 2))) { sb.Append(c.Char); continue; }
                if (sb.Length > 0) parts.Add(sb.ToString());
                sb.Clear();
            }
            if (sb.Length > 0) parts.Add(sb.ToString());
            foreach (var p in parts)
            {
                var t = p.Trim().Trim('.', ',', ';', ':', '(', ')', '"', '\'');
                if (t.Count(char.IsLetterOrDigit) >= MinFragmentLength) yield return t;
            }
        }
    }

    /// <summary>Teksty poza treścią stron: właściwości, XMP, zakładki, komentarze, pola, pozostałe ciągi. Zwraca liczbę załączników (ich zawartość nie jest czytana) i danych, których nie dało się odczytać.</summary>
    private static (int Attachments, int Unread) CheckObjects(PdfDocument doc, Action<string?, RedactionLeftoverPlace, int> check, CancellationToken ct)
    {
        int attachments = 0, unread = 0;
        var pageOf = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < doc.PageCount; i++)
            foreach (var a in PdfObjects.Annotations(doc.Pages[i])) pageOf[a] = i;
        foreach (var kv in doc.Info.Elements) check((PdfObjects.Resolve(kv.Value) as PdfString)?.Value, RedactionLeftoverPlace.Metadata, -1);
        // teksty i tablice zapisane jako osobne obiekty: nie wiadomo, do czego należą
        foreach (var obj in doc.Internals.GetAllObjects().Where(o => o is PdfArray or PdfStringObject))
            foreach (var s in Strings(obj, 0, () => unread++)) check(s, RedactionLeftoverPlace.Other, -1);
        foreach (var obj in doc.Internals.GetAllObjects().OfType<PdfDictionary>().Concat(pageOf.Keys).Distinct<PdfDictionary>(ReferenceEqualityComparer.Instance))
        {
            ct.ThrowIfCancellationRequested();
            if (ReferenceEquals(obj, doc.Info)) continue;
            if (obj.Elements.ContainsKey("/EF")) attachments++;
            if (obj.Stream is not null && obj.Elements.GetName("/Type") == "/Metadata")
            {
                if (DecodeText(obj) is { } text) check(text, RedactionLeftoverPlace.Metadata, -1);
                else unread++;
                continue;
            }
            bool annotation = pageOf.TryGetValue(obj, out var page);
            var place = obj.Elements.ContainsKey("/FT") || obj.Elements.ContainsKey("/Opt") || (annotation && PdfObjects.Subtype(obj) == "/Widget") ? RedactionLeftoverPlace.FormField
                : annotation ? RedactionLeftoverPlace.Comment
                : obj.Elements.ContainsKey("/Title") && obj.Elements.ContainsKey("/Parent") ? RedactionLeftoverPlace.Bookmark
                : RedactionLeftoverPlace.Other;
            foreach (var s in Strings(obj, 0, () => unread++)) check(s, place, annotation ? page : -1);
        }
        return (attachments, unread);
    }

    private static string? DecodeText(PdfDictionary stream)
    {
        try { return Encoding.UTF8.GetString(PdfStreamLimits.Decode(stream, PdfStreamLimits.SmallDataBytes)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private const int MaxDepth = 64;

    private static IEnumerable<string> Strings(PdfItem? item, int depth, Action tooDeep)
    {
        if (depth > MaxDepth) { tooDeep(); yield break; }
        IEnumerable<PdfItem?> children;
        switch (item)
        {
            case PdfString s: yield return s.Value; yield break;
            case PdfStringObject s: yield return s.Value; yield break;
            case PdfArray a: children = a.Elements; break;
            case PdfDictionary d: children = d.Elements.Values; break;
            default: yield break; // obiekty pośrednie są odwiedzane osobno
        }
        foreach (var c in children)
            foreach (var s in Strings(c, depth + 1, tooDeep)) yield return s;
    }
}
