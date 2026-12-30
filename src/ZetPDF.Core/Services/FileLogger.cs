using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace ZetPDF.Core.Services;

/// <summary>
/// Dziennik do pliku lokalnego %LOCALAPPDATA%\ZetPDF\logs\zetpdf-yyyyMMdd.log. Nic nie jest wysyłane w sieć.
/// Zapis synchroniczny pod blokadą (mały ruch); pliki starsze niż 14 dni usuwane przy starcie.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly LogLevel _minLevel;
    private readonly object _gate = new();
    private readonly LogPrivacy _privacy = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();

    public FileLoggerProvider(string directory, LogLevel minLevel = LogLevel.Information)
    {
        _directory = directory;
        _minLevel = minLevel;
        try
        {
            Directory.CreateDirectory(directory);
            foreach (var f in Directory.EnumerateFiles(directory, "zetpdf-*.log"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-14)) File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Tryb diagnostyczny: pełne ścieżki i nazwy plików w dzienniku. Domyślnie tylko identyfikatory dokumentów.</summary>
    public bool IncludePaths { get; set; }

    public string CurrentFile => Path.Combine(_directory, $"zetpdf-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, n => new FileLogger(this, n));

    public void Dispose() { }

    private void Write(string category, LogLevel level, string message, Exception? ex, IEnumerable<string>? names)
    {
        var sb = new StringBuilder();
        sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
          .Append(level.ToString().ToUpperInvariant()[..4]).Append(' ')
          .Append('[').Append(Environment.CurrentManagedThreadId).Append("] ")
          .Append(category).Append(": ").Append(message);
        if (ex is not null) sb.AppendLine().Append(ex);
        var entry = (IncludePaths ? sb.ToString() : _privacy.Clean(sb.ToString(), names)) + Environment.NewLine;
        lock (_gate)
        {
            try { File.AppendAllText(CurrentFile, entry, Encoding.UTF8); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class FileLogger : ILogger
    {
        private readonly FileLoggerProvider _owner;
        private readonly string _category;

        public FileLogger(FileLoggerProvider owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        /// <summary>Pola komunikatu z nazwą lub ścieżką dokumentu; także pola wyjątku, bo jego tekst zawiera samą nazwę.</summary>
        private static List<string> FileNames<TState>(TState state, Exception? exception)
        {
            var names = new List<string>();
            if (state is IEnumerable<KeyValuePair<string, object?>> fields)
                foreach (var f in fields)
                    if (f.Key is "Path" or "File" or "Name" or "Context" && f.Value is string s && !string.IsNullOrWhiteSpace(s)) Add(s);
            for (var e = exception; e is not null; e = e.InnerException)
                if (e is FileNotFoundException { FileName: { Length: > 0 } missing }) Add(missing);
            return names;

            void Add(string value)
            {
                names.Add(value);
                try { if (Path.GetFileName(value) is { Length: > 0 } name && Path.HasExtension(name)) names.Add(name); }
                catch (ArgumentException) { }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= _owner._minLevel && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            _owner.Write(_category, logLevel, formatter(state, exception), exception, _owner.IncludePaths ? null : FileNames(state, exception));
        }
    }
}
