using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;
using ZetPDF.Security.Watching;

namespace ZetPDF.Security.UI;

/// <summary>Monitorowane foldery: lista z włącznikami, dodawanie i zmiana, kolejka z wynikami tej sesji programu.</summary>
internal sealed class WatchedFoldersWindow : SecurityDialog
{
    private readonly FolderWatchService _watch;
    private readonly IActionWizard _wizard;
    private readonly IDialogService _dialogs;
    private readonly ListBox _folders = new() { Height = 170 }, _queue = new() { Height = 190 };
    private readonly Button _edit, _remove;
    private readonly TextBlock _empty, _emptyQueue;
    private IReadOnlyList<ActionDefinition> _actions = Array.Empty<ActionDefinition>();

    public WatchedFoldersWindow(ILocalizationService loc, FolderWatchService watch, IActionWizard wizard, IDialogService dialogs) : base(loc, "Security.Watch.Title", 760)
    {
        _watch = watch;
        _wizard = wizard;
        _dialogs = dialogs;
        AutomationProperties.SetName(_folders, loc["Security.Watch.Title"]);
        AutomationProperties.SetName(_queue, loc["Security.Watch.Queue"]);
        _edit = Ui.Button(loc, "Security.Watch.Edit", (_, _) => EditSelected());
        _remove = Ui.Button(loc, "Core.Button.Remove", (_, _) => RemoveSelected());
        _empty = Ui.Text(loc, "Security.Watch.Empty", secondary: true, wrap: true);
        _emptyQueue = Ui.Text(loc, "Security.Watch.QueueEmpty", secondary: true, wrap: true);
        var body = new StackPanel();
        body.Children.Add(Ui.Text(loc, "Security.Watch.Intro", wrap: true));
        body.Children.Add(_empty);
        body.Children.Add(_folders);
        body.Children.Add(Ui.Row(Ui.Button(loc, "Core.Button.Add", (_, _) => Add()), _edit, _remove));
        var title = Ui.Text(loc, "Security.Watch.Queue");
        title.Margin = new Thickness(0, 12, 0, 4);
        body.Children.Add(title);
        body.Children.Add(_emptyQueue);
        body.Children.Add(_queue);
        var retry = Ui.Button(loc, "Security.Watch.Retry", (_, _) =>
        {
            if ((_queue.SelectedItem as ListBoxItem)?.Tag is WatchItem item && !_watch.Retry(item.Path)) _dialogs.ShowMessage(Loc["Security.Watch.RetryGone"], Loc["Security.Watch.Title"]);
        });
        retry.IsEnabled = false;
        _queue.SelectionChanged += (_, _) => retry.IsEnabled = (_queue.SelectedItem as ListBoxItem)?.Tag is WatchItem { State: WatchState.Failed };
        body.Children.Add(Ui.Row(retry));
        SetBody(body);
        AddClose();
        _folders.SelectionChanged += (_, _) => _edit.IsEnabled = _remove.IsEnabled = _folders.SelectedItem is not null;
        _folders.MouseDoubleClick += (_, _) => EditSelected();
        _edit.IsEnabled = _remove.IsEnabled = false;
        void OnItem(object? s, WatchItem i) => Dispatcher.BeginInvoke(FillQueue);
        Loaded += async (_, _) =>
        {
            _watch.ItemChanged += OnItem;
            FillQueue();
            try { _actions = await _wizard.GetActionsAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.ShowError(ex); }
            FillFolders();
        };
        Closed += (_, _) => _watch.ItemChanged -= OnItem;
    }

    private string ActionName(string id) => _actions.FirstOrDefault(a => a.Id == id) is { } a ? (a.IsBuiltIn ? Loc[a.Name] : a.Name) : Loc["Security.Watch.ActionMissing"];

    private void FillFolders()
    {
        _folders.Items.Clear();
        foreach (var f in _watch.Folders)
        {
            var on = new CheckBox { IsChecked = f.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            AutomationProperties.SetName(on, Loc.Format("Security.Watch.EnabledFor", f.Folder));
            on.Click += (_, _) => _watch.Save(_watch.Folders.Select(x => x.Id == f.Id ? x with { Enabled = on.IsChecked == true } : x).ToList());
            var text = new StackPanel();
            text.Children.Add(Ui.Plain(f.Folder));
            text.Children.Add(Ui.Plain(Loc.Format("Security.Watch.Item", ActionName(f.ActionId), f.OutputFolder), secondary: true));
            var row = new DockPanel();
            row.Children.Add(on);
            row.Children.Add(text);
            var item = new ListBoxItem { Content = row, Tag = f };
            AutomationProperties.SetName(item, f.Folder);
            _folders.Items.Add(item);
        }
        _empty.Visibility = _folders.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _folders.Visibility = _folders.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FillQueue()
    {
        _queue.Items.Clear();
        foreach (var i in _watch.Items.Reverse())
        {
            var line = new StackPanel();
            var head = Ui.Plain(Loc.Format("Security.Watch.QueueItem", i.Time.ToString("t", Loc.CurrentCulture), Path.GetFileName(i.Path), Loc["Security.Watch.State." + i.State]));
            if (i.State == WatchState.Failed) head.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.StatusError);
            line.Children.Add(head);
            if (i.Note is { Length: > 0 } note) line.Children.Add(Ui.Plain(note, secondary: true));
            _queue.Items.Add(new ListBoxItem { Content = line, ToolTip = i.Output ?? i.Path, Tag = i });
        }
        _emptyQueue.Visibility = _queue.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _queue.Visibility = _queue.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private WatchedFolder? Selected => (_folders.SelectedItem as ListBoxItem)?.Tag as WatchedFolder;

    private void Add()
    {
        var dlg = new WatchedFolderDialog(Loc, _dialogs, _actions, _watch.Folders, null);
        if (_dialogs.ShowDialog(dlg) != true) return;
        _watch.Save(_watch.Folders.Append(dlg.Result).ToList(), dlg.Result, dlg.IncludeExisting);
        FillFolders();
    }

    private void EditSelected()
    {
        if (Selected is not { } f) return;
        var dlg = new WatchedFolderDialog(Loc, _dialogs, _actions, _watch.Folders, f);
        if (_dialogs.ShowDialog(dlg) != true) return;
        bool moved = !string.Equals(f.Folder, dlg.Result.Folder, StringComparison.OrdinalIgnoreCase);
        _watch.Save(_watch.Folders.Select(x => x.Id == f.Id ? dlg.Result : x).ToList(), moved ? dlg.Result : null, dlg.IncludeExisting);
        FillFolders();
    }

    private void RemoveSelected()
    {
        if (Selected is not { } f || !_dialogs.Confirm(Loc.Format("Security.Watch.ConfirmRemove", f.Folder), Loc["Security.Watch.Title"])) return;
        _watch.Save(_watch.Folders.Where(x => x.Id != f.Id).ToList());
        FillFolders();
    }
}

/// <summary>Dodawanie lub zmiana monitorowanego folderu.</summary>
internal sealed class WatchedFolderDialog : SecurityDialog
{
    private readonly IDialogService _dialogs;
    private readonly IReadOnlyList<WatchedFolder> _others;
    private readonly WatchedFolder _start;
    private readonly TextBox _folder, _output, _suffix;
    private readonly ComboBox _action = new();
    private readonly CheckBox _existing;

    public WatchedFolderDialog(ILocalizationService loc, IDialogService dialogs, IReadOnlyList<ActionDefinition> actions, IReadOnlyList<WatchedFolder> others, WatchedFolder? edit)
        : base(loc, edit is null ? "Security.Watch.AddTitle" : "Security.Watch.EditTitle", 600)
    {
        _dialogs = dialogs;
        _others = others;
        _start = edit ?? new WatchedFolder();
        _folder = new TextBox { Text = _start.Folder };
        _output = new TextBox { Text = _start.OutputFolder };
        _suffix = new TextBox { Text = _start.Suffix, Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
        // Działania z hasłem lub podpisem pytają użytkownika, więc nie nadają się do pracy bez nadzoru.
        foreach (var a in actions.Where(a => !ActionWizard.NeedsPasswords(a) && !ActionWizard.NeedsSignature(a)))
            _action.Items.Add(new ComboBoxItem { Tag = a, Content = a.IsBuiltIn ? loc[a.Name] : a.Name, IsSelected = a.Id == _start.ActionId });
        _existing = Ui.Check(loc, "Security.Watch.IncludeExisting");
        AutomationProperties.SetName(_folder, loc["Security.Watch.Folder"]);
        AutomationProperties.SetName(_output, loc["Security.Watch.Output"]);
        AutomationProperties.SetName(_suffix, loc["Security.Watch.Suffix"]);
        AutomationProperties.SetName(_action, loc["Security.Watch.Action"]);
        var body = new StackPanel();
        body.Children.Add(Form(
            (Ui.Text(loc, "Security.Watch.Folder"), Browse(_folder, "Security.Watch.Folder")),
            (Ui.Text(loc, "Security.Watch.Action"), _action),
            (Ui.Text(loc, "Security.Watch.Output"), Browse(_output, "Security.Watch.Output")),
            (Ui.Text(loc, "Security.Watch.Suffix"), _suffix)));
        body.Children.Add(_existing);
        body.Children.Add(Ui.Text(loc, "Security.Watch.Hint", secondary: true, wrap: true));
        SetBody(body);
        AddOkCancel();
    }

    public WatchedFolder Result => _start with
    {
        Folder = _folder.Text.Trim(), OutputFolder = _output.Text.Trim(), Suffix = _suffix.Text.Trim(), ActionId = Action?.Id ?? string.Empty,
    };

    public bool IncludeExisting => _existing.IsChecked == true;

    private ActionDefinition? Action => (_action.SelectedItem as ComboBoxItem)?.Tag as ActionDefinition;

    private DockPanel Browse(TextBox box, string titleKey)
    {
        var p = new DockPanel();
        var b = Ui.Button(Loc, "Core.Button.Browse", (_, _) => { if (_dialogs.SelectFolder(Loc[titleKey], box.Text.Length > 0 ? box.Text : null) is { } d) box.Text = d; });
        DockPanel.SetDock(b, Dock.Right);
        p.Children.Add(b);
        p.Children.Add(box);
        return p;
    }

    protected override bool Validate()
    {
        if (_suffix.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { ShowError(Loc["Security.Watch.Error.Suffix"]); return false; }
        if (FolderWatchService.Validate(Result, _others, Action) is not { } key) return true;
        ShowError(Loc[key]);
        return false;
    }
}
