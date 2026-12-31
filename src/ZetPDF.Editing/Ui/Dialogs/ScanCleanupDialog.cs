using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;
using ZetPDF.Editing.Imaging;

namespace ZetPDF.Editing.Ui.Dialogs;

/// <summary>Poprawianie skanu: wybór poprawek i podgląd strony przed i po.</summary>
internal sealed class ScanCleanupDialog : DialogBase
{
    private readonly IPdfRenderer _renderer;
    private readonly IScanCleanupService _service;
    private readonly byte[] _pdf;
    private readonly int _count;
    private readonly CheckBox _rotate, _deskew, _edges, _background, _ocr;
    private readonly Slider _contrast = new() { Minimum = 0, Maximum = 100, Value = 20, TickFrequency = 10, IsSnapToTickEnabled = true, MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _dpi, _quality, _languages;
    private readonly PageRangePicker _range;
    private readonly Image _before = new() { Stretch = Stretch.Uniform }, _after = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _pageText, _state;
    private int _page;
    private CancellationTokenSource? _preview;

    public ScanCleanupDialog(ILocalizationService loc, IPdfRenderer renderer, IScanCleanupService service, byte[] pdf, int page, int count, string languages, IReadOnlyList<string>? installed = null)
        : base(loc, "Edit.CleanScan.Title", 980)
    {
        _renderer = renderer;
        _service = service;
        _pdf = pdf;
        _page = page;
        _count = count;
        _rotate = Option("Edit.CleanScan.Rotate");
        _deskew = Option("Edit.CleanScan.Deskew");
        _edges = Option("Edit.CleanScan.Edges");
        _background = Option("Edit.CleanScan.Background");
        _ocr = Ui.Check(loc, "Edit.CleanScan.Ocr", true);
        AutomationProperties.SetName(_contrast, loc["Edit.CleanScan.Contrast"]);
        _contrast.ValueChanged += (_, _) => Refresh();
        _dpi = Choice("Edit.CleanScan.Dpi", new[] { 150, 200, 300 }, 200, v => v + " DPI");
        _quality = Choice("Edit.CleanScan.Quality", new[] { 50, 75, 90 }, 75, v => v + "%");
        _languages = Choice("Edit.CleanScan.Languages", new[] { "pol+eng" }.Concat(installed ?? new[] { "pol", "eng" }).Append(languages).Distinct().ToArray(), languages, v => v);
        _range = new PageRangePicker(loc, page, count, "scan");

        var options = new StackPanel { Width = 300, Margin = new Thickness(0, 0, 16, 0) };
        foreach (var c in new UIElement[] { _rotate, _deskew, _edges, _background }) options.Children.Add(c);
        options.Children.Add(Ui.Form(
            (Ui.Label(loc, "Edit.CleanScan.Contrast"), _contrast),
            (Ui.Label(loc, "Edit.CleanScan.Dpi"), _dpi),
            (Ui.Label(loc, "Edit.CleanScan.Quality"), _quality)));
        options.Children.Add(_ocr);
        options.Children.Add(Ui.Form((Ui.Label(loc, "Edit.CleanScan.Languages"), _languages)));
        options.Children.Add(Ui.Label(loc, "Edit.CleanScan.Pages"));
        options.Children.Add(_range);
        options.Children.Add(Ui.Label(loc, "Edit.CleanScan.Hint", secondary: true));

        _pageText = Ui.Text(string.Empty);
        _state = Ui.Text(string.Empty, secondary: true);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        nav.Children.Add(Ui.Button(loc, "Edit.CleanScan.PreviousPage", (_, _) => Step(-1)));
        _pageText.Margin = new Thickness(12, 0, 6, 0);
        nav.Children.Add(_pageText);
        nav.Children.Add(Ui.Button(loc, "Edit.CleanScan.NextPage", (_, _) => Step(1)));

        var views = new Grid { Height = 440 };
        views.ColumnDefinitions.Add(new ColumnDefinition());
        views.ColumnDefinitions.Add(new ColumnDefinition());
        views.Children.Add(View("Edit.CleanScan.Before", _before));
        var after = View("Edit.CleanScan.After", _after);
        Grid.SetColumn(after, 1);
        views.Children.Add(after);
        var right = new StackPanel();
        right.Children.Add(views);
        right.Children.Add(nav);
        right.Children.Add(_state);

        var body = new DockPanel();
        DockPanel.SetDock(options, Dock.Left);
        body.Children.Add(options);
        body.Children.Add(right);
        SetBody(body);
        AddOkCancel("Edit.CleanScan.Run");
        Loaded += (_, _) => Refresh();
        Closed += (_, _) => _preview?.Cancel();
    }

    public ScanCleanupOptions Options => Look with
    {
        Dpi = Ui.Selected<int>(_dpi), JpegQuality = Ui.Selected<int>(_quality), RecognizeText = _ocr.IsChecked == true, Languages = Ui.Selected<string>(_languages), Pages = _range.Pages,
    };

    private ScanCleanupOptions Look => new()
    {
        AutoRotate = _rotate.IsChecked == true, Deskew = _deskew.IsChecked == true, RemoveEdges = _edges.IsChecked == true, CleanBackground = _background.IsChecked == true, Contrast = (int)_contrast.Value,
    };

    protected override bool Validate()
    {
        if (_range.RangeText is not null) return true;
        ShowError(L["Edit.Range.Invalid"]);
        return false;
    }

    private CheckBox Option(string key)
    {
        var c = Ui.Check(L, key, true);
        c.Checked += (_, _) => Refresh();
        c.Unchecked += (_, _) => Refresh();
        return c;
    }

    private ComboBox Choice<T>(string nameKey, T[] values, T selected, Func<T, string> text)
    {
        var c = new ComboBox { Margin = new Thickness(0, 3, 0, 3), MinWidth = 110 };
        foreach (var v in values) c.Items.Add(new ComboBoxItem { Tag = v, Content = text(v), IsSelected = Equals(v, selected) });
        if (c.SelectedIndex < 0) c.SelectedIndex = 0;
        AutomationProperties.SetName(c, L[nameKey]);
        return c;
    }

    private DockPanel View(string key, Image image)
    {
        var p = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
        var label = Ui.Label(L, key);
        DockPanel.SetDock(label, Dock.Top);
        p.Children.Add(label);
        AutomationProperties.SetName(image, L[key]);
        p.Children.Add(new Border { Child = image, BorderThickness = new Thickness(1), Padding = new Thickness(6) }.Themed(Border.BackgroundProperty, ThemeKeys.ViewerBackground).Themed(Border.BorderBrushProperty, ThemeKeys.Border));
        return p;
    }

    private void Step(int delta)
    {
        int next = Math.Clamp(_page + delta, 0, _count - 1);
        if (next == _page) return;
        _page = next;
        Refresh();
    }

    private async void Refresh()
    {
        if (!IsLoaded) return;
        _preview?.Cancel();
        var cts = _preview = new CancellationTokenSource();
        _pageText.Text = L.Format("Edit.CleanScan.Page", _page + 1, _count);
        _state.Text = L["Edit.CleanScan.Preparing"];
        try
        {
            await Task.Delay(200, cts.Token); // przeciąganie suwaka nie liczy podglądu za każdym krokiem
            int page = _page;
            using (var doc = await _renderer.OpenAsync(_pdf, null, cts.Token))
                _before.Source = ImageCodec.ToBitmapSource(await doc.RenderPageAsync(page, RenderRequest.ForDpi(110, RenderFlags.None), cts.Token), 96);
            var after = await _service.PreviewAsync(_pdf, page, Look, cts.Token);
            if (cts.IsCancellationRequested) return;
            _after.Source = after is null ? _before.Source : ImageCodec.ToBitmapSource(after, 96);
            _state.Text = after is null ? L["Edit.CleanScan.NotScan"] : string.Empty;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!cts.IsCancellationRequested) _state.Text = L["Edit.CleanScan.PreviewFailed"];
        }
    }
}
