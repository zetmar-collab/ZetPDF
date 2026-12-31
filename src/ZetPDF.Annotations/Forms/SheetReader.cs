using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ZetPDF.Core.Localization;

namespace ZetPDF.Annotations.Forms;

/// <summary>Tabela z arkusza: nagłówki i niepuste wiersze (komórki jako tekst, każdy wiersz tej samej długości co nagłówki).</summary>
internal sealed record SheetTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>
/// Odczyt tabeli z CSV (UTF-8, UTF-16 z BOM lub Windows-1250, jak zapisuje polski Excel) i z pierwszego arkusza XLSX. Pierwszy wiersz to nagłówki.
/// Bez zewnętrznej biblioteki: potrzebne są tylko wartości, daty i zera wiodące.
/// </summary>
internal static class SheetReader
{
    private const int MaxRows = 20_000, MaxColumns = 1_000;
    private const long MaxPartBytes = MaxFileBytes;

    /// <summary>Największy plik CSV/XLSX; sprawdzany przed wczytaniem (<see cref="ReadFileAsync"/>) i dla danych z pamięci.</summary>
    public const long MaxFileBytes = 200L * 1024 * 1024;

    /// <summary>Wczytuje plik z dysku, sprawdzając rozmiar przed odczytem.</summary>
    public static async Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default)
    {
        CheckSize(new FileInfo(path).Length);
        return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
    }

    private static void CheckSize(long bytes)
    {
        if (bytes > MaxFileBytes) throw new InvalidDataException("File too large.").WithMessageKey("Annot.Batch.Error.TooLarge", bytes / (1024 * 1024), MaxFileBytes / (1024 * 1024));
    }

    public static SheetTable Read(byte[] data, CultureInfo culture)
    {
        CheckSize(data.LongLength);
        List<List<string>> rows;
        if (data.AsSpan().StartsWith("PK"u8))
        {
            try { rows = new Workbook(data, culture).Rows(); }
            catch (Exception ex) when (ex is XmlException or FormatException or OverflowException || (ex is InvalidDataException && ex.Data.Count == 0)) { throw Invalid(ex); }
        }
        else rows = FormDataIO.ParseCsv(Decode(data), MaxRows + 1, MaxColumns).Select(r => r.Select(CsvText.Restore).ToList()).ToList();

        rows.RemoveAll(r => r.All(string.IsNullOrWhiteSpace));
        if (rows.Count < 2) throw Invalid();
        if (rows.Count > MaxRows + 1) throw new InvalidDataException("Too many rows.").WithMessageKey("Annot.Batch.Error.TooManyRows", MaxRows);
        var headers = rows[0].Select(h => h.Trim()).ToList();
        while (headers.Count > 0 && headers[^1].Length == 0) headers.RemoveAt(headers.Count - 1);
        return new SheetTable(headers, rows.Skip(1).Select(r => (IReadOnlyList<string>)headers.Select((_, i) => i < r.Count ? r[i] : string.Empty).ToList()).ToList());
    }

    private static Exception Invalid(Exception? inner = null) => new InvalidDataException("Not a readable table.", inner).WithMessageKey("Annot.Batch.Error.NoTable");

    /// <summary>Tekst CSV: UTF-16 ze znacznikiem, UTF-8, a gdy to nie UTF-8 – Windows-1250 (polski Excel).</summary>
    internal static string Decode(byte[] data)
    {
        if (data.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException) { return CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetString(data); }
    }

    private sealed class Workbook
    {
        private readonly ZipArchive _zip;
        private readonly CultureInfo _culture;
        private readonly List<string> _shared = new();
        private readonly List<string> _formats = new();
        private readonly bool _date1904;
        private readonly XElement _sheet;

        public Workbook(byte[] data, CultureInfo culture)
        {
            _culture = culture;
            _zip = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            var book = Part("xl/workbook.xml") ?? throw new InvalidDataException();
            _date1904 = Named(book, "workbookPr").FirstOrDefault()?.Attribute("date1904")?.Value is "1" or "true";
            var id = Named(book, "sheet").FirstOrDefault()?.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0)?.Value;
            var target = Part("xl/_rels/workbook.xml.rels") is { } rels ? Named(rels, "Relationship").FirstOrDefault(r => (string?)r.Attribute("Id") == id)?.Attribute("Target")?.Value : null;
            if (target is null) throw new InvalidDataException();
            _sheet = Part(target.StartsWith('/') ? target[1..] : "xl/" + target) ?? throw new InvalidDataException();
            if (Part("xl/sharedStrings.xml") is { } shared) _shared.AddRange(shared.Elements().Where(e => e.Name.LocalName == "si").Select(TextOf));
            if (Part("xl/styles.xml") is { } styles)
            {
                var custom = Named(styles, "numFmt").GroupBy(f => (string?)f.Attribute("numFmtId") ?? "").ToDictionary(g => g.Key, g => (string?)g.First().Attribute("formatCode") ?? "");
                foreach (var xf in Named(styles, "cellXfs").Elements())
                {
                    var number = (string?)xf.Attribute("numFmtId") ?? "0";
                    _formats.Add(custom.TryGetValue(number, out var code) ? code : int.TryParse(number, out var n) && n is >= 14 and <= 22 ? n is >= 18 and <= 21 ? "h:mm" : n == 22 ? "d h" : "d" : "");
                }
            }
        }

        private static IEnumerable<XElement> Named(XElement root, string name) => root.Descendants().Where(e => e.Name.LocalName == name);

        /// <summary>Tekst sformatowany w kawałkach; wymowa fonetyczna (rPh) nie należy do treści.</summary>
        private static string TextOf(XElement e) => string.Concat(e.Descendants().Where(t => t.Name.LocalName == "t" && t.Ancestors().All(a => a.Name.LocalName != "rPh")).Select(t => t.Value));

        private XElement? Part(string name)
        {
            if (_zip.GetEntry(name) is not { } entry) return null;
            if (entry.Length > MaxPartBytes) throw new InvalidDataException();
            using var reader = XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPartBytes });
            return XDocument.Load(reader).Root;
        }

        public List<List<string>> Rows()
        {
            var rows = new List<List<string>>();
            foreach (var row in Named(_sheet, "row"))
            {
                if (rows.Count > MaxRows + 1) break; // zgłosi to Read
                var cells = new List<string>();
                foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
                {
                    int column = (string?)c.Attribute("r") is { } r ? Column(r) : cells.Count;
                    if (column >= MaxColumns) throw new InvalidDataException();
                    while (cells.Count <= column) cells.Add(string.Empty);
                    cells[column] = Value(c);
                }
                rows.Add(cells);
            }
            _zip.Dispose();
            return rows;
        }

        private static int Column(string reference)
        {
            int column = 0;
            foreach (var ch in reference.TakeWhile(char.IsAsciiLetter))
                if ((column = column * 26 + (char.ToUpperInvariant(ch) - 'A' + 1)) > MaxColumns) break;
            return column - 1 < 0 ? throw new InvalidDataException() : column - 1;
        }

        private string Value(XElement c)
        {
            var type = (string?)c.Attribute("t");
            if (type == "inlineStr") return TextOf(c);
            var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? string.Empty;
            if (type == "s") return int.TryParse(v, out var i) && i >= 0 && i < _shared.Count ? _shared[i] : string.Empty;
            if (type == "e") return string.Empty; // #N/D!, #ADR! itd.
            if (type is "str" or "b" or "d" || !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return v;
            var format = int.TryParse((string?)c.Attribute("s"), out var s) && s >= 0 && s < _formats.Count ? _formats[s] : string.Empty;
            if (format.Length > 0 && format.All(ch => ch == '0')) return Math.Round(number).ToString(format, CultureInfo.InvariantCulture); // PESEL, kod
            // sekcja formatu bez napisów w cudzysłowach i nawiasów ([Red], [$-415])
            var code = System.Text.RegularExpressions.Regex.Replace(format.Split(';')[0], "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "").ToLowerInvariant();
            bool date = code.Contains('d') || code.Contains('y') || code.Contains('r'), time = code.Contains('h');
            if ((date || time) && number is >= 0 and < 2_958_466)
            {
                var value = DateTime.FromOADate(number + (_date1904 ? 1462 : 0));
                return value.ToString(date ? time ? "g" : "d" : "t", _culture);
            }
            return Math.Abs(number) < 1e15 ? ((decimal)number).ToString("0.###############", _culture) : v;
        }
    }
}
