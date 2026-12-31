using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Documents;

namespace ZetPDF.Core.Services;

/// <summary>
/// Autozapis: co ustawiony czas zapisuje zmienione dokumenty do folderu odzyskiwania (<see cref="RecoveryStore"/>), w tle.
/// Kopię usuwa po zapisie dokumentu (także Cofnij do wersji zapisanej), po zamknięciu i przy normalnym wyjściu. Metody
/// (poza samym zapisem na dysk) działają na wątku UI, jak <see cref="IDocumentManager"/>.
/// </summary>
public sealed class AutoSaveService
{
    public const int MinMinutes = 1, MaxMinutes = 120;

    private sealed class Tracked(string id)
    {
        public string Id { get; } = id;
        public long Version { get; set; } = long.MinValue;
        public string? Path { get; set; }
        public volatile bool Cancelled;
    }

    private readonly IDocumentManager _documents;
    private readonly ISettingsService _settings;
    private readonly ILogger<AutoSaveService> _log;
    private readonly Dictionary<IPdfDocumentSession, Tracked> _tracked = new();
    private readonly long _processStart = RecoveryStore.CurrentProcessStartUtcTicks();
    /// <summary>Kopie po awarii, z których odzyskano otwarte dokumenty – zostają, dopóki nie zastąpi ich nowa kopia lub zapis.</summary>
    private readonly Dictionary<IPdfDocumentSession, string> _recoveredFrom = new();
    private DispatcherTimer? _timer;
    private bool _started, _running;
    private int _stops;

    public AutoSaveService(IDocumentManager documents, IAppPaths paths, ISettingsService settings, ILogger<AutoSaveService> log)
    {
        _documents = documents;
        _settings = settings;
        _log = log;
        Store = new RecoveryStore(paths.RecoveryDirectory);
    }

    public RecoveryStore Store { get; }

    /// <summary>Czas ostatniej udanej kopii (czas lokalny); null, gdy w tej sesji programu żadnej jeszcze nie było.</summary>
    public DateTime? LastSuccess { get; private set; }

    /// <summary>Ostatnia próba zapisania kopii się nie powiodła. Wraca do false po udanym zapisie.</summary>
    public bool LastFailed { get; private set; }

    /// <summary>Zmiana <see cref="LastSuccess"/> lub <see cref="LastFailed"/> (wątek UI).</summary>
    public event EventHandler? StatusChanged;

    private void Report(bool success)
    {
        LastFailed = !success;
        if (success) LastSuccess = DateTime.Now;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Uruchamia śledzenie i zegar (wątek UI). Tryby diagnostyczne tego nie wołają.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _documents.DocumentOpened += OnDocumentOpened;
        _documents.DocumentClosed += OnDocumentClosed;
        foreach (var d in _documents.Documents) d.StateChanged += OnStateChanged;
        _settings.Changed += OnSettingsChanged;
        ApplySettings();
    }

    /// <summary>Zatrzymuje autozapis. deleteFiles = normalne wyjście (bez tego kopie zostają, np. przy zamykaniu Windows).</summary>
    public void Stop(bool deleteFiles)
    {
        if (_started)
        {
            _started = false;
            _documents.DocumentOpened -= OnDocumentOpened;
            _documents.DocumentClosed -= OnDocumentClosed;
            foreach (var d in _documents.Documents) d.StateChanged -= OnStateChanged;
            _settings.Changed -= OnSettingsChanged;
            _timer?.Stop();
            _timer = null;
        }
        _stops++; // trwający przebieg nie zacznie już kolejnego dokumentu
        if (!deleteFiles) return;
        foreach (var t in _tracked.Values) t.Cancelled = true;
        _tracked.Clear();
        foreach (var d in _recoveredFrom.Keys.ToArray()) ReleaseRecovered(d);
        Store.DeleteOwn();
    }

    /// <summary>
    /// Przejmuje kopię, z której odzyskano dokument, i od razu próbuje zapisać nową. Stara kopia znika dopiero wtedy, gdy nowa
    /// jest na dysku albo dokument zapisano lub zamknięto – autozapis może być wyłączony, zajęty albo się nie udać.
    /// </summary>
    public Task AdoptRecoveredAsync(IPdfDocumentSession session, string recoveryId)
    {
        _recoveredFrom[session] = recoveryId;
        return SaveNowAsync();
    }

    private void ReleaseRecovered(IPdfDocumentSession session)
    {
        if (_recoveredFrom.Remove(session, out var id)) Store.Delete(id);
    }

    /// <summary>Jeden przebieg autozapisu; zmienione dokumenty zapisywane kolejno w tle. Równoległy przebieg jest pomijany.</summary>
    public async Task SaveNowAsync(CancellationToken ct = default)
    {
        if (_running || !_settings.Current.AutoSaveEnabled) return;
        _running = true;
        int stops = _stops;
        try
        {
            foreach (var session in _documents.Documents.ToArray())
            {
                ct.ThrowIfCancellationRequested();
                if (_stops != stops) return;
                // Lista powstała przed zapisem poprzednich dokumentów: ten mógł zostać w tym czasie zamknięty, a jego zmiany odrzucone.
                if (!_documents.Documents.Contains(session)) continue;
                await SaveOneAsync(session, ct);
            }
        }
        finally
        {
            _running = false;
        }
    }

    /// <summary>Kopie wszystkich zmienionych dokumentów od razu i na wątku wywołującym – przy zamykaniu Windows nie ma na co czekać.</summary>
    public void SaveNowBlocking()
    {
        if (!_settings.Current.AutoSaveEnabled) return;
        foreach (var session in _documents.Documents.ToArray())
        {
            if (!session.IsModified || Prepare(session) is not { } job) continue;
            try
            {
                if (Store.Write(job.Info, job.Snapshot.GetSharedBytes(), () => !job.Tracked.Cancelled, CancellationToken.None))
                    Saved(session, job);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.LogWarning(ex, "Autosave failed for {Id}", job.Tracked.Id);
                Report(success: false);
            }
        }
    }

    private async Task SaveOneAsync(IPdfDocumentSession session, CancellationToken ct)
    {
        if (!session.IsModified)
        {
            Drop(session);
            return;
        }
        if (Prepare(session) is not { } job) return;
        try
        {
            bool written = await Task.Run(() => Store.Write(job.Info, job.Snapshot.GetSharedBytes(), () => !job.Tracked.Cancelled, ct), ct);
            if (written) Saved(session, job);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Bez okien: autozapis działa w tle, następny przebieg spróbuje ponownie (np. po zwolnieniu miejsca na dysku).
            _log.LogWarning(ex, "Autosave failed for {Id}", job.Tracked.Id);
            Report(success: false);
        }
    }

    private sealed record Job(Tracked Tracked, DocumentSnapshot Snapshot, RecoveryInfo Info, string? Path);

    private void Saved(IPdfDocumentSession session, Job job)
    {
        job.Tracked.Version = job.Snapshot.Version;
        job.Tracked.Path = job.Path;
        ReleaseRecovered(session);
        Report(success: true);
    }

    /// <summary>Opis kopii do zapisania; null, gdy ten stan dokumentu już jest zapisany.</summary>
    private Job? Prepare(IPdfDocumentSession session)
    {
        var snapshot = session.Current;
        if (!_tracked.TryGetValue(session, out var tracked))
        {
            tracked = new Tracked(RecoveryStore.NewId());
            _tracked[session] = tracked;
        }
        if (tracked.Version == snapshot.Version && tracked.Path == session.FilePath) return null;

        var source = (_documents as DocumentManager)?.GetRecoverySource(session) ?? default;
        var info = new RecoveryInfo
        {
            Id = tracked.Id,
            ProcessId = Environment.ProcessId,
            ProcessStartUtcTicks = _processStart,
            OriginalPath = session.FilePath,
            DisplayName = session.DisplayName,
            SavedUtc = DateTime.UtcNow,
            State = session.FilePath is null ? RecoveryDocumentState.NeverSaved : RecoveryDocumentState.Modified,
            IsProtected = snapshot.Encryption is not null,
            Permissions = session.Permissions,
            SourceLength = source.Length,
            SourceModifiedUtcTicks = source.ModifiedUtcTicks,
            SourceSigned = source.Signed,
        };
        return new Job(tracked, snapshot, info, session.FilePath);
    }

    private void Drop(IPdfDocumentSession session)
    {
        if (!_tracked.Remove(session, out var tracked)) return;
        tracked.Cancelled = true;
        Store.Delete(tracked.Id);
    }

    private void OnDocumentOpened(object? sender, IPdfDocumentSession d) => d.StateChanged += OnStateChanged;

    private void OnDocumentClosed(object? sender, IPdfDocumentSession d)
    {
        d.StateChanged -= OnStateChanged;
        Drop(d);
        ReleaseRecovered(d);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (sender is not IPdfDocumentSession { IsModified: false } d) return;
        Drop(d);
        ReleaseRecovered(d);
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => ApplySettings();

    private void ApplySettings()
    {
        var s = _settings.Current;
        if (!s.AutoSaveEnabled)
        {
            _timer?.Stop();
            _timer = null;
            foreach (var d in _tracked.Keys.ToArray()) Drop(d);
            return;
        }
        var interval = TimeSpan.FromMinutes(Math.Clamp(s.AutoSaveMinutes, MinMinutes, MaxMinutes));
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            _timer.Tick += OnTick;
            _timer.Start();
        }
        else if (_timer.Interval != interval) _timer.Interval = interval;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        try { await SaveNowAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log.LogWarning(ex, "Autosave pass failed"); }
    }
}
