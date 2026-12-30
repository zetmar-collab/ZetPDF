using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Utilities;
using ZetPDF.Editing.Imaging;
using ZetPDF.Ocr.Pdf;

namespace ZetPDF.Editing.Scanning;

/// <summary>
/// Poprawianie skanów: obrót, prostowanie, ciemne brzegi, tło, kontrast, potem JPEG i OCR. Dotyczy tylko stron, na których obraz
/// zajmuje większość kartki i nie ma widocznego tekstu; inne strony zostają bez zmian, żeby tekst nie stał się obrazem.
/// Adnotacje i pola formularza zostają na swoich miejscach.
/// </summary>
public sealed class ScanCleanupService : IScanCleanupService
{
    private const int OrientationDpi = 150;
    private readonly IPdfRenderer _renderer;
    private readonly IOcrService? _ocr;

    public ScanCleanupService(IPdfRenderer renderer, IOcrService? ocr = null)
    {
        _renderer = renderer;
        _ocr = ocr;
    }

    private sealed record Cleaned(int Page, int Rotate, byte[] Jpeg);

    public Task<ScanCleanupResult> CleanAsync(byte[] pdf, ScanCleanupOptions options, IProgress<OperationProgress>? progress = null, CancellationToken ct = default) => Task.Run(async () =>
    {
        bool ocrReady = _ocr is not null && (options.AutoRotate || options.RecognizeText) && await _ocr.IsAvailableAsync(ct).ConfigureAwait(false);
        double share = options.RecognizeText && ocrReady ? 0.6 : 1;
        var cleaned = new List<Cleaned>();
        var skipped = new List<int>();
        using (var doc = await _renderer.OpenAsync(pdf, null, ct).ConfigureAwait(false))
        {
            var scans = FindScans(pdf, ct);
            var pages = (options.Pages ?? Enumerable.Range(0, doc.PageCount).ToList()).Where(p => p >= 0 && p < doc.PageCount).Distinct().OrderBy(p => p).ToList();
            for (int i = 0; i < pages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress(share * i / pages.Count));
                int p = pages[i];
                if (!scans.Contains(p) || doc.DamagedPages.Contains(p)) { skipped.Add(p); continue; }
                var (image, rotate) = await ProcessAsync(doc, p, options, ocrReady, ct).ConfigureAwait(false);
                cleaned.Add(new Cleaned(p, rotate, Encode(image, options.JpegQuality)));
            }
        }
        if (cleaned.Count == 0) return new ScanCleanupResult(pdf, Array.Empty<int>(), skipped, false);
        var result = await PdfSharpEdit.ModifyAsync(pdf, doc => { foreach (var c in cleaned) Replace(doc, c); }, ct).ConfigureAwait(false);
        var done = cleaned.Select(c => c.Page).ToList();
        if (!options.RecognizeText || !ocrReady) return new ScanCleanupResult(result, done, skipped, false);
        var ocrProgress = progress is null ? null : new Progress<OperationProgress>(o => progress.Report(new OperationProgress(share + (1 - share) * (o.Fraction ?? 0))));
        result = await _ocr!.OcrDocumentAsync(result, new OcrOptions { Pages = done, Languages = options.Languages, Deskew = false }, ocrProgress, ct).ConfigureAwait(false);
        return new ScanCleanupResult(result, done, skipped, true);
    }, ct);

    public Task<RenderedBitmap?> PreviewAsync(byte[] pdf, int page, ScanCleanupOptions options, CancellationToken ct = default) => Task.Run(async () =>
    {
        if (!FindScans(pdf, ct).Contains(page)) return null;
        bool ocrReady = options.AutoRotate && _ocr is not null && await _ocr.IsAvailableAsync(ct).ConfigureAwait(false);
        using var doc = await _renderer.OpenAsync(pdf, null, ct).ConfigureAwait(false);
        return (RenderedBitmap?)(await ProcessAsync(doc, page, options with { Dpi = 110 }, ocrReady, ct).ConfigureAwait(false)).Image;
    }, ct);

    // ------------------------------------------------------------------ rozpoznanie skanów

    private static HashSet<int> FindScans(byte[] pdf, CancellationToken ct)
    {
        var result = new HashSet<int>();
        using var doc = UglyToad.PdfPig.PdfDocument.Open(pdf);
        for (int i = 1; i <= doc.NumberOfPages; i++)
        {
            ct.ThrowIfCancellationRequested();
            var page = doc.GetPage(i);
            // Tryb 3 = niewidoczna warstwa po wcześniejszym OCR; zastąpi ją nowa.
            int visible = page.Letters.Count(l => l.RenderingMode != UglyToad.PdfPig.Core.TextRenderingMode.Neither && !string.IsNullOrWhiteSpace(l.Value));
            if (visible >= 3) continue;
            double area = page.Width * page.Height;
            // Niektóre skanery dzielą kartkę na poziome paski, stąd suma.
            double images = page.GetImages().Sum(m => Math.Abs(m.BoundingBox.Width * m.BoundingBox.Height));
            if (area > 0 && images >= area * 0.5) result.Add(i - 1);
        }
        return result;
    }

    // ------------------------------------------------------------------ obraz

    private async Task<(RenderedBitmap Image, int Rotate)> ProcessAsync(IRenderDocument doc, int page, ScanCleanupOptions o, bool ocrReady, CancellationToken ct)
    {
        int rotate = o.AutoRotate && ocrReady ? await FindRotationAsync(doc, page, o.Languages, ct).ConfigureAwait(false) : 0;
        var size = doc.Pages[page].DisplaySize;
        double scale = Math.Min(Math.Clamp(o.Dpi, 72, 600) / 72.0, 9000 / Math.Max(1, Math.Max(size.Width, size.Height)));
        var image = await doc.RenderPageAsync(page, new RenderRequest(scale, Flags: RenderFlags.None), ct).ConfigureAwait(false);
        image = ScanImage.RotateQuarter(image, rotate);
        if (o.RemoveEdges) image = ScanImage.RemoveEdges(image);
        ct.ThrowIfCancellationRequested();
        if (o.CleanBackground) image = ScanImage.CleanBackground(image);
        ct.ThrowIfCancellationRequested();
        if (o.Deskew) image = Deskew.Rotate(image, Deskew.EstimateAngle(image, ct));
        return (ScanImage.Contrast(image, o.Contrast), rotate);
    }

    /// <summary>
    /// O ile stopni (zgodnie z ruchem wskazówek zegara) obrócić stronę, żeby tekst stał prosto. Tesseract czyta też wiersze pionowe
    /// i oddaje wtedy wysokie, wąskie słowa, więc wystarczą dwa odczyty: strona tak, jak jest, i do góry nogami. Zmiana wymaga
    /// wyraźnej przewagi: strona bez tekstu i zdjęcie zostają w swoim położeniu.
    /// </summary>
    private async Task<int> FindRotationAsync(IRenderDocument doc, int page, string languages, CancellationToken ct)
    {
        var image = await doc.RenderPageAsync(page, new RenderRequest(OrientationDpi / 72.0, Flags: RenderFlags.None), ct).ConfigureAwait(false);
        async Task<(double Score, bool Certain, bool Sideways)> ReadAsync(int degrees)
        {
            var words = (await _ocr!.RecognizeBitmapAsync(ScanImage.RotateQuarter(image, degrees), languages, ct).ConfigureAwait(false)).Where(w => w.Text.Count(char.IsLetter) >= 3).ToList();
            var good = words.Where(w => w.Confidence >= 80).ToList();
            return (good.Sum(w => w.Confidence / 100.0), good.Count >= 8 && good.Count >= words.Count * 0.6, good.Count(w => w.Box.Height > w.Box.Width) > good.Count / 2);
        }
        var upright = await ReadAsync(0).ConfigureAwait(false);
        if (upright.Certain) return upright.Sideways ? 270 : 0;
        var turned = await ReadAsync(180).ConfigureAwait(false);
        if (turned.Score > Math.Max(2.5, upright.Score * 2)) return turned.Sideways ? 90 : 180;
        return upright.Score > Math.Max(2.5, turned.Score * 2) && upright.Sideways ? 270 : 0;
    }

    private static byte[] Encode(RenderedBitmap b, int quality)
    {
        BitmapSource src = new FormatConvertedBitmap(ImageCodec.ToBitmapSource(b, 96), ScanImage.IsGray(b) ? PixelFormats.Gray8 : PixelFormats.Bgr24, null, 0);
        src.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 10, 100) };
        encoder.Frames.Add(BitmapFrame.Create(src));
        return ImageCodec.Encode(encoder);
    }

    // ------------------------------------------------------------------ zapis

    private static void Replace(PdfDocument doc, Cleaned c)
    {
        var page = doc.Pages[c.Page];
        page.Elements.SetInteger("/Rotate", (PageGeometry.Rotation(page) + c.Rotate) % 360);
        var box = PageGeometry.CropBox(page);
        var t = PageGeometry.Transform(page);
        bool swap = PageGeometry.Rotation(page) % 180 != 0;
        double w = swap ? box.Height : box.Width, h = swap ? box.Width : box.Height;
        PdfPoint origin = t.ToPage(new Point(0, h)), right = t.ToPage(new Point(w, h)), top = t.ToPage(new Point(0, 0));
        page.Elements["/Resources"] = new PdfDictionary(doc);
        var image = new PdfImage(doc, XImage.FromStream(new MemoryStream(c.Jpeg)));
        doc.Internals.AddObject(image);
        var names = new PdfDictionary(doc);
        names.Elements["/ZScan"] = image.Reference!;
        ((PdfDictionary)page.Elements["/Resources"]!).Elements["/XObject"] = names;
        page.Elements.Remove("/Contents");
        PageContent.Append(page, Encoding.ASCII.GetBytes(
            $"q {PageContent.Matrix(right.X - origin.X, right.Y - origin.Y, top.X - origin.X, top.Y - origin.Y, origin.X, origin.Y)} cm /ZScan Do Q\n"));
    }
}
