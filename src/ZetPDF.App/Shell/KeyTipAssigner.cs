using System.Globalization;
using System.Text;

namespace ZetPDF.App.Shell;

/// <summary>
/// Litery KeyTips wstążki (Alt, potem litera): przydzielane z etykiet w bieżącym języku, bez polskich znaków diakrytycznych.
/// Wstążka uruchamia polecenie przy pierwszym pełnym dopasowaniu, więc żaden skrót nie może być początkiem innego: litera, od
/// której zaczynają się skróty dwuznakowe, nie jest samodzielnym skrótem. Kolejno: litery etykiety, potem dwa znaki. Po zmianie
/// języka litery liczą się od nowa.
/// </summary>
public static class KeyTipAssigner
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    public static string[] Assign(IReadOnlyList<string> labels, IEnumerable<string>? reserved = null)
    {
        var fixedKeys = (reserved ?? Array.Empty<string>()).Where(k => k.Length > 0).ToList();
        var letters = labels.Select(Letters).ToList();
        var prefixes = new HashSet<char>();
        while (true)
        {
            var result = TryAssign(letters, fixedKeys, prefixes, out int failed);
            if (failed < 0) return result;
            // Brakuje skrótu: kolejna litera (najlepiej z tej etykiety) zaczyna odtąd skróty dwuznakowe i przydział rusza od nowa.
            var next = letters[failed].Concat(Alphabet.Reverse()).FirstOrDefault(c => !prefixes.Contains(c) && !Conflicts(c.ToString(), fixedKeys));
            if (next == default) return result;
            prefixes.Add(next);
        }
    }

    private static string[] TryAssign(IReadOnlyList<string> letters, IReadOnlyList<string> reserved, HashSet<char> prefixes, out int failed)
    {
        var taken = new List<string>(reserved);
        var result = new string[letters.Count];
        failed = -1;
        for (int i = 0; i < letters.Count; i++)
        {
            var own = letters[i];
            var single = (own.Length > 0 ? own : "123456789").Where(c => !prefixes.Contains(c)).Select(c => c.ToString());
            var pairs = own.Where(prefixes.Contains).Concat(prefixes.Where(p => own.All(prefixes.Contains) && !own.Contains(p)))
                .SelectMany(p => own.Where(c => c != p).Concat(Alphabet).Select(c => string.Concat(p, c)));
            result[i] = single.Concat(pairs).FirstOrDefault(k => !Conflicts(k, taken)) ?? string.Empty;
            if (result[i].Length > 0) taken.Add(result[i]);
            else if (failed < 0) failed = i;
        }
        return result;
    }

    private static bool Conflicts(string key, IReadOnlyList<string> taken) =>
        taken.Any(t => t.StartsWith(key, StringComparison.Ordinal) || key.StartsWith(t, StringComparison.Ordinal));

    /// <summary>Litery A–Z i cyfry etykiety, wielkie, bez diakrytyków (ł → L), bez powtórzeń.</summary>
    internal static string Letters(string label)
    {
        var sb = new StringBuilder();
        var normalized = (label ?? string.Empty).Replace('ł', 'l').Replace('Ł', 'L').Normalize(NormalizationForm.FormD);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var c = char.ToUpperInvariant(ch);
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') && sb.ToString().IndexOf(c) < 0) sb.Append(c);
        }
        return sb.ToString();
    }
}
