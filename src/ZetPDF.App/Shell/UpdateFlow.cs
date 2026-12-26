using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.Logging;
using ZetPDF.App.Dialogs;
using ZetPDF.App.Licenses;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Services;

namespace ZetPDF.App.Shell;

internal enum UpdateChoice { Later, Install, Skip }

/// <summary>
/// Proponowanie nowej wersji: raz dziennie po starcie (wyłącznik w Ustawieniach) i na polecenie. Nic nie jest pobierane ani instalowane
/// bez zgody. Instalator rusza dopiero po zwykłym zamknięciu programu, więc pytania o niezapisane dokumenty działają jak zawsze.
/// </summary>
internal sealed class UpdateFlow
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly ILocalizationService _loc;
    private readonly ILogger<UpdateFlow> _log;
    private readonly UpdateService _service;
    private readonly string _directory;
    private (string Path, UpdateInfo Info)? _pending;
    private bool _busy;

    public UpdateFlow(ISettingsService settings, IDialogService dialogs, ILocalizationService loc, IAppPaths paths, UpdateService service, ILogger<UpdateFlow> log)
    {
        _settings = settings;
        _dialogs = dialogs;
        _loc = loc;
        _service = service;
        _log = log;
        _directory = Path.Combine(paths.LocalDataDirectory, "updates");
    }

    internal string CurrentVersion { get; init; } = ThirdPartyLibraries.AppVersion;
    /// <summary>Wersja z instalatora ma obok siebie deinstalator Inno Setup; przenośną użytkownik podmienia sam.</summary>
    internal bool IsInstalled { get; init; } = File.Exists(Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? string.Empty, "unins000.exe"));
    internal Func<UpdateInfo, UpdateChoice>? Ask { get; init; }
    internal Action<string> Launch { get; init; } = target => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
    internal Action CloseProgram { get; init; } = () => Application.Current.MainWindow?.Close();

    internal static bool IsDue(AppSettings s, DateTime utcNow) =>
        s.CheckForUpdates && (s.LastUpdateCheckUtc is not { } last || last > utcNow || utcNow - last >= CheckInterval);

    /// <summary>Sprawdzenie po starcie: bez komunikatu, gdy nie ma nowej wersji albo sieci.</summary>
    public async Task CheckOnStartupAsync()
    {
        RemoveOldInstallers();
        if (!IsDue(_settings.Current, DateTime.UtcNow)) return;
        try { await CheckAsync(manual: false); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException) { _log.LogInformation("Update check failed: {Message}", ex.Message); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.LogWarning(ex, "Update check failed"); }
    }

    /// <summary>Polecenie „Sprawdź aktualizacje”: zawsze kończy się odpowiedzią.</summary>
    public async Task CheckNowAsync()
    {
        try { await CheckAsync(manual: true); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Update failed");
            _dialogs.ShowMessage(_loc[ex is HttpRequestException ? "Shell.Update.Error.Network" : ex is InvalidDataException ? "Shell.Update.Error.Invalid" : "Shell.Update.Error.File"],
                _loc["Shell.Update.Title"], MessageSeverity.Warning);
        }
    }

    private async Task CheckAsync(bool manual)
    {
        if (_busy || _pending is not null) return;
        _busy = true;
        try
        {
            UpdateInfo? info = null;
            if (manual)
            {
                if (!await _dialogs.RunWithProgressAsync(_loc["Shell.Update.Checking"], async (_, ct) => info = await _service.CheckAsync(CurrentVersion, ct))) return;
            }
            else info = await _service.CheckAsync(CurrentVersion);
            _settings.Update(s => s.LastUpdateCheckUtc = DateTime.UtcNow);
            if (info is null)
            {
                if (manual) _dialogs.ShowMessage(_loc.Format("Shell.Update.None", CurrentVersion), _loc["Shell.Update.Title"]);
                return;
            }
            if (!manual && _settings.Current.SkippedUpdateVersion == info.Version) return;
            switch (Ask?.Invoke(info) ?? ShowWindow(info))
            {
                case UpdateChoice.Skip:
                    _settings.Update(s => s.SkippedUpdateVersion = info.Version);
                    break;
                case UpdateChoice.Install when IsInstalled:
                    await InstallAsync(info);
                    break;
                case UpdateChoice.Install:
                    Launch(UpdateService.ReleasesPage);
                    break;
            }
        }
        finally { _busy = false; }
    }

    private UpdateChoice ShowWindow(UpdateInfo info)
    {
        var w = new UpdateWindow(_loc, info, CurrentVersion, IsInstalled);
        _dialogs.ShowDialog(w);
        return w.Choice;
    }

    private async Task InstallAsync(UpdateInfo info)
    {
        string? path = null;
        try
        {
            if (!await _dialogs.RunWithProgressAsync(_loc.Format("Shell.Update.Downloading", info.Version), async (p, ct) => path = await _service.DownloadAsync(info, _directory, p, ct)) || path is null) return;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Użytkownik kliknął „Zainstaluj”, więc błąd widać także przy sprawdzeniu po starcie.
            _log.LogWarning(ex, "Update download failed");
            _dialogs.ShowMessage(_loc[ex is HttpRequestException ? "Shell.Update.Error.Network" : ex is InvalidDataException ? "Shell.Update.Error.Invalid" : "Shell.Update.Error.File"],
                _loc["Shell.Update.Title"], MessageSeverity.Warning);
            return;
        }
        _pending = (path, info);
        CloseProgram();
    }

    /// <summary>Użytkownik nie zamknął programu (niezapisane zmiany): instalacja przepada, propozycja wróci przy następnym sprawdzeniu.</summary>
    public void CancelInstall() => _pending = null;

    /// <summary>Wywoływane po zamknięciu programu: skrót sprawdzany ponownie, a plik zablokowany do zapisu aż do uruchomienia.</summary>
    public void LaunchPendingInstaller()
    {
        if (_pending is not { } p) return;
        _pending = null;
        try
        {
            using var locked = UpdateService.OpenVerified(p.Path, p.Info);
            Launch(p.Path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.LogError(ex, "Starting the installer failed"); }
    }

    private void RemoveOldInstallers()
    {
        try
        {
            if (!Directory.Exists(_directory)) return;
            foreach (var f in Directory.EnumerateFiles(_directory, "ZetPDF-Setup-*.exe")) File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogInformation("Old installer not removed: {Message}", ex.Message); }
    }
}
