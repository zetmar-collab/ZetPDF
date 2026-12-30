using System.Text;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Viewer.ReadAloud.Export;

/// <summary>Podział nagrania na pliki.</summary>
public enum AudioSplit
{
    /// <summary>Cały dokument w jednym pliku.</summary>
    None,
    /// <summary>Zakładki najwyższego poziomu.</summary>
    Chapters,
    /// <summary>Wszystkie zakładki, także podrzędne.</summary>
    AllBookmarks,
}

/// <summary>Rozdział do nagrania: tytuł i tekst.</summary>
internal sealed record AudioChapter(string Title, string Text)
{
    /// <summary>Tekst w porcjach po kilka zdań: po każdej postęp trafia na dysk, więc przerwanie traci najwyżej jedną porcję.</summary>
    public IReadOnlyList<string> Chunks(int size = 800)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        foreach (var (position, length) in SpokenPage.SplitSentences(Text))
        {
            if (sb.Length > 0 && sb.Length + length > size) { result.Add(sb.ToString()); sb.Clear(); }
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Text, position, length);
        }
        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }
}

internal static class AudioText
{
    /// <summary>Tekst stron podzielony na rozdziały. Strony spoza <paramref name="pages"/> są pomijane; rozdziały bez tekstu nie powstają.</summary>
    public static IReadOnlyList<AudioChapter> Chapters(IReadOnlyList<PageText> pages, IReadOnlyList<BookmarkNode> bookmarks, AudioSplit split, string documentTitle)
    {
        var starts = split == AudioSplit.None ? new List<(int Page, double? Top, string Title)>() : Starts(bookmarks, split == AudioSplit.AllBookmarks);
        var chapters = new List<(string Title, StringBuilder Text)> { (documentTitle, new StringBuilder()) };
        int next = 0;
        foreach (var page in pages.OrderBy(p => p.PageIndex))
        {
            int from = 0;
            while (next < starts.Count && starts[next].Page <= page.PageIndex)
            {
                var (startPage, top, title) = starts[next++];
                int cut = startPage < page.PageIndex ? from : Math.Max(from, IndexAt(page, top));
                Append(page, from, cut);
                from = cut;
                chapters.Add((title, new StringBuilder()));
            }
            Append(page, from, page.Text.Length);
        }
        return chapters.Select(c => new AudioChapter(c.Title, c.Text.ToString())).Where(c => c.Text.Any(char.IsLetterOrDigit)).ToList();

        void Append(PageText page, int from, int to)
        {
            if (to <= from) return;
            var part = new PageText(page.PageIndex, page.Text[from..to], page.Chars.Skip(from).Take(to - from).ToList());
            var text = SpokenPage.Build(part).Text;
            if (text.Length == 0) return;
            var sb = chapters[^1].Text;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(text);
        }
    }

    private static List<(int Page, double? Top, string Title)> Starts(IReadOnlyList<BookmarkNode> nodes, bool deep)
    {
        var result = new List<(int Page, double? Top, string Title)>();
        void Walk(IReadOnlyList<BookmarkNode> level)
        {
            foreach (var n in level)
            {
                if (n.PageIndex >= 0 && !string.IsNullOrWhiteSpace(n.Title)) result.Add((n.PageIndex, n.Target is { Y: > 0 } t ? t.Y : null, n.Title.Trim()));
                if (deep || n.PageIndex < 0) Walk(n.Children); // zakładka bez celu to tylko nagłówek grupy
            }
        }
        Walk(nodes);
        // Zakładki bywają w innej kolejności niż strony.
        return result.OrderBy(s => s.Page).ThenByDescending(s => s.Top ?? double.MaxValue).ToList();
    }

    /// <summary>Indeks pierwszego znaku, który leży na wysokości celu zakładki lub niżej.</summary>
    private static int IndexAt(PageText page, double? top)
    {
        if (top is not { } y) return 0;
        for (int i = 0; i < Math.Min(page.Text.Length, page.Chars.Count); i++)
        {
            var c = page.Chars[i];
            if (!c.IsGenerated && !char.IsWhiteSpace(c.Char) && !c.Box.IsEmpty && c.Box.Bottom < y) return c.Box.Top <= y + 3 ? i : LineStartAfter(page, i);
        }
        return 0;
    }

    private static int LineStartAfter(PageText page, int i)
    {
        int s = page.Text.LastIndexOf('\n', i);
        return s < 0 ? 0 : s + 1;
    }

    /// <summary>
    /// Usuwa nagłówki i stopki: wiersze z dwóch skrajnych poziomów strony (góra i dół), które po zamianie liczb na „#” powtarzają się
    /// na innych stronach. Wiersz, który się nie powtarza, zostaje.
    /// </summary>
    public static IReadOnlyList<PageText> WithoutHeadersAndFooters(IReadOnlyList<PageText> pages)
    {
        var edges = pages.Select(Edges).ToList();
        int needed = pages.Count <= 3 ? 2 : 3;
        var repeated = edges.SelectMany(e => e.Select(l => (l.Top, l.Key)).Distinct()).GroupBy(k => k).Where(g => g.Count() >= needed).Select(g => g.Key).ToHashSet();
        return pages.Select((page, i) =>
        {
            var remove = edges[i].Where(l => repeated.Contains((l.Top, l.Key))).ToList();
            if (remove.Count == 0) return page;
            var text = new StringBuilder();
            var chars = new List<TextChar>();
            for (int c = 0; c < page.Text.Length; c++)
            {
                if (remove.Any(l => c >= l.Start && c < l.End)) continue;
                text.Append(page.Text[c]);
                if (c < page.Chars.Count) chars.Add(page.Chars[c]);
            }
            return new PageText(page.PageIndex, text.ToString(), chars);
        }).ToList();
    }

    private static List<(int Start, int End, bool Top, string Key)> Edges(PageText page)
    {
        var lines = new List<(int Start, int End, double Y)>();
        int start = 0;
        for (int i = 0; i <= page.Text.Length; i++)
        {
            if (i < page.Text.Length && page.Text[i] is not ('\r' or '\n')) continue;
            var boxes = Enumerable.Range(start, i - start).Where(c => c < page.Chars.Count && !page.Chars[c].IsGenerated && !page.Chars[c].Box.IsEmpty).Select(c => page.Chars[c].Box.Bottom).ToList();
            if (boxes.Count > 0) lines.Add((start, i, boxes.Average()));
            start = i + 1;
        }
        var levels = new List<double>();
        foreach (var y in lines.Select(l => l.Y).OrderByDescending(y => y)) if (levels.Count == 0 || levels[^1] - y > 3) levels.Add(y);
        var result = new List<(int, int, bool, string)>();
        foreach (var l in lines)
        {
            int level = levels.FindIndex(y => y - l.Y <= 3);
            bool top = level < 2, bottom = level >= levels.Count - 2;
            if (top || bottom) result.Add((l.Start, l.End, top, Normalize(page.Text[l.Start..l.End])));
        }
        return result;
    }

    private static string Normalize(string line)
    {
        var sb = new StringBuilder();
        foreach (char c in line)
        {
            char n = char.IsDigit(c) ? '#' : char.IsWhiteSpace(c) ? ' ' : char.ToLowerInvariant(c);
            if (n is '#' or ' ' && sb.Length > 0 && sb[^1] == n) continue;
            sb.Append(n);
        }
        return sb.ToString().Trim();
    }
}
