using System.Text;
using System.Text.RegularExpressions;

namespace ZetPDF.Viewer.ReadAloud.Wilga;

/// <summary>Fragment tekstu (pozycja i długość w tekście źródłowym).</summary>
internal readonly record struct TextSpan(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Podział tekstu na zdania według tych samych reguł co <c>wilga.js</c> (skróty, inicjały), z zachowaniem pozycji
/// w tekście. Zbyt długie odcinki (tabele, wiersze bez kropek) są dzielone na przecinkach i spacjach.
/// </summary>
internal static class WilgaText
{
    public const int MaxSpan = 300;

    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly Regex SentenceEnd = new("(?:(?<=[.!?…])|(?<=[.!?…][\"')\\]]))\\s+(?=[\"'(\\[]?[A-ZĄĆĘŁŃÓŚŹŻ0-9])", Options);
    private const string Word = "\\p{L}\\p{N}_";
    private static readonly Regex NotAnEndPl = new(
        $"(?:(?<![{Word}])(?:np|itd|itp|tzn|tj|dr|prof|mgr|inż|ul|al|św|ks|gen|płk|nr|godz|tel|ok|wg|zob|por|jw|ww|pt|tys|mln|mld|zł|gr|ur|zm|ang|łac)|(?<![{Word}])[A-ZĄĆĘŁŃÓŚŹŻ])\\.$",
        Options | RegexOptions.IgnoreCase);
    private static readonly Regex NotAnEndEn = new(
        $"(?:(?<![{Word}])(?:mr|mrs|ms|dr|prof|sr|jr|st|vs|etc|no|inc|ltd|co|corp|gen|col|capt|lt|sgt|rev|mt|ft|approx|dept|est|fig|vol|jan|feb|mar|apr|aug|sep|sept|oct|nov|dec)|(?<![{Word}])[A-Z])\\.$",
        Options | RegexOptions.IgnoreCase);

    public static IReadOnlyList<TextSpan> Split(string text, string language)
    {
        var notAnEnd = language == "pl" ? NotAnEndPl : NotAnEndEn;
        var result = new List<TextSpan>();
        int start = 0;
        foreach (Match m in SentenceEnd.Matches(text))
        {
            if (m.Index <= start) continue;
            int tail = Math.Max(start, m.Index - 16); // najdłuższy skrót ma 6 liter
            if (notAnEnd.IsMatch(text.Substring(tail, m.Index - tail))) continue;
            AddSpan(text, start, m.Index, result);
            start = m.Index + m.Length;
        }
        AddSpan(text, start, text.Length, result);
        return result;
    }

    private static void AddSpan(string text, int start, int end, List<TextSpan> result)
    {
        while (true)
        {
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            if (end <= start) return;
            int cut = end - start <= MaxSpan ? end : CutPoint(text, start);
            if (HasSpeech(text.AsSpan(start, cut - start))) result.Add(new TextSpan(start, cut - start));
            if (cut == end) return;
            start = cut;
        }
    }

    private static int CutPoint(string text, int start)
    {
        int limit = start + MaxSpan;
        for (int i = limit; i > start + MaxSpan / 3; i--)
            if (char.IsWhiteSpace(text[i]) && text[i - 1] is ',' or ';' or ':' or '—' or '–') return i;
        for (int i = limit; i > start; i--)
            if (char.IsWhiteSpace(text[i])) return i;
        return char.IsLowSurrogate(text[limit]) ? limit - 1 : limit;
    }

    public static bool HasSpeech(ReadOnlySpan<char> s)
    {
        foreach (char c in s) if (char.IsLetterOrDigit(c)) return true;
        return false;
    }

    /// <summary>Słowa (rozdzielone białymi znakami) zawierające literę lub cyfrę.</summary>
    public static IReadOnlyList<TextSpan> Words(string text, TextSpan span)
    {
        var words = new List<TextSpan>();
        int i = span.Start;
        while (i < span.End)
        {
            while (i < span.End && char.IsWhiteSpace(text[i])) i++;
            int s = i;
            while (i < span.End && !char.IsWhiteSpace(text[i])) i++;
            if (i > s && HasSpeech(text.AsSpan(s, i - s))) words.Add(new TextSpan(s, i - s));
        }
        return words;
    }

    /// <summary>Usuwa to, czego nie przyjmie moduł wymowy (osierocone surogaty, znaki sterujące i niedozwolone), i składa znaki do NFC.</summary>
    public static string Clean(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes()) // osierocony surogat → U+FFFD
        {
            int v = rune.Value;
            // U+FFFE i pozostałe „nieznaki” Unicode odrzuca Normalize
            if (v is 0xFFFD or (>= 0xFDD0 and <= 0xFDEF) || (v & 0xFFFE) == 0xFFFE || Rune.IsControl(rune)) sb.Append(' ');
            else sb.Append(rune.ToString());
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Dodaje kropkę, gdy tekst nie kończy się znakiem przestankowym (intonacja końca zdania).</summary>
    public static string Finished(string text)
    {
        var body = text.TrimEnd();
        var core = body.TrimEnd('"', '\'', '”', '’', ')', ']', '»');
        return core.Length > 0 && ".!?…,;:".Contains(core[^1]) ? body : body + ".";
    }

    /// <summary>Dzieli odcinek za długi dla modelu: na przecinkach, potem w połowie słów, na końcu w połowie znaków.</summary>
    public static IReadOnlyList<string> Shorter(string text)
    {
        var pieces = Regex.Split(text, "(?<=[,;:—])\\s+", Options).Where(p => p.Length > 0).ToArray();
        if (pieces.Length > 1) return pieces;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1)
        {
            int half = (words.Length + 1) / 2;
            return new[] { string.Join(' ', words[..half]), string.Join(' ', words[half..]) };
        }
        if (text.Length < 2) return Array.Empty<string>();
        int mid = text.Length / 2;
        if (char.IsLowSurrogate(text[mid])) mid++;
        return mid >= text.Length ? Array.Empty<string>() : new[] { text[..mid], text[mid..] };
    }
}
