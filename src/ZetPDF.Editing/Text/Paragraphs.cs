using ZetPDF.Core.Contracts;

namespace ZetPDF.Editing.Text;

public enum ParagraphAlignment { Left, Center, Right, Justified }

/// <summary>Kolejne linie tworzące akapit, z cechami potrzebnymi do ponownego złamania tekstu.</summary>
public sealed class TextParagraph
{
    public const string Prefix = "para:";

    public TextParagraph(IReadOnlyList<TextLine> lines) => Lines = lines;

    public IReadOnlyList<TextLine> Lines { get; }
    public PdfRect Bounds => Lines.Select(l => l.Bounds).Aggregate((a, b) => a.Union(b));
    public double FontSize => Lines[0].FontSize;
    public double Left => Lines.Min(l => l.Baseline.X);
    public double Width => Lines.Max(l => l.Bounds.Right) - Left;
    public double LinePitch => Lines.Count < 2 ? FontSize * 1.2 : (Lines[0].Baseline.Y - Lines[^1].Baseline.Y) / (Lines.Count - 1);

    public ParagraphAlignment Alignment
    {
        get
        {
            static bool Same(IEnumerable<double> values) { var v = values.ToList(); return v.Count < 2 || v.Max() - v.Min() < 2.5; }
            var rest = Lines.Skip(1).ToList();
            bool lefts = Same(rest.Select(l => l.Baseline.X));
            if (lefts && Lines.Count > 2 && Same(Lines.Take(Lines.Count - 1).Select(l => l.Bounds.Right))) return ParagraphAlignment.Justified;
            if (lefts && (rest.Count > 1 || Math.Abs(rest[0].Baseline.X - Lines[0].Baseline.X) < 2.5)) return ParagraphAlignment.Left;
            if (Same(Lines.Select(l => (l.Bounds.Left + l.Bounds.Right) / 2))) return ParagraphAlignment.Center;
            return Same(Lines.Select(l => l.Bounds.Right)) ? ParagraphAlignment.Right : ParagraphAlignment.Left;
        }
    }

    /// <summary>Wcięcie pierwszej linii.</summary>
    public double Indent => Alignment is ParagraphAlignment.Left or ParagraphAlignment.Justified ? Math.Max(0, Lines[0].Baseline.X - Left) : 0;

    /// <summary>Tekst bez łamania: linie łączone spacją, a przeniesione słowa sklejane.</summary>
    public string Text
    {
        get
        {
            var text = Lines[0].Text;
            foreach (var line in Lines.Skip(1))
            {
                var next = line.Text;
                if (text.Length > 1 && text[^1] == '-' && char.IsLetter(text[^2]) && next.Length > 0 && char.IsLower(next[0])) text = text[..^1] + next;
                else text += " " + next;
            }
            return text;
        }
    }

    public PdfTextBlock ToBlock(string firstLineId)
    {
        var l = Lines[0];
        return new PdfTextBlock(Prefix + firstLineId, l.PageIndex, Bounds, Text, l.FontName, l.FontSize, l.Color, l.Bold, l.Italic);
    }
}

/// <summary>Grupowanie linii w akapity: ten sam krój i rozmiar, równa interlinia, wspólna krawędź lub środek.</summary>
public static class Paragraphs
{
    public static List<TextParagraph> Build(IReadOnlyList<TextLine> lines)
    {
        var groups = new List<List<TextLine>>();
        foreach (var line in lines.OrderByDescending(l => l.Baseline.Y).ThenBy(l => l.Baseline.X))
        {
            var group = groups.FirstOrDefault(g => Continues(g, line));
            if (group is null) groups.Add(new List<TextLine> { line });
            else group.Add(line);
        }
        return groups.Where(g => g.Count > 1).Select(g => new TextParagraph(g)).ToList();
    }

    private static bool Continues(List<TextLine> group, TextLine line)
    {
        var last = group[^1];
        double size = Math.Max(1, last.FontSize), gap = last.Baseline.Y - line.Baseline.Y;
        if (gap < size * 0.8 || gap > size * 1.75) return false;
        if (group.Count > 1 && Math.Abs(gap - (group[^2].Baseline.Y - last.Baseline.Y)) > size * 0.25) return false;
        if (Math.Abs(line.FontSize - size) > size * 0.1 || line.Bold != last.Bold || FontNames.ToFamily(line.FontName) != FontNames.ToFamily(last.FontName)) return false;
        PdfRect a = last.Bounds, b = line.Bounds;
        if (Math.Min(a.Right, b.Right) <= Math.Max(a.Left, b.Left)) return false;
        bool aligned = Math.Abs(a.Left - b.Left) < size * 2.5 || Math.Abs((a.Left + a.Right) - (b.Left + b.Right)) < size || Math.Abs(a.Right - b.Right) < size * 0.5;
        if (!aligned) return false;
        // koniec akapitu: krótka linia zakończona kropką albo nowy punkt listy
        if (last.Text.TrimEnd().EndsWith('.') && a.Right < group.Max(l => l.Bounds.Right) - size * 3) return false;
        var start = line.Text.TrimStart();
        return !(start.StartsWith('•') || start.StartsWith("– ", StringComparison.Ordinal) || start.StartsWith("- ", StringComparison.Ordinal)
            || System.Text.RegularExpressions.Regex.IsMatch(start, @"^\d{1,3}[.)]\s"));
    }
}
