using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;
using ZetPDF.Core.Localization;

namespace ZetPDF.Core.Services;

public static class CoreServiceCollectionExtensions
{
    /// <summary>
    /// Rejestruje usługi rdzenia: ścieżki, dziennik plikowy, ustawienia, ostatnie pliki, zapis plików,
    /// lokalizację, rejestr poleceń i paneli, zarządcę dokumentów, metadane.
    /// </summary>
    public static IServiceCollection AddZetPdfCore(this IServiceCollection services, IAppPaths? paths = null)
    {
        paths ??= new AppPaths();
        services.AddSingleton(paths);
        var log = new FileLoggerProvider(paths.LogDirectory);
        services.AddLogging(b =>
        {
            b.ClearProviders();
            b.SetMinimumLevel(LogLevel.Information);
            b.AddProvider(log);
        });
        services.AddSingleton<ISettingsService>(sp =>
        {
            var settings = new SettingsService(sp.GetRequiredService<IAppPaths>(), sp.GetService<ILogger<SettingsService>>());
            log.IncludePaths = settings.Current.LogFullPaths;
            settings.Changed += (_, _) => log.IncludePaths = settings.Current.LogFullPaths;
            return settings;
        });
        services.AddSingleton<RedactionProfileStore>();
        services.AddSingleton<IRecentFilesService, RecentFilesService>();
        services.AddSingleton<IFileService, FileService>();
        services.AddSingleton<LocalizationService>(sp => new LocalizationService(
            sp.GetService<ILogger<LocalizationService>>(),
            LocalizationService.ResolveCulture(sp.GetRequiredService<ISettingsService>().Current.Language)));
        services.AddSingleton<ILocalizationService>(sp => sp.GetRequiredService<LocalizationService>());
        services.AddSingleton<CommandRegistry>();
        services.AddSingleton<ICommandRegistry>(sp => sp.GetRequiredService<CommandRegistry>());
        services.AddSingleton<IPanelRegistry, PanelRegistry>();
        services.AddSingleton<IDocumentManager, DocumentManager>();
        services.AddSingleton<IMetadataService, MetadataService>();
        services.AddSingleton<AutoSaveService>();
        services.AddSingleton<BackgroundWork>();
        services.AddSingleton<VersionHistory>();
        services.AddSingleton(_ => new UpdateService());
        return services;
    }
}
