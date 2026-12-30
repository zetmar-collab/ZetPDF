using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;
using ZetPDF.Editing.Indexing;

namespace ZetPDF.Editing.Ui.Indexing;

public enum SearchScope { CurrentDocument, OpenDocuments, FolderIndex }

/// <summary>
/// Indeks pełnotekstowy folderu i wyszukiwanie zaawansowane (Index.BuildFolder, Index.Search): budowanie indeksu w tle,
/// wyszukiwanie w bieżącym/otwartych dokumentach lub w indeksie, przejście do trafienia z podświetleniem.
/// </summary>
internal sealed class IndexController
{
    private readonly EditingContext _ctx;
    private readonly Dictionary<string, IPdfDocumentSession> _sessionSources = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<IDocumentView, SearchHighlightOverlay> _overlays = new();
    public const string PanelId = "Panel.AdvancedSearch";
    private AdvancedSearchPanel? _window;
    private string? _pendingQuery;

    public IndexController(EditingContext ctx, FullTextIndex index)
    {
        _ctx = ctx;
        Index = index;
    }

    public FullTextIndex Index { get; }
    /// <summary>Ile wyszukiwanie czeka na odświeżenie, zanim pokaże wyniki z dotychczasowego indeksu.</summary>
    internal TimeSpan RefreshWait { get; init; } = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, (Task Task, long Started)> _refreshes = new(StringComparer.OrdinalIgnoreCase);

    public bool IsRefreshing(string folder) => _refreshes.TryGetValue(folder, out var r) && !r.Task.IsCompleted;

    /// <summary>Nowe, zmienione i usunięte pliki trafiają do indeksu przed wyszukiwaniem; duży zaległy zestaw dokańcza się w tle.</summary>
    private async Task RefreshAsync(string folder, CancellationToken ct)
    {
        if (!_refreshes.TryGetValue(folder, out var refresh) || (refresh.Task.IsCompleted && Environment.TickCount64 - refresh.Started > RefreshInterval.TotalMilliseconds))
        {
            async Task Run()
            {
                try { await Index.RefreshAsync(folder, ct: _ctx.Background.Token); }
                catch (OperationCanceledException) { } // zamykanie programu
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { } // zostaje dotychczasowy indeks
            }
            _refreshes[folder] = refresh = (_ctx.Background.Track(Run()), Environment.TickCount64);
        }
        await Task.WhenAny(refresh.Task, Task.Delay(RefreshWait, ct));
        ct.ThrowIfCancellationRequested();
    }
    private ILocalizationService L => _ctx.Loc;

    public void Register(ICommandRegistry? registry, IPanelRegistry? panels)
    {
        panels?.Register(new PanelDescriptor(PanelId, "Edit.Search.Title", "", 70, _ =>
        {
            _window = new AdvancedSearchPanel(_ctx.Loc, this);
            _window.FocusQuery(_pendingQuery);
            return _window;
        }));
        if (registry is null) return;
        registry.Register(CommandIds.Index.BuildFolder, new AsyncCommand(() => BuildFolderAsync(), _ctx));
        registry.Register(CommandIds.Index.Search, new AsyncCommand(() => { ShowSearch(); return Task.CompletedTask; }, _ctx));
        registry.Register(CommandIds.Index.Manage, new AsyncCommand(() => { ManageIndexes(); return Task.CompletedTask; }, _ctx));
        _ = _ctx.Background.Run(_ => { Index.ProtectLegacyFiles(); return Task.CompletedTask; });
    }

    // ------------------------------------------------------------------ budowanie

    /// <summary>Wybór folderu, opcja podfolderów, budowa/aktualizacja indeksu w oknie postępu. Zwraca indeks albo null.</summary>
    public async Task<FolderIndex?> BuildFolderAsync(string? folder = null)
    {
        folder ??= _ctx.Dialogs?.SelectFolder(L["Edit.Index.ChooseFolder"], _ctx.Documents.ActiveDocument?.FilePath is { } p ? Path.GetDirectoryName(p) : null);
        if (folder is null) return null;
        var answer = _ctx.Dialogs?.AskYesNoCancel(L.Format("Edit.Index.Recursive", folder) + "\n\n" + L["Edit.Index.Privacy"], L["Edit.Index.Title"]) ?? YesNoCancel.Yes;
        if (answer == YesNoCancel.Cancel) return null;
        return await BuildCoreAsync(folder, answer == YesNoCancel.Yes);
    }

    private async Task<FolderIndex?> BuildCoreAsync(string folder, bool recursive)
    {
        IndexBuildResult? result = null;
        if (!await _ctx.RunAsync("Edit.Index.Progress", async (pr, ct) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _ctx.Background.Token);
            result = await Index.BuildAsync(folder, recursive, pr, linked.Token);
        }) || result is null)
        {
            _ctx.Status(L["Edit.Index.Cancelled"]);
            return null;
        }
        var text = L.Format("Edit.Index.Done", result.Index.Files.Count, result.Indexed, result.Reused, result.Removed);
        if (result.Encrypted.Count > 0) text += "\n\n" + L.Format("Edit.Index.SkippedEncrypted", result.Encrypted.Count, string.Join(", ", result.Encrypted.Take(10)));
        if (result.Failed.Count > 0) text += "\n\n" + L.Format("Edit.Index.SkippedFailed", result.Failed.Count, string.Join(", ", result.Failed.Take(10)));
        _ctx.Dialogs?.ShowMessage(text, L["Edit.Index.Title"]);
        _window?.RefreshIndexes(result.Index.Root);
        return result.Index;
    }

    // ------------------------------------------------------------------ zarządzanie

    /// <summary>Okno zarządzania indeksami (Index.Manage).</summary>
    public void ManageIndexes()
    {
        _ctx.Dialogs?.ShowDialog(new IndexManageWindow(L, this));
        _window?.RefreshIndexes(null);
    }

    public Task<IReadOnlyList<IndexEntry>> ListEntriesAsync() => Task.Run(Index.ListEntries);

    public bool ConfirmDelete(string text) => _ctx.Dialogs?.Confirm(text, L["Edit.Index.Manage.Title"]) ?? true;

    /// <summary>Usuwa wpis lub (null) wszystkie indeksy. Zwraca, czy się udało; błąd pokazuje użytkownikowi.</summary>
    public async Task<bool> DeleteAsync(IndexEntry? entry)
    {
        try
        {
            await Task.Run(() => { if (entry is null) Index.DeleteAll(); else Index.DeleteEntry(entry); });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ctx.Dialogs?.ShowError(ex);
            return false;
        }
    }

    /// <summary>Aktualizacja przyrostowa wskazanego indeksu; folder, którego już nie ma, daje komunikat zamiast błędu.</summary>
    public async Task UpdateAsync(IndexEntry entry)
    {
        if (entry.Root is null) return;
        if (!Directory.Exists(entry.Root))
        {
            _ctx.Dialogs?.ShowMessage(L.Format("Edit.Index.Manage.FolderMissing", entry.Root), L["Edit.Index.Manage.Title"], MessageSeverity.Warning);
            return;
        }
        try { await BuildCoreAsync(entry.Root, entry.Recursive); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ctx.Dialogs?.ShowError(ex); }
    }

    // ------------------------------------------------------------------ wyszukiwanie

    public void ShowSearch()
    {
        var initial = _ctx.View?.TextSelection?.Text?.Trim();
        _pendingQuery = string.IsNullOrEmpty(initial) || initial.Length > 200 ? null : initial;
        _ctx.Shell?.ShowPanel(PanelId);
        _window?.FocusQuery(_pendingQuery);
    }

    public bool HasActiveDocument => _ctx.Documents.ActiveDocument is not null;
    public int OpenDocumentCount => _ctx.Documents.Documents.Count;

    public async Task<(IReadOnlyList<FullTextHit> Hits, int Skipped)> SearchAsync(SearchScope scope, string? folder, string query, TextSearchOptionsEx options, CancellationToken ct)
    {
        if (scope == SearchScope.FolderIndex)
        {
            if (folder is null) return (Array.Empty<FullTextHit>(), 0);
            await RefreshAsync(folder, ct);
            return await Task.Run(() =>
            {
                var index = Index.Load(folder) ?? throw new FileNotFoundException(L.Format("Edit.Index.Missing", folder));
                int skipped = index.Files.Count(f => f.Status != IndexedFileStatus.Ok);
                return (FullTextIndex.Search(index, query, options, ct), skipped);
            }, ct);
        }
        var sessions = scope == SearchScope.CurrentDocument
            ? (_ctx.Documents.ActiveDocument is { } a ? new[] { a } : Array.Empty<IPdfDocumentSession>())
            : _ctx.Documents.Documents.ToArray();
        var hits = new List<FullTextHit>();
        int failed = 0;
        _sessionSources.Clear();
        foreach (var s in sessions)
        {
            ct.ThrowIfCancellationRequested();
            var key = SourceKey(s);
            _sessionSources[key] = s;
            if (!s.Can(DocumentPermissions.CopyContent)) { failed++; continue; }
            var bytes = s.Current.GetSharedBytes();
            try
            {
                var pages = await Task.Run(() => FullTextIndex.ExtractPages(bytes), ct);
                FullTextIndex.SearchPages(key, s.DisplayName, pages, query, options, hits);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { failed++; }
            if (hits.Count >= options.MaxHits) break;
        }
        return (hits, failed);
    }

    private static string SourceKey(IPdfDocumentSession s) => s.FilePath ?? s.DisplayName + "#" + RuntimeHelpers.GetHashCode(s).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Otwiera plik/dokument trafienia na stronie i podświetla trafienie (nakładka nad stroną).</summary>
    public async Task NavigateAsync(FullTextHit hit, string query, TextSearchOptionsEx options)
    {
        var session = _sessionSources.TryGetValue(hit.Source, out var known) && _ctx.Documents.Documents.Contains(known)
            ? known
            : _ctx.Documents.Documents.FirstOrDefault(d => d.FilePath is { } p && string.Equals(Path.GetFullPath(p), Path.GetFullPath(hit.Source), StringComparison.OrdinalIgnoreCase));
        if (session is null)
        {
            if (!File.Exists(hit.Source)) { _ctx.Message("Edit.Index.FileMissing", hit.Source); return; }
            session = await _ctx.Documents.OpenAsync(hit.Source);
            if (session is null) return;
        }
        _ctx.Documents.ActiveDocument = session;
        var view = await WaitForViewAsync(session);
        if (view is null) return;
        int page = Math.Clamp(hit.PageIndex, 0, view.PageCount - 1);
        view.GoToPage(page);
        var text = await view.GetPageTextAsync(page);
        var rects = HitRects(text, query, options, hit.OccurrenceOnPage);
        var overlay = Overlay(view);
        overlay.Set(page, rects);
        if (rects.Count > 0) view.ScrollIntoView(page, rects[0]);
        view.InvalidateOverlays();
        _ctx.Status(L.Format("Edit.Index.HitStatus", hit.DisplayName, page + 1));
    }

    /// <summary>Prostokąty (wiersze) n-tego wystąpienia frazy w tekście strony z PDFium; gdy brak – pierwszego.</summary>
    internal static IReadOnlyList<PdfRect> HitRects(PageText text, string query, TextSearchOptionsEx options, int occurrence)
    {
        var spans = FullTextIndex.FindSpans(text.Text, query, options);
        if (spans.Count == 0) return Array.Empty<PdfRect>();
        var (start, len) = spans[Math.Clamp(occurrence, 0, spans.Count - 1)];
        var result = new List<PdfRect>();
        PdfRect? cur = null;
        for (int i = start; i < Math.Min(text.Chars.Count, start + len); i++)
        {
            var b = text.Chars[i].Box;
            if (b.IsEmpty) continue;
            if (cur is { } c && Math.Abs(c.Bottom - b.Bottom) < Math.Max(2, b.Height * 0.5)) cur = c.Union(b);
            else { if (cur is { } done) result.Add(done); cur = b; }
        }
        if (cur is { } last) result.Add(last);
        return result;
    }

    private SearchHighlightOverlay Overlay(IDocumentView view)
    {
        if (_overlays.TryGetValue(view, out var o)) return o;
        o = new SearchHighlightOverlay();
        _overlays.Add(view, o);
        view.AddOverlay(o);
        view.Session.Changed += (_, _) => { o.Set(-1, Array.Empty<PdfRect>()); view.InvalidateOverlays(); };
        return o;
    }

    private async Task<IDocumentView?> WaitForViewAsync(IPdfDocumentSession session)
    {
        for (int i = 0; i < 200; i++)
        {
            if (_ctx.Viewer?.GetView(session) is { PageCount: > 0 } v) return v;
            await Task.Delay(50);
        }
        return null;
    }

    public Task ExportCsvAsync(IReadOnlyList<FullTextHit> hits)
    {
        var path = _ctx.Dialogs?.SaveFile(L["Edit.Search.ExportTitle"], new[] { new FileFilter(L["Edit.Filter.Csv"], "*.csv") }, L["Edit.Search.ExportFileName"] + ".csv");
        if (path is null) return Task.CompletedTask;
        var headers = new[] { L["Edit.Search.Column.File"], L["Edit.Search.Column.Path"], L["Edit.Search.Column.Page"], L["Edit.Search.Column.Context"] };
        var csv = FullTextIndex.ToCsv(hits, headers, L.CurrentCulture.TextInfo.ListSeparator);
        var bytes = new System.Text.UTF8Encoding(true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray();
        _ctx.Status(L.Format("Edit.Convert.Saved", path));
        return _ctx.Files is { } files ? files.WriteAllBytesSafeAsync(path, bytes) : ZetPDF.Core.Services.SafeFile.WriteAsync(path, bytes);
    }

    public void ShowError(Exception ex) => _ctx.Dialogs?.ShowError(ex);

    /// <summary>Polecenie asynchroniczne niezależne od dokumentu.</summary>
    private sealed class AsyncCommand : ICommand
    {
        private readonly Func<Task> _run;
        private readonly EditingContext _ctx;
        private bool _busy;

        public AsyncCommand(Func<Task> run, EditingContext ctx) { _run = run; _ctx = ctx; }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => !_busy;

        public async void Execute(object? parameter)
        {
            if (_busy || _ctx.Background.IsStopping) return;
            _busy = true;
            try { await _ctx.Background.Track(_run()); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _ctx.Dialogs?.ShowError(ex); }
            finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
        }
    }
}

/// <summary>Podświetlenie trafienia wyszukiwania zaawansowanego (pędzel motywu „bieżące trafienie”).</summary>
internal sealed class SearchHighlightOverlay : IPageOverlay
{
    private int _page = -1;
    private IReadOnlyList<PdfRect> _rects = Array.Empty<PdfRect>();

    public int ZIndex => 950;
    public bool IsVisible => _page >= 0 && _rects.Count > 0;
    public int Page => _page;
    public IReadOnlyList<PdfRect> Rects => _rects;

    public void Set(int page, IReadOnlyList<PdfRect> rects)
    {
        _page = page;
        _rects = rects;
    }

    public void Render(DrawingContext dc, int pageIndex, PageTransform transform)
    {
        if (pageIndex != _page) return;
        var app = Application.Current;
        var fill = app?.TryFindResource(ThemeKeys.ViewerSearchHitCurrent) as Brush;
        var outline = app?.TryFindResource(ThemeKeys.ViewerOverlayOutline) as Brush;
        if (fill is null && outline is null) return;
        var pen = outline is null ? null : new Pen(outline, 1);
        foreach (var r in _rects) dc.DrawRectangle(fill, pen, transform.ToView(r.Inflate(1)));
    }
}
