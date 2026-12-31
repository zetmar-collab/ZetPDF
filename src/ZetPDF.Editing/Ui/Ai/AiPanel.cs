using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Theming;
using ZetPDF.Editing.Ai;
using ZetPDF.Editing.Indexing;

namespace ZetPDF.Editing.Ui.Ai;

/// <summary>
/// Panel asystenta. Łączy się z Ollamą dopiero po kliknięciu użytkownika; samo otwarcie panelu niczego nie wysyła. Odpowiedź jest zwykłym
/// tekstem, a przyciski stron prowadzą do dokumentu, którego dotyczyła, także po zmianie karty.
/// </summary>
internal sealed class AiPanel : UserControl, IPanelOpenAware
{
    public const string PanelId = "Panel.Ai";
    private static readonly string[] Languages = { "pl", "en", "de", "fr", "es", "it", "uk", "cs" };

    private readonly EditingContext _ctx;
    private readonly ILocalizationService _loc;
    private readonly AiService _ai;
    private readonly ConditionalWeakTable<IPdfDocumentSession, Tuple<long, DocumentPassages>> _passages = new();
    private readonly ComboBox _model = new() { Margin = new Thickness(0, 3, 0, 3) }, _language = new() { Margin = new Thickness(0, 3, 0, 3) };
    private readonly TextBox _address, _question, _output;
    private readonly CheckBox _remote;
    private readonly TextBlock _status, _warning;
    private readonly WrapPanel _actions = new(), _pages = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _names = new();
    private readonly Button _ask, _stop, _copy;
    private CancellationTokenSource? _run;

    private bool _setupOffered;

    internal Func<bool> IsOllamaInstalled { get; init; } = OllamaInstall.IsInstalled;
    internal Action<string> OpenPage { get; init; } = page => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true })?.Dispose();

    /// <summary>Bez Ollamy asystent nie zadziała: raz na uruchomienie programu proponujemy otwarcie strony z instalatorem.</summary>
    public void OnOpenedByUser()
    {
        if (_setupOffered || _ctx.Dialogs is not { } dialogs) return;
        // własny serwer pod innym adresem: Ollama na tym komputerze nie jest potrzebna
        var s = Settings;
        if (s.AllowRemote && Uri.TryCreate(s.Address.Trim(), UriKind.Absolute, out var server) && !OllamaClient.IsLocal(server)) return;
        if (IsOllamaInstalled()) return;
        _setupOffered = true;
        if (!dialogs.Confirm(_loc["Edit.Ai.Setup.Offer"], _loc["Edit.Ai.Title"], MessageSeverity.Info)) return;
        try
        {
            OpenPage(OllamaInstall.DownloadPage);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            dialogs.ShowError(ex);
        }
    }

    public AiPanel(EditingContext ctx, AiService ai)
    {
        _ctx = ctx;
        _loc = ctx.Loc;
        _ai = ai;
        this.Themed(BackgroundProperty, ThemeKeys.Surface).Themed(ForegroundProperty, ThemeKeys.TextPrimary);
        var s = Settings;

        _address = Ui.Box(s.Address);
        _remote = Ui.Check(_loc, "Edit.Ai.AllowRemote", s.AllowRemote);
        _warning = Ui.Label(_loc, "Edit.Ai.RemoteWarning");
        _warning.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.StatusWarning);
        _address.LostKeyboardFocus += (_, _) => Save();
        _remote.Click += (_, _) => Save();
        var connection = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        connection.Children.Add(Ui.Label(_loc, "Edit.Ai.Address"));
        connection.Children.Add(_address);
        connection.Children.Add(_remote);
        var expander = new Expander { Content = connection, Margin = new Thickness(0, 4, 0, 4) }.Loc(HeaderedContentControl.HeaderProperty, _loc, "Edit.Ai.Connection");
        expander.Themed(ForegroundProperty, ThemeKeys.TextPrimary);

        if (s.Model.Length > 0) { _model.Items.Add(s.Model); _model.SelectedIndex = 0; }
        _model.SelectionChanged += (_, _) => { if (_model.SelectedItem is string) Save(); };
        var refresh = Ui.Button(_loc, "Edit.Ai.LoadModels", async (_, _) => await RunAsync(LoadModelsAsync));
        var modelRow = new DockPanel();
        DockPanel.SetDock(refresh, Dock.Right);
        modelRow.Children.Add(refresh);
        modelRow.Children.Add(_model);

        foreach (var code in Languages)
        {
            var item = new ComboBoxItem { Tag = code }.Loc(ContentControl.ContentProperty, _loc, "Edit.Ai.Language." + code);
            _language.Items.Add(item);
            if (code == s.TargetLanguage) _language.SelectedItem = item;
        }
        if (_language.SelectedItem is null) _language.SelectedIndex = 0;
        _language.SelectionChanged += (_, _) => Save();

        AddAction("Edit.Ai.Summarize", SummarizeAsync);
        AddAction("Edit.Ai.Invoice", InvoiceAsync);
        AddAction("Edit.Ai.InvoiceBatch", InvoiceBatchAsync);
        AddAction("Edit.Ai.Names", NamesAsync);
        AddAction("Edit.Ai.Translate", TranslateAsync);

        _question = Ui.Box(multiline: true);
        _question.MaxHeight = 120;
        _question.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || !_ask!.IsEnabled) return;
            e.Handled = true;
            await RunAsync(AskAsync);
        };
        _ask = Ui.Button(_loc, "Edit.Ai.Ask", async (_, _) => await RunAsync(AskAsync));
        _stop = Ui.Button(_loc, "Edit.Ai.Stop", (_, _) => _run?.Cancel());
        _stop.IsEnabled = false;
        _copy = Ui.Button(_loc, "Edit.Ai.Copy", (_, _) => Copy(_output!.Text));
        var askRow = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var b in new[] { _ask, _stop, _copy }) askRow.Children.Add(b);

        _output = Ui.Box(multiline: true);
        _output.IsReadOnly = true;
        _status = Ui.Text(string.Empty, secondary: true);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        foreach (var (control, key) in new (FrameworkElement, string)[] { (_address, "Edit.Ai.Address"), (_model, "Edit.Ai.Model"), (_language, "Edit.Ai.Language"), (_question, "Edit.Ai.Question"), (_output, "Edit.Ai.Answer") })
            AutomationProperties.SetName(control, _loc[key]);

        var top = new StackPanel();
        top.Children.Add(Ui.Label(_loc, "Edit.Ai.Intro", secondary: true));
        top.Children.Add(_warning);
        top.Children.Add(Ui.Label(_loc, "Edit.Ai.Model"));
        top.Children.Add(modelRow);
        top.Children.Add(expander);
        top.Children.Add(_actions);
        top.Children.Add(Ui.Label(_loc, "Edit.Ai.Language"));
        top.Children.Add(_language);
        top.Children.Add(Ui.Label(_loc, "Edit.Ai.Question"));
        top.Children.Add(_question);
        top.Children.Add(askRow);
        top.Children.Add(_status); // nad odpowiedzią: w niskim oknie dół panelu jest poza ekranem
        var bottom = new StackPanel();
        bottom.Children.Add(_names);
        bottom.Children.Add(_pages);
        bottom.Children.Add(Ui.Label(_loc, "Edit.Ai.Disclaimer", secondary: true));
        var root = new DockPanel { Margin = new Thickness(8), LastChildFill = true };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_output);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _output.MinHeight = 160;
        UpdateWarning();
    }

    internal string Output => _output.Text;
    internal string Status => _status.Text;
    internal IReadOnlyList<int> PageLinks => _pages.Children.OfType<Button>().Select(b => (int)b.Tag).ToList();
    internal TextBox Question => _question;
    internal IReadOnlyList<Button> Actions => _actions.Children.OfType<Button>().ToList();

    private AiSettings Settings => _ctx.SettingsService?.GetModuleSettings<AiSettings>(AiSettings.Key) ?? new AiSettings();

    private string InterfaceLanguage => _loc.CurrentCulture.TwoLetterISOLanguageName;

    private void Save()
    {
        var s = Settings;
        s.Address = _address.Text.Trim().Length == 0 ? AiSettings.DefaultAddress : _address.Text.Trim();
        s.AllowRemote = _remote.IsChecked == true;
        s.Model = _model.SelectedItem as string ?? s.Model;
        s.TargetLanguage = Ui.Selected<string>(_language) ?? s.TargetLanguage;
        _ctx.SettingsService?.SetModuleSettings(AiSettings.Key, s);
        UpdateWarning();
    }

    private void UpdateWarning() =>
        _warning.Visibility = _remote.IsChecked == true && !(Uri.TryCreate(_address.Text.Trim(), UriKind.Absolute, out var uri) && OllamaClient.IsLocal(uri)) ? Visibility.Visible : Visibility.Collapsed;

    private void AddAction(string key, Func<CancellationToken, Task> run)
    {
        var b = Ui.Button(_loc, key, async (_, _) => await RunAsync(run));
        b.Margin = new Thickness(0, 4, 6, 0);
        _actions.Children.Add(b);
    }

    internal async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (_run is not null) return;
        Save();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ctx.Background.Token);
        _run = cts;
        SetBusy(true);
        _status.Text = _loc["Edit.Ai.Working"];
        try
        {
            await work(cts.Token);
        }
        catch (OperationCanceledException) { _status.Text = _loc["Edit.Ai.Stopped"]; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _status.Text = _loc.Describe(ex); }
        finally
        {
            _run = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _actions.IsEnabled = _ask.IsEnabled = !busy;
        _stop.IsEnabled = busy;
    }

    private async Task LoadModelsAsync(CancellationToken ct)
    {
        var models = await _ai.GetModelsAsync(Settings, ct);
        var current = Settings.Model;
        _model.Items.Clear();
        foreach (var m in models) _model.Items.Add(m);
        _model.SelectedItem = models.Contains(current) ? current : models.FirstOrDefault();
        _status.Text = models.Count == 0 ? _loc["Edit.Ai.NoModels"] : _loc.Format("Edit.Ai.Models", models.Count);
    }

    /// <summary>Brak wybranego modelu: jednorazowe pobranie listy zamiast błędu.</summary>
    private async Task<AiSettings> ReadyAsync(CancellationToken ct)
    {
        if (Settings.Model.Length == 0) await LoadModelsAsync(ct);
        _status.Text = _loc["Edit.Ai.Working"];
        return Settings;
    }

    private async Task<(IPdfDocumentSession Session, DocumentPassages Passages)> DocumentAsync(CancellationToken ct)
    {
        var session = _ctx.Documents.ActiveDocument ?? throw new InvalidOperationException("No document.").WithMessageKey("Edit.Ai.Error.NoDocument");
        if (!session.Can(DocumentPermissions.CopyContent)) throw new DocumentPermissionException(DocumentPermissions.CopyContent);
        long version = session.Current.Version;
        if (_passages.TryGetValue(session, out var cached) && cached.Item1 == version) return (session, cached.Item2);
        var pdf = session.Current.GetSharedBytes();
        var passages = await Task.Run(() => new DocumentPassages(FullTextIndex.ExtractPages(pdf)), ct);
        _passages.AddOrUpdate(session, Tuple.Create(version, passages));
        return (session, passages);
    }

    private void Clear()
    {
        _output.Clear();
        _pages.Children.Clear();
        _names.Children.Clear();
    }

    /// <summary>Fragmenty odpowiedzi przychodzą z wątku sieci; spóźnione po zatrzymaniu są pomijane.</summary>
    private Action<string> Live(CancellationToken ct) => text => Dispatcher.BeginInvoke(() =>
    {
        if (ct.IsCancellationRequested || _run is null) return;
        _output.Text = text;
        _output.ScrollToEnd();
    });

    private void Show(AiAnswer answer, IPdfDocumentSession session)
    {
        _output.Text = answer.Text;
        foreach (int page in answer.Pages) AddPage(session, page);
        _status.Text = _loc[answer.Pages.Count > 0 ? "Edit.Ai.Done" : "Edit.Ai.DoneNoPages"];
    }

    private void AddPage(IPdfDocumentSession session, int page)
    {
        var b = new Button { Content = _loc.Format("Edit.Ai.Page", page), Tag = page, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(8, 2, 8, 2) };
        AutomationProperties.SetName(b, _loc.Format("Edit.Ai.GoToPage", page));
        b.Click += (_, _) =>
        {
            if (!_ctx.Documents.Documents.Contains(session)) { _status.Text = _loc["Edit.Ai.DocumentClosed"]; return; }
            _ctx.Documents.ActiveDocument = session;
            if (_ctx.Viewer?.GetView(session) is { } view && page <= view.PageCount) view.GoToPage(page - 1);
        };
        _pages.Children.Add(b);
    }

    internal async Task SummarizeAsync(CancellationToken ct)
    {
        var (session, doc) = await DocumentAsync(ct);
        var s = await ReadyAsync(ct);
        Clear();
        var progress = new Progress<(int Done, int Total)>(p => { if (_run is not null && p.Total > 1) _status.Text = _loc.Format("Edit.Ai.Part", Math.Min(p.Done + 1, p.Total), p.Total); });
        Show(await _ai.SummarizeAsync(s, doc, InterfaceLanguage, Live(ct), progress, ct), session);
    }

    internal async Task AskAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_question.Text)) { _status.Text = _loc["Edit.Ai.EmptyQuestion"]; _question.Focus(); return; }
        var (session, doc) = await DocumentAsync(ct);
        var s = await ReadyAsync(ct);
        Clear();
        Show(await _ai.AskAsync(s, doc, _question.Text, InterfaceLanguage, Live(ct), ct), session);
    }

    internal async Task InvoiceAsync(CancellationToken ct)
    {
        var (session, doc) = await DocumentAsync(ct);
        var s = await ReadyAsync(ct);
        Clear();
        var fields = await _ai.ReadInvoiceAsync(s, doc, ct);
        var sb = new StringBuilder();
        foreach (var f in fields) sb.Append(_loc["Edit.Ai.Invoice." + f.Key]).Append(": ").Append(f.Value).AppendLine(f.Found ? string.Empty : " " + _loc["Edit.Ai.Unverified"]);
        _output.Text = sb.ToString();
        foreach (int page in fields.Select(f => f.Page).OfType<int>().Distinct().Order()) AddPage(session, page);
        _status.Text = _loc[fields.Count == 0 ? "Edit.Ai.InvoiceEmpty" : fields.Any(f => !f.Found) ? "Edit.Ai.InvoiceCheck" : "Edit.Ai.InvoiceDone"];
    }

    /// <summary>Faktury z wybranych plików do jednej tabeli XLSX/CSV.</summary>
    private async Task InvoiceBatchAsync(CancellationToken ct)
    {
        if (_ctx.Dialogs is not { } dialogs) return;
        var files = dialogs.OpenFiles(_loc["Edit.Ai.Batch.Choose"], new[] { FileFilter.Pdf(_loc) }, multiselect: true);
        if (files is null || files.Count == 0) { _status.Text = string.Empty; return; }
        var target = dialogs.SaveFile(_loc["Edit.Ai.Batch.Save"],
            new[] { new FileFilter(_loc["Edit.Filter.Excel"], "*.xlsx"), new FileFilter("CSV", "*.csv") }, _loc["Edit.Ai.Batch.FileName"] + ".xlsx");
        if (target is null) { _status.Text = string.Empty; return; }
        var s = await ReadyAsync(ct);
        Clear();
        var progress = new Progress<(int Done, int Total)>(p => { if (_run is not null && p.Done < p.Total) _status.Text = _loc.Format("Edit.Ai.Batch.Progress", p.Done + 1, p.Total); });
        var (rows, cancelled) = await InvoiceBatch.ReadAsync(_ai, s, files, _loc, progress, ct);
        if (rows.Count == 0) { _status.Text = _loc["Edit.Ai.Stopped"]; return; }
        var labels = new InvoiceTableLabels(_loc["Edit.Ai.Batch.Column.File"], k => _loc["Edit.Ai.Invoice." + k], _loc["Edit.Ai.Batch.Column.Check"],
            _loc["Edit.Ai.Batch.Column.Pages"], _loc["Edit.Ai.Batch.Column.Error"], _loc["Edit.Ai.Batch.FileName"]);
        await InvoiceBatch.WriteAsync(rows, target, labels, CancellationToken.None); // po zatrzymaniu zapisujemy to, co już odczytane
        _output.Text = string.Join(Environment.NewLine, rows.Select(r => r.File + " – " + (r.Error ?? _loc.Format("Edit.Ai.Batch.Fields", r.Fields.Count, r.Fields.Count(f => !f.Found)))));
        _status.Text = _loc.Format(cancelled ? "Edit.Ai.Batch.Stopped" : "Edit.Ai.Batch.Done", rows.Count, files.Count, target);
    }

    internal async Task NamesAsync(CancellationToken ct)
    {
        var (_, doc) = await DocumentAsync(ct);
        var s = await ReadyAsync(ct);
        Clear();
        var names = await _ai.SuggestNamesAsync(s, doc, InterfaceLanguage, ct);
        _output.Text = string.Join(Environment.NewLine, names);
        foreach (var name in names)
        {
            var b = new Button { Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap }, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(8, 3, 8, 3) };
            AutomationProperties.SetName(b, _loc.Format("Edit.Ai.CopyName", name));
            b.ToolTip = _loc.Format("Edit.Ai.CopyName", name);
            b.Click += (_, _) => Copy(name);
            _names.Children.Add(b);
        }
        _status.Text = _loc["Edit.Ai.NamesDone"];
    }

    internal async Task TranslateAsync(CancellationToken ct)
    {
        var session = _ctx.Documents.ActiveDocument;
        if (session?.Can(DocumentPermissions.CopyContent) == false) throw new DocumentPermissionException(DocumentPermissions.CopyContent);
        var text = _ctx.View?.TextSelection?.Text;
        if (string.IsNullOrWhiteSpace(text)) { _status.Text = _loc["Edit.Ai.Error.NoSelection"]; return; }
        var s = await ReadyAsync(ct);
        Clear();
        _output.Text = await _ai.TranslateAsync(s, text, s.TargetLanguage, Live(ct), ct);
        _status.Text = _loc["Edit.Ai.TranslateDone"];
    }

    private void Copy(string text)
    {
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
            _status.Text = _loc["Edit.Ai.Copied"];
        }
        catch (System.Runtime.InteropServices.ExternalException ex) { _status.Text = _loc.Describe(ex); }
    }
}
