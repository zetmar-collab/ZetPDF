using ZetPDF.Core.Contracts;

namespace ZetPDF.Editing.Profiles;

/// <summary>Co powstaje: kopia PDF, kopia PDF/A, obrazy stron albo wydruk.</summary>
public enum ExportProfileKind { Pdf, PdfA, Images, Print }

/// <summary>Zapamiętany zestaw ustawień eksportu lub wydruku. Pola nieużywane przez dany rodzaj są pomijane.</summary>
public sealed record ExportProfile
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    /// <summary>Nazwa użytkownika; w profilach wbudowanych klucz tekstu.</summary>
    public string Name { get; init; } = string.Empty;
    public ExportProfileKind Kind { get; init; }
    public bool Grayscale { get; init; }

    /// <summary>PDF: największa rozdzielczość obrazów, 0 = bez zmian. Obrazy: rozdzielczość eksportu.</summary>
    public int Dpi { get; init; } = 150;
    public int JpegQuality { get; init; } = 75;
    /// <summary>PDF: docelowy rozmiar w MB, 0 = bez ograniczenia (wtedy liczą się Dpi i JpegQuality).</summary>
    public double TargetMegabytes { get; init; }
    public ImageFormat Format { get; init; } = ImageFormat.Jpeg;

    public int Copies { get; init; } = 1;
    public bool PrintAnnotations { get; init; } = true;
    public bool ActualSize { get; init; }
    public int PagesPerSheet { get; init; } = 1;
    public bool HighQuality { get; init; }

    [System.Text.Json.Serialization.JsonIgnore] public bool IsBuiltIn => Id.StartsWith("builtin.", StringComparison.Ordinal);

    /// <summary>Wartości spoza zakresu (np. po ręcznej zmianie settings.json) wracają do dozwolonych.</summary>
    public ExportProfile Normalized() => this with
    {
        Kind = Enum.IsDefined(Kind) ? Kind : ExportProfileKind.Pdf,
        Format = Enum.IsDefined(Format) ? Format : ImageFormat.Jpeg,
        Dpi = Kind == ExportProfileKind.Images ? Math.Clamp(Dpi, 36, 1200) : Dpi <= 0 ? 0 : Math.Clamp(Dpi, 36, 1200),
        JpegQuality = Math.Clamp(JpegQuality, 1, 100),
        TargetMegabytes = double.IsFinite(TargetMegabytes) ? Math.Clamp(TargetMegabytes, 0, 2000) : 0,
        Copies = Math.Clamp(Copies, 1, 999),
        PagesPerSheet = PagesPerSheet is 1 or 2 or 4 or 6 or 9 or 16 ? PagesPerSheet : 1,
    };
}

/// <summary>Profile użytkownika (sekcja „ExportProfiles” w settings.json).</summary>
public sealed class ExportProfileSettings
{
    public const string Key = "ExportProfiles";
    public List<ExportProfile> Profiles { get; set; } = new();
    public string LastUsed { get; set; } = string.Empty;
}

/// <param name="Pdf">Kopia do zapisania; null, gdy nie powstała.</param>
/// <param name="WarningKey">Uwaga do pokazania po zapisie albo powód braku kopii.</param>
public sealed record ProfilePdfResult(byte[]? Pdf, string? WarningKey = null);

/// <summary>Lista profili i ich wykonanie. Otwarty dokument nigdy się nie zmienia: powstaje kopia, obrazy albo wydruk.</summary>
public sealed class ExportProfileService
{
    public static readonly IReadOnlyList<ExportProfile> BuiltIn = new ExportProfile[]
    {
        new() { Id = "builtin.email", Name = "Edit.Profile.Email", Kind = ExportProfileKind.Pdf, TargetMegabytes = 5 },
        new() { Id = "builtin.print", Name = "Edit.Profile.HighQualityPrint", Kind = ExportProfileKind.Print, HighQuality = true },
        new() { Id = "builtin.archive", Name = "Edit.Profile.Archive", Kind = ExportProfileKind.PdfA },
        new() { Id = "builtin.web", Name = "Edit.Profile.Web", Kind = ExportProfileKind.Images, Format = ImageFormat.Jpeg, Dpi = 96, JpegQuality = 80 },
        new() { Id = "builtin.gray", Name = "Edit.Profile.Gray", Kind = ExportProfileKind.Pdf, Grayscale = true, Dpi = 0 },
    };

    private readonly ISettingsService _settings;
    private readonly IServiceProvider _services;

    public ExportProfileService(ISettingsService settings, IServiceProvider services)
    {
        _settings = settings;
        _services = services;
    }

    public IReadOnlyList<ExportProfile> Profiles =>
        BuiltIn.Concat(Load().Profiles.Where(p => !p.IsBuiltIn && !string.IsNullOrWhiteSpace(p.Name)).Select(p => p.Normalized())).ToList();

    public string LastUsed
    {
        get => Load().LastUsed;
        set { var s = Load(); s.LastUsed = value; _settings.SetModuleSettings(ExportProfileSettings.Key, s); }
    }

    private ExportProfileSettings Load() => _settings.GetModuleSettings<ExportProfileSettings>(ExportProfileSettings.Key);

    /// <summary>Dodaje profil albo zastępuje istniejący o tym samym Id.</summary>
    public void Save(ExportProfile profile)
    {
        if (profile.IsBuiltIn) throw new ArgumentException("Built-in profiles are read-only.", nameof(profile));
        var s = Load();
        int i = s.Profiles.FindIndex(p => p.Id == profile.Id);
        if (i >= 0) s.Profiles[i] = profile.Normalized();
        else s.Profiles.Add(profile.Normalized());
        _settings.SetModuleSettings(ExportProfileSettings.Key, s);
    }

    public void Delete(string id)
    {
        var s = Load();
        if (s.Profiles.RemoveAll(p => p.Id == id) > 0) _settings.SetModuleSettings(ExportProfileSettings.Key, s);
    }

    /// <summary>Uprawnienie dokumentu potrzebne do wykonania profilu.</summary>
    public static DocumentPermissions PermissionFor(ExportProfile p) => p.Kind switch
    {
        ExportProfileKind.Print => DocumentPermissions.Print,
        ExportProfileKind.Images => DocumentPermissions.CopyContent,
        _ => DocumentPermissions.ModifyContent | DocumentPermissions.CopyContent, // kopia bez ograniczeń, jak Convert.ToPdfA
    };

    /// <summary>Kopia PDF lub PDF/A według profilu.</summary>
    public async Task<ProfilePdfResult> CreatePdfAsync(byte[] pdf, ExportProfile profile, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        profile = profile.Normalized();
        var optimizer = Get<IOptimizerService>();
        string? warning = null;
        if (profile.Grayscale) pdf = await optimizer.ConvertToGrayscaleAsync(pdf, rasterize: false, progress, ct).ConfigureAwait(false);
        if (profile.Kind == ExportProfileKind.PdfA)
        {
            var result = await Get<IPdfAService>().ConvertAsync(pdf, new PdfAConvertOptions { AllowRasterize = true, AllowContentRemoval = true }, progress, ct).ConfigureAwait(false);
            if (result.Pdf is null) return new ProfilePdfResult(null, "Edit.Profile.PdfAFailed");
            bool lost = result.Plan.RemovesContent || result.Plan.PagesToRasterize.Count > 0;
            return new ProfilePdfResult(result.Pdf, lost ? "Edit.Profile.PdfALoss" : null);
        }
        if (profile.TargetMegabytes > 0)
        {
            long target = (long)(profile.TargetMegabytes * 1024 * 1024);
            if (pdf.LongLength > target)
            {
                var c = await optimizer.CompressToSizeAsync(pdf, target, progress, ct).ConfigureAwait(false);
                pdf = c.Pdf;
                warning = !c.TargetReached ? "Edit.Profile.TargetMissed" : c.ExcessiveLoss ? "Edit.Profile.QualityLoss" : null;
            }
        }
        else if (profile.Dpi > 0)
        {
            pdf = (await optimizer.OptimizeAsync(pdf, new OptimizeOptions { JpegQuality = profile.JpegQuality, MaxImageDpi = profile.Dpi }, progress, ct).ConfigureAwait(false)).Pdf;
        }
        return new ProfilePdfResult(pdf, warning);
    }

    public static ImageExportOptions ImageOptions(ExportProfile p, string range) =>
        new() { Format = p.Format, Dpi = p.Dpi, JpegQuality = p.JpegQuality, PageRange = range, MultiPageTiff = p.Format == ImageFormat.Tiff };

    /// <summary>Obrazy stron; odcienie szarości powstają z kopii dokumentu.</summary>
    public async Task<IReadOnlyList<string>> CreateImagesAsync(byte[] pdf, ExportProfile profile, string range, string folder, string baseName, Func<string, FileConflictDecision>? onConflict,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        profile = profile.Normalized();
        if (profile.Grayscale) pdf = await Get<IOptimizerService>().ConvertToGrayscaleAsync(pdf, rasterize: false, progress, ct).ConfigureAwait(false);
        return await Get<IConversionService>().PdfToImagesAsync(pdf, ImageOptions(profile, range) with { OnConflict = onConflict }, folder, baseName, progress, ct).ConfigureAwait(false);
    }

    public static PrintOptions PrintOptions(ExportProfile p, string range) =>
        new(null, range, p.Copies, Scaling: p.ActualSize ? PrintScaling.ActualSize : PrintScaling.FitToPaper, PagesPerSheet: p.PagesPerSheet, PrintAnnotations: p.PrintAnnotations, Grayscale: p.Grayscale, HighQuality: p.HighQuality);

    private T Get<T>() where T : class => (T)(_services.GetService(typeof(T)) ?? throw new InvalidOperationException(typeof(T).Name + " is not registered."));
}
