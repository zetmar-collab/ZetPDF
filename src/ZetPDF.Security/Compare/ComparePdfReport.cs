using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;

namespace ZetPDF.Security.Compare;

/// <summary>Raport różnic jako PDF (A4): nagłówek z podsumowaniem i lista zmian; usunięty tekst czerwony i przekreślony, dodany zielony.</summary>
internal static class ComparePdfReport
{
    private const double Margin = 48;

    public static byte[] Build(CompareResult r, CultureInfo c)
    {
        PdfSharpEdit.EnsureInitialized();
        using var doc = new PdfDocument();
        string S(string key) => SecurityModule.Strings.GetString(key, c) ?? key;
        doc.Info.Title = S("Security.Compare.Report.Title");
        var title = new XFont("Arial", 16, XFontStyleEx.Bold);
        var bold = new XFont("Arial", 10, XFontStyleEx.Bold);
        var body = new XFont("Arial", 10);
        var small = new XFont("Arial", 8);
        // Kolory dokumentu wynikowego, nie interfejsu.
        var black = XBrushes.Black;
        var removed = new XSolidBrush(XColor.FromArgb(178, 24, 24));
        var added = new XSolidBrush(XColor.FromArgb(20, 110, 40));

        XGraphics? g = null;
        double y = 0, width = 0, bottom = 0;
        try
        {
            NewPage();
            Write(S("Security.Compare.Report.Title"), title, black, 0);
            Write(string.Format(c, S("Security.Compare.Report.DocA"), r.NameA, r.PageCountA), body, black, 0);
            Write(string.Format(c, S("Security.Compare.Report.DocB"), r.NameB, r.PageCountB), body, black, 0);
            Write(string.Format(c, S("Security.Compare.Report.Summary"), r.Changes.Count, r.Changes.Count(x => x.Kind == CompareChangeKind.Inserted),
                r.Changes.Count(x => x.Kind == CompareChangeKind.Deleted), r.Changes.Count(x => x.Kind == CompareChangeKind.Changed)), body, black, 0);
            if (r.NotCompared.Count > 0) Write(CompareService.NotComparedText(r, c), bold, removed, 0);
            foreach (var line in CompareService.CompletenessLines(r, c)) Write(line, body, black, 0);
            y += 6;
            foreach (var ch in r.Changes)
            {
                y += 6;
                if (y > bottom - 40) NewPage(); // nagłówek zmiany nie zostaje sam na dole strony
                Write(string.Format(c, S("Security.Compare.Report.Item"), ch.Index + 1, CompareService.KindText(ch.Kind, c), CompareService.PageText(ch.PageA), CompareService.PageText(ch.PageB)), bold, black, 0);
                if (ch.TextA.Length == 0 && ch.TextB.Length == 0) Write(S("Security.Compare.Graphic"), body, black, 12);
                if (ch.TextA.Length > 0) Write("− " + ch.TextA, body, removed, 12, strike: true);
                if (ch.TextB.Length > 0) Write("+ " + ch.TextB, body, added, 12);
            }
        }
        finally { g?.Dispose(); }
        return PdfSharpEdit.Save(doc);

        void NewPage()
        {
            g?.Dispose();
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(PdfSize.A4.Width);
            page.Height = XUnit.FromPoint(PdfSize.A4.Height);
            g = XGraphics.FromPdfPage(page);
            width = page.Width.Point - 2 * Margin;
            bottom = page.Height.Point - Margin;
            y = Margin;
            g.DrawString(doc.PageCount.ToString(c), small, XBrushes.Black, new XPoint(page.Width.Point / 2, page.Height.Point - 24), XStringFormats.Center);
        }

        void Write(string text, XFont font, XBrush brush, double indent, bool strike = false)
        {
            double line = font.GetHeight() * 1.15;
            foreach (var part in Wrap(text, font, width - indent))
            {
                if (y + line > bottom) NewPage();
                g!.DrawString(part, font, brush, new XPoint(Margin + indent, y + font.Size));
                if (strike) g.DrawLine(new XPen(((XSolidBrush)brush).Color, 0.6), Margin + indent, y + font.Size * 0.68, Margin + indent + g.MeasureString(part, font).Width, y + font.Size * 0.68);
                y += line;
            }
        }

        IEnumerable<string> Wrap(string text, XFont font, double max)
        {
            var current = string.Empty;
            foreach (var word in text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var rest = word;
                if (current.Length > 0)
                {
                    if (g!.MeasureString(current + " " + rest, font).Width <= max) { current += " " + rest; continue; }
                    yield return current;
                }
                // Słowo szersze niż strona (długi adres) dzielone w środku.
                while (g!.MeasureString(rest, font).Width > max && rest.Length > 1)
                {
                    int n = rest.Length;
                    while (n > 1 && g.MeasureString(rest[..n], font).Width > max) n = Math.Max(1, n * 3 / 4);
                    yield return rest[..n];
                    rest = rest[n..];
                }
                current = rest;
            }
            if (current.Length > 0) yield return current;
        }
    }
}
