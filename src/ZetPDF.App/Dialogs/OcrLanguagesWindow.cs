using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;

namespace ZetPDF.App.Dialogs;

/// <summary>Języki OCR: lista dostępnych z rozmiarem, pobieranie i usuwanie.</summary>
internal sealed class OcrLanguagesWindow : Window
{
    private readonly IOcrLanguages _languages;
    private readonly IDialogService _dialogs;
    private readonly ILocalizationService _loc;
    private readonly ListBox _list = new() { Height = 320 };
    private readonly Button _download, _remove;

    public OcrLanguagesWindow(IOcrLanguages languages, IDialogService dialogs, ILocalizationService loc)
    {
        _languages = languages;
        _dialogs = dialogs;
        _loc = loc;
        Title = loc["Shell.Ocr.Languages"].TrimEnd('…'); // ten sam napis jest na przycisku
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Brush.Surface");
        AutomationProperties.SetName(_list, Title);

        _download = new Button { Content = loc["Shell.Ocr.Download"], MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        _remove = new Button { Content = loc["Core.Button.Remove"], MinWidth = 90 };
        var close = new Button { Content = loc["Shell.Ocr.Close"], MinWidth = 90, IsCancel = true };
        _download.Click += async (_, _) => await DownloadAsync();
        _remove.Click += (_, _) => Remove();
        _list.SelectionChanged += (_, _) => Enable();

        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_download);
        left.Children.Add(_remove);
        buttons.Children.Add(left);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = loc["Shell.Ocr.Intro"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        root.Children.Add(_list);
        root.Children.Add(buttons);
        Content = root;
        Fill();
    }

    private string Name(string code) => _loc["Core.Ocr.Language." + code];

    private OcrLanguage? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as OcrLanguage;

    private void Fill()
    {
        var selected = Selected?.Code;
        var installed = _languages.Installed;
        _list.Items.Clear();
        foreach (var language in _languages.Catalog.OrderBy(l => Name(l.Code), StringComparer.Create(_loc.CurrentCulture, true)))
        {
            var state = installed.Contains(language.Code) ? _loc["Shell.Ocr.Installed"] : (language.Size / (1024.0 * 1024)).ToString("0.0", _loc.CurrentCulture) + " MB";
            var item = new ListBoxItem { Content = $"{Name(language.Code)}  —  {state}", Tag = language, IsSelected = language.Code == selected };
            AutomationProperties.SetName(item, $"{Name(language.Code)}, {state}");
            _list.Items.Add(item);
        }
        Enable();
    }

    private void Enable()
    {
        bool has = Selected is { } l && _languages.Installed.Contains(l.Code);
        _download.IsEnabled = Selected is not null && !has;
        _remove.IsEnabled = has;
    }

    private async Task DownloadAsync()
    {
        if (Selected is not { } language) return;
        try
        {
            await _dialogs.RunWithProgressAsync(_loc.Format("Shell.Ocr.Downloading", Name(language.Code)), (progress, ct) => _languages.InstallAsync(language.Code, progress, ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException)
        {
            _dialogs.ShowError(ex);
        }
        Fill();
    }

    private void Remove()
    {
        if (Selected is not { } language) return;
        try { _languages.Remove(language.Code); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _dialogs.ShowError(ex); }
        Fill();
    }
}
