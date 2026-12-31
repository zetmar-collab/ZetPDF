using System.Resources;
using Microsoft.Extensions.DependencyInjection;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Accessibility;
using ZetPDF.Editing.Indexing;
using ZetPDF.Editing.Ui;
using ZetPDF.Editing.Ui.Accessibility;
using ZetPDF.Editing.Ui.Indexing;

namespace ZetPDF.Editing;

/// <summary>
/// Moduł ZetPDF.Editing (właściciel: edit-convert-ocr): edycja tekstu i obiektów, łącza, zakładki z nagłówków,
/// konwersje, redakcja oraz okna OCR (silnik OCR: ZetPDF.Ocr).
/// </summary>
public sealed class EditingModule : IFeatureModule
{
    /// <summary>Zasoby tekstów modułu (Resources\Strings.resx + Strings.pl.resx).</summary>
    public static ResourceManager Strings { get; } = new("ZetPDF.Editing.Resources.Strings", typeof(EditingModule).Assembly);

    public FeatureModuleId Id => FeatureModuleId.Editing;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ITextEditService, TextEditService>();
        services.AddSingleton<IObjectEditService, ObjectEditService>();
        services.AddSingleton<ILinkService, LinkService>();
        services.AddSingleton<IConversionService>(sp => new ConversionService(sp.GetRequiredService<IPdfRenderer>(), sp.GetService<ILocalizationService>(), sp.GetService<Conversion.IOfficeConverter>(), sp.GetService<IPageOperations>()));
        services.AddSingleton<Conversion.IOfficeConverter, Conversion.OfficeComConverter>();
        services.AddSingleton<IRedactionService>(sp => new RedactionService(sp.GetRequiredService<IPdfRenderer>(), sp.GetService<ILocalizationService>()));
        services.AddSingleton<IRedactionVerifier>(sp => new Redaction.RedactionVerifier(sp.GetRequiredService<IPdfRenderer>()));
        services.AddSingleton<IPdfAService>(sp => new PdfA.PdfAService(sp.GetRequiredService<IPdfRenderer>(), sp.GetService<ILocalizationService>()));
        services.AddSingleton<IScanCleanupService>(sp => new Scanning.ScanCleanupService(sp.GetRequiredService<IPdfRenderer>(), sp.GetService<IOcrService>()));
        services.AddSingleton(sp => new Profiles.ExportProfileService(sp.GetRequiredService<ISettingsService>(), sp));
        services.AddSingleton(_ => new Ai.OllamaClient());
        services.AddSingleton(sp => new Ai.AiService(sp.GetRequiredService<Ai.OllamaClient>()));
        services.AddSingleton<Scanning.IScannerBackend, Scanning.WiaScannerBackend>();
        services.AddSingleton<Conversion.IWebPdfPrinter>(sp => new Conversion.EdgePdfPrinter(sp.GetRequiredService<IAppPaths>().TempDirectory));
        services.AddSingleton<AccessibilityService>();
        services.AddSingleton(sp => new AutoTagService(sp.GetService<IPdfRenderer>()));
        services.AddSingleton(sp => new FullTextIndex(Path.Combine(sp.GetRequiredService<IAppPaths>().LocalDataDirectory, "index")));
    }

    public void Initialize(IServiceProvider services)
    {
        services.GetRequiredService<ILocalizationService>().RegisterResources(Strings);
        var registry = services.GetService<ICommandRegistry>();
        var ctx = new EditingContext(services);
        if (registry is not null)
        {
            new EditingCommands(ctx, registry).RegisterAll();
            new Ui.PdfA.PdfACommands(ctx).Register(registry);
        }
        // asystent na lokalnym modelu; panel łączy się z nim dopiero po kliknięciu
        services.GetService<IPanelRegistry>()?.Register(new PanelDescriptor(Ui.Ai.AiPanel.PanelId, "Edit.Ai.Title", "\uE99A", 80, sp => new Ui.Ai.AiPanel(ctx, sp.GetRequiredService<Ai.AiService>())));
        // etap 3: ułatwienia dostępu
        AccessibilityCommands.Register(ctx, registry, services.GetService<IPanelRegistry>());
        // etap 3: indeks pełnotekstowy i wyszukiwanie zaawansowane
        new IndexController(ctx, services.GetRequiredService<FullTextIndex>()).Register(registry, services.GetService<IPanelRegistry>());
    }
}
