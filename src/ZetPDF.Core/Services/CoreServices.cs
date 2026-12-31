using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;

namespace ZetPDF.Core.Services;

/// <summary>Ścieżki aplikacji. ZETPDF_HOME przekierowuje wszystkie katalogi (testy, wersja przenośna).</summary>
public sealed class AppPaths : IAppPaths
{
    public AppPaths(string? homeOverride = null, string? tempRootOverride = null)
    {
        var home = homeOverride ?? Environment.GetEnvironmentVariable("ZETPDF_HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            AppDataDirectory = Path.Combine(home, "AppData");
            LocalDataDirectory = Path.Combine(home, "Local");
            TempRoot = Path.Combine(home, "Temp");
        }
        else
        {
            AppDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZetPDF");
            LocalDataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZetPDF");
            TempRoot = Path.Combine(Path.GetTempPath(), "ZetPDF");
        }
        if (!string.IsNullOrWhiteSpace(tempRootOverride)) TempRoot = tempRootOverride;
        TempDirectory = Path.Combine(TempRoot, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private string TempRoot { get; }
    public string AppDataDirectory { get; }
    public string LocalDataDirectory { get; }
    public string LogDirectory => Path.Combine(LocalDataDirectory, "logs");
    public string TempDirectory { get; }
    public string SettingsFile => Path.Combine(AppDataDirectory, "settings.json");
    public string SignaturesDirectory => Path.Combine(AppDataDirectory, "signatures");
    public string StampsDirectory => Path.Combine(AppDataDirectory, "stamps");
    public string ActionsDirectory => Path.Combine(AppDataDirectory, "actions");
    public string DigitalIdsDirectory => Path.Combine(AppDataDirectory, "digital-ids");
    public string RecoveryDirectory => Path.Combine(LocalDataDirectory, "recovery");

    /// <summary>Usuwa foldery tymczasowe procesów, które już nie działają (zostają po awarii programu).</summary>
    public int CleanupOrphanedTemp()
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(TempRoot)) return 0;
            foreach (var dir in Directory.EnumerateDirectories(TempRoot))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid) || pid == Environment.ProcessId || IsZetPdfProcess(pid)) continue;
                try { Directory.Delete(dir, recursive: true); removed++; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return removed;
    }

    private static bool IsZetPdfProcess(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return string.Equals(p.ProcessName, System.Diagnostics.Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase) && !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        // Brak dostępu (np. kopia uruchomiona jako administrator): nie wiadomo, czy działa, więc folderu nie usuwamy.
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    /// <summary>Usuwa folder tymczasowy procesu (wołane przy zamknięciu aplikacji).</summary>
    public void CleanupTemp()
    {
        try { if (Directory.Exists(TempDirectory)) Directory.Delete(TempDirectory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Bezpieczny zapis: plik tymczasowy w tym samym folderze + File.Replace/File.Move.</summary>
public sealed class FileService : IFileService
{
    private readonly IAppPaths _paths;

    public FileService(IAppPaths paths) => _paths = paths;

    public Task WriteAllBytesSafeAsync(string path, byte[] data, bool keepBackup = false, CancellationToken ct = default)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is null) throw new ArgumentException("Invalid path.", nameof(path)).WithMessageKey("Core.Error.InvalidPath", path);
        return SafeFile.WriteAsync(path, data, keepBackup, ct);
    }

    public string GetTempFilePath(string extension = ".tmp")
    {
        Directory.CreateDirectory(_paths.TempDirectory);
        if (!extension.StartsWith('.')) extension = "." + extension;
        return Path.Combine(_paths.TempDirectory, Guid.NewGuid().ToString("N") + extension);
    }

    public string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim().TrimEnd('.');
        return string.IsNullOrEmpty(s) ? "_" : s;
    }
}

/// <summary>Ustawienia w JSON: { "General": AppSettings, "Modules": { klucz: obiekt } }. Zapis atomowy.</summary>
public sealed class SettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly object _gate = new();
    private readonly string _file;
    private readonly ILogger<SettingsService>? _log;
    private JsonObject _modules = new();
    /// <summary>
    /// Ustawienia domyślne z chwili, gdy pliku nie dało się odczytać (np. trzyma go inny program). Dopóki nie jest null, plik nie
    /// jest nadpisywany; po udanym odczycie nakładane są na niego tylko wartości zmienione od tego czasu.
    /// </summary>
    private JsonObject? _unreadDefaults;

    public SettingsService(IAppPaths paths, ILogger<SettingsService>? log = null)
    {
        _file = paths.SettingsFile;
        _log = log;
        for (int attempt = 0; ; attempt++)
        {
            if (TryLoad(out var general, out var modules)) { (Current, _modules) = (general, modules); return; }
            if (attempt == ReadAttempts) break;
            Thread.Sleep(ReadRetryDelay);
        }
        Current = new AppSettings();
        _unreadDefaults = ToJson(Current);
    }

    private const int ReadAttempts = 5;
    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(50);

    private static JsonObject ToJson(AppSettings settings) => (JsonObject)JsonSerializer.SerializeToNode(settings, Json)!;

    /// <summary>Wczytuje plik, którego nie udało się odczytać przy starcie, i nakłada na niego zmiany z tego czasu.</summary>
    private void LoadUnreadLocked()
    {
        if (_unreadDefaults is not { } defaults || !TryLoad(out var general, out var modules)) return;
        var merged = ToJson(general);
        foreach (var (key, value) in ToJson(Current))
            if (!JsonNode.DeepEquals(value, defaults[key])) merged[key] = value?.DeepClone();
        general = merged.Deserialize<AppSettings>(Json)!;
        general.Normalize();
        foreach (var (key, value) in _modules) modules[key] = value?.DeepClone();
        (Current, _modules, _unreadDefaults) = (general, modules, null);
    }

    public AppSettings Current { get; private set; }

    /// <summary>Ustawienia, których wartości nie dało się odczytać (zastąpione domyślnymi); "*" = cały plik.</summary>
    public IReadOnlyList<string> InvalidKeys { get; private set; } = Array.Empty<string>();

    public event EventHandler? Changed;

    public void Update(Action<AppSettings> change)
    {
        lock (_gate)
        {
            LoadUnreadLocked();
            change(Current);
            SaveLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public T GetModuleSettings<T>(string key) where T : class, new()
    {
        lock (_gate)
        {
            LoadUnreadLocked();
            if (_modules.TryGetPropertyValue(key, out var node) && node is not null)
            {
                try { return node.Deserialize<T>(Json) ?? new T(); }
                catch (JsonException ex) { _log?.LogWarning(ex, "Invalid module settings {Key}", key); }
            }
            return new T();
        }
    }

    public void SetModuleSettings<T>(string key, T value) where T : class, new()
    {
        lock (_gate)
        {
            LoadUnreadLocked();
            _modules[key] = JsonSerializer.SerializeToNode(value, Json);
            SaveLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>False tylko wtedy, gdy plik jest, ale nie da się go teraz odczytać. Uszkodzony plik daje ustawienia domyślne i kopię .invalid.</summary>
    private bool TryLoad(out AppSettings settings, out JsonObject moduleSettings)
    {
        (settings, moduleSettings) = (new AppSettings(), new JsonObject());
        try
        {
            if (File.Exists(_file))
            {
                var root = JsonNode.Parse(File.ReadAllText(_file)) as JsonObject;
                var general = ReadGeneral(root?["General"], out var invalid);
                general.Normalize();
                InvalidKeys = invalid;
                if (invalid.Count > 0) KeepInvalidCopy();
                var modules = root?["Modules"] as JsonObject ?? new JsonObject();
                root?.Remove("Modules");
                (settings, moduleSettings) = (general, (JsonObject)modules.DeepClone());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(ex, "Settings file cannot be read now");
            return false;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            _log?.LogWarning(ex, "Settings file is invalid – using defaults");
            InvalidKeys = new[] { "*" };
            KeepInvalidCopy();
        }
        return true;
    }

    private void KeepInvalidCopy()
    {
        try { File.Copy(_file, _file + ".invalid", overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Ustawienia ogólne; zła wartość odpada sama, reszta zostaje.</summary>
    private AppSettings ReadGeneral(JsonNode? node, out IReadOnlyList<string> invalid)
    {
        invalid = Array.Empty<string>();
        if (node is null) return new AppSettings();
        try { return node.Deserialize<AppSettings>(Json) ?? new AppSettings(); }
        catch (JsonException ex) when (node is JsonObject source)
        {
            _log?.LogWarning(ex, "Some settings are invalid");
            var valid = new JsonObject();
            var bad = new List<string>();
            foreach (var (key, value) in source)
            {
                try { new JsonObject { [key] = value?.DeepClone() }.Deserialize<AppSettings>(Json); valid[key] = value?.DeepClone(); }
                catch (JsonException) { bad.Add(key); }
            }
            invalid = bad;
            return valid.Deserialize<AppSettings>(Json) ?? new AppSettings();
        }
    }

    private void SaveLocked()
    {
        if (_unreadDefaults is not null) return; // plik ma prawdziwe ustawienia, których jeszcze nie znamy
        try
        {
            var root = new JsonObject
            {
                ["General"] = JsonSerializer.SerializeToNode(Current, Json),
                ["Modules"] = _modules.DeepClone(),
            };
            var dir = Path.GetDirectoryName(_file)!;
            Directory.CreateDirectory(dir);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(Json));
            if (File.Exists(_file)) File.Replace(tmp, _file, null, true);
            else File.Move(tmp, _file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.LogError(ex, "Cannot save settings");
        }
    }
}

/// <summary>Ostatnie pliki (lista w AppSettings.RecentFiles).</summary>
public sealed class RecentFilesService : IRecentFilesService
{
    private readonly ISettingsService _settings;

    public RecentFilesService(ISettingsService settings) => _settings = settings;

    public IReadOnlyList<string> Files => _settings.Current.RecentFiles.ToArray();

    public event EventHandler? Changed;

    public void Add(string path)
    {
        var full = Path.GetFullPath(path);
        _settings.Update(s =>
        {
            s.RecentFiles.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            s.RecentFiles.Insert(0, full);
            int max = Math.Clamp(s.MaxRecentFiles, AppSettings.MinRecentFiles, AppSettings.MaxRecentFilesLimit);
            if (s.RecentFiles.Count > max) s.RecentFiles.RemoveRange(max, s.RecentFiles.Count - max);
        });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { full = path; }
        _settings.Update(s => s.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase) || string.Equals(p, full, StringComparison.OrdinalIgnoreCase)));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _settings.Update(s => s.RecentFiles.Clear());
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Rejestr paneli bocznych.</summary>
public sealed class PanelRegistry : IPanelRegistry
{
    private readonly List<PanelDescriptor> _panels = new();
    private readonly object _gate = new();

    public IReadOnlyList<PanelDescriptor> Panels
    {
        get { lock (_gate) return _panels.OrderBy(p => p.Order).ToArray(); }
    }

    public event EventHandler? Changed;

    public void Register(PanelDescriptor panel)
    {
        lock (_gate)
        {
            if (_panels.Any(p => p.Id == panel.Id)) throw new InvalidOperationException($"Panel '{panel.Id}' already registered.");
            _panels.Add(panel);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
