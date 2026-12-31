using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Services;

namespace ZetPDF.Security.Watching;

/// <summary>Folder, którego nowe pliki PDF przechodzą przez działanie z Kreatora. Oryginał zostaje na miejscu.</summary>
public sealed record WatchedFolder
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public bool Enabled { get; init; } = true;
    public string Folder { get; init; } = string.Empty;
    public string ActionId { get; init; } = ActionWizard.ScansId;
    public string OutputFolder { get; init; } = string.Empty;
    public string Suffix { get; init; } = string.Empty;
}

/// <summary>Ustawienia (sekcja „WatchedFolders” w settings.json).</summary>
public sealed class WatchedFolderSettings
{
    public List<WatchedFolder> Folders { get; set; } = new();
}

public enum WatchState { Waiting, Processing, Done, Failed }

/// <summary>Pozycja kolejki i historii tej sesji programu.</summary>
public sealed record WatchItem(string Path, WatchState State, DateTimeOffset Time, string? Output = null, string? Note = null);

/// <summary>
/// Co kilka sekund przegląda monitorowane foldery i przetwarza po kolei nowe pliki PDF. Przegląd zamiast samych zdarzeń systemu
/// działa też w folderach sieciowych i po przepełnieniu bufora zdarzeń. Plik wchodzi do kolejki dopiero, gdy między dwoma
/// przeglądami nie zmienił rozmiaru ani daty i da się go otworzyć na wyłączność, więc skaner zdąży go zapisać do końca.
/// </summary>
public sealed class FolderWatchService : IFolderWatchService, IDisposable
{
    public const string SettingsKey = "WatchedFolders";
    private const int HistoryLimit = 200;

    private readonly ISettingsService _settings;
    private readonly IActionWizard _wizard;
    private readonly ILocalizationService _loc;
    private readonly BackgroundWork _work;
    private readonly ILogger? _log;
    private readonly TimeSpan _interval;
    private readonly string _stateFile, _lockFile;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _stamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WatchItem> _items = new();
    /// <summary>Pliki czekające na usunięcie przeszkody (brak folderu wyników, błędne ustawienia) – żeby zgłosić ją raz.</summary>
    private readonly Dictionary<string, string> _blocked = new(StringComparer.Ordinal);
    private HashSet<string>? _seen;
    private FileStream? _lock;
    private bool _started;

    public FolderWatchService(ISettingsService settings, IActionWizard wizard, ILocalizationService loc, IAppPaths paths, BackgroundWork work, ILogger<FolderWatchService>? log = null)
        : this(settings, wizard, loc, paths, work, TimeSpan.FromSeconds(4), log) { }

    internal FolderWatchService(ISettingsService settings, IActionWizard wizard, ILocalizationService loc, IAppPaths paths, BackgroundWork work, TimeSpan interval, ILogger? log = null)
    {
        _settings = settings;
        _wizard = wizard;
        _loc = loc;
        _work = work;
        _interval = interval;
        _log = log;
        _stateFile = Path.Combine(paths.LocalDataDirectory, "watched.json");
        _lockFile = Path.Combine(paths.LocalDataDirectory, "watched.lock");
    }

    /// <summary>Zmiana kolejki lub historii; podnoszone na wątku roboczym.</summary>
    public event EventHandler<WatchItem>? ItemChanged;

    public event EventHandler<WatchBatch>? BatchFinished;

    /// <summary>Ponawia plik, który się nie udał: zostanie przetworzony przy najbliższym przeglądzie. False, gdy pliku już nie ma.</summary>
    public bool Retry(string path)
    {
        if (Stamp(path) is not { } stamp) return false;
        bool found = false;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        lock (_gate)
        {
            foreach (var folder in Folders.Where(f => TryFull(f.Folder, out var full) && Same(full, directory)))
            {
                var key = Key(folder, path, stamp);
                Seen.Remove(key);
                _blocked.Remove(key);
                _stamps[path] = stamp; // już stabilny: nie czekamy kolejnego przeglądu
                found = true;
            }
            if (found) SaveSeen();
        }
        return found;
    }

    public IReadOnlyList<WatchedFolder> Folders => _settings.GetModuleSettings<WatchedFolderSettings>(SettingsKey).Folders;

    public IReadOnlyList<WatchItem> Items { get { lock (_gate) return _items.ToArray(); } }

    /// <summary>Zapisuje listę. Pliki leżące już w folderze dodanym z <paramref name="includeExisting"/> = false nie będą przetwarzane.</summary>
    public void Save(IReadOnlyList<WatchedFolder> folders, WatchedFolder? added = null, bool includeExisting = true)
    {
        if (added is not null && !includeExisting)
        {
            lock (_gate)
            {
                foreach (var file in Files(added.Folder)) if (Stamp(file) is { } stamp) Seen.Add(Key(added, file, stamp));
                SaveSeen();
            }
        }
        _settings.SetModuleSettings(SettingsKey, new WatchedFolderSettings { Folders = folders.ToList() });
    }

    /// <summary>Klucz komunikatu, dlaczego folder nie może być monitorowany, albo null.</summary>
    public static string? Validate(WatchedFolder folder, IEnumerable<WatchedFolder> others, ActionDefinition? action)
    {
        if (!TryFull(folder.Folder, out var source) || !Directory.Exists(source)) return "Security.Watch.Error.Folder";
        if (!TryFull(folder.OutputFolder, out var output)) return "Security.Watch.Error.Output";
        if (action is null) return "Security.Watch.Error.Action";
        if (ActionWizard.NeedsPasswords(action) || ActionWizard.NeedsSignature(action)) return "Security.Watch.Error.Interactive";
        var rest = others.Where(o => o.Id != folder.Id).ToList();
        if (rest.Any(o => TryFull(o.Folder, out var f) && Same(f, source))) return "Security.Watch.Error.Duplicate";
        // Wynik nie może wrócić do folderu źródłowego, także przez inne monitorowane foldery: pliki przetwarzałyby się bez końca.
        var next = output;
        for (int i = 0; i <= rest.Count; i++)
        {
            if (Same(next, source)) return "Security.Watch.Error.Loop";
            if (rest.FirstOrDefault(o => TryFull(o.Folder, out var f) && Same(f, next)) is not { } hop || !TryFull(hop.OutputFolder, out next)) break;
        }
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool TryFull(string path, out string full)
    {
        full = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); return true; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    // ------------------------------------------------------------------ praca

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }
        _ = _work.Run(async ct =>
        {
            try
            {
                while (true)
                {
                    try { await ScanAsync(ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { _log?.LogError(ex, "Watched folder scan failed"); }
                    await Task.Delay(_interval, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            finally { Release(); }
        });
    }

    /// <summary>Jeden przegląd wszystkich włączonych folderów wraz z przetworzeniem gotowych plików.</summary>
    internal async Task ScanAsync(CancellationToken ct)
    {
        var folders = Folders.Where(f => f.Enabled).ToList();
        if (folders.Count == 0) { Release(); return; }
        if (!Acquire()) return; // pilnuje ich inna otwarta kopia programu
        var ready = new List<(WatchedFolder Folder, string File, string Key)>();
        foreach (var folder in folders)
            foreach (var file in Files(folder.Folder))
            {
                ct.ThrowIfCancellationRequested();
                if (Stamp(file) is not { } stamp) continue;
                var key = Key(folder, file, stamp);
                lock (_gate)
                {
                    if (Seen.Contains(key)) continue;
                    bool stable = _stamps.TryGetValue(file, out var last) && last == stamp;
                    _stamps[file] = stamp;
                    if (!stable) continue;
                }
                if (!CanOpen(file)) continue;
                ready.Add((folder, file, key));
                if (!_blocked.ContainsKey(key)) Report(new WatchItem(file, WatchState.Waiting, DateTimeOffset.Now));
            }
        if (ready.Count == 0) return;
        var actions = await _wizard.GetActionsAsync(ct).ConfigureAwait(false);
        int done = 0, failed = 0;
        foreach (var (folder, file, key) in ready)
        {
            ct.ThrowIfCancellationRequested();
            var action = actions.FirstOrDefault(a => a.Id == folder.ActionId);
            var blocker = Validate(folder, Folders, action) ?? (CanWrite(folder.OutputFolder) ? null : "Security.Watch.Error.Output");
            if (blocker is not null)
            {
                if (_blocked.GetValueOrDefault(key) != blocker) { Report(new WatchItem(file, WatchState.Failed, DateTimeOffset.Now, Note: _loc[blocker])); failed++; }
                _blocked[key] = blocker;
                continue;
            }
            _blocked.Remove(key);
            var result = await ProcessAsync(folder, file, action!, ct).ConfigureAwait(false);
            if (result.State == WatchState.Done) done++;
            else failed++;
            // Błąd z winy otoczenia (dysk wyników zniknął, ktoś zajął plik) nie skreśla pliku – będzie następna próba.
            if (result.State == WatchState.Failed && (!CanWrite(folder.OutputFolder) || !CanOpen(file)))
            {
                _blocked[key] = result.Note ?? string.Empty;
                continue;
            }
            // Po błędzie samego pliku też: nie wraca w kółko. Zapisany ponownie ma nową datę i dostaje nową próbę.
            lock (_gate)
            {
                Seen.Add(key);
                _stamps.Remove(file);
                SaveSeen();
            }
        }
        if (done + failed > 0) BatchFinished?.Invoke(this, new WatchBatch(done, failed));
    }

    private async Task<WatchItem> ProcessAsync(WatchedFolder folder, string file, ActionDefinition action, CancellationToken ct)
    {
        Report(new WatchItem(file, WatchState.Processing, DateTimeOffset.Now));
        WatchItem result;
        try
        {
            var report = await _wizard.RunAsync(action, new[] { file }, new ActionRunOptions { OutputDirectory = folder.OutputFolder, FileNameSuffix = folder.Suffix }, null, ct).ConfigureAwait(false);
            var r = report.Files[0];
            result = new WatchItem(file, r.Success ? WatchState.Done : WatchState.Failed, DateTimeOffset.Now, r.OutputPath, r.Success ? r.Warning : r.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            result = new WatchItem(file, WatchState.Failed, DateTimeOffset.Now, Note: _loc.Describe(ex, Path.GetFileName(file)));
        }
        Report(result);
        return result;
    }

    private void Report(WatchItem item)
    {
        lock (_gate)
        {
            int i = _items.FindLastIndex(x => Same(x.Path, item.Path) && x.State is (WatchState.Waiting or WatchState.Processing));
            if (i >= 0) _items[i] = item;
            else _items.Add(item);
            if (_items.Count > HistoryLimit) _items.RemoveAt(0);
        }
        ItemChanged?.Invoke(this, item);
    }

    // ------------------------------------------------------------------ pliki

    private static bool CanWrite(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using var probe = new FileStream(Path.Combine(folder, ".zetpdf-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static IReadOnlyList<string> Files(string folder)
    {
        try { return Directory.EnumerateFiles(folder, "*.pdf").OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return Array.Empty<string>(); } // np. odłączony dysk: następny przegląd
    }

    private static string? Stamp(string file)
    {
        try
        {
            var i = new FileInfo(file);
            return i.Length == 0 ? null : i.Length + "|" + i.LastWriteTimeUtc.Ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool CanOpen(string file)
    {
        try { using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Skrót zamiast ścieżki: plik stanu nie zdradza nazw dokumentów.</summary>
    private static string Key(WatchedFolder folder, string file, string stamp) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.Id + "|" + Path.GetFullPath(file).ToUpperInvariant() + "|" + stamp)))[..32];

    private HashSet<string> Seen
    {
        get
        {
            if (_seen is not null) return _seen;
            try { _seen = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(_stateFile)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _log?.LogInformation("No watched folder state: {Type}", ex.GetType().Name); }
            return _seen ??= new HashSet<string>();
        }
    }

    private void SaveSeen()
    {
        try { SafeFile.Write(_stateFile, JsonSerializer.SerializeToUtf8Bytes(Seen)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.LogWarning("Watched folder state not saved: {Type}", ex.GetType().Name); }
    }

    private bool Acquire()
    {
        if (_lock is not null) return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_lockFile)!);
            _lock = new FileStream(_lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            lock (_gate) _seen = null; // inna kopia mogła w międzyczasie coś przetworzyć
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Release()
    {
        _lock?.Dispose();
        _lock = null;
    }

    public void Dispose() => Release();
}
