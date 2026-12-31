using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Localization;
using ZetPDF.Editing.Conversion;
using ZetPDF.Editing.Indexing;

namespace ZetPDF.Editing.Ai;

/// <summary>Faktura z jednego pliku; <paramref name="Error"/> = dlaczego pliku nie odczytano.</summary>
public sealed record InvoiceRow(string File, IReadOnlyList<InvoiceField> Fields, string? Error = null);

/// <summary>Nagłówki tabeli w języku programu.</summary>
public sealed record InvoiceTableLabels(string File, Func<string, string> Field, string ToCheck, string Pages, string Error, string Sheet);

/// <summary>
/// Faktury z wielu plików do jednej tabeli (XLSX albo CSV). Wartości, których nie ma dosłownie w dokumencie, są wymienione w kolumnie
/// „do sprawdzenia” (w XLSX także podświetlone). Treść pochodzi z dokumentów i modelu, więc nigdy nie staje się formułą.
/// </summary>
public static class InvoiceBatch
{
    private static readonly HashSet<string> Amounts = new(StringComparer.Ordinal) { "net", "vat", "gross" };

    /// <summary>Czyta pliki po kolei; błąd jednego nie przerywa pozostałych. Po anulowaniu zwraca to, co zdążył odczytać.</summary>
    public static async Task<(IReadOnlyList<InvoiceRow> Rows, bool Cancelled)> ReadAsync(AiService ai, AiSettings settings, IReadOnlyList<string> files,
        ILocalizationService loc, IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var rows = new List<InvoiceRow>();
        for (int i = 0; i < files.Count; i++)
        {
            progress?.Report((i, files.Count));
            var name = Path.GetFileName(files[i]);
            try
            {
                ct.ThrowIfCancellationRequested();
                var passages = await Task.Run(async () =>
                {
                    var pdf = DocumentFile.ReadAllBytes(files[i]);
                    await PdfFileProbes.EnsureSafeAsync(pdf, null, ct).ConfigureAwait(false);
                    // zaszyfrowany plik: Analyze zgłosi brak hasła; ograniczenie kopiowania obowiązuje jak przy otwartym dokumencie
                    if (PdfSecurityHelper.IsEncrypted(pdf) && !PdfSecurityHelper.Analyze(pdf, null).FilePermissions.HasFlag(DocumentPermissions.CopyContent))
                        throw new DocumentPermissionException(DocumentPermissions.CopyContent);
                    return new DocumentPassages(FullTextIndex.ExtractPages(pdf));
                }, ct).ConfigureAwait(false);
                rows.Add(new InvoiceRow(name, await ai.ReadInvoiceAsync(settings, passages, ct).ConfigureAwait(false)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (rows, true); }
            // Ollama niedostępna dotyczyłaby każdego pliku: przerywamy całość zamiast wypełniać tabelę tym samym błędem.
            catch (Exception ex) when (ex is not OutOfMemoryException and not System.Net.Http.HttpRequestException)
            {
                rows.Add(new InvoiceRow(name, Array.Empty<InvoiceField>(), loc.Describe(ex, name)));
            }
        }
        progress?.Report((files.Count, files.Count));
        return (rows, false);
    }

    public static Task WriteAsync(IReadOnlyList<InvoiceRow> rows, string path, InvoiceTableLabels labels, CancellationToken ct = default) =>
        Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? Core.Services.SafeFile.WriteAsync(path, Csv(rows, labels), ct: ct)
            : Core.Services.SafeFile.WriteAsync(path, Xlsx(rows, labels), ct: ct);

    private static IEnumerable<(string Text, bool Uncertain, bool Amount)[]> Table(IReadOnlyList<InvoiceRow> rows, InvoiceTableLabels labels)
    {
        var keys = AiService.InvoiceKeys;
        yield return new[] { labels.File }.Concat(keys.Select(labels.Field)).Concat(new[] { labels.ToCheck, labels.Pages, labels.Error })
            .Select(x => (x, false, false)).ToArray();
        foreach (var row in rows)
        {
            var byKey = row.Fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
            var cells = new List<(string, bool, bool)> { (row.File, false, false) };
            cells.AddRange(keys.Select(k => byKey.TryGetValue(k, out var f) ? (f.Value, !f.Found, Amounts.Contains(k)) : (string.Empty, false, false)));
            var toCheck = string.Join(", ", row.Fields.Where(f => !f.Found).Select(f => labels.Field(f.Key)));
            var pages = string.Join("; ", row.Fields.Where(f => f.Page is not null).GroupBy(f => f.Page!.Value).OrderBy(g => g.Key)
                .Select(g => g.Key.ToString(CultureInfo.InvariantCulture) + ": " + string.Join(", ", g.Select(f => labels.Field(f.Key)))));
            cells.Add((toCheck, toCheck.Length > 0, false));
            cells.Add((pages, false, false));
            cells.Add((row.Error ?? string.Empty, row.Error is not null, false));
            yield return cells.ToArray();
        }
    }

    /// <summary>Średniki i UTF-8 z BOM – tak otwiera to polski Excel.</summary>
    private static byte[] Csv(IReadOnlyList<InvoiceRow> rows, InvoiceTableLabels labels)
    {
        var sb = new StringBuilder();
        foreach (var row in Table(rows, labels))
        {
            sb.Append(string.Join(";", row.Select(c =>
            {
                var text = c.Text;
                if (XlsxWriter.LooksLikeFormula(text) && !(c.Amount && CellNumberParser.TryParse(text, DecimalSeparatorHint.Unknown, out _))) text = "'" + text;
                return text.IndexOfAny(new[] { ';', '"', '\r', '\n' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
            }))).Append("\r\n");
        }
        var encoding = new UTF8Encoding(true);
        return encoding.GetPreamble().Concat(encoding.GetBytes(sb.ToString())).ToArray();
    }

    private static byte[] Xlsx(IReadOnlyList<InvoiceRow> rows, InvoiceTableLabels labels)
    {
        var table = Table(rows, labels).ToList();
        var hint = CellNumberParser.DetectHint(table.Skip(1).SelectMany(r => r).Where(c => c.Amount).Select(c => c.Text));
        using var buffer = new MemoryStream();
        using (var xl = SpreadsheetDocument.Create(buffer, SpreadsheetDocumentType.Workbook))
        {
            var wb = xl.AddWorkbookPart();
            wb.Workbook = new Workbook();
            wb.AddNewPart<WorkbookStylesPart>().Stylesheet = Styles();
            var data = new SheetData();
            for (int r = 0; r < table.Count; r++)
            {
                var row = new Row { RowIndex = (uint)r + 1 };
                for (int c = 0; c < table[r].Length; c++)
                {
                    var (text, uncertain, amount) = table[r][c];
                    if (text.Length == 0 && !uncertain) continue;
                    var reference = (char)('A' + c) + (r + 1).ToString(CultureInfo.InvariantCulture);
                    Cell cell;
                    if (amount && CellNumberParser.TryParse(text, hint, out var number))
                        cell = new Cell { CellReference = reference, DataType = CellValues.Number, CellValue = new CellValue(number.ToString("R", CultureInfo.InvariantCulture)), StyleIndex = uncertain ? 3u : 0u };
                    else // numery, NIP i konta zostają tekstem, żeby nie straciły cyfr
                        cell = new Cell { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(XlsxWriter.CleanText(text))), StyleIndex = uncertain ? 2u : 1u };
                    row.Append(cell);
                }
                data.Append(row);
            }
            var columns = new Columns();
            for (int c = 0; c < table[0].Length; c++)
                columns.Append(new Column { Min = (uint)c + 1, Max = (uint)c + 1, Width = Math.Clamp(table.Max(r => r[c].Text.Length) + 2, 8, 60), CustomWidth = true });
            var part = wb.AddNewPart<WorksheetPart>();
            part.Worksheet = new Worksheet(columns, data);
            wb.Workbook.AppendChild(new Sheets()).Append(new Sheet { Id = wb.GetIdOfPart(part), SheetId = 1, Name = XlsxWriter.UniqueName(labels.Sheet, new HashSet<string>()) });
            wb.Workbook.Save();
        }
        return buffer.ToArray();
    }

    /// <summary>0 zwykła, 1 tekst, 2 tekst do sprawdzenia, 3 liczba do sprawdzenia (żółte tło).</summary>
    private static Stylesheet Styles() => new(
        new Fonts(new Font()) { Count = 1 },
        new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
            new Fill(new PatternFill(new ForegroundColor { Rgb = "FFFFE699" }) { PatternType = PatternValues.Solid })) { Count = 3 },
        new Borders(new Border()) { Count = 1 },
        new CellStyleFormats(new CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0 }) { Count = 1 },
        new CellFormats(
            new CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0, FormatId = 0 },
            new CellFormat { NumberFormatId = 49, FontId = 0, FillId = 0, BorderId = 0, FormatId = 0, ApplyNumberFormat = true, QuotePrefix = true },
            new CellFormat { NumberFormatId = 49, FontId = 0, FillId = 2, BorderId = 0, FormatId = 0, ApplyNumberFormat = true, ApplyFill = true, QuotePrefix = true },
            new CellFormat { NumberFormatId = 0, FontId = 0, FillId = 2, BorderId = 0, FormatId = 0, ApplyFill = true }) { Count = 4 });
}
