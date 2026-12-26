using ZetPDF.Annotations.Forms.Scripting;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Annotations.Forms;

/// <param name="NameColumn">Kolumna z nazwą pliku; null albo pusta komórka = nazwa bazowa z numerem wiersza.</param>
internal sealed record FormBatchOptions(string OutputDirectory, string BaseName, string? NameColumn = null);

/// <param name="Row">Numer wiersza danych od 1.</param>
/// <param name="Problems">Pola, których wartość z arkusza nie pasuje do formularza (plik powstał bez niej lub z wartością spoza listy).</param>
internal sealed record FormBatchFile(int Row, string? Path, IReadOnlyList<string> Problems, Exception? Error = null);

/// <summary>Seryjne wypełnianie: jeden PDF na wiersz tabeli. Nagłówek kolumny = pełna nazwa pola. Istniejące pliki nie są nadpisywane.</summary>
internal static class FormBatch
{
    private const int MaxNameLength = 120;
    private static readonly string[] Yes = { "tak", "t", "x", "1", "yes", "y", "true", "prawda", "on" };
    private static readonly string[] No = { "", "nie", "n", "0", "no", "false", "fałsz", "off" };

    /// <summary>Kolumny, których nazwa jest nazwą pola do wypełnienia.</summary>
    public static IReadOnlyList<string> MatchedColumns(SheetTable table, IEnumerable<FormFieldInfo> fields)
    {
        var names = Fillable(fields).Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return table.Headers.Where(names.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<FormFieldInfo> Fillable(IEnumerable<FormFieldInfo> fields) => fields.Where(f => f.Kind is not (FormFieldKind.PushButton or FormFieldKind.Signature));

    public static async Task<IReadOnlyList<FormBatchFile>> RunAsync(FormService forms, byte[] pdf, SheetTable table, FormBatchOptions options, ScriptPolicy policy,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var fields = Fillable(await forms.GetFieldsAsync(pdf, ct).ConfigureAwait(false)).GroupBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        int nameColumn = options.NameColumn is null ? -1 : table.Headers.ToList().IndexOf(options.NameColumn);
        Directory.CreateDirectory(options.OutputDirectory);
        var files = new List<FormBatchFile>();
        for (int row = 0; row < table.Rows.Count; row++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(OperationProgress.Of(row, table.Rows.Count));
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var problems = new List<string>();
            for (int c = 0; c < table.Headers.Count; c++)
            {
                if (!fields.TryGetValue(table.Headers[c], out var field) || values.ContainsKey(field.FullName)) continue;
                var (value, fits) = Fit(field, table.Rows[row][c]);
                values[field.FullName] = value;
                if (!fits) problems.Add(field.FullName);
            }
            try
            {
                var report = new ScriptReport();
                var filled = await forms.SetValuesAsync(pdf, values, policy, report, ct).ConfigureAwait(false);
                problems.AddRange(report.Rejected.Except(problems));
                var name = nameColumn >= 0 ? SafeName(table.Rows[row][nameColumn]) : string.Empty;
                if (name.Length == 0) name = SafeName(options.BaseName) + "_" + (row + 1).ToString("D" + table.Rows.Count.ToString().Length);
                files.Add(new FormBatchFile(row + 1, await WriteNewAsync(options.OutputDirectory, name, filled, ct).ConfigureAwait(false), problems));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                files.Add(new FormBatchFile(row + 1, null, problems, ex));
                if (ex is IOException or UnauthorizedAccessException) break; // pełny dysk albo brak dostępu: kolejne wiersze skończą się tak samo
            }
        }
        progress?.Report(new OperationProgress(1));
        return files;
    }

    private static (string Value, bool Fits) Fit(FormFieldInfo field, string cell)
    {
        var text = cell.Trim();
        switch (field.Kind)
        {
            case FormFieldKind.CheckBox:
                if (field.ExportValues.FirstOrDefault(e => string.Equals(e, text, StringComparison.OrdinalIgnoreCase)) is { } export) return (export, true);
                if (Yes.Contains(text.ToLowerInvariant())) return (field.ExportValues.FirstOrDefault() ?? "Yes", true);
                return ("Off", No.Contains(text.ToLowerInvariant()));
            case FormFieldKind.RadioButton:
                var choice = field.ExportValues.FirstOrDefault(e => string.Equals(e, text, StringComparison.OrdinalIgnoreCase));
                return (choice ?? "Off", choice is not null || text.Length == 0);
            case FormFieldKind.ComboBox or FormFieldKind.ListBox:
                return (cell, text.Length == 0 || field.Options.Contains(cell) || field.ExportValues.Contains(cell));
            default:
                return (cell, true);
        }
    }

    /// <summary>Nazwa pliku z komórki: bez separatorów ścieżki i nazw zastrzeżonych przez Windows.</summary>
    private static string SafeName(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(text.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c));
        if (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        name = (name.Length > MaxNameLength ? name[..MaxNameLength] : name).Trim(' ', '.');
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3]));
        return reserved ? "_" + name : name;
    }

    private static async Task<string> WriteNewAsync(string directory, string name, byte[] data, CancellationToken ct)
    {
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(directory, (n == 1 ? name : $"{name} ({n})") + ".pdf");
            if (File.Exists(path)) continue;
            FileStream stream;
            try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write); }
            catch (IOException) when (File.Exists(path)) { continue; }
            try { await using (stream.ConfigureAwait(false)) await stream.WriteAsync(data, ct).ConfigureAwait(false); }
            catch
            {
                File.Delete(path); // własny, niedokończony plik
                throw;
            }
            return path;
        }
    }
}
