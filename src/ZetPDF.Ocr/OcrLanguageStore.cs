using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Localization;

namespace ZetPDF.Ocr;

/// <summary>
/// Pobieranie danych językowych Tesseract z oficjalnego repozytorium tessdata_fast (Apache 2.0), z przypiętego commitu.
/// Plik trafia do katalogu silnika dopiero po sprawdzeniu rozmiaru i sumy kontrolnej. Sieć tylko na polecenie użytkownika (D-47).
/// </summary>
public sealed class OcrLanguageStore : IOcrLanguages
{
    private const string Commit = "88169441a5a6de8aa40939d709b3db1ab4270774";
    private static readonly string[] BuiltIn = { "pol", "eng" };

    public static IReadOnlyList<OcrLanguage> Official { get; } = new[]
    {
        new OcrLanguage("ces", 3795684, "dd6fc79a62f9fcd1c7c6da06b31bb4fdb10dc173"),
        new OcrLanguage("dan", 2580059, "85501b582937493f9ae6a64ccd0a6bb0a2ea33d5"),
        new OcrLanguage("deu", 1525436, "97ed7b2b60f2771c07040660ef0f6daf596dc7bf"),
        new OcrLanguage("est", 4458101, "a2b52c3388358e6dfc4eb8d64d8fc6afbb3630ea"),
        new OcrLanguage("fin", 7865732, "73f92402f1891b9066e0e145f245145a2402105c"),
        new OcrLanguage("fra", 1130365, "d9e2b2160be0d1ca3b8f1bf2730fae476ef3b4a6"),
        new OcrLanguage("hun", 5296273, "5d24fa8e922d6b57853dcb0cc490060c76643cab"),
        new OcrLanguage("ita", 2701314, "edbffbe0e51892b240630b5eeabededa7e7c9c4f"),
        new OcrLanguage("lav", 2717247, "71d925c8b6c73980157fd0128412b46e6e8396b5"),
        new OcrLanguage("lit", 3154896, "af9e2b3cd6a65650206b7d89f1b93b51683b9692"),
        new OcrLanguage("nld", 6050296, "53ce95a9c2488a9a0228939944a184157373d0ae"),
        new OcrLanguage("nor", 3610079, "9209df2c9904c127437c07e16c287cdefd024e7c"),
        new OcrLanguage("por", 1982756, "e9f373e95c66b4bf557c263721ef31f78e5bc301"),
        new OcrLanguage("ron", 2376323, "04cd2bc7b471431354e9446e973f3472f442e189"),
        new OcrLanguage("rus", 3861738, "b146cb2263acbc6383f8e92ea0ce759537687bb8"),
        new OcrLanguage("slk", 4427661, "ca99e3e82f69a0e16b48cdfec3c4e706758269f2"),
        new OcrLanguage("spa", 2294433, "72e901f13ca52cfe34cf239a368b9ed3c0ddaf26"),
        new OcrLanguage("swe", 4167034, "684e1fa66e4a55b983febf5f9ed04f26ad946e59"),
        new OcrLanguage("ukr", 3825102, "d02cf90b2911a3da66dac6ae380bcefb18dd7663"),
    };

    private readonly Func<string> _directory;
    private readonly HttpClient _http;

    public OcrLanguageStore(TesseractBootstrap boot) : this(() => boot.TessdataDirectory, null, null) { }

    public OcrLanguageStore(Func<string> directory, HttpMessageHandler? handler, IReadOnlyList<OcrLanguage>? catalog)
    {
        _directory = directory;
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZetPDF");
        Catalog = catalog ?? Official;
    }

    public IReadOnlyList<OcrLanguage> Catalog { get; }

    public IReadOnlyList<string> Installed => BuiltIn.Concat(Catalog.Select(l => l.Code).Where(c => File.Exists(PathOf(c)))).ToList();

    private string PathOf(string code) => Path.Combine(_directory(), code + ".traineddata");

    private OcrLanguage Find(string code) => Catalog.FirstOrDefault(l => l.Code == code) ?? throw new ArgumentException("Unknown OCR language: " + code);

    public async Task InstallAsync(string code, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        var language = Find(code);
        var url = $"https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/{Commit}/{language.Code}.traineddata";
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var data = new byte[language.Size];
        int read = 0;
        while (read < data.Length)
        {
            int n = await input.ReadAsync(data.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
            progress?.Report(new OperationProgress((double)read / data.Length, language.Code));
        }
        bool longer = read == data.Length && await input.ReadAsync(new byte[1], ct).ConfigureAwait(false) > 0;
        if (read != data.Length || longer || BlobHash(data) != language.Hash)
            throw new InvalidDataException("The downloaded OCR data does not match the expected checksum.").WithMessageKey("Core.Ocr.BadDownload", language.Code);
        Directory.CreateDirectory(_directory());
        ZetPDF.Core.Services.SafeFile.Write(PathOf(code), s => s.Write(data));
    }

    public void Remove(string code)
    {
        Find(code); // wbudowanych nie ma w katalogu, więc nie da się ich usunąć
        File.Delete(PathOf(code));
    }

    /// <summary>Suma, którą git zapisuje dla pliku: SHA-1 z „blob długość\0” i treści.</summary>
    internal static string BlobHash(byte[] data)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes($"blob {data.Length}\0"));
        hash.AppendData(data);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
