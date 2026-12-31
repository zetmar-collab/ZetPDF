using PdfSharp.Pdf;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Pages.Engine;

/// <summary>
/// Etykiety stron idą razem ze stroną. /PageLabels liczy zakresy od pozycji, więc po usunięciu, przeniesieniu czy imporcie
/// stron trzeba je wyliczyć od nowa: na czas operacji każda strona nosi swoją etykietę, a zapis składa z nich zakresy.
/// </summary>
internal static class LabelCarry
{
    private const string Tag = "/ZetPDFLabel";
    private const string Unlabeled = "/ZetPDFNoLabels";

    private sealed record Label(PageLabelStyle Style, string Prefix, int Number, int Index);

    /// <summary>Po otwarciu do zmiany: zapamiętuje etykietę każdej strony (albo to, że dokument etykiet nie ma).</summary>
    public static void Prepare(PdfDocument doc)
    {
        var ranges = PageLabels.Read(doc);
        if (ranges.Count == 0) { doc.Internals.Catalog.Elements[Unlabeled] = new PdfBoolean(true); return; }
        for (int i = 0; i < doc.PageCount; i++) Set(doc.Pages[i], At(ranges, i, i));
    }

    /// <summary>Strona skopiowana z innego dokumentu zachowuje etykietę ze źródła.</summary>
    public static void Copy(PdfDocument src, PdfPage srcPage, PdfPage added)
    {
        var ranges = PageLabels.Read(src);
        if (ranges.Count == 0) return;
        for (int i = 0; i < src.PageCount; i++)
            if (ReferenceEquals(src.Pages[i], srcPage)) { Set(added, At(ranges, i, -1)); return; }
    }

    /// <summary>Usuwa znaczniki bez zmiany drzewa etykiet (gdy ustawia je sam użytkownik).</summary>
    public static void Discard(PdfDocument doc)
    {
        doc.Internals.Catalog.Elements.Remove(Unlabeled);
        for (int i = 0; i < doc.PageCount; i++) doc.Pages[i].Elements.Remove(Tag);
    }

    /// <summary>Przed zapisem: składa zakresy z etykiet stron i usuwa znaczniki.</summary>
    public static void Apply(PdfDocument doc)
    {
        bool keepNone = doc.Internals.Catalog.Elements.Remove(Unlabeled);
        var labels = new Label?[doc.PageCount];
        for (int i = 0; i < labels.Length; i++)
        {
            if (doc.Pages[i].Elements[Tag] is not PdfArray a) continue;
            labels[i] = new Label((PageLabelStyle)a.Elements.GetInteger(0), a.Elements.GetString(1), a.Elements.GetInteger(2), a.Elements.GetInteger(3));
            doc.Pages[i].Elements.Remove(Tag);
        }
        if (keepNone || labels.All(l => l is null)) return;
        // układ bez zmian – drzewo zostaje, jak było
        if (labels.Select((l, i) => l is not null && l.Index == i).All(x => x) && PageLabels.Read(doc).All(r => r.StartPageIndex < doc.PageCount)) return;

        var ranges = new List<PageLabelRange>();
        Label? previous = null;
        for (int i = 0; i < labels.Length; i++)
        {
            // strona bez etykiety (np. nowa, pusta) kontynuuje numerację poprzedniej
            var label = labels[i] ?? (previous is null ? new Label(PageLabelStyle.Decimal, string.Empty, i + 1, -1) : previous with { Number = previous.Number + 1 });
            if (previous is null || label.Style != previous.Style || label.Prefix != previous.Prefix
                || (label.Style != PageLabelStyle.None && label.Number != previous.Number + 1))
                ranges.Add(new PageLabelRange(i, label.Style, label.Prefix, label.Number));
            previous = label;
        }
        PageLabels.Write(doc, ranges);
    }

    private static Label At(IReadOnlyList<PageLabelRange> ranges, int page, int index)
    {
        var r = ranges.LastOrDefault(x => x.StartPageIndex <= page);
        return r is null ? new Label(PageLabelStyle.Decimal, string.Empty, page + 1, index)
            : new Label(r.Style, r.Prefix, r.StartNumber + page - r.StartPageIndex, index);
    }

    private static void Set(PdfPage page, Label label)
    {
        var a = new PdfArray();
        a.Elements.Add(new PdfInteger((int)label.Style));
        a.Elements.Add(new PdfString(label.Prefix, PdfStringEncoding.Unicode));
        a.Elements.Add(new PdfInteger(label.Number));
        a.Elements.Add(new PdfInteger(label.Index));
        page.Elements[Tag] = a;
    }
}
