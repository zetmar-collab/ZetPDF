using System.Globalization;
using System.IO.Compression;
using System.Text;
using ZetPDF.Annotations.Forms;
using ZetPDF.Annotations.Forms.Scripting;
using ZetPDF.TestData;

namespace ZetPDF.Annotations.Tests;

/// <summary>Seryjne wypełnianie: odczyt CSV i XLSX, jeden plik na wiersz.</summary>
public class FormBatchTests
{
    private static readonly CultureInfo Pl = CultureInfo.GetCultureInfo("pl-PL");

    [Fact]
    public void Huge_csv_is_rejected_while_reading_and_names_the_limit()
    {
        var csv = new StringBuilder("imie;nazwisko\r\n");
        for (int i = 0; i < 2_000_000; i++) csv.Append("Jan;Kowalski\r\n");
        var data = Encoding.UTF8.GetBytes(csv.ToString());
        csv.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var ex = Assert.Throws<InvalidDataException>(() => SheetReader.Read(data, Pl));
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(ZetPDF.Core.Localization.LocalizedError.TryGetMessageKey(ex, out var key, out _));
        Assert.Equal("Annot.Batch.Error.TooManyRows", key);
        Assert.True(used < data.Length * 3L, $"allocated {used / 1e6:0} MB for {data.Length / 1e6:0} MB file");
    }

    [Fact]
    public void Csv_with_too_many_columns_is_rejected()
    {
        var ex = Assert.Throws<InvalidDataException>(() => SheetReader.Read(Encoding.UTF8.GetBytes(new string(';', 5000) + "\r\n1;2\r\n"), Pl));
        Assert.True(ZetPDF.Core.Localization.LocalizedError.TryGetMessageKey(ex, out var key, out _));
        Assert.Equal("Annot.Batch.Error.TooManyColumns", key);
    }

    [Fact]
    public async Task Oversized_data_file_is_refused_before_it_is_read()
    {
        var path = Path.Combine(ZetPDF.TestData.TestPaths.NewDirectory(), "duzy.csv");
        using (var f = File.Create(path)) f.SetLength(SheetReader.MaxFileBytes + 1);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => SheetReader.ReadFileAsync(path));
        File.Delete(path);
        Assert.True(ZetPDF.Core.Localization.LocalizedError.TryGetMessageKey(ex, out var key, out _));
        Assert.Equal("Annot.Batch.Error.TooLarge", key);
    }

    [Fact]
    public void Reads_csv_in_utf8_and_windows_1250()
    {
        const string csv = "imie;miasto\r\n\"Łęcka; Żaneta\";Gdańsk\r\n;\r\nJan;Łódź\r\n";
        foreach (var bytes in new[] { Encoding.UTF8.GetBytes(csv), CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetBytes(csv) })
        {
            var t = SheetReader.Read(bytes, Pl);
            Assert.Equal(new[] { "imie", "miasto" }, t.Headers);
            Assert.Equal(2, t.Rows.Count); // pusty wiersz pominięty
            Assert.Equal(new[] { "Łęcka; Żaneta", "Gdańsk" }, t.Rows[0]);
            Assert.Equal(new[] { "Jan", "Łódź" }, t.Rows[1]);
        }
    }

    private static byte[] Xlsx(string sheet, string? shared = null, string styles = "")
    {
        const string ns = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string xml) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(xml); }
            Add("xl/workbook.xml", $"<workbook {ns} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"A\" sheetId=\"1\" r:id=\"rId7\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId7\" Target=\"worksheets/dane.xml\"/></Relationships>");
            Add("xl/worksheets/dane.xml", $"<worksheet {ns}><sheetData>{sheet}</sheetData></worksheet>");
            if (shared is not null) Add("xl/sharedStrings.xml", $"<sst {ns}>{shared}</sst>");
            Add("xl/styles.xml", $"<styleSheet {ns}><numFmts><numFmt numFmtId=\"170\" formatCode=\"00000000000\"/></numFmts><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"170\"/></cellXfs>{styles}</styleSheet>");
        }
        return ms.ToArray();
    }

    [Fact]
    public void Reads_xlsx_with_shared_text_dates_leading_zeros_and_gaps()
    {
        var t = SheetReader.Read(Xlsx(
            "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"inlineStr\"><is><t>data</t></is></c><c r=\"C1\" t=\"inlineStr\"><is><t>pesel</t></is></c><c r=\"D1\" t=\"inlineStr\"><is><t>kwota</t></is></c></row>" +
            "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>1</v></c><c r=\"B2\" s=\"1\"><v>45658</v></c><c r=\"C2\" s=\"2\"><v>2070803628</v></c><c r=\"D2\"><v>0.1</v></c></row>" +
            "<row r=\"3\"><c r=\"C3\" t=\"str\"><v>x</v></c><c r=\"D3\" t=\"b\"><v>1</v></c></row>",
            "<si><t>imie</t></si><si><r><t>Ża</t></r><r><t>neta</t></r></si>"), Pl);
        Assert.Equal(new[] { "imie", "data", "pesel", "kwota" }, t.Headers);
        Assert.Equal(new[] { "Żaneta", new DateTime(2025, 1, 1).ToString("d", Pl), "02070803628", "0,1" }, t.Rows[0]);
        Assert.Equal(new[] { "", "", "x", "1" }, t.Rows[1]);
    }

    [Fact]
    public void Rejects_file_that_is_not_a_table()
    {
        Assert.Throws<InvalidDataException>(() => SheetReader.Read("PK\u0003\u0004zepsute"u8.ToArray(), Pl));
        Assert.Throws<InvalidDataException>(() => SheetReader.Read(Encoding.UTF8.GetBytes("tylko naglowek\r\n"), Pl));
        Assert.Throws<InvalidDataException>(() => SheetReader.Read(Xlsx("<row r=\"1\"><c r=\"ZZZZZZ1\"><v>1</v></c></row>"), Pl));
    }

    private static SheetTable Table(string[] headers, params string[][] rows) => new(headers, rows);

    [Fact]
    public async Task Creates_one_filled_pdf_per_row()
    {
        var dir = TestPaths.NewDirectory();
        var forms = new FormService();
        var pdf = SamplePdfFactory.WithForm();
        var table = Table(new[] { "imie", "zgoda", "miasto", "nazwa" }, new[] { "Żaneta", "tak", "Kraków", "umowa/1" }, new[] { "Jan", "nie", "Gdańsk", "umowa/1" }, new[] { "Ewa", "", "Warszawa", "" });
        var files = await FormBatch.RunAsync(forms, pdf, table, new FormBatchOptions(dir, "formularz", "nazwa"), ScriptPolicy.AfOnly);

        Assert.Equal(new[] { "umowa_1.pdf", "umowa_1 (2).pdf", "formularz_3.pdf" }, files.Select(f => Path.GetFileName(f.Path)));
        Assert.All(files, f => Assert.Empty(f.Problems));
        Assert.Equal(3, Directory.GetFiles(dir).Length);
        var first = (await forms.GetFieldsAsync(await File.ReadAllBytesAsync(files[0].Path!))).ToLookup(f => f.FullName);
        Assert.Equal("Żaneta", first["imie"].First().Value);
        Assert.Equal("Kraków", first["miasto"].First().Value);
        Assert.NotEqual("Off", first["zgoda"].First().Value);
        var second = (await forms.GetFieldsAsync(await File.ReadAllBytesAsync(files[1].Path!))).ToLookup(f => f.FullName);
        Assert.Equal("Jan", second["imie"].First().Value);
        Assert.Contains(second["zgoda"].First().Value, new[] { "Off", "" });
    }

    [Fact]
    public async Task Existing_files_are_kept_and_unfitting_values_are_reported()
    {
        var dir = TestPaths.NewDirectory();
        var existing = Path.Combine(dir, "f_1.pdf");
        await File.WriteAllTextAsync(existing, "moje");
        var table = Table(new[] { "miasto", "plec", "zgoda" }, new[] { "Radom", "x", "może" });
        var file = Assert.Single(await FormBatch.RunAsync(new FormService(), SamplePdfFactory.WithForm(), table, new FormBatchOptions(dir, "f"), ScriptPolicy.AfOnly));
        Assert.Equal("moje", await File.ReadAllTextAsync(existing));
        Assert.Equal("f_1 (2).pdf", Path.GetFileName(file.Path));
        Assert.Equal(new[] { "miasto", "plec", "zgoda" }, file.Problems);
    }
}
