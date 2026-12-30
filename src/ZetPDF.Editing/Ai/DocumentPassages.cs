using System.Globalization;
using System.Text;

namespace ZetPDF.Editing.Ai;

/// <summary>Fragment dokumentu; <paramref name="Page"/> od 1.</summary>
public sealed record Passage(int Page, string Text);

/// <summary>
/// Indeks treści jednego dokumentu w pamięci: fragmenty z numerami stron i wyszukiwanie BM25 bez polskich znaków i z obcięciem końcówek
/// („faktury” znajduje „fakturę”). Nic nie trafia na dysk.
/// </summary>
public sealed class DocumentPassages
{
    private const int PassageLength = 900;
    private readonly List<Dictionary<string, int>> _terms = new();
    private readonly Dictionary<string, int> _documents = new(StringComparer.Ordinal);
    private readonly double _average;

    public DocumentPassages(IReadOnlyList<string> pages)
    {
        var passages = new List<Passage>();
        for (int i = 0; i < pages.Count; i++) foreach (var part in Cut(pages[i], PassageLength)) passages.Add(new Passage(i + 1, part));
        Passages = passages;
        foreach (var p in passages)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in Terms(p.Text)) counts[t] = counts.GetValueOrDefault(t) + 1;
            _terms.Add(counts);
            foreach (var t in counts.Keys) _documents[t] = _documents.GetValueOrDefault(t) + 1;
        }
        _average = _terms.Count == 0 ? 1 : Math.Max(1, _terms.Average(t => t.Values.Sum()));
        PageCount = pages.Count;
    }

    public int PageCount { get; }
    public IReadOnlyList<Passage> Passages { get; }
    public bool IsEmpty => Passages.Count == 0;

    /// <summary>Fragmenty najbliższe pytaniu, razem do <paramref name="budget"/> znaków, w kolejności stron. Bez trafień: początek dokumentu.</summary>
    public IReadOnlyList<Passage> Find(string question, int budget)
    {
        var query = Terms(question).Distinct().ToList();
        var ranked = Enumerable.Range(0, Passages.Count).Select(i => (Index: i, Score: Score(i, query))).Where(s => s.Score > 0).OrderByDescending(s => s.Score).ThenBy(s => s.Index).Select(s => s.Index).ToList();
        if (ranked.Count == 0) ranked = Enumerable.Range(0, Passages.Count).ToList();
        var chosen = new List<int>();
        int used = 0;
        foreach (int i in ranked)
        {
            if (used + Passages[i].Text.Length > budget && chosen.Count > 0) break;
            chosen.Add(i);
            used += Passages[i].Text.Length;
        }
        return chosen.Order().Select(i => Passages[i]).ToList();
    }

    private double Score(int index, List<string> query)
    {
        const double k = 1.4, b = 0.75;
        var terms = _terms[index];
        double length = terms.Values.Sum(), score = 0;
        foreach (var t in query)
        {
            if (!terms.TryGetValue(t, out int count)) continue;
            double idf = Math.Log(1 + (Passages.Count - _documents[t] + 0.5) / (_documents[t] + 0.5));
            score += idf * count * (k + 1) / (count + k * (1 - b + b * length / _average));
        }
        return score;
    }

    /// <summary>Kolejne porcje całego tekstu z oznaczeniem stron, każda do <paramref name="size"/> znaków.</summary>
    public IReadOnlyList<string> Portions(int size)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        int page = 0;
        foreach (var p in Passages)
        {
            if (sb.Length > 0 && sb.Length + p.Text.Length > size) { result.Add(sb.ToString()); sb.Clear(); page = 0; }
            if (p.Page != page) sb.Append("[str. ").Append(page = p.Page).Append("]\n");
            sb.Append(p.Text).Append('\n');
        }
        if (sb.Length > 0) result.Add(sb.ToString());
        return result;
    }

    internal static IEnumerable<string> Cut(string text, int size)
    {
        text = text.Trim();
        while (text.Length > size)
        {
            int at = text.LastIndexOfAny(new[] { '\n', '.', ' ' }, size - 1, size / 2);
            at = at < 0 ? size : at + 1;
            if (char.IsHighSurrogate(text[at - 1])) at++;
            yield return text[..at].Trim();
            text = text[at..].TrimStart();
        }
        if (text.Length > 0) yield return text;
    }

    internal static IEnumerable<string> Terms(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in (text + " ").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) { sb.Append(char.ToLowerInvariant(c) is 'ł' ? 'l' : char.ToLowerInvariant(c)); continue; }
            if (sb.Length > 0)
            {
                var word = sb.ToString();
                sb.Clear();
                if (word.Length < 3 && !word.Any(char.IsDigit)) continue;
                yield return word.Length > 5 && word.All(char.IsLetter) ? word[..Math.Max(5, word.Length - 3)] : word;
            }
        }
    }
}
