namespace ZetPDF.Core.Contracts;

// =====================================================================================
//  OCR – implementacja: ZetPDF.Ocr (edit-convert-ocr). Tesseract 5.2.0, dane pol + eng (tessdata_fast).
//  Render strony przez IPdfRenderer (300 DPI) → Tesseract → słowa z prostokątami → ukryta warstwa
//  tekstu (tryb renderowania 3) dodana do strony.
// =====================================================================================

public sealed record OcrOptions
{
    /// <summary>Języki Tesseract, np. "pol+eng".</summary>
    public string Languages { get; init; } = "pol+eng";
    public int Dpi { get; init; } = 300;
    /// <summary>Strony 0-based; null = wszystkie.</summary>
    public IReadOnlyList<int>? Pages { get; init; }
    /// <summary>Tylko obszar (OCR zaznaczonego obszaru) – wspólny dla wszystkich wybranych stron.</summary>
    public PdfRect? Region { get; init; }
    /// <summary>Pomiń strony, które mają już tekst.</summary>
    public bool SkipPagesWithText { get; init; } = true;
    /// <summary>Próg pewności (0–100) – słowa poniżej to "podejrzane".</summary>
    public int SuspectThreshold { get; init; } = 70;
    /// <summary>Prostowanie przekrzywionych skanów (do ±5°) przed rozpoznawaniem całej strony. Pozycje słów wracają do układu strony.</summary>
    public bool Deskew { get; init; } = true;
}

/// <summary>Rozpoznane słowo: tekst, prostokąt w punktach strony, pewność 0–100.</summary>
public sealed record OcrWord(string Text, PdfRect Box, float Confidence, int LineIndex, bool IsSuspect);

/// <summary>
/// Wynik strony. <paramref name="RegionOfInterest"/> = obszar strony (punkty), z którego pochodzi wynik (OCR zaznaczonego
/// obszaru, <see cref="OcrOptions.Region"/>); null = cała strona. Warstwa z obszaru jest dopisywana bez usuwania
/// istniejącej warstwy OCR strony.
/// </summary>
public sealed record OcrPageResult(int PageIndex, IReadOnlyList<OcrWord> Words, float MeanConfidence, bool Skipped, PdfRect? RegionOfInterest = null);

public sealed record OcrResult(IReadOnlyList<OcrPageResult> Pages)
{
    public IEnumerable<OcrWord> SuspectWords => Pages.SelectMany(p => p.Words.Where(w => w.IsSuspect));
}

public interface IOcrService
{
    /// <summary>Czy silnik i dane językowe są dostępne (rozpakowanie natywnych DLL przy pierwszym użyciu).</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    /// <summary>Rozpoznaje tekst (bez zmiany dokumentu) – wynik do przeglądu podejrzanych słów.</summary>
    Task<OcrResult> RecognizeAsync(byte[] pdf, OcrOptions options, IProgress<OperationProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Dodaje ukrytą warstwę tekstu z (ewentualnie poprawionego) wyniku.</summary>
    Task<byte[]> ApplyTextLayerAsync(byte[] pdf, OcrResult result, CancellationToken ct = default);

    /// <summary>Recognize + Apply w jednym kroku (Szybkie rozpoznawanie, Kreator działań).</summary>
    Task<byte[]> OcrDocumentAsync(byte[] pdf, OcrOptions options, IProgress<OperationProgress>? progress = null, CancellationToken ct = default);

    /// <summary>OCR gotowej bitmapy (np. migawka). Box w pikselach bitmapy przeliczony na punkty wg bitmap.Scale.</summary>
    Task<IReadOnlyList<OcrWord>> RecognizeBitmapAsync(RenderedBitmap bitmap, string languages, CancellationToken ct = default);
}

/// <param name="Size">Rozmiar pliku danych w bajtach.</param>
/// <param name="Hash">Suma „git blob” SHA-1 pliku z repozytorium tessdata_fast (przypięta w programie).</param>
public sealed record OcrLanguage(string Code, long Size, string Hash);

/// <summary>Dodatkowe języki OCR: polski i angielski są w programie, pozostałe pobiera się na polecenie użytkownika.</summary>
public interface IOcrLanguages
{
    /// <summary>Języki, które można pobrać.</summary>
    IReadOnlyList<OcrLanguage> Catalog { get; }

    /// <summary>Kody języków gotowych do użycia, zawsze z „pol” i „eng” na początku.</summary>
    IReadOnlyList<string> Installed { get; }

    /// <summary>Pobiera plik i przyjmuje go tylko wtedy, gdy rozmiar i suma kontrolna się zgadzają.</summary>
    Task InstallAsync(string code, IProgress<OperationProgress>? progress = null, CancellationToken ct = default);

    void Remove(string code);
}
