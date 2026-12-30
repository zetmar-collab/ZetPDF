using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ZetPDF.Core.Services;

/// <summary>
/// Usuwa z wpisów dziennika ścieżki i nazwy plików użytkownika. Ten sam plik ma w jednym uruchomieniu programu ten sam identyfikator
/// („dok-1a2b3c4d.pdf”), więc przebieg zdarzeń da się prześledzić. Klucz jest losowy i nigdzie nie jest zapisywany, więc z identyfikatora
/// nie da się sprawdzić, czy chodziło o plik o znanej nazwie.
/// </summary>
internal sealed partial class LogPrivacy
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly string _program;

    public LogPrivacy(string? programDirectory = null) =>
        _program = (programDirectory ?? AppContext.BaseDirectory).TrimEnd('\\', '/');

    // Apostrof kończy ścieżkę tylko na jej końcu (.NET pisze 'C:\a.pdf'), a nie w środku nazwy („Jan's.pdf”).
    [GeneratedRegex(@"(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\[^\\\s])(?:[^\r\n""<>|*?:']|'(?=\w))*")]
    private static partial Regex PathPattern();

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,5}$")]
    private static partial Regex ExtensionPattern();

    /// <param name="names">Wartości z pól komunikatu, które mogą być samą nazwą dokumentu.</param>
    public string Clean(string text, IEnumerable<string>? names = null)
    {
        var known = (names ?? Array.Empty<string>()).Where(n => n.Length > 2).Distinct().OrderByDescending(n => n.Length).ToList();
        foreach (var n in known) text = text.Replace(n, IsProgramFile(n) ? ProgramPath(n) : Id(n), StringComparison.Ordinal);
        return PathPattern().Replace(text, m =>
        {
            var path = m.Value.TrimEnd(' ', '.', ',', ')', ';');
            var rest = m.Value[path.Length..];
            return (IsProgramFile(path) ? ProgramPath(path) : Id(path)) + rest;
        });
    }

    private bool IsProgramFile(string path) => path.StartsWith(_program, StringComparison.OrdinalIgnoreCase);

    private string ProgramPath(string path) => "<ZetPDF>" + path[_program.Length..];

    private string Id(string path)
    {
        string full = path;
        try { if (Path.IsPathFullyQualified(path)) full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { }
        var hash = Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(full.ToUpperInvariant())), 0, 4).ToLowerInvariant();
        return "dok-" + hash + ExtensionPattern().Match(path).Value.ToLowerInvariant();
    }
}
