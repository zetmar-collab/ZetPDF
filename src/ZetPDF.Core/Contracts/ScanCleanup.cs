namespace ZetPDF.Core.Contracts;

// =====================================================================================
//  Poprawianie skanów – implementacja: ZetPDF.Editing (Scanning\ScanCleanupService).
// =====================================================================================

public sealed record ScanCleanupOptions
{
    /// <summary>Obrót o 90/180/270 stopni, gdy OCR czyta tekst dopiero po obróceniu.</summary>
    public bool AutoRotate { get; init; } = true;
    public bool Deskew { get; init; } = true;
    /// <summary>Usuwa ciemne obramowanie przy krawędziach kartki.</summary>
    public bool RemoveEdges { get; init; } = true;
    /// <summary>Wyrównuje do bieli pożółkły lub nierówno oświetlony papier.</summary>
    public bool CleanBackground { get; init; } = true;
    /// <summary>Wzmocnienie kontrastu 0–100.</summary>
    public int Contrast { get; init; } = 20;
    public int Dpi { get; init; } = 200;
    public int JpegQuality { get; init; } = 75;
    /// <summary>Po poprawieniu rozpoznaje tekst i dodaje ukrytą warstwę.</summary>
    public bool RecognizeText { get; init; } = true;
    public string Languages { get; init; } = "pol+eng";
    /// <summary>Strony 0-based; null = wszystkie.</summary>
    public IReadOnlyList<int>? Pages { get; init; }
}

/// <param name="CleanedPages">Poprawione strony (od 0).</param>
/// <param name="SkippedPages">Strony, które nie są skanem (mają zwykły tekst albo nie mają obrazu na całą stronę) – bez zmian.</param>
/// <param name="TextRecognized">false, gdy OCR wyłączono albo jest niedostępny.</param>
public sealed record ScanCleanupResult(byte[] Pdf, IReadOnlyList<int> CleanedPages, IReadOnlyList<int> SkippedPages, bool TextRecognized);

public interface IScanCleanupService
{
    /// <summary>Poprawia strony będące skanami. Zwykłych stron z tekstem nie zamienia na obrazy.</summary>
    Task<ScanCleanupResult> CleanAsync(byte[] pdf, ScanCleanupOptions options, IProgress<OperationProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Podgląd jednej strony po poprawkach (bez OCR); null, gdy strona nie jest skanem.</summary>
    Task<RenderedBitmap?> PreviewAsync(byte[] pdf, int page, ScanCleanupOptions options, CancellationToken ct = default);
}
