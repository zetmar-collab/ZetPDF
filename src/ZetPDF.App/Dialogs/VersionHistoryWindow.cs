using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Services;
using ZetPDF.Core.Theming;

namespace ZetPDF.App.Dialogs;

/// <summary>Historia wersji dokumentu: lista z datą i operacją, podgląd stron, przywracanie, zapis jako kopia, limit miejsca.</summary>
internal sealed class VersionHistoryWindow : Window
{
    private readonly ILocalizationService _loc;
    private readonly IDialogService _dialogs;
    private readonly VersionHistory _history;
    private readonly IPdfRenderer _renderer;
    private readonly string _path;
    private readonly Func<DocumentVersion, byte[], Task<bool>> _restore;
    private readonly ListBox _list = new() { Width = 300, Margin = new Thickness(16, 0, 0, 12) };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _pageText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 110, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16) };
    private readonly TextBlock _used = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly CheckBox _enabled;
    private readonly TextBox _limit = new() { Width = 70, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _restoreButton, _copyButton, _previous, _next, _delete;
    private readonly Func<DocumentVersion, bool> _allowCopy;
    private IRenderDocument? _document;
    private int _page, _request;

    public VersionHistoryWindow(ILocalizationService loc, IDialogService dialogs, VersionHistory history, IPdfRenderer renderer, string path, Func<DocumentVersion, byte[], Task<bool>> restore, Func<DocumentVersion, bool> allowCopy)
    {
        _loc = loc;
        _dialogs = dialogs;
        _history = history;
        _renderer = renderer;
        _path = path;
        _restore = restore;
        _allowCopy = allowCopy;
        Title = loc.Format("Shell.Versions.Title", Path.GetFileName(path));
        Width = 860;
        Height = 620;
        MinWidth = 640;
        MinHeight = 420;
        ShowInTaskbar = false;
        AutomationProperties.SetAutomationId(this, "Shell.VersionHistoryWindow");

        _restoreButton = Button("Shell.Versions.Restore", async () => await RestoreAsync());
        _restoreButton.SetResourceReference(StyleProperty, "Shell.Button.Accent");
        _copyButton = Button("Shell.Versions.SaveCopy", async () => await SaveCopyAsync());
        _delete = Button("Shell.Versions.DeleteAll", DeleteAll);
        var close = Button("Core.Button.Close", Close);
        close.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { _restoreButton, _copyButton, close } };
        DockPanel.SetDock(_delete, Dock.Left);
        var footer = new Border { Padding = new Thickness(16, 12, 16, 12), Child = new DockPanel { Children = { _delete, buttons } } };
        footer.SetResourceReference(Border.BackgroundProperty, ThemeKeys.SurfaceAlt);
        DockPanel.SetDock(footer, Dock.Bottom);

        var settings = history.Settings;
        _enabled = new CheckBox { Content = loc["Shell.Versions.Enabled"], IsChecked = settings.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        _limit.Text = settings.MaxMegabytes.ToString(CultureInfo.CurrentCulture);
        AutomationProperties.SetName(_limit, loc["Shell.Versions.Limit"]);
        var options = new WrapPanel
        {
            Margin = new Thickness(16, 0, 16, 10),
            Children = { _enabled, new TextBlock { Text = loc["Shell.Versions.Limit"], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, _limit, _used },
        };
        DockPanel.SetDock(options, Dock.Bottom);
        var intro = new TextBlock { Text = loc["Shell.Versions.Intro"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 14, 16, 10) };
        DockPanel.SetDock(intro, Dock.Top);

        _previous = Button("Shell.Versions.PreviousPage", async () => await ShowPageAsync(_page - 1));
        _next = Button("Shell.Versions.NextPage", async () => await ShowPageAsync(_page + 1));
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), Children = { _previous, _pageText, _next } };
        DockPanel.SetDock(navigation, Dock.Bottom);
        var frame = new Border { BorderThickness = new Thickness(1), Child = new Grid { Children = { _image, _message } } };
        frame.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.Border);
        frame.SetResourceReference(Border.BackgroundProperty, ThemeKeys.ViewerBackground);
        var preview = new DockPanel { Margin = new Thickness(12, 0, 16, 12), Children = { navigation, frame } };

        DockPanel.SetDock(_list, Dock.Left);
        AutomationProperties.SetName(_list, Title);
        _list.SelectionChanged += async (_, _) => await ShowVersionAsync();
        Content = new DockPanel { Children = { footer, options, intro, _list, preview } };
        Refresh();
        Closed += (_, _) => { _request++; _document?.Dispose(); _document = null; SaveSettings(); };
    }

    private Button Button(string key, Action click)
    {
        var b = new Button { Content = _loc[key], MinWidth = 88, Margin = new Thickness(8, 0, 0, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private DocumentVersion? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as DocumentVersion;

    private void Refresh()
    {
        _list.Items.Clear();
        foreach (var v in _history.List(_path))
        {
            var time = v.CreatedUtc.ToLocalTime().ToString("g", _loc.CurrentCulture);
            var reason = _loc.Format("Shell.Versions.Before", _loc.HasKey(v.ReasonKey) ? _loc[v.ReasonKey] : _loc["Shell.Versions.UnknownOperation"]);
            var details = new TextBlock { Text = reason + " · " + Size(v.Size), TextWrapping = TextWrapping.Wrap };
            details.SetResourceReference(StyleProperty, "Shell.Text.Secondary");
            var item = new ListBoxItem { Tag = v, Content = new StackPanel { Margin = new Thickness(0, 4, 0, 4), Children = { new TextBlock { Text = time, FontWeight = FontWeights.SemiBold }, details } } };
            AutomationProperties.SetName(item, time + ", " + reason);
            _list.Items.Add(item);
        }
        _used.Text = _loc.Format("Shell.Versions.Used", Size(_history.UsedBytes));
        _delete.IsEnabled = _list.Items.Count > 0;
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        else _ = ShowVersionAsync();
    }

    private string Size(long bytes) => bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#", _loc.CurrentCulture) + " KB" : (bytes / 1048576.0).ToString("0.#", _loc.CurrentCulture) + " MB";

    private async Task ShowVersionAsync()
    {
        int request = ++_request;
        _document?.Dispose();
        _document = null;
        _image.Source = null;
        _pageText.Text = string.Empty;
        _restoreButton.IsEnabled = _copyButton.IsEnabled = Selected is not null;
        _previous.IsEnabled = _next.IsEnabled = false;
        _message.Text = Selected is null ? _loc["Shell.Versions.Empty"] : string.Empty;
        if (Selected is not { } version) return;
        try
        {
            var pdf = await Task.Run(() => _history.Read(version));
            var document = await _renderer.OpenAsync(pdf);
            if (request != _request) { document.Dispose(); return; }
            _document = document;
            await ShowPageAsync(0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (request == _request) _message.Text = _loc["Shell.Versions.NoPreview"];
        }
    }

    private async Task ShowPageAsync(int page)
    {
        if (_document is not { } document || page < 0 || page >= document.PageCount) return;
        _page = page;
        _pageText.Text = _loc.Format("Shell.Versions.Page", page + 1, document.PageCount);
        _previous.IsEnabled = page > 0;
        _next.IsEnabled = page < document.PageCount - 1;
        var size = document.Pages[page].DisplaySize;
        var b = await document.RenderPageAsync(page, new RenderRequest(Math.Min(2, 900 / Math.Max(1, Math.Max(size.Width, size.Height)))));
        if (!ReferenceEquals(document, _document) || page != _page) return;
        var source = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Pbgra32, null, b.Bgra, b.Stride);
        source.Freeze();
        _image.Source = source;
    }

    private async Task RestoreAsync()
    {
        if (Selected is not { } version) return;
        IsEnabled = false;
        try
        {
            var pdf = await Task.Run(() => _history.Read(version));
            if (await _restore(version, pdf)) Close();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _dialogs.ShowError(ex); }
        finally { IsEnabled = true; }
    }

    private async Task SaveCopyAsync()
    {
        if (Selected is not { } version) return;
        try { if (!_allowCopy(version)) return; }
        catch (DocumentPermissionException ex) { _dialogs.ShowError(ex); return; }
        var name = Path.GetFileNameWithoutExtension(_path) + version.CreatedUtc.ToLocalTime().ToString(" yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture) + ".pdf";
        if (_dialogs.SaveFile(_loc["Shell.Versions.SaveCopy"], new[] { FileFilter.Pdf(_loc) }, name, Path.GetDirectoryName(_path)) is not { } target) return;
        try { await SafeFile.WriteAsync(target, await Task.Run(() => _history.Read(version))); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _dialogs.ShowError(ex); }
    }

    private void DeleteAll()
    {
        if (!_dialogs.Confirm(_loc["Shell.Versions.DeleteConfirm"])) return;
        _history.Delete(_path);
        Refresh();
    }

    private void SaveSettings()
    {
        var s = _history.Settings;
        s.Enabled = _enabled.IsChecked == true;
        if (int.TryParse(_limit.Text, NumberStyles.Integer, _loc.CurrentCulture, out var mb) && mb is >= 10 and <= 100_000) s.MaxMegabytes = mb;
        _history.Settings = s;
    }
}
